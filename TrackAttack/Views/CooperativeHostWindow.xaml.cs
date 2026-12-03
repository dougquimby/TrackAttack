using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using TrackAttack.Multiplayer;
using TrackAttack.Services;
using TrackAttack.Settings;

namespace TrackAttack.Views;

/// <summary>Creates a direct host lobby and hands it to quiz setup.</summary>
public partial class CooperativeHostWindow : Window
{
    private CooperativeHostSession? session;
    private bool transferred;
    private readonly Action<string> copyText;
    private readonly Action<int> saveDelay;
    public event Action<CooperativeHostSession>? SetupRequested;

    public CooperativeHostWindow() : this(Clipboard.SetText,
        AppSettings.Load().HeadToHeadAudioDelayMilliseconds, SaveAudioDelay) { }

    internal CooperativeHostWindow(Action<string> copyText) : this(copyText, 0, _ => { }) { }

    internal CooperativeHostWindow(Action<string> copyText, int delay, Action<int> saveDelay)
    {
        this.copyText = copyText;
        this.saveDelay = saveDelay;
        InitializeComponent();
        DelayText.Text = delay.ToString();
        Closed += (_, _) =>
        {
            if (session is null) return;
            session.GuestConnected -= OnConnected;
            session.GuestDisconnected -= OnDisconnected;
            session.ConnectionRejected -= OnRejected;
            session.ListenerFailed -= OnListenerFailed;
            if (!transferred) session.Dispose();
        };
    }

    private static void SaveAudioDelay(int delay)
    {
        var settings = AppSettings.Load();
        settings.HeadToHeadAudioDelayMilliseconds = delay;
        settings.Save();
    }

    private void OnModeChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (DelayPanel is not null)
            DelayPanel.Visibility = ModeCombo.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnHostClick(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(PortText.Text, out int port) || port is < 1 or > 65535)
        {
            StatusText.Text = "Enter a port between 1 and 65535.";
            return;
        }
        try
        {
            session = new CooperativeHostSession(port);
            session.GuestConnected += OnConnected;
            session.GuestDisconnected += OnDisconnected;
            session.ConnectionRejected += OnRejected;
            session.ListenerFailed += OnListenerFailed;
            InvitationPort.Text = session.Port.ToString();
            FingerprintText.Text = session.Fingerprint;
            SecretText.Text = session.Secret;
            CopyButton.IsEnabled = true;
            HostButton.IsEnabled = false;
            PortText.IsEnabled = false;
            StatusText.Text = "Waiting for a guest. Keep this window open.";
        }
        catch (Exception exception) when (exception is SocketException or CryptographicException or UnauthorizedAccessException)
        {
            StatusText.Text = $"Could not open the lobby: {exception.Message}";
        }
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (!IPAddress.TryParse(AddressText.Text.Trim(), out var address)
            || address.AddressFamily != AddressFamily.InterNetwork)
        {
            CopyStatusText.Text = "Enter the host IPv4 address before copying the invitation.";
            AddressText.Focus();
            return;
        }

        if (session is null)
        {
            CopyStatusText.Text = "Open the lobby before copying an invitation.";
            return;
        }
        var invitation = new DirectInvitation(address.ToString(), session.Port, session.Fingerprint, session.Secret).Format();
        try
        {
            copyText(invitation);
            CopyStatusText.Text = "Invitation copied. Share it privately.";
        }
        catch (ExternalException exception)
        {
            CopyStatusText.Text = $"Could not copy the invitation: {exception.Message}";
        }
    }

    private void OnConnected(PeerConnection peer)
    {
        StatusText.Text = "Guest connected. Configure a local quiz when ready.";
        SetupButton.IsEnabled = true;
        ReadyBanner.Visibility = Visibility.Visible;
        SetupButton.BringIntoView();
    }

    private void OnDisconnected(PeerConnection peer, Exception? error)
    {
        if (session?.HasIdentifiedGuest == true) return;
        StatusText.Text = "Guest disconnected. Waiting for them to reconnect.";
        SetupButton.IsEnabled = false;
        ReadyBanner.Visibility = Visibility.Collapsed;
    }

    private void OnRejected(Exception error) => StatusText.Text = $"Guest connection rejected: {error.Message}";

    private void OnListenerFailed(Exception error)
    {
        StatusText.Text = $"Lobby stopped: {error.Message}";
        SetupButton.IsEnabled = false;
        CopyButton.IsEnabled = false;
        ReadyBanner.Visibility = Visibility.Collapsed;
    }

    private void OnSetupClick(object sender, RoutedEventArgs e)
    {
        if (session?.HasIdentifiedGuest != true) return;
        bool headToHead = ModeCombo.SelectedIndex == 1;
        int delay = 0;
        if (headToHead)
        {
            if (!int.TryParse(DelayText.Text, out delay) || delay is < 0 or > 5000)
            {
                StatusText.Text = "Enter a host audio delay between 0 and 5000 milliseconds.";
                DelayText.Focus();
                return;
            }
            try { saveDelay(delay); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SettingsLoadException)
            {
                StatusText.Text = $"Could not save the audio delay: {exception.Message}";
                return;
            }
        }
        session.IsHeadToHead = headToHead;
        session.HeadAudioDelayMilliseconds = delay;
        transferred = true;
        SetupRequested?.Invoke(session);
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();
}
