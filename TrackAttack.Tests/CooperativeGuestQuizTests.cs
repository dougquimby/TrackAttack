using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Text;
using System.Reflection;
using TrackAttack.Data;
using TrackAttack.Models;
using TrackAttack.Multiplayer;
using TrackAttack.Services;
using TrackAttack.Settings;
using TrackAttack.Views;

namespace TrackAttack.Tests;

public sealed class CooperativeGuestQuizTests
{
    [Fact]
    public async Task CountdownDefersStartAndResumeAndDisposalCancelsIt()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher? dispatcher = null;
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            QuizView? quiz = null;
            QuizView? cancelled = null;
            async void Run()
            {
                try
                {
                    var songs = new[] { new Song { Title = "First", Artist = "Artist", SourcePath = "first",
                        Duration = TimeSpan.FromMinutes(3) } };
                    var settings = new AppSettings { QuizCountdownEnabled = true, QuizCountdownSeconds = 1 };
                    var playback = new CountdownPlayback();
                    quiz = new QuizView(new QuizConfig(), songs, [], new MemoryHistory(), playback, initialSettings: settings);
                    var engine = Assert.IsType<TrackAttack.Engine.QuizEngine>(typeof(QuizView)
                        .GetField("_engine", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(quiz));
                    var overlay = Assert.IsType<Grid>(quiz.FindName("CountdownOverlay"));
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    quiz.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                    Assert.Equal(Visibility.Visible, overlay.Visibility);
                    await Task.Delay(500);
                    Assert.False(engine.IsRunning);
                    Assert.Equal(0, playback.Plays);
                    while (!engine.IsRunning) await Task.Delay(20);
                    Assert.True(clock.Elapsed >= TimeSpan.FromSeconds(1));
                    Assert.Equal(Visibility.Collapsed, overlay.Visibility);
                    Assert.Equal(1, playback.Plays);
                    var pause = Assert.IsType<Button>(quiz.FindName("QuizPauseButton"));
                    pause.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.True(engine.IsPaused);
                    var remaining = engine.RemainingSeconds;
                    clock.Restart();
                    pause.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal(Visibility.Visible, overlay.Visibility);
                    await Task.Delay(500);
                    Assert.True(engine.IsPaused);
                    Assert.Equal(remaining, engine.RemainingSeconds);
                    Assert.Equal(0, playback.Resumes);
                    while (engine.IsPaused) await Task.Delay(20);
                    Assert.True(clock.Elapsed >= TimeSpan.FromSeconds(1));
                    Assert.Equal(1, playback.Resumes);
                    var cancelledPlayback = new CountdownPlayback();
                    cancelled = new QuizView(new QuizConfig(), songs, [], new MemoryHistory(), cancelledPlayback, initialSettings: settings);
                    cancelled.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                    cancelled.Dispose();
                    await Task.Delay(1200);
                    Assert.Equal(0, cancelledPlayback.Plays);
                    completion.TrySetResult();
                }
                catch (Exception exception) { completion.TrySetException(exception); }
                finally
                {
                    quiz?.Dispose();
                    cancelled?.Dispose();
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            }
            Run();
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await completion.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
        finally { dispatcher?.BeginInvokeShutdown(DispatcherPriority.Send); thread.Join(TimeSpan.FromSeconds(5)); }
    }

    [Fact]
    public async Task GuestSeesHostCountdownAndReconnectRestartsPendingStart()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher? dispatcher = null;
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            CooperativeHostSession? host = null;
            CooperativeGuestWindow? guest = null;
            QuizView? quiz = null;
            async void Run()
            {
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    host = new CooperativeHostSession(0);
                    async Task<CooperativeGuestWindow> Connect()
                    {
                        var window = new CooperativeGuestWindow(() => "", "Guest", () => new FakeGuestAudio());
                        Assert.IsType<TextBox>(window.FindName("AddressText")).Text = "127.0.0.1";
                        Assert.IsType<TextBox>(window.FindName("PortText")).Text = host.Port.ToString();
                        Assert.IsType<TextBox>(window.FindName("FingerprintText")).Text = host.Fingerprint;
                        Assert.IsType<PasswordBox>(window.FindName("SecretText")).Password = host.Secret;
                        Assert.IsType<Button>(window.FindName("ConnectButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        while (!host.HasIdentifiedGuest) await Task.Delay(20, timeout.Token);
                        return window;
                    }
                    guest = await Connect();
                    var playback = new CountdownPlayback();
                    var song = new Song { Title = "First", Artist = "Artist", SourcePath = "first", Duration = TimeSpan.FromMinutes(3) };
                    quiz = new QuizView(new QuizConfig { IsCooperative = true }, [song], [], new MemoryHistory(), playback,
                        cooperativeHost: host, initialSettings: new AppSettings { QuizCountdownEnabled = true, QuizCountdownSeconds = 1 })
                        { ChooseOnGuestDisconnect = _ => MessageBoxResult.Yes };
                    var engine = Assert.IsType<TrackAttack.Engine.QuizEngine>(typeof(QuizView)
                        .GetField("_engine", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(quiz));
                    var guestView = Assert.IsType<CooperativeGuestQuizView>(guest.FindName("GuestQuiz"));
                    var hostOverlay = Assert.IsType<Grid>(quiz.FindName("CountdownOverlay"));
                    var guestOverlay = Assert.IsType<Grid>(guestView.FindName("CountdownOverlay"));
                    quiz.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                    while (guestOverlay.Visibility != Visibility.Visible) await Task.Delay(20, timeout.Token);
                    Assert.False(engine.IsRunning);
                    host.Current!.Dispose();
                    while (hostOverlay.Visibility != Visibility.Collapsed) await Task.Delay(20, timeout.Token);
                    await Task.Delay(1200, timeout.Token);
                    Assert.False(engine.IsRunning);
                    Assert.Equal(0, playback.Plays);
                    guest.Close();
                    guest = await Connect();
                    guestView = Assert.IsType<CooperativeGuestQuizView>(guest.FindName("GuestQuiz"));
                    guestOverlay = Assert.IsType<Grid>(guestView.FindName("CountdownOverlay"));
                    while (guestOverlay.Visibility != Visibility.Visible) await Task.Delay(20, timeout.Token);
                    Assert.Equal(Visibility.Visible, hostOverlay.Visibility);
                    Assert.False(engine.IsRunning);
                    while (!engine.IsRunning || guestOverlay.Visibility != Visibility.Collapsed) await Task.Delay(20, timeout.Token);
                    Assert.Equal(1, playback.Plays);
                    var pause = Assert.IsType<Button>(quiz.FindName("QuizPauseButton"));
                    pause.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    pause.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    while (guestOverlay.Visibility != Visibility.Visible) await Task.Delay(20, timeout.Token);
                    Assert.True(engine.IsPaused);
                    Assert.Equal(0, playback.Resumes);
                    while (engine.IsPaused || guestOverlay.Visibility != Visibility.Collapsed) await Task.Delay(20, timeout.Token);
                    Assert.Equal(1, playback.Resumes);
                    completion.TrySetResult();
                }
                catch (Exception exception) { completion.TrySetException(exception); }
                finally
                {
                    quiz?.Dispose();
                    guest?.Close();
                    host?.Dispose();
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            }
            Run();
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await completion.Task.WaitAsync(TimeSpan.FromSeconds(20)); }
        finally { dispatcher?.BeginInvokeShutdown(DispatcherPriority.Send); thread.Join(TimeSpan.FromSeconds(5)); }
    }

    [Fact]
    public async Task CompetitiveScoreboardsHighlightLeadersAndShowClearResults()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var name = new string('A', 100);
                var board = new HeadToHeadScoreboard();
                board.ShowScores(name, "Bob", 1.5, 2);
                board.Measure(new Size(280, 100));
                board.Arrange(new Rect(0, 0, 280, 100));
                board.UpdateLayout();
                var hostName = Assert.IsType<TextBlock>(board.FindName("HostNameText"));
                Assert.Equal(TextTrimming.CharacterEllipsis, hostName.TextTrimming);
                Assert.Equal(name, hostName.ToolTip);
                Assert.InRange(hostName.ActualWidth, 20, 100);
                Assert.Equal(Visibility.Visible, Assert.IsType<TextBlock>(board.FindName("GuestLeadText")).Visibility);
                Assert.Equal(Visibility.Collapsed, Assert.IsType<TextBlock>(board.FindName("HostLeadText")).Visibility);
                board.ShowScores("", "", 2, 2, true);
                Assert.Equal("Host", hostName.Text);
                Assert.Equal("Guest", Assert.IsType<TextBlock>(board.FindName("GuestNameText")).Text);
                Assert.Equal(Visibility.Collapsed, Assert.IsType<TextBlock>(board.FindName("GuestLeadText")).Visibility);
                Assert.Equal("It's a tie!", Assert.IsType<TextBlock>(board.FindName("OutcomeText")).Text);
                board.ShowScores("Alice", "Bob", 3, 2, false);
                Assert.Equal("MATCH ENDED EARLY", Assert.IsType<TextBlock>(board.FindName("OutcomeText")).Text);

                var result = new GuestQuizResults(0, 0, 0, false, 0, 10, false, false, 1)
                {
                    Competition = new GuestCompetitionResult(1.5, 2, true) { HostName = "Alice", GuestName = "Bob" }
                };
                var guestResults = new CooperativeGuestResultsView();
                guestResults.ShowResults(result, []);
                var guestBoard = Assert.IsType<HeadToHeadScoreboard>(guestResults.FindName("CompetitiveScoreboard"));
                Assert.Equal("Bob wins!", Assert.IsType<TextBlock>(guestBoard.FindName("OutcomeText")).Text);
                Assert.Equal("WINNER", Assert.IsType<TextBlock>(guestBoard.FindName("GuestLeadText")).Text);
                Assert.Equal("1.5", Assert.IsType<TextBlock>(guestBoard.FindName("HostPointsText")).Text);
                Assert.Equal("2", Assert.IsType<TextBlock>(guestBoard.FindName("GuestPointsText")).Text);
                guestResults.ShowResults(result with { Competition = null }, []);
                Assert.Equal(Visibility.Collapsed, guestBoard.Visibility);
                Assert.Equal(Visibility.Visible, Assert.IsType<TextBlock>(guestResults.FindName("ScoreText")).Visibility);

                completion.SetResult();
            }
            catch (Exception exception) { completion.SetException(exception); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task;
    }

    [Fact]
    public async Task HeadToHeadPassVotesDoNotPromptAndReconnectResumesTheMatch()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher? dispatcher = null;
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            CooperativeHostSession? host = null;
            PeerConnection? guest = null;
            QuizView? quiz = null;
            try
            {
                host = new CooperativeHostSession(0) { IsHeadToHead = true };
                var config = new QuizConfig
                {
                    IsCooperative = true, QuizMode = QuizMode.GuessBoth, TimerMode = TimerMode.PerSong,
                    TimePerSong = TimeSpan.FromMinutes(2), ClipPlaybackMode = ClipPlaybackMode.Loop,
                    SkipOnCorrectGuess = true, FuzzySongTitleMatching = false, FuzzyArtistMatching = false
                };
                var songs = Enumerable.Range(1, 2).Select(i => new Song
                {
                    Title = $"Title {i}", Artist = $"Artist {i}", SourcePath = $"private-{i}",
                    Duration = TimeSpan.FromMinutes(3)
                }).ToArray();
                var history = new MemoryHistory();
                var approvals = 0;
                quiz = new QuizView(config, songs, [], history, new SilentPlayback(),
                    cooperativeHost: host, initialSettings: new AppSettings())
                {
                    ApproveGuestAction = _ => { approvals++; return true; },
                    ChooseOnGuestDisconnect = _ => MessageBoxResult.Yes
                };
                var engine = Assert.IsType<TrackAttack.Engine.QuizEngine>(typeof(QuizView)
                    .GetField("_engine", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(quiz));
                GuestQuizState? current = null;
                async Task Connect(CancellationToken token)
                {
                    guest = await DirectGuest.ConnectAsync("127.0.0.1", host.Port, host.Fingerprint, host.Secret, token);
                    guest.MessageReceived += message =>
                    {
                        if (message.Kind == MessageKind.State)
                        {
                            var state = QuizMessages.ReadState(message.Payload);
                            dispatcher.BeginInvoke(() => current = state);
                        }
                    };
                    Assert.True(guest.TrySend(MessageKind.GuestIdentity, QuizMessages.Serialize(new GuestIdentity("Guest"))));
                    guest.Start();
                }
                async Task WaitUntil(Func<bool> condition, CancellationToken token)
                {
                    while (!condition()) await Task.Delay(20, token);
                }
                async void Run()
                {
                    try
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                        await Connect(timeout.Token);
                        await WaitUntil(() => host.HasIdentifiedGuest, timeout.Token);
                        quiz.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                        await WaitUntil(() => current?.SongNumber == 1, timeout.Token);
                        Assert.IsType<TextBox>(quiz.FindName("AnswerText")).Text = "Title 1";
                        var first = current!;
                        Assert.True(guest!.TrySend(MessageKind.ActionRequest, QuizMessages.Serialize(
                            new GuestActionRequest(first.QuizId, first.SongEpoch, 1, HeadToHeadAction.Pass))));
                        await WaitUntil(() => current?.Competition?.GuestVotedToPass == true, timeout.Token);
                        Assert.False(engine.IsPaused);
                        Assert.False(current!.Paused);
                        Assert.Equal(0, approvals);
                        Assert.Contains("guest voted to pass", Assert.IsType<TextBlock>(quiz.FindName("PassVoteText")).Text);
                        Assert.Equal("Title 1", engine.CurrentSong!.Title);
                        Assert.True(guest.TrySend(MessageKind.ActionRequest, QuizMessages.Serialize(
                            new GuestActionRequest(first.QuizId, first.SongEpoch, 2, HeadToHeadAction.Pass))));
                        await Task.Delay(100, timeout.Token);
                        Assert.Equal("Title 1", engine.CurrentSong!.Title);
                        Assert.IsType<Button>(quiz.FindName("PassButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        await WaitUntil(() => current?.SongNumber == 2, timeout.Token);
                        Assert.False(current!.Competition!.GuestVotedToPass);
                        Assert.False(current.Competition.HostVotedToPass);
                        Assert.Equal(0, approvals);
                        var secondSong = current;
                        Assert.True(guest.TrySend(MessageKind.ActionRequest, QuizMessages.Serialize(
                            new GuestActionRequest(secondSong.QuizId, secondSong.SongEpoch, 3, HeadToHeadAction.Pass))));
                        await WaitUntil(() => current?.Competition?.GuestVotedToPass == true, timeout.Token);
                        guest.Dispose();
                        await WaitUntil(() => engine.IsPaused && host.Current is null, timeout.Token);
                        current = null;
                        await Connect(timeout.Token);
                        await WaitUntil(() => host.HasIdentifiedGuest && !engine.IsPaused && current?.SongNumber == 2, timeout.Token);
                        var second = current!;
                        Assert.False(second.Competition!.GuestVotedToPass);
                        Assert.True(guest!.TrySend(MessageKind.Guess, QuizMessages.Serialize(
                            new GuestGuess(second.SongEpoch, second.AnswerRevision, 1, "Title 2") { QuizId = second.QuizId })));
                        await WaitUntil(() => current?.AnswerRevision > second.AnswerRevision, timeout.Token);
                        second = current!;
                        Assert.True(guest.TrySend(MessageKind.Guess, QuizMessages.Serialize(
                            new GuestGuess(second.SongEpoch, second.AnswerRevision, 2, "Artist 2") { QuizId = second.QuizId })));
                        await WaitUntil(() => history.LastSaved is not null, timeout.Token);
                        Assert.Equal(1.5, history.LastSaved!.HeadToHead!.HostPoints);
                        Assert.Equal(2, history.LastSaved.HeadToHead.GuestPoints);
                        completion.TrySetResult();
                    }
                    catch (Exception exception) { completion.TrySetException(exception); }
                    finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
                }
                Run();
                Dispatcher.Run();
            }
            catch (Exception exception) { completion.TrySetException(exception); }
            finally { quiz?.Dispose(); guest?.Dispose(); host?.Dispose(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await completion.Task.WaitAsync(TimeSpan.FromSeconds(20)); }
        finally { dispatcher?.BeginInvokeShutdown(DispatcherPriority.Send); thread.Join(TimeSpan.FromSeconds(5)); }
    }

    [Fact]
    public async Task HeadToHeadGuestReceivesArtworkAndCanRequestSharedActions()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher? dispatcher = null;
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            CooperativeHostSession? host = null;
            CooperativeGuestWindow? guest = null;
            try
            {
                host = new CooperativeHostSession(0) { IsHeadToHead = true };
                guest = new CooperativeGuestWindow(() => "", "Guest", () => new FakeGuestAudio());
                Assert.IsType<TextBox>(guest.FindName("AddressText")).Text = "127.0.0.1";
                Assert.IsType<TextBox>(guest.FindName("PortText")).Text = host.Port.ToString();
                Assert.IsType<TextBox>(guest.FindName("FingerprintText")).Text = host.Fingerprint;
                Assert.IsType<PasswordBox>(guest.FindName("SecretText")).Password = host.Secret;
                var guestView = Assert.IsType<CooperativeGuestQuizView>(guest.FindName("GuestQuiz"));
                var requested = new TaskCompletionSource<GuestActionRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
                var passRequested = new TaskCompletionSource<GuestActionRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
                host.ActionRequested += (_, request) =>
                {
                    if (request.Action == HeadToHeadAction.Pass) passRequested.TrySetResult(request);
                    else requested.TrySetResult(request);
                };
                async void Run()
                {
                    try
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                        Assert.IsType<Button>(guest.FindName("ConnectButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        while (!host.HasIdentifiedGuest) await Task.Delay(20, timeout.Token);
                        var peer = host.Current!;
                        var quizId = Guid.NewGuid();
                        Assert.True(peer.TrySend(MessageKind.QuizStarting, QuizMessages.Serialize(new GuestQuizStarting(quizId))));
                        var competition = new GuestCompetitionState(1.5, 0.5, true, false, false, false, true, null)
                            { HostName = "Alice", GuestName = "Bob", HostVotedToPass = true };
                        var state = new GuestQuizState(1, 0, 0, 1, 1, 25, 2, 0, false, 0, "Guess", true,
                            false, [new GuestSongRow(1, "", "", "Playing")], ["Album cover"], "Match", 1,
                            0, 15, 0, 180, -1, -1, -1, 1, false, 0, false, 0, false, false)
                            { QuizId = quizId, Competition = competition };
                        Assert.True(peer.TrySend(MessageKind.State, QuizMessages.Serialize(state)));
                        var bitmap = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgr32, null,
                            new byte[] { 0, 0, 255, 0, 0, 255, 0, 0, 255, 0, 0, 0, 255, 255, 255, 0 }, 8);
                        var image = QuizView.EncodeGuestArtwork(bitmap);
                        Assert.True(peer.TrySend(MessageKind.HintArtwork, QuizMessages.Serialize(new GuestHintArtwork(quizId, 1, 0, image))));
                        var hints = Assert.IsType<ItemsControl>(guestView.FindName("HintsList"));
                        while (hints.Items.Count != 1
                            || hints.Items[0].GetType().GetProperty("Artwork")!.GetValue(hints.Items[0]) is null)
                            await Task.Delay(20, timeout.Token);
                        var board = Assert.IsType<HeadToHeadScoreboard>(guestView.FindName("CompetitiveScoreboard"));
                        Assert.Equal("Alice", Assert.IsType<TextBlock>(board.FindName("HostNameText")).Text);
                        Assert.Equal("Bob", Assert.IsType<TextBlock>(board.FindName("GuestNameText")).Text);
                        Assert.Equal("1.5", Assert.IsType<TextBlock>(board.FindName("HostPointsText")).Text);
                        Assert.Equal(Visibility.Visible, Assert.IsType<TextBlock>(board.FindName("HostLeadText")).Visibility);
                        Assert.Equal(Visibility.Collapsed, Assert.IsType<TextBlock>(board.FindName("GuestLeadText")).Visibility);
                        Assert.Equal(Visibility.Visible, Assert.IsType<Border>(guestView.FindName("PassVoteBanner")).Visibility);
                        Assert.Contains("host voted to pass", Assert.IsType<TextBlock>(guestView.FindName("PassVoteText")).Text);
                        Assert.True(Assert.IsType<TextBox>(guestView.FindName("AnswerText")).IsEnabled);
                        var passButton = Assert.IsType<Button>(guestView.FindName("PassButton"));
                        Assert.True(passButton.IsEnabled);
                        passButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        var pass = await passRequested.Task.WaitAsync(timeout.Token);
                        Assert.Equal(HeadToHeadAction.Pass, pass.Action);
                        Assert.Equal(quizId, pass.QuizId);
                        Assert.Contains("pass", Assert.IsType<Button>(guestView.FindName("PassButton")).ToolTip.ToString());
                        Assert.Contains("mulligan", Assert.IsType<Button>(guestView.FindName("MulliganButton")).ToolTip.ToString());
                        Assert.Contains("extender", Assert.IsType<Button>(guestView.FindName("ExtenderButton")).ToolTip.ToString());
                        Assert.Contains("reroll", Assert.IsType<Button>(guestView.FindName("ClipRerollButton")).ToolTip.ToString());
                        Assert.Contains("hint", Assert.IsType<Button>(guestView.FindName("HintButton")).ToolTip.ToString());
                        Assert.Contains("HEAD TO HEAD", Assert.IsType<TextBlock>(guest.FindName("ConnectionText")).Text);
                        var hintButton = Assert.IsType<Button>(guestView.FindName("HintButton"));
                        Assert.True(hintButton.IsEnabled);
                        hintButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        var request = await requested.Task.WaitAsync(timeout.Token);
                        Assert.Equal(HeadToHeadAction.Hint, request.Action);
                        Assert.Equal(quizId, request.QuizId);
                        Assert.Equal(1, request.SongEpoch);
                        guestView.ApplyState(state with
                        {
                            Competition = competition with { HostVotedToPass = false, GuestVotedToPass = true, CanPass = false }
                        }, false);
                        Assert.False(Assert.IsType<Button>(guestView.FindName("PassButton")).IsEnabled);
                        Assert.Contains("You voted to pass", Assert.IsType<TextBlock>(guestView.FindName("PassVoteText")).Text);
                        guestView.Reset();
                        Assert.Equal(Visibility.Collapsed, Assert.IsType<Border>(guestView.FindName("PassVoteBanner")).Visibility);
                        completion.TrySetResult();
                    }
                    catch (Exception exception) { completion.TrySetException(exception); }
                    finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
                }
                Run();
                Dispatcher.Run();
            }
            catch (Exception exception) { completion.TrySetException(exception); }
            finally { guest?.Close(); host?.Dispose(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await completion.Task.WaitAsync(TimeSpan.FromSeconds(15)); }
        finally { dispatcher?.BeginInvokeShutdown(DispatcherPriority.Send); thread.Join(TimeSpan.FromSeconds(5)); }
    }

    [Fact]
    public async Task HeadToHeadLoopbackAttributesAnswersAndApprovesSharedHint()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher? dispatcher = null;
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            CooperativeHostSession? host = null;
            PeerConnection? guest = null;
            QuizView? quiz = null;
            try
            {
                host = new CooperativeHostSession(0) { IsHeadToHead = true };
                var history = new MemoryHistory();
                var config = new QuizConfig
                {
                    IsCooperative = true, QuizMode = QuizMode.GuessBoth, TimerMode = TimerMode.PerSong,
                    TimePerSong = TimeSpan.FromMinutes(2), ClipPlaybackMode = ClipPlaybackMode.Loop,
                    SkipOnCorrectGuess = true, FuzzySongTitleMatching = false, FuzzyArtistMatching = false,
                    HintCount = 1, HintPenalty = 0.25, EnabledHintTypes = [HintType.Genre]
                };
                var song = new Song { Title = "Blue Moon", Artist = "The Visitors", Genre = "Jazz",
                    SourcePath = "private-path", Duration = TimeSpan.FromMinutes(3) };
                quiz = new QuizView(config, [song], [], history, new SilentPlayback(), profileName: "Host player",
                    cooperativeHost: host, initialSettings: new AppSettings
                    {
                        QuizCountdownEnabled = true, QuizCountdownSeconds = 1
                    });
                var latest = new TaskCompletionSource<GuestQuizState>(TaskCreationOptions.RunContinuationsAsynchronously);
                var hinted = new TaskCompletionSource<GuestQuizState>(TaskCreationOptions.RunContinuationsAsynchronously);
                var final = new TaskCompletionSource<GuestQuizResults>(TaskCreationOptions.RunContinuationsAsynchronously);
                int approved = 0;
                quiz.QuizFinished += _ => { };

                async void Run()
                {
                    try
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                        guest = await DirectGuest.ConnectAsync("127.0.0.1", host.Port, host.Fingerprint, host.Secret, timeout.Token);
                        guest.MessageReceived += message =>
                        {
                            if (message.Kind == MessageKind.State)
                            {
                                var state = QuizMessages.ReadState(message.Payload);
                                latest.TrySetResult(state);
                                if (state.Competition?.Pending is { RequestedByGuest: false } request
                                    && Interlocked.Exchange(ref approved, 1) == 0)
                                    guest.TrySend(MessageKind.ActionResponse, QuizMessages.Serialize(
                                        new GuestActionResponse(state.QuizId, state.SongEpoch, request.RequestId, true)));
                                if (state.Hints.Contains("Genre: Jazz")) hinted.TrySetResult(state);
                            }
                            else if (message.Kind == MessageKind.Finished)
                                final.TrySetResult(QuizMessages.ReadResults(message.Payload));
                        };
                        Assert.True(guest.TrySend(MessageKind.GuestIdentity, QuizMessages.Serialize(new GuestIdentity("Guest"))));
                        guest.Start();
                        while (!host.HasIdentifiedGuest) await Task.Delay(20, timeout.Token);
                        quiz.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                        var first = await latest.Task.WaitAsync(timeout.Token);
                        Assert.NotNull(first.Competition);
                        Assert.Equal("Host player", first.Competition.HostName);
                        Assert.Equal("Guest", first.Competition.GuestName);
                        Assert.DoesNotContain("private-path", Encoding.UTF8.GetString(QuizMessages.Serialize(first)));
                        Assert.IsType<TextBox>(quiz.FindName("AnswerText")).Text = "Blue Moon";
                        Assert.IsType<Button>(quiz.FindName("HintButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        var afterHint = await hinted.Task.WaitAsync(timeout.Token);
                        Assert.False(afterHint.Paused);
                        Assert.Equal(Visibility.Collapsed, Assert.IsType<Grid>(quiz.FindName("CountdownOverlay")).Visibility);
                        Assert.Equal(1.25, afterHint.Competition!.HostPoints);
                        Assert.True(guest.TrySend(MessageKind.Guess, QuizMessages.Serialize(
                            new GuestGuess(afterHint.SongEpoch, afterHint.AnswerRevision, 1, "The Visitors")
                                { QuizId = afterHint.QuizId })));
                        var result = await final.Task.WaitAsync(timeout.Token);
                        Assert.Equal(1.25, result.Competition!.HostPoints);
                        Assert.Equal(0.25, result.Competition.GuestPoints);
                        Assert.Equal("Host player", result.Competition.HostName);
                        Assert.Equal("Guest", result.Competition.GuestName);
                        Assert.Equal("Guest", history.LastSaved!.HeadToHead!.GuestName);
                        Assert.Equal(HeadToHeadPlayer.Host, Assert.Single(history.LastSaved!.HeadToHead!.Slots).TitleWinner);
                        Assert.Equal(HeadToHeadPlayer.Guest, Assert.Single(history.LastSaved.HeadToHead.Slots).ArtistWinner);
                        completion.TrySetResult();
                    }
                    catch (Exception exception) { completion.TrySetException(exception); }
                    finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
                }
                Run();
                Dispatcher.Run();
            }
            catch (Exception exception) { completion.TrySetException(exception); }
            finally { quiz?.Dispose(); guest?.Dispose(); host?.Dispose(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await completion.Task.WaitAsync(TimeSpan.FromSeconds(20)); }
        finally { dispatcher?.BeginInvokeShutdown(DispatcherPriority.Send); thread.Join(TimeSpan.FromSeconds(5)); }
    }

    [Fact]
    public async Task GuestSeesResultsAndPlaysAnotherQuizOnTheSameConnection()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher? dispatcher = null;
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            CooperativeHostSession? host = null;
            CooperativeGuestWindow? guest = null;
            QuizView? quiz = null;
            try
            {
                host = new CooperativeHostSession(0);
                var fakeAudio = new FakeGuestAudio();
                guest = new CooperativeGuestWindow(() => "", "Guest", () => fakeAudio);
                Assert.IsType<TextBox>(guest.FindName("AddressText")).Text = "127.0.0.1";
                Assert.IsType<TextBox>(guest.FindName("PortText")).Text = host.Port.ToString();
                Assert.IsType<TextBox>(guest.FindName("FingerprintText")).Text = host.Fingerprint;
                Assert.IsType<PasswordBox>(guest.FindName("SecretText")).Password = host.Secret;
                var guestQuiz = Assert.IsType<CooperativeGuestQuizView>(guest.FindName("GuestQuiz"));
                var resultsPanel = Assert.IsType<DockPanel>(guest.FindName("ResultsPanel"));
                var quizPanel = Assert.IsType<DockPanel>(guest.FindName("QuizPanel"));
                var status = Assert.IsType<TextBlock>(guest.FindName("ResultsStatusText"));
                var guestResults = Assert.IsType<CooperativeGuestResultsView>(guest.FindName("GuestResults"));
                var history = new MemoryHistory();

                async Task WaitUntil(Func<bool> condition)
                {
                    for (int attempt = 0; attempt < 200 && !condition(); attempt++)
                        await Task.Delay(25);
                    Assert.True(condition(), "The expected co-op state was not reached.");
                }

                QuizView StartQuiz(string title)
                {
                    var song = new Song { Title = title, Artist = "Artist", SourcePath = "private-path", Duration = TimeSpan.FromMinutes(3) };
                    var view = new QuizView(new QuizConfig { IsCooperative = true }, [song], [], history, new SilentPlayback(),
                        cooperativeHost: host, initialSettings: new AppSettings());
                    view.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                    return view;
                }

                async void Run()
                {
                    try
                    {
                        Assert.IsType<Button>(guest.FindName("ConnectButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        await WaitUntil(() => host.HasIdentifiedGuest);
                        var originalConnection = host.Current;
                        quiz = StartQuiz("First");
                        await WaitUntil(() => Assert.IsType<TextBox>(guestQuiz.FindName("AnswerText")).IsEnabled);
                        var stateField = typeof(CooperativeGuestWindow).GetField("state", BindingFlags.Instance | BindingFlags.NonPublic)!;
                        var firstState = Assert.IsType<GuestQuizState>(stateField.GetValue(guest));
                        Assert.IsType<TextBox>(guestQuiz.FindName("AnswerText")).Text = "First";
                        await WaitUntil(() => resultsPanel.Visibility == Visibility.Visible);
                        Assert.Contains("Waiting for the host", status.Text);
                        Assert.Equal("1 pts", Assert.IsType<TextBlock>(guestResults.FindName("ScoreText")).Text);
                        var grid = Assert.IsType<DataGrid>(guestResults.FindName("ResultsGrid"));
                        var row = Assert.IsType<GuestResultRow>(Assert.Single(grid.Items.Cast<object>()));
                        Assert.Equal("First", row.Title);
                        Assert.Equal("Correct", row.Status);
                        Assert.DoesNotContain("private-path", Encoding.UTF8.GetString(QuizMessages.Serialize(row)));
                        quiz.Dispose();

                        Assert.Same(originalConnection, host.Current);
                        quiz = StartQuiz("Second");
                        await WaitUntil(() => quizPanel.Visibility == Visibility.Visible
                            && Assert.IsType<TextBox>(guestQuiz.FindName("AnswerText")).IsEnabled);
                        Assert.Equal(Visibility.Collapsed, resultsPanel.Visibility);
                        var guestPeer = Assert.IsType<PeerConnection>(typeof(CooperativeGuestWindow)
                            .GetField("peer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(guest));
                        Assert.True(guestPeer.TrySend(MessageKind.Guess, QuizMessages.Serialize(
                            new GuestGuess(1, 0, 999, "Second") { QuizId = firstState.QuizId })));
                        await Task.Delay(150);
                        Assert.Equal("0 pts", Assert.IsType<TextBlock>(quiz.FindName("ScoreText")).Text);
                        Assert.IsType<TextBox>(guestQuiz.FindName("AnswerText")).Text = "Second";
                        await WaitUntil(() => resultsPanel.Visibility == Visibility.Visible);
                        Assert.Equal("Second", Assert.IsType<GuestResultRow>(Assert.Single(grid.Items.Cast<object>())).Title);
                        Assert.Equal(2, fakeAudio.NewQuizResets);
                        Assert.Equal(2, fakeAudio.FinishedResets);
                        Assert.Same(originalConnection, host.Current);

                        guestPeer.Dispose();
                        await WaitUntil(() => host.Current is null
                            && Assert.IsType<Button>(guest.FindName("ReconnectButton")).Visibility == Visibility.Visible);
                        Assert.Equal(Visibility.Visible, resultsPanel.Visibility);
                        Assert.Contains("Disconnected", status.Text);
                        Assert.IsType<Button>(guest.FindName("ReconnectButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.IsType<Button>(guest.FindName("ConnectButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        await WaitUntil(() => host.HasIdentifiedGuest && !ReferenceEquals(originalConnection, host.Current));
                        quiz.Dispose();
                        var songs = Enumerable.Range(1, 40).Select(i => new Song
                        {
                            Title = $"Track {i}", Artist = "Artist", SourcePath = $"private-{i}", Duration = TimeSpan.FromMinutes(3)
                        }).ToArray();
                        quiz = new QuizView(new QuizConfig { IsCooperative = true }, songs, [], history, new SilentPlayback(),
                            cooperativeHost: host, initialSettings: new AppSettings());
                        quiz.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                        await WaitUntil(() => quizPanel.Visibility == Visibility.Visible);
                        var engine = Assert.IsType<TrackAttack.Engine.QuizEngine>(typeof(QuizView)
                            .GetField("_engine", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(quiz));
                        engine.End();
                        await WaitUntil(() => resultsPanel.Visibility == Visibility.Visible);
                        Assert.Equal(40, grid.Items.Count);
                        Assert.All(grid.Items.Cast<GuestResultRow>(), item => Assert.Equal("Missed", item.Status));
                        completion.TrySetResult();
                    }
                    catch (Exception exception) { completion.TrySetException(exception); }
                    finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
                }
                Run();
                Dispatcher.Run();
            }
            catch (Exception exception) { completion.TrySetException(exception); }
            finally { quiz?.Dispose(); guest?.Close(); host?.Dispose(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await completion.Task.WaitAsync(TimeSpan.FromSeconds(20)); }
        finally { dispatcher?.BeginInvokeShutdown(DispatcherPriority.Send); thread.Join(TimeSpan.FromSeconds(5)); }
    }

    [Fact]
    public async Task GuestNamesSurviveReconnectionAndAreSavedTogether()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher? dispatcher = null;
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            CooperativeHostSession? host = null;
            QuizView? view = null;
            PeerConnection? first = null;
            PeerConnection? second = null;
            try
            {
                host = new CooperativeHostSession(0);
                var song = new Song { Title = "Track", Artist = "Artist", SourcePath = "track", Duration = TimeSpan.FromMinutes(3) };
                view = new QuizView(new QuizConfig { IsCooperative = true }, [song], [], new MemoryHistory(), new SilentPlayback(),
                    cooperativeHost: host, initialSettings: new AppSettings());
                var firstReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var secondReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                host.GuestConnected += _ =>
                {
                    if (host.CurrentGuestName == "First") firstReady.TrySetResult();
                    if (host.CurrentGuestName == "Second") secondReady.TrySetResult();
                };
                host.GuestDisconnected += (_, _) => disconnected.TrySetResult();
                view.QuizFinished += session =>
                {
                    try
                    {
                        Assert.Equal(["First", "Second"], session.CooperativeGuestNames);
                        completion.TrySetResult();
                    }
                    catch (Exception exception) { completion.TrySetException(exception); }
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                };

                async Task<PeerConnection> Connect(string name)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    var peer = await DirectGuest.ConnectAsync("127.0.0.1", host.Port, host.Fingerprint, host.Secret, timeout.Token);
                    Assert.True(peer.TrySend(MessageKind.GuestIdentity, QuizMessages.Serialize(new GuestIdentity(name))));
                    peer.Start();
                    return peer;
                }

                async void Run()
                {
                    try
                    {
                        first = await Connect("First");
                        await firstReady.Task;
                        first.Dispose();
                        await disconnected.Task;
                        second = await Connect("Second");
                        await secondReady.Task;
                        view.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                        Assert.IsType<TextBox>(view.FindName("AnswerText")).Text = "Track";
                    }
                    catch (Exception exception) { completion.TrySetException(exception); dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
                }
                Run();
                Dispatcher.Run();
            }
            catch (Exception exception) { completion.TrySetException(exception); }
            finally { view?.Dispose(); host?.Dispose(); first?.Dispose(); second?.Dispose(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await completion.Task.WaitAsync(TimeSpan.FromSeconds(15)); }
        finally { dispatcher?.BeginInvokeShutdown(DispatcherPriority.Send); thread.Join(TimeSpan.FromSeconds(5)); }
    }

    [Fact]
    public async Task GuestGuessUpdatesSharedGridWithoutSendingUnrevealedAnswers()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher? dispatcher = null;
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            CooperativeHostSession? host = null;
            QuizView? hostView = null;
            PeerConnection? guestPeer = null;
            try
            {
                host = new CooperativeHostSession(0);
                var songs = new[]
                {
                    new Song { Title = "First", Artist = "One", SourcePath = "first", Duration = TimeSpan.FromMinutes(3) },
                    new Song { Title = "Secret Second", Artist = "Two", SourcePath = "second", Duration = TimeSpan.FromMinutes(3) }
                };
                var history = new MemoryHistory();
                hostView = new QuizView(new QuizConfig { IsCooperative = true }, songs, [], history, new SilentPlayback(),
                    cooperativeHost: host, initialSettings: new AppSettings());
                var guestView = new CooperativeGuestQuizView();
                long sequence = 0;
                GuestQuizState? current = null;
                bool submitted = false;
                bool revealed = false;
                bool submittedSecond = false;
                hostView.QuizFinished += result =>
                {
                    try
                    {
                        Assert.Equal(["Guest profile"], result.CooperativeGuestNames);
                        Assert.Same(result, history.LastSaved);
                        completion.TrySetResult();
                    }
                    catch (Exception exception) { completion.TrySetException(exception); }
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                };
                guestView.GuessChanged += text =>
                {
                    if (current is not null && guestPeer is not null)
                        guestPeer.TrySend(MessageKind.Guess, QuizMessages.Serialize(
                            new GuestGuess(current.SongEpoch, current.AnswerRevision, ++sequence, text) { QuizId = current.QuizId }));
                };
                host.GuestConnected += _ => hostView.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                async void Connect()
                {
                    try
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                        guestPeer = await DirectGuest.ConnectAsync("127.0.0.1", host.Port, host.Fingerprint, host.Secret, timeout.Token);
                        Assert.True(guestPeer.TrySend(MessageKind.GuestIdentity,
                            QuizMessages.Serialize(new GuestIdentity("Guest profile"))));
                        guestPeer.MessageReceived += message =>
                        {
                            if (message.Kind != MessageKind.State) return;
                            try
                            {
                                if (!Volatile.Read(ref submittedSecond))
                                    Assert.DoesNotContain("Secret Second", Encoding.UTF8.GetString(message.Payload));
                                var next = QuizMessages.ReadState(message.Payload);
                                dispatcher.BeginInvoke(() =>
                                {
                                    try
                                    {
                                        current = next;
                                        guestView.ApplyState(next, !submitted);
                                        revealed |= next.Rows.Any(row => row.Title == "First");
                                        if (!submitted && next.SongNumber == 1)
                                        {
                                            submitted = true;
                                            Assert.IsType<TextBox>(guestView.FindName("AnswerText")).Text = "First";
                                        }
                                        if (next.SongNumber == 2 && revealed && !submittedSecond)
                                        {
                                            Assert.Equal("1 pts", Assert.IsType<TextBlock>(guestView.FindName("ScoreText")).Text);
                                            Volatile.Write(ref submittedSecond, true);
                                            Assert.IsType<TextBox>(guestView.FindName("AnswerText")).Text = "Secret Second";
                                        }
                                    }
                                    catch (Exception exception) { completion.TrySetException(exception); dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
                                });
                            }
                            catch (Exception exception) { completion.TrySetException(exception); dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
                        };
                        guestPeer.Start();
                    }
                    catch (Exception exception) { completion.TrySetException(exception); dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
                }
                Connect();
                Dispatcher.Run();
            }
            catch (Exception exception) { completion.TrySetException(exception); }
            finally
            {
                hostView?.Dispose();
                host?.Dispose();
                guestPeer?.Dispose();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await completion.Task.WaitAsync(TimeSpan.FromSeconds(15)); }
        finally { dispatcher?.BeginInvokeShutdown(DispatcherPriority.Send); thread.Join(TimeSpan.FromSeconds(5)); }
    }

    [Fact]
    public async Task HostQuizStillStartsAndAcceptsAnswersOnSharedSurface()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            QuizView? view = null;
            try
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
                var songs = new[]
                {
                    new Song { Title = "First", Artist = "Artist", SourcePath = "first", Duration = TimeSpan.FromMinutes(3) },
                    new Song { Title = "Second", Artist = "Artist", SourcePath = "second", Duration = TimeSpan.FromMinutes(3) }
                };
                view = new QuizView(new QuizConfig(), songs, [], new MemoryHistory(), new SilentPlayback(),
                    initialSettings: new AppSettings());
                view.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                var answer = Assert.IsType<TextBox>(view.FindName("AnswerText"));
                Assert.True(answer.IsEnabled);
                answer.Text = "First";
                Assert.Equal("1 pts", Assert.IsType<TextBlock>(view.FindName("ScoreText")).Text);
                Assert.Equal("Song 2 of 2", Assert.IsType<TextBlock>(view.FindName("NowPlayingText")).Text);
                view.Dispose();
                view = null;
                completion.SetResult();
            }
            catch (Exception exception) { completion.SetException(exception); }
            finally { view?.Dispose(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task;
    }

    [Fact]
    public async Task GuestUsesSharedQuizSurfaceAndAppliesVisibleGridDeltas()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var view = new CooperativeGuestQuizView();
                Assert.IsAssignableFrom<QuizSurface>(view);
                var answer = Assert.IsType<TextBox>(view.FindName("AnswerText"));
                Assert.True(SpellCheck.GetIsEnabled(answer));
                Assert.False(Assert.IsType<Button>(view.FindName("QuizPauseButton")).IsEnabled);
                Assert.False(Assert.IsType<Button>(view.FindName("PassButton")).IsEnabled);
                Assert.False(Assert.IsType<Button>(view.FindName("HintButton")).IsEnabled);
                var sent = new List<string>();
                view.GuessChanged += sent.Add;
                var state = new GuestQuizState(1, 0, 0, 1, 3, 60, 0, 0, false, 0, "Guess", true, false,
                    [new GuestSongRow(1, "", "", "Playing")], [], "Quiz", 1, 5, 15, 25, 200,
                    -1, 2, -1, 1, true, 3, true, 0.5, false, false);
                view.ApplyState(state, true);
                Assert.True(answer.IsEnabled);
                Assert.Equal("2", Assert.IsType<TextBlock>(view.FindName("ExtenderCountText")).Text);
                Assert.Equal(Visibility.Visible, Assert.IsType<Grid>(view.FindName("StreakPanel")).Visibility);
                answer.Text = "first guess";
                Assert.Equal(["first guess"], sent);
                var grid = Assert.IsType<DataGrid>(view.FindName("SongsGrid"));
                Assert.Equal(3, grid.Items.Count);
                view.ApplyState(state with
                {
                    SongEpoch = 2,
                    SongNumber = 2,
                    Rows = [new GuestSongRow(1, "Revealed", "Artist", "Correct"), new GuestSongRow(2, "", "", "Playing")]
                }, true);
                Assert.Empty(answer.Text);
                Assert.Single(sent);
                var firstCells = Assert.IsType<GuestSongRow?[]>(grid.Items[0].GetType().GetProperty("Cells")!.GetValue(grid.Items[0]));
                Assert.Equal("Revealed", firstCells[0]!.Title);
                Assert.Empty(Assert.IsType<GuestSongRow?[]>(grid.Items[1].GetType().GetProperty("Cells")!.GetValue(grid.Items[1]))[0]!.Title);
                view.Measure(new Size(1000, 700));
                view.Arrange(new Rect(0, 0, 1000, 700));
                view.UpdateLayout();
                Assert.Contains(VisualText(grid), text => text == "Revealed");
                view.ApplyState(state with { Paused = true }, false);
                Assert.False(answer.IsEnabled);
                view.Finish();
                Assert.False(answer.IsEnabled);
                view.Reset();
                view.ApplyState(state with { Rows = [new GuestSongRow(2, "", "", "Playing")] }, true);
                firstCells = Assert.IsType<GuestSongRow?[]>(grid.Items[0].GetType().GetProperty("Cells")!.GetValue(grid.Items[0]));
                Assert.Empty(firstCells[0]!.Title);
                completion.SetResult();
            }

            catch (Exception exception) { completion.SetException(exception); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task;
    }

    private static IEnumerable<string> VisualText(DependencyObject root)
    {
        if (root is TextBlock text) yield return text.Text;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var value in VisualText(VisualTreeHelper.GetChild(root, i)))
                yield return value;
    }

    private sealed class MemoryHistory : IQuizHistoryRepository
    {
        public QuizSession? LastSaved { get; private set; }
        public Task SaveAsync(QuizSession session) { LastSaved = session; return Task.CompletedTask; }
        public Task<IEnumerable<QuizSession>> GetAllAsync() => Task.FromResult<IEnumerable<QuizSession>>([]);
        public Task<QuizSession?> GetByIdAsync(int id) => Task.FromResult<QuizSession?>(null);
        public Task<IReadOnlyList<Song>> GetRecentQuizSongsAsync(int quizCount, string sourceType, string sourceDirectory, string profileName)
            => Task.FromResult<IReadOnlyList<Song>>([]);
        public Task<bool> DeleteAsync(int id) => Task.FromResult(false);
        public Task ClearAllAsync() => Task.CompletedTask;
    }

    private sealed class FakeGuestAudio : IGuestAudioPlayer
    {
        public event Action<Exception>? PlaybackFailed { add { } remove { } }
        public float Volume { get; set; }
        public int NewQuizResets { get; private set; }
        public int FinishedResets { get; private set; }
        public void Process(PeerMessage message) { }
        public void Reset(bool newQuiz)
        {
            if (newQuiz) NewQuizResets++;
            else FinishedResets++;
        }
        public void Dispose() { }
    }

    private sealed class SilentPlayback : IPlaybackService
    {
        public event EventHandler? ClipEnded { add { } remove { } }
        public bool ShouldStopLooping { get; set; }
        public bool IsPlaying => true;
        public bool IsPaused => false;
        public float Volume { get; set; }
        public TimeSpan CurrentPosition => TimeSpan.Zero;
        public TimeSpan ClipDuration => TimeSpan.FromSeconds(15);
        public TimeSpan SongPosition => TimeSpan.Zero;
        public TimeSpan SongDuration => TimeSpan.FromMinutes(3);
        public void PlayClip(Song song, TimeSpan startTime, TimeSpan duration, ClipPlaybackMode mode) { }
        public void Stop() { }
        public void Pause() { }
        public void Resume() { }
        public void RestartClip() { }
        public void SeekClip(TimeSpan position) { }
        public void ExtendClip(TimeSpan newDuration) { }
        public void Dispose() { }
    }

    private sealed class CountdownPlayback : IPlaybackService
    {
        public event EventHandler? ClipEnded { add { } remove { } }
        public bool ShouldStopLooping { get; set; }
        public bool IsPlaying { get; private set; }
        public bool IsPaused { get; private set; }
        public int Plays { get; private set; }
        public int Resumes { get; private set; }
        public float Volume { get; set; }
        public TimeSpan CurrentPosition => TimeSpan.Zero;
        public TimeSpan ClipDuration => TimeSpan.FromSeconds(15);
        public TimeSpan SongPosition => TimeSpan.Zero;
        public TimeSpan SongDuration => TimeSpan.FromMinutes(3);
        public void PlayClip(Song song, TimeSpan startTime, TimeSpan duration, ClipPlaybackMode mode) { Plays++; IsPlaying = true; }
        public void Stop() { IsPlaying = false; IsPaused = false; }
        public void Pause() { IsPaused = true; IsPlaying = false; }
        public void Resume() { Resumes++; IsPaused = false; IsPlaying = true; }
        public void RestartClip() { }
        public void SeekClip(TimeSpan position) { }
        public void ExtendClip(TimeSpan newDuration) { }
        public void Dispose() { }
    }
}
