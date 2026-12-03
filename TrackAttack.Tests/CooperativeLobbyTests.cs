using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.IO;
using TrackAttack.Multiplayer;
using TrackAttack.Settings;
using TrackAttack.Views;

namespace TrackAttack.Tests;

public sealed class CooperativeLobbyTests
{
    [Fact]
    public void DefaultDelayAppliesToMissingSettingsButPreservesSavedZero()
    {
        string path = Path.Combine(Path.GetTempPath(), $"TrackAttack-settings-{Guid.NewGuid():N}.json");
        try
        {
            Assert.Equal(15, AppSettings.Load(path).HeadToHeadAudioDelayMilliseconds);
            var settings = new AppSettings { HeadToHeadAudioDelayMilliseconds = 0 };
            settings.Save(path);
            Assert.Equal(0, AppSettings.Load(path).HeadToHeadAudioDelayMilliseconds);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task HeadToHeadLobbyValidatesAndPersistsManualDelay()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher? dispatcher = null;
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            CooperativeHostWindow? window = null;
            PeerConnection? guest = null;
            TrackAttack.Services.CooperativeHostSession? transferred = null;
            string path = Path.Combine(Path.GetTempPath(), $"TrackAttack-settings-{Guid.NewGuid():N}.json");
            try
            {
                window = new CooperativeHostWindow(_ => { }, 125, delay =>
                {
                    var settings = AppSettings.Load(path);
                    settings.HeadToHeadAudioDelayMilliseconds = delay;
                    settings.Save(path);
                });
                window.SetupRequested += session => transferred = session;
                var mode = Assert.IsType<ComboBox>(window.FindName("ModeCombo"));
                mode.SelectedIndex = 1;
                var delay = Assert.IsType<TextBox>(window.FindName("DelayText"));
                Assert.Equal("125", delay.Text);
                Assert.Equal(Visibility.Visible, Assert.IsType<StackPanel>(window.FindName("DelayPanel")).Visibility);
                var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                listener.Stop();
                Assert.IsType<TextBox>(window.FindName("PortText")).Text = port.ToString();
                Assert.IsType<Button>(window.FindName("HostButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                async void Run()
                {
                    try
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                        guest = await DirectGuest.ConnectAsync("127.0.0.1", port,
                            Assert.IsType<TextBox>(window.FindName("FingerprintText")).Text,
                            Assert.IsType<TextBox>(window.FindName("SecretText")).Text, timeout.Token);
                        guest.TrySend(MessageKind.GuestIdentity, QuizMessages.Serialize(new GuestIdentity("Guest")));
                        guest.Start();
                        var setup = Assert.IsType<Button>(window.FindName("SetupButton"));
                        while (!setup.IsEnabled) await Task.Delay(20, timeout.Token);
                        delay.Text = "5001";
                        setup.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.Null(transferred);
                        Assert.Contains("0 and 5000", Assert.IsType<TextBlock>(window.FindName("StatusText")).Text);
                        delay.Text = "275";
                        setup.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.NotNull(transferred);
                        Assert.True(transferred.IsHeadToHead);
                        Assert.Equal(275, transferred.HeadAudioDelayMilliseconds);
                        Assert.Equal(275, AppSettings.Load(path).HeadToHeadAudioDelayMilliseconds);
                        window = null;
                        completion.TrySetResult();
                    }
                    catch (Exception exception) { completion.TrySetException(exception); }
                    finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
                }
                Run();
                Dispatcher.Run();
            }
            catch (Exception exception) { completion.TrySetException(exception); }
            finally { guest?.Dispose(); transferred?.Dispose(); window?.Close(); File.Delete(path); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await completion.Task.WaitAsync(TimeSpan.FromSeconds(15)); }
        finally { dispatcher?.BeginInvokeShutdown(DispatcherPriority.Send); thread.Join(TimeSpan.FromSeconds(5)); }
    }

    [Fact]
    public async Task HostReadyBannerAppearsOnConnectionAndDisappearsOnDisconnect()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher? dispatcher = null;
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            CooperativeHostWindow? window = null;
            PeerConnection? guest = null;
            try
            {
                window = new CooperativeHostWindow(_ => { });
                var banner = Assert.IsType<Border>(window.FindName("ReadyBanner"));
                var setup = Assert.IsType<Button>(window.FindName("SetupButton"));
                Assert.Equal(Visibility.Collapsed, banner.Visibility);
                Assert.False(setup.IsEnabled);
                var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                listener.Stop();
                Assert.IsType<TextBox>(window.FindName("PortText")).Text = port.ToString();
                Assert.IsType<Button>(window.FindName("HostButton"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                string fingerprint = Assert.IsType<TextBox>(window.FindName("FingerprintText")).Text;
                string secret = Assert.IsType<TextBox>(window.FindName("SecretText")).Text;
                bool connected = false;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
                timer.Tick += (_, _) =>
                {
                    if (!connected && guest is not null && banner.Visibility == Visibility.Visible)
                    {
                        connected = true;
                        if (!setup.IsEnabled)
                        {
                            completion.TrySetException(new InvalidOperationException("Setup was not enabled when the guest connected."));
                            dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                            return;
                        }
                        guest?.Dispose();
                    }
                    else if (connected && banner.Visibility == Visibility.Collapsed)
                    {
                        if (setup.IsEnabled)
                            completion.TrySetException(new InvalidOperationException("Setup remained enabled after the guest disconnected."));
                        else
                            completion.TrySetResult();
                        timer.Stop();
                        dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                    }
                };
                timer.Start();
                async void Connect()
                {
                    try
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                        guest = await DirectGuest.ConnectAsync("127.0.0.1", port, fingerprint, secret, timeout.Token);
                        Assert.True(guest.TrySend(MessageKind.GuestIdentity, QuizMessages.Serialize(new GuestIdentity(""))));
                        guest.Start();
                    }
                    catch (Exception exception) { completion.TrySetException(exception); dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
                }
                Connect();
                Dispatcher.Run();
            }
            catch (Exception exception) { completion.TrySetException(exception); }
            finally { guest?.Dispose(); window?.Close(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await completion.Task.WaitAsync(TimeSpan.FromSeconds(15)); }
        finally { dispatcher?.BeginInvokeShutdown(DispatcherPriority.Send); thread.Join(TimeSpan.FromSeconds(5)); }
    }

    [Fact]
    public async Task PasteInvitationPopulatesAllFieldsAndPreservesThemOnFailure()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            CooperativeGuestWindow? window = null;
            try
            {
                var invitation = new DirectInvitation("192.168.1.20", 45821, new string('A', 64), new string('B', 64));
                string text = invitation.Format();
                bool failRead = false;
                window = new CooperativeGuestWindow(() => failRead ? throw new ExternalException("Clipboard unavailable") : text, "Guest profile");
                Assert.Equal("Guest profile", Assert.IsType<TextBox>(window.FindName("GuestNameText")).Text);
                var button = Assert.IsType<Button>(window.FindName("PasteButton"));
                var address = Assert.IsType<TextBox>(window.FindName("AddressText"));
                var port = Assert.IsType<TextBox>(window.FindName("PortText"));
                var fingerprint = Assert.IsType<TextBox>(window.FindName("FingerprintText"));
                var secret = Assert.IsType<PasswordBox>(window.FindName("SecretText"));
                var status = Assert.IsType<TextBlock>(window.FindName("PasteStatusText"));
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(invitation.Address, address.Text);
                Assert.Equal(invitation.Port.ToString(), port.Text);
                Assert.Equal(invitation.Fingerprint, fingerprint.Text);
                Assert.Equal(invitation.Secret, secret.Password);
                Assert.Contains("pasted", status.Text);

                text = invitation.Format().Replace(invitation.Secret, "invalid");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Contains("secret", status.Text);
                Assert.Equal(invitation.Address, address.Text);
                Assert.Equal(invitation.Port.ToString(), port.Text);
                Assert.Equal(invitation.Fingerprint, fingerprint.Text);
                Assert.Equal(invitation.Secret, secret.Password);

                failRead = true;
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Contains("Clipboard unavailable", status.Text);
                Assert.Equal(invitation.Secret, secret.Password);
                window.Close();
                window = null;
                completion.SetResult();
            }
            catch (Exception exception) { completion.SetException(exception); }
            finally { window?.Close(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task;
    }

    [Fact]
    public async Task CopyInvitationRequiresAddressAndIncludesAllConnectionDetails()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            CooperativeHostWindow? window = null;
            try
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
                string? copied = null;
                bool failCopy = false;
                window = new CooperativeHostWindow(text =>
                {
                    if (failCopy) throw new ExternalException("Clipboard unavailable");
                    copied = text;
                });
                var button = Assert.IsType<Button>(window.FindName("CopyButton"));
                Assert.False(button.IsEnabled);
                var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                listener.Stop();
                Assert.IsType<TextBox>(window.FindName("PortText")).Text = port.ToString();
                Assert.IsType<Button>(window.FindName("HostButton"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(button.IsEnabled);

                var address = Assert.IsType<TextBox>(window.FindName("AddressText"));
                var status = Assert.IsType<TextBlock>(window.FindName("CopyStatusText"));
                address.Text = "::1";
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Null(copied);
                Assert.Contains("IPv4", status.Text);

                address.Text = "192.168.1.20";
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(
                    $"TrackAttack multiplayer invitation\nHost IPv4 address: 192.168.1.20\nPort: {port}\n"
                    + $"Certificate fingerprint: {Assert.IsType<TextBox>(window.FindName("FingerprintText")).Text}\n"
                    + $"Secret: {Assert.IsType<TextBox>(window.FindName("SecretText")).Text}", copied);
                Assert.Contains("copied", status.Text);

                failCopy = true;
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Contains("Clipboard unavailable", status.Text);
                window.Close();
                window = null;
                completion.SetResult();
            }
            catch (Exception exception) { completion.SetException(exception); }
            finally { window?.Close(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task;
    }
}
