using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Windows;
using TrackAttack.Multiplayer;
using TrackAttack.Services;

namespace TrackAttack.Views;

/// <summary>Connects a guest and displays host-authoritative quiz state.</summary>
public partial class CooperativeGuestWindow : Window
{
    private sealed class IncomingQuiz
    {
        public Guid Id;
        public List<GuestResultRow> Results { get; } = [];
    }

    private PeerConnection? peer;
    private IGuestAudioPlayer? audio;
    private readonly CancellationTokenSource lifetime = new();
    private GuestQuizState? state;
    private bool closed;
    private bool finished;
    private long guessSequence;
    private float volume = 1;
    private readonly Func<string> readClipboard;
    private readonly Func<IGuestAudioPlayer> createAudio;

    public CooperativeGuestWindow(string profileName) : this(Clipboard.GetText, profileName) { }

    internal CooperativeGuestWindow(Func<string> readClipboard, string profileName, Func<IGuestAudioPlayer>? createAudio = null)
    {
        this.readClipboard = readClipboard;
        this.createAudio = createAudio ?? (() => new GuestAudioPlayer());
        InitializeComponent();
        GuestNameText.Text = profileName;
        GuestQuiz.GuessChanged += OnGuessChanged;
        GuestQuiz.VolumeChanged += value =>
        {
            volume = value;
            try { if (audio is not null) audio.Volume = value; }
            catch (Exception exception) when (exception is NAudio.MmException or System.Runtime.InteropServices.COMException)
            {
                if (peer is { } connection) ShowFailure(connection, $"Could not change guest volume: {exception.Message}");
                else MessageBox.Show($"Could not change guest volume: {exception.Message}", "Co-op audio", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        Closed += (_, _) =>
        {
            closed = true;
            lifetime.Cancel();
            peer?.Dispose();
            audio?.Dispose();
            lifetime.Dispose();
        };
    }

    private void OnPasteClick(object sender, RoutedEventArgs e)
    {
        string text;
        try { text = readClipboard(); }
        catch (ExternalException exception)
        {
            PasteStatusText.Text = $"Could not read the clipboard: {exception.Message}";
            return;
        }
        if (!DirectInvitation.TryParse(text, out var invitation, out var error))
        {
            PasteStatusText.Text = error;
            return;
        }
        AddressText.Text = invitation.Address;
        PortText.Text = invitation.Port.ToString();
        FingerprintText.Text = invitation.Fingerprint;
        SecretText.Password = invitation.Secret;
        PasteStatusText.Text = "Invitation pasted. Check the details, then select Connect.";
    }

    private async void OnConnectClick(object sender, RoutedEventArgs e)
    {
        var guestName = GuestNameText.Text.Trim();
        if (!QuizMessages.IsValidGuestName(guestName))
        {
            StatusText.Text = $"Guest name must be at most {QuizMessages.MaximumGuestNameLength} characters and cannot contain control characters.";
            return;
        }
        if (!int.TryParse(PortText.Text, out int port) || port is < 1 or > 65535)
        {
            StatusText.Text = "Enter a port between 1 and 65535.";
            return;
        }
        ConnectButton.IsEnabled = false;
        PasteButton.IsEnabled = false;
        GuestNameText.IsEnabled = false;
        StatusText.Text = "Connecting…";
        PeerConnection? connection = null;
        try
        {
            connection = await DirectGuest.ConnectAsync(AddressText.Text.Trim(), port,
                FingerprintText.Text.Trim(), SecretText.Password.Trim(), lifetime.Token);
            if (closed) { connection.Dispose(); return; }
            audio?.Dispose();
            audio = createAudio();
            audio.Volume = volume;
            audio.PlaybackFailed += error => Dispatcher.BeginInvoke(() => ShowFailure(connection, $"Audio playback failed: {error.Message}"));
            var incoming = new IncomingQuiz();
            connection.MessageReceived += message => OnMessage(connection, incoming, message);
            connection.Disconnected += error => Dispatcher.BeginInvoke(() => OnDisconnected(connection, error));
            if (!connection.TrySend(MessageKind.GuestIdentity, QuizMessages.Serialize(new GuestIdentity(guestName))))
                throw new IOException("Could not send the guest name to the host.");
            peer = connection;
            connection.Start();
            state = null;
            GuestQuiz.Reset();
            finished = false;
            guessSequence = 0;
            StatusText.Text = "Connected. Waiting for the host to start the quiz.";
        }
        catch (OperationCanceledException) when (closed) { connection?.Dispose(); }
        catch (OperationCanceledException)
        {
            connection?.Dispose();
            audio?.Dispose();
            audio = null;
            StatusText.Text = "Connection timed out.";
            ConnectButton.IsEnabled = true;
            PasteButton.IsEnabled = true;
            GuestNameText.IsEnabled = true;
        }
        catch (Exception exception) when (exception is IOException or SocketException or AuthenticationException
            or ArgumentException or FormatException or NAudio.MmException or System.Runtime.InteropServices.COMException)
        {
            connection?.Dispose();
            audio?.Dispose();
            audio = null;
            StatusText.Text = $"Could not connect: {exception.Message}";
            ConnectButton.IsEnabled = true;
            PasteButton.IsEnabled = true;
            GuestNameText.IsEnabled = true;
        }
    }

    private void OnMessage(PeerConnection connection, IncomingQuiz incoming, PeerMessage message)
    {
        if (!ReferenceEquals(Volatile.Read(ref peer), connection)) return;
        if (message.Kind == MessageKind.QuizStarting)
        {
            var starting = QuizMessages.ReadStarting(message.Payload);
            incoming.Id = starting.QuizId;
            incoming.Results.Clear();
            try { audio?.Reset(newQuiz: true); }
            catch (Exception exception) when (exception is InvalidOperationException or NAudio.MmException)
            {
                Dispatcher.BeginInvoke(() => ShowFailure(connection, $"Audio playback failed: {exception.Message}"));
                return;
            }
            Dispatcher.BeginInvoke(() =>
            {
                if (!ReferenceEquals(peer, connection) || closed) return;
                state = null;
                finished = false;
                GuestQuiz.Reset();
                ConnectPanel.Visibility = Visibility.Collapsed;
                ResultsPanel.Visibility = Visibility.Collapsed;
                QuizPanel.Visibility = Visibility.Visible;
                QuizTitleText.Text = "Co-op quiz";
                ConnectionText.Text = $"CO-OP GUEST · Connected to {AddressText.Text.Trim()} · Starting quiz";
            });
            return;
        }
        if (message.Kind is MessageKind.Audio or MessageKind.AudioReset)
        {
            try { audio?.Process(message); }
            catch (Exception exception) when (exception is InvalidOperationException or NAudio.MmException)
            {
                Dispatcher.BeginInvoke(() => ShowFailure(connection, $"Audio playback failed: {exception.Message}"));
            }
            return;
        }
        if (message.Kind == MessageKind.State)
        {
            var next = QuizMessages.ReadState(message.Payload);
            if (next.QuizId != incoming.Id)
                throw new InvalidDataException("Quiz state does not match the current quiz.");
            Dispatcher.BeginInvoke(() => ApplyState(connection, next));
            return;
        }
        if (message.Kind == MessageKind.ResultRows)
        {
            if (incoming.Id == Guid.Empty)
                throw new InvalidDataException("Results arrived before the quiz started.");
            var rows = QuizMessages.ReadResultRows(message.Payload);
            if (incoming.Results.Count + rows.Length > QuizMessages.MaximumResultRows)
                throw new InvalidDataException("Too many quiz results.");
            incoming.Results.AddRange(rows);
            return;
        }
        if (message.Kind == MessageKind.Finished)
        {
            var results = QuizMessages.ReadResults(message.Payload);
            if (incoming.Id == Guid.Empty || incoming.Results.Count != results.RowCount)
                throw new InvalidDataException("Incomplete quiz results.");
            var rows = incoming.Results.ToArray();
            incoming.Id = Guid.Empty;
            incoming.Results.Clear();
            try { audio?.Reset(newQuiz: false); }
            catch (Exception exception) when (exception is InvalidOperationException or NAudio.MmException)
            {
                Dispatcher.BeginInvoke(() => ShowFailure(connection, $"Audio playback failed: {exception.Message}"));
                return;
            }
            Dispatcher.BeginInvoke(() =>
            {
                if (!ReferenceEquals(peer, connection)) return;
                finished = true;
                state = null;
                GuestQuiz.Finish();
                GuestResults.ShowResults(results, rows);
                ResultsTitleText.Text = $"{QuizTitleText.Text} · Results";
                ResultsStatusText.Text = "CO-OP GUEST · Waiting for the host to start another quiz.";
                ReconnectButton.Visibility = Visibility.Collapsed;
                QuizPanel.Visibility = Visibility.Collapsed;
                ResultsPanel.Visibility = Visibility.Visible;
            });
            return;
        }
        throw new InvalidDataException("The host sent an unexpected message.");
    }

    private void ApplyState(PeerConnection connection, GuestQuizState next)
    {
        if (!ReferenceEquals(peer, connection) || closed || finished) return;
        bool clearGuess = state is null || state.SongEpoch != next.SongEpoch
            || (next.AcceptedGuestSequence > state.AcceptedGuestSequence && guessSequence <= next.AcceptedGuestSequence);
        state = next;
        QuizTitleText.Text = string.IsNullOrWhiteSpace(next.QuizTitle) ? "Co-op quiz" : next.QuizTitle;
        ConnectionText.Text = $"CO-OP GUEST · Connected to {AddressText.Text.Trim()}"
            + (next.Paused ? " · Paused by host" : "");
        ConnectPanel.Visibility = Visibility.Collapsed;
        QuizPanel.Visibility = Visibility.Visible;
        GuestQuiz.ApplyState(next, clearGuess);
        StatusText.Text = next.Paused ? "Connected; quiz paused." : "Connected.";
    }

    private void OnGuessChanged(string text)
    {
        if (state is null || peer is null || finished) return;
        peer.TrySend(MessageKind.Guess, QuizMessages.Serialize(
            new GuestGuess(state.SongEpoch, state.AnswerRevision, ++guessSequence, text) { QuizId = state.QuizId }));
    }

    private void ShowFailure(PeerConnection connection, string message)
    {
        if (!ReferenceEquals(peer, connection)) return;
        connection.Dispose();
        OnDisconnected(connection, new InvalidOperationException(message));
    }

    private void OnDisconnected(PeerConnection connection, Exception? error)
    {
        if (!ReferenceEquals(peer, connection) || closed) return;
        peer = null;
        audio?.Dispose();
        audio = null;
        state = null;
        if (!finished)
        {
            GuestQuiz.Reset();
            QuizPanel.Visibility = Visibility.Collapsed;
            ConnectPanel.Visibility = Visibility.Visible;
        }
        else
        {
            ResultsStatusText.Text = error is null
                ? "Disconnected from the host. Reconnect to play again."
                : $"Disconnected: {error.Message} Reconnect to play again.";
            ReconnectButton.Visibility = Visibility.Visible;
        }
        ConnectButton.IsEnabled = true;
        PasteButton.IsEnabled = true;
        GuestNameText.IsEnabled = true;
        StatusText.Text = error is null
            ? "Disconnected. Connect again to rejoin."
            : $"Disconnected: {error.Message} Connect again to rejoin.";
    }

    private void OnReconnectClick(object sender, RoutedEventArgs e)
    {
        ResultsPanel.Visibility = Visibility.Collapsed;
        ConnectPanel.Visibility = Visibility.Visible;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
