using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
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
}
