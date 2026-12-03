using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using MetaBrainz.Common;
using TrackAttack.Data;
using TrackAttack.Engine;
using TrackAttack.Models;
using TrackAttack.Multiplayer;
using TrackAttack.Services;
using TrackAttack.Settings;

namespace TrackAttack.Views;

/// <summary>Presents a running quiz and forwards player actions to the quiz engine.</summary>
public class QuizView : QuizSurface, IDisposable
{
    private sealed record QuizHintDisplay(string DisplayText, BitmapImage? Artwork, byte[]? SharedArtwork = null);
    private enum CountdownPhase { None, Start, Resume }

    private readonly QuizConfig _config;
    private readonly IQuizHistoryRepository _history;
    private readonly string _profileName;
    private readonly IPlaybackService _playback;
    private readonly QuizEngine _engine;
    private readonly HeadToHeadCoordinator? _headToHead;
    private CooperativeHostSession? _cooperativeHost;
    private readonly CooperativePlaybackService? _cooperativePlayback;
    private readonly CooperativeGuessGuard _guessGuard = new();
    private readonly Guid _cooperativeQuizId = Guid.NewGuid();
    private readonly List<string> _cooperativeGuestNames = [];
    private long _acceptedGuestSequence;
    private long _lastGuestSequence;
    private long _lastGuestActionSequence;
    private bool _endedEarly;
    private readonly Dictionary<int, GuestSongRow> _sentGuestRows = [];
    private PeerConnection? _guestRowsPeer;
    private bool _waitingForGuest;
    private bool _disconnectPromptOpen;
    private bool _resumeAfterReconnect;
    private string? _cooperativeAudioError;
    private readonly SpotifyAlbumCoverArtHintProvider _spotifyCoverArtHintProvider = new();
    private readonly MusicBrainzCoverArtHintProvider _coverArtHintProvider = new();
    private readonly TheAudioDbMetadataSuggestionProvider _audioDbCoverArtProvider = new();
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly ObservableCollection<QuizRow> _rows = [];
    private readonly List<QuizGridRow> _gridRows = [];
    private readonly Dictionary<string, (int Row, int Group)> _songSlots = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<QuizHintDisplay>> _hintsBySong = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _progressTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _countdownTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly Stopwatch _countdownClock = new();
    private readonly bool _countdownEnabled;
    private readonly int _countdownSeconds;
    private CountdownPhase _countdownPhase;
    private int _lastCountdownSeconds;
    private bool _initialStartPending;
    private Song? _displayedSong;
    private long _lastClipPositionSecond = -1;
    private long _lastClipDurationSecond = -1;
    private long _lastSongPositionSecond = -1;
    private long _lastSongDurationSecond = -1;
    private float _lastAudibleVolume = 1f;
    private bool _isMuted;
    private bool _isInitializingVolume = true;
    private bool _volumeSaveFailed;
    private bool _hintRequestInProgress;
    private bool _finished;
    private bool _disposed;
    private bool _starPowerVisualActive;
    private string? _playbackFailureMessage;
    private string? _coverArtLookupStatus;
    private string? _preparedCoverArtSongPath;
    private BitmapImage? _preparedCoverArtImage;
    private AlbumCoverWindow? _albumCoverWindow;

    /// <summary>Occurs after a finished quiz has been prepared for results display.</summary>
    public event Action<QuizSession>? QuizFinished;
    internal CooperativeHostSession? ActiveCooperativeHost => _cooperativeHost;
    internal Func<string, bool>? ApproveGuestAction { get; set; }
    internal Func<string, MessageBoxResult>? ChooseOnGuestDisconnect { get; set; }

    /// <summary>Creates a quiz view and its engine.</summary>
    /// <param name="config">The quiz rules.</param>
    /// <param name="songs">The initial quiz songs.</param>
    /// <param name="reserve">The mulligan replacement songs.</param>
    /// <param name="history">The repository used to save quiz history.</param>
    /// <param name="playback">The playback service, or null to create local playback.</param>
    /// <param name="profileName">The player profile recorded with the quiz.</param>
    /// <param name="initialClipStarts">Optional initial clip positions in song order.</param>
    /// <param name="cooperativeHost">The optional direct co-op host session.</param>
    /// <param name="initialSettings">Optional settings for initializing quiz volume.</param>
    public QuizView(
        QuizConfig config,
        IReadOnlyList<Song> songs,
        IReadOnlyList<Song> reserve,
        IQuizHistoryRepository history,
        IPlaybackService? playback = null,
        string profileName = "Default",
        IReadOnlyList<TimeSpan>? initialClipStarts = null,
        CooperativeHostSession? cooperativeHost = null,
        AppSettings? initialSettings = null)
    {
        _config = config;
        _history = history;
        _profileName = profileName;
        _playback = playback ?? new NAudioPlaybackService();
        _cooperativePlayback = _playback as CooperativePlaybackService;
        _cooperativeHost = cooperativeHost;
        _engine = new QuizEngine(config, songs, reserve, _playback, initialClipStarts,
            cooperativeHost?.IsHeadToHead == true ? TimeSpan.FromMilliseconds(cooperativeHost.HeadAudioDelayMilliseconds) : TimeSpan.Zero);
        if (cooperativeHost?.IsHeadToHead == true)
            _headToHead = new HeadToHeadCoordinator(_engine, config);
        var settings = initialSettings ?? AppSettings.Load();
        if (settings.QuizCountdownSeconds is < 1 or > 30)
            throw new ArgumentOutOfRangeException(nameof(initialSettings), "Quiz countdown must be between 1 and 30 seconds.");
        _countdownEnabled = settings.QuizCountdownEnabled;
        _countdownSeconds = settings.QuizCountdownSeconds;
        var volume = GetNormalizedAudioVolume(settings.AudioVolume);
        VolumeSlider.Value = volume;
        _playback.Volume = (float)volume;
        _isMuted = volume <= 0;
        _lastAudibleVolume = volume > 0 ? (float)volume : 1f;
        _isInitializingVolume = false;
        UpdateMuteButton();
        if (GetLocalPlayback() is { } localPlayback)
        {
            localPlayback.PlaybackFailed += OnLocalPlaybackFailed;
            localPlayback.PlaybackStarted += OnLocalPlaybackStarted;
        }
        if (_playback is SpotifyPlaybackService spotifyPlayback)
        {
            spotifyPlayback.PlaybackFailed += OnPlaybackFailed;
            spotifyPlayback.PlaybackStatusChanged += OnPlaybackStatusChanged;
        }
        for (var index = 0; index < songs.Count; index++)
            _rows.Add(new QuizRow(songs[index], index + 1));
        ConfigureSongGrid();
        _engine.SongChanged += OnSongChanged;
        _engine.SongCorrect += OnSongCorrect;
        _engine.ArtistBonusGuessed += OnArtistGuessed;
        _engine.SongPassed += OnSongPassed;
        _engine.SongTimedOut += OnSongTimedOut;
        _engine.TimerTick += OnTimerTick;
        _engine.QuizEnded += OnQuizEnded;
        _engine.MulliganUsed += OnMulliganUsed;
        _engine.ExtenderUsed += (_, _) => { UpdatePowers(); UpdateScore(); };
        _engine.ClipRerollUsed += OnClipRerollUsed;
        _engine.HintUsed += OnHintUsed;
        _engine.StreakChanged += OnStreakChanged;
        if (_cooperativeHost is not null)
        {
            RememberGuestName(_cooperativeHost.MostRecentGuestName);
            _cooperativeHost.GuessReceived += OnGuestGuess;
            _cooperativeHost.ActionRequested += OnGuestActionRequested;
            _cooperativeHost.ActionResponded += OnGuestActionResponded;
            _cooperativeHost.GuestDisconnected += OnGuestDisconnected;
            _cooperativeHost.GuestConnected += OnGuestConnected;
            _cooperativeHost.ListenerFailed += OnCooperativeFailure;
        }
        if (_cooperativePlayback is not null)
            _cooperativePlayback.StreamingFailed += OnStreamingFailed;
        _progressTimer.Tick += OnProgressTick;
        _countdownTimer.Tick += OnCountdownTick;
        TimerText.Text = FormatTime(_engine.RemainingSeconds);
        Loaded += (_, _) =>
        {
            CompositionTarget.Rendering += OnProgressRendering;
            _progressTimer.Start();
            SendCooperativeStart();
            _initialStartPending = true;
            BeginCountdown(CountdownPhase.Start);
        };
        Unloaded += (_, _) => Dispose();
        UpdatePrompt();
        UpdatePowers();
        UpdateScore();
        UpdateStreak();
        if (_headToHead is not null)
        {
            ReplayButton.IsEnabled = false;
            ClipPauseButton.IsEnabled = false;
            ClipProgress.Cursor = Cursors.Arrow;
            ClipProgress.ToolTip = "Seeking is unavailable in Head to Head.";
            ShortcutText.Text = "Ctrl+P or Tab votes to pass · Ctrl+Shift+Space pauses the quiz";
            Stars.Visibility = Visibility.Collapsed;
            ScoreText.Visibility = Visibility.Collapsed;
            CompetitiveScoreboard.Visibility = Visibility.Visible;
        }
    }

    private void BeginCountdown(CountdownPhase phase)
    {
        if (_disposed || _finished) return;
        _countdownPhase = phase;
        if (!_countdownEnabled)
        {
            CompleteCountdown();
            return;
        }
        _lastCountdownSeconds = -1;
        _countdownClock.Restart();
        OnCountdownTick(this, EventArgs.Empty);
        if (_countdownPhase != CountdownPhase.None) _countdownTimer.Start();
    }

    private void OnCountdownTick(object? sender, EventArgs e)
    {
        if (_disposed || _finished || _countdownPhase == CountdownPhase.None) return;
        int seconds = Math.Max(0, (int)Math.Ceiling(_countdownSeconds - _countdownClock.Elapsed.TotalSeconds));
        if (seconds == 0)
        {
            CompleteCountdown();
            return;
        }
        if (seconds == _lastCountdownSeconds) return;
        _lastCountdownSeconds = seconds;
        bool starting = _countdownPhase == CountdownPhase.Start;
        ShowCountdown(seconds, starting);
        SendCountdown(seconds, starting);
    }

    private void CompleteCountdown()
    {
        var phase = _countdownPhase;
        if (phase == CountdownPhase.None) return;
        if (_cooperativeHost is not null && !_cooperativeHost.HasIdentifiedGuest) return;
        if (_countdownEnabled && !SendCountdown(0, phase == CountdownPhase.Start)) return;
        _countdownTimer.Stop();
        _countdownClock.Stop();
        _countdownPhase = CountdownPhase.None;
        if (_countdownEnabled)
            ShowCountdown(0, phase == CountdownPhase.Start);
        if (phase == CountdownPhase.Start)
        {
            _initialStartPending = false;
            _engine.Start();
        }
        else
            _engine.Resume();
        RefreshPauseControls();
        PublishCooperativeState();
        if (AnswerText.IsEnabled) AnswerText.Focus();
    }

    private void CancelCountdown()
    {
        _countdownTimer.Stop();
        _countdownClock.Stop();
        _countdownPhase = CountdownPhase.None;
        ShowCountdown(0, false);
    }

    private bool SendCountdown(int seconds, bool starting)
    {
        if (_cooperativeHost is null) return true;
        return _cooperativeHost.HasIdentifiedGuest && _cooperativeHost.Current is { } peer
            && peer.TrySend(MessageKind.Countdown, QuizMessages.Serialize(new GuestCountdown(_cooperativeQuizId, seconds, starting)));
    }

    private void OnStreakChanged(object? sender, EventArgs e) => UpdateStreak();

    private void UpdateStreak()
    {
        StreakPanel.Visibility = _config.StarPowerEnabled ? Visibility.Visible : Visibility.Collapsed;
        StreakText.Text = $"STREAK  {_engine.CurrentStreak}";
        var active = _engine.IsStarPowerActive;
        StarPowerBanner.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        StarPowerBackdrop.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        StarPowerText.Text = $"STAR POWER ACTIVE  +{_config.StarPowerBonusPoints:0.##} / song";
        if (active == _starPowerVisualActive)
            return;
        _starPowerVisualActive = active;
        if (active)
        {
            StarPowerBackdrop.BeginAnimation(OpacityProperty, new DoubleAnimation(0.7, 1, TimeSpan.FromSeconds(1.5))
            {
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever
            });
            StarPowerIcon.BeginAnimation(OpacityProperty, new DoubleAnimation(0.55, 1, TimeSpan.FromMilliseconds(650))
            {
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever
            });
            StarPowerRotation.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(-18, 18, TimeSpan.FromMilliseconds(650))
            {
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever
            });
        }
        else
        {
            StarPowerBackdrop.BeginAnimation(OpacityProperty, null);
            StarPowerIcon.BeginAnimation(OpacityProperty, null);
            StarPowerRotation.BeginAnimation(RotateTransform.AngleProperty, null);
        }
    }

    private void OnSongChanged(object? sender, SongChangedEventArgs e)
    {
        _guessGuard.NextSong();
        if (_displayedSong is not null && _displayedSong.SourcePath != e.Song.SourcePath)
        {
            _albumCoverWindow?.Close();
            var previousRow = FindRow(_displayedSong);
            if (previousRow.Status == "Playing")
                previousRow.Status = string.Empty;
        }
        _displayedSong = e.Song;
        NowPlayingText.Text = $"Song {e.SongNumber} of {_engine.TotalSongs}";
        var currentRow = EnsureRow(e.Song, e.SongNumber);
        if (string.IsNullOrEmpty(currentRow.Status))
            currentRow.Status = "Playing";
        AnswerText.Clear();
        FeedbackText.Text = string.Empty;
        _playbackFailureMessage = null;
        if (_playback is NAudioPlaybackService)
            PlaybackStatusText.Visibility = Visibility.Collapsed;
        HintsList.ItemsSource = _hintsBySong.TryGetValue(e.Song.SourcePath, out var hints) ? hints.ToArray() : null;
        UpdatePrompt();
        if (AnswerText.IsEnabled)
            AnswerText.Focus();
        ClipProgressFill.Width = 0;
        ClipPauseButton.Content = "Ⅱ";
        ClipPauseButton.ToolTip = "Pause only the song clip";
        AutomationProperties.SetName(ClipPauseButton, "Pause only the song clip");
        UpdatePowers();
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(UpdatePowers));
        SongsGrid.SelectedItem = null;
        if (_songSlots.TryGetValue(e.Song.SourcePath, out var slot))
            SongsGrid.ScrollIntoView(_gridRows[slot.Row]);
        PublishCooperativeState();
    }

    private void OnSongCorrect(object? sender, SongCorrectEventArgs e)
    {
        _guessGuard.AnswerAccepted();
        var row = FindRow(e.Song);
        row.Title = e.Song.Title;
        row.Artist = _config.QuizMode == QuizMode.GuessBoth && !_engine.GuessBothArtistDone ? "?" : e.Song.DisplayArtistYear;
        row.Status = _config.QuizMode == QuizMode.GuessBoth && !_engine.GuessBothArtistDone ? "Title guessed" : "Correct";
        FeedbackText.Text = "Correct!";
        AnswerText.Clear();
        UpdatePrompt();
        UpdatePowers();
        UpdateScore();
    }

    private void OnArtistGuessed(object? sender, SongCorrectEventArgs e)
    {
        _guessGuard.AnswerAccepted();
        var row = FindRow(e.Song);
        row.Artist = e.Song.DisplayArtistYear;
        row.Title = _engine.GuessBothTitleDone ? e.Song.Title : "?";
        row.Status = _engine.GuessBothTitleDone ? "Correct" : "Artist guessed";
        FeedbackText.Text = "Artist correct!";
        AnswerText.Clear();
        UpdatePrompt();
        UpdatePowers();
        UpdateScore();
    }

    private void OnSongPassed(object? sender, EventArgs e)
    {
        if (_engine.CurrentSong is { } song)
        {
            var row = FindRow(song);
            if (row.Status == "Playing")
            {
                row.Status = string.Empty;
            }
        }
        AnswerText.Clear();
        FeedbackText.Text = string.Empty;
        UpdatePowers();
    }

    private void OnTimerTick(object? sender, int remaining)
    {
        TimerText.Text = $"{remaining / 60:D2}:{remaining % 60:D2}";
        UpdateScore();
    }

    private void OnSongTimedOut(object? sender, Song song)
    {
        FindRow(song).Status = "Timed out";
    }

    private void OnPlaybackFailed(object? sender, PlaybackFailureEventArgs e)
        => ShowPlaybackFailure(e.Message);

    private void OnLocalPlaybackFailed(Song song, string message)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_disposed || _displayedSong?.SourcePath != song.SourcePath)
                return;
            _playbackFailureMessage = message;
            FeedbackText.Text = message;
            PlaybackStatusText.Text = "Playback failed. Click Replay to retry, or select another song.";
            PlaybackStatusText.Visibility = Visibility.Visible;
        });
    }

    private void OnLocalPlaybackStarted(Song song)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_disposed || _displayedSong?.SourcePath != song.SourcePath || _playbackFailureMessage is null)
                return;
            if (string.Equals(FeedbackText.Text, _playbackFailureMessage, StringComparison.Ordinal))
                FeedbackText.Text = string.Empty;
            _playbackFailureMessage = null;
            PlaybackStatusText.Visibility = Visibility.Collapsed;
        });
    }

    private NAudioPlaybackService? GetLocalPlayback()
        => _playback as NAudioPlaybackService ?? _cooperativePlayback?.LocalPlayback;

    private void OnGuestGuess(PeerConnection peer, GuestGuess guess)
    {
        if (_disposed || _finished || guess.QuizId != _cooperativeQuizId || !ReferenceEquals(_cooperativeHost?.Current, peer)
            || guess.Sequence <= _lastGuestSequence)
            return;
        _lastGuestSequence = guess.Sequence;
        var oldEpoch = _guessGuard.SongEpoch;
        var oldRevision = _guessGuard.AnswerRevision;
        bool submitted = _headToHead is null
            ? _guessGuard.Submit(_engine, guess)
            : _guessGuard.CanSubmit(guess) && _headToHead.SubmitGuess(HeadToHeadPlayer.Guest, guess.SongEpoch, guess.Text);
        if (submitted
            && (_guessGuard.SongEpoch != oldEpoch || _guessGuard.AnswerRevision != oldRevision))
            _acceptedGuestSequence = guess.Sequence;
        PublishCooperativeState();
    }

    private void OnGuestActionRequested(PeerConnection peer, GuestActionRequest request)
    {
        if (_headToHead is null || _disposed || _finished || request.QuizId != _cooperativeQuizId
            || !ReferenceEquals(_cooperativeHost?.Current, peer) || request.Sequence <= _lastGuestActionSequence)
            return;
        _lastGuestActionSequence = request.Sequence;
        if (request.Action == HeadToHeadAction.Pass)
        {
            _headToHead.TryVotePass(HeadToHeadPlayer.Guest, request.SongEpoch);
            UpdatePowers();
            PublishCooperativeState();
            return;
        }
        if (!_headToHead.TryRequest(HeadToHeadPlayer.Guest, request.SongEpoch, request.Action, out var pending))
        {
            PublishCooperativeState();
            return;
        }
        RefreshPauseControls();
        PublishCooperativeState();
        var prompt = $"The guest requests {ActionLabel(request.Action)}. Approve?";
        var approved = ApproveGuestAction?.Invoke(prompt)
            ?? (MessageBox.Show(prompt, "Head to Head request", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes);
        _ = ResolveHeadToHeadAsync(pending!, HeadToHeadPlayer.Host, approved);
    }

    private void OnGuestActionResponded(PeerConnection peer, GuestActionResponse response)
    {
        if (_headToHead?.Pending is not { } pending || _disposed || _finished
            || response.QuizId != _cooperativeQuizId || response.RequestId != pending.Id
            || response.SongEpoch != pending.SongEpoch || !ReferenceEquals(_cooperativeHost?.Current, peer))
            return;
        _ = ResolveHeadToHeadAsync(pending, HeadToHeadPlayer.Guest, response.Approved == true);
    }

    private void RequestHeadToHeadAction(HeadToHeadAction action)
    {
        if (_headToHead?.TryRequest(HeadToHeadPlayer.Host, _guessGuard.SongEpoch, action, out _) != true)
        {
            FeedbackText.Text = "That action is not available right now.";
            return;
        }
        FeedbackText.Text = $"Waiting for the guest to approve {ActionLabel(action)}.";
        RefreshPauseControls();
        PublishCooperativeState();
    }

    private async Task ResolveHeadToHeadAsync(HeadToHeadRequest request, HeadToHeadPlayer responder, bool approved)
    {
        if (_headToHead is null) return;
        try
        {
            var resolution = await _headToHead.ResolveAsync(request.Id, request.SongEpoch, responder, approved,
                FetchValidCoverArtAsync, _lifetimeCts.Token);
            if (_disposed || _finished) return;
            FeedbackText.Text = resolution switch
            {
                HeadToHeadResolution.Declined => "Request declined.",
                HeadToHeadResolution.Unavailable => "That action is no longer available.",
                HeadToHeadResolution.Approved => $"Approved: {ActionLabel(request.Action)}.",
                _ => "That request is no longer active."
            };
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (Exception exception) when (exception is HttpError or HttpRequestException or IOException or TaskCanceledException)
        {
            if (!_disposed) FeedbackText.Text = $"The requested action failed: {exception.Message}";
        }
        finally
        {
            if (!_disposed && !_finished)
            {
                RefreshPauseControls();
                UpdateScore();
                PublishCooperativeState();
            }
        }
    }

    private static string ActionLabel(HeadToHeadAction action) => action switch
    {
        HeadToHeadAction.Mulligan => "a mulligan",
        HeadToHeadAction.Extender => "an extender",
        HeadToHeadAction.Reroll => "a clip reroll",
        HeadToHeadAction.Hint => "a hint",
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    private int PublishCooperativeState(bool final = false)
    {
        if ((_finished && !final) || _cooperativeHost?.HasIdentifiedGuest != true
            || _cooperativeHost.Current is not { } peer
            || _displayedSong is null || _guessGuard.SongEpoch < 1)
            return 0;
        var row = FindRow(_displayedSong);
        var hints = _hintsBySong.TryGetValue(_displayedSong.SourcePath, out var currentHints)
            ? currentHints.Select(hint => hint.DisplayText).ToArray() : [];
        var stars = _engine.StarRating;
        if (!ReferenceEquals(_guestRowsPeer, peer))
        {
            _guestRowsPeer = peer;
            _sentGuestRows.Clear();
        }
        var changedRows = _rows.Select(item => new GuestSongRow(item.Number, item.Title, item.Artist, item.Status))
            .Where(item => _sentGuestRows.TryGetValue(item.Number, out var previous)
               ? previous != item
               : item.Title.Length > 0 || item.Artist.Length > 0 || item.Status.Length > 0)
            .OrderByDescending(item => item.Number == row.Number)
            .Take(32).ToArray();
        var state = new GuestQuizState(_guessGuard.SongEpoch, _guessGuard.AnswerRevision, _acceptedGuestSequence, row.Number, _engine.TotalSongs,
            Math.Max(0, _engine.RemainingSeconds), _engine.TotalPoints, stars.Stars, stars.IsGold, stars.Progress, AnswerPrompt.Text,
            !_finished && _engine.IsRunning && !_engine.IsCurrentSongCompleted && _headToHead?.IsExecutingAction != true, _engine.IsPaused,
            changedRows, hints, _config.QuizTitle ?? string.Empty, _gridRows[0].Cells.Length,
            DisplaySeconds(_playback.CurrentPosition), DisplaySeconds(_playback.ClipDuration),
            DisplaySeconds(_playback.SongPosition), DisplaySeconds(_playback.SongDuration),
            _config.MulliganCount > 0 ? _engine.MulligansRemaining : -1,
            _config.ExtenderCount > 0 ? _engine.ExtendersRemaining : -1,
            _config.ClipRerollCount > 0 ? _engine.ClipRerollsRemaining : -1,
            _config.HintCount > 0 ? _engine.HintsRemaining : -1,
            _config.StarPowerEnabled, _engine.CurrentStreak, _engine.IsStarPowerActive, _config.StarPowerBonusPoints,
            _config.TimerMode == TimerMode.PerSong && _engine.IsRevisitingCompletedSong, _playback.IsPaused)
            {
                QuizId = _cooperativeQuizId,
                Competition = _headToHead is null ? null : new GuestCompetitionState(
                    _headToHead.Points(HeadToHeadPlayer.Host), _headToHead.Points(HeadToHeadPlayer.Guest),
                    _headToHead.CanVotePass(HeadToHeadPlayer.Guest), _headToHead.CanRequest(HeadToHeadAction.Mulligan),
                    _headToHead.CanRequest(HeadToHeadAction.Extender), _headToHead.CanRequest(HeadToHeadAction.Reroll),
                    _headToHead.CanRequest(HeadToHeadAction.Hint),
                    _headToHead.Pending is { } pending
                        ? new GuestPendingDecision(pending.Id, pending.SongEpoch,
                            pending.Requester == HeadToHeadPlayer.Guest, pending.Action) : null)
                     {
                         HostName = MultiplayerName(_profileName),
                         GuestName = MultiplayerName(_cooperativeHost?.MostRecentGuestName),
                         HostVotedToPass = _headToHead.HostVotedToPass,
                         GuestVotedToPass = _headToHead.GuestVotedToPass
                     }
            };
        var payload = QuizMessages.Serialize(state);
        while (payload.Length > PeerConnection.MaximumPayloadBytes && state.Rows.Length > 1)
        {
            state = state with { Rows = state.Rows[..(state.Rows.Length / 2)] };
            payload = QuizMessages.Serialize(state);
        }
        if (payload.Length > PeerConnection.MaximumPayloadBytes)
        {
            MessageBox.Show("The quiz state is too large to send to the guest. The co-op connection will close.",
                "Co-op connection", MessageBoxButton.OK, MessageBoxImage.Warning);
            peer.Dispose();
            return 0;
        }
        if (peer.TrySend(MessageKind.State, payload))
        {
            foreach (var sent in state.Rows) _sentGuestRows[sent.Number] = sent;
            return state.Rows.Length;
        }
        return 0;
    }

    private static int DisplaySeconds(TimeSpan value)
        => (int)Math.Clamp(value.TotalSeconds, 0, int.MaxValue);

    private void OnGuestDisconnected(PeerConnection peer, Exception? error)
    {
        if (_disposed || _finished || (!_engine.IsRunning && !_initialStartPending)
            || _cooperativeHost is null || _waitingForGuest)
            return;
        if (_cooperativeHost.HasIdentifiedGuest && !ReferenceEquals(_cooperativeHost.Current, peer))
            return;
        _resumeAfterReconnect = _initialStartPending || _countdownPhase == CountdownPhase.Resume
            || !_engine.IsPaused || _headToHead?.Pending is not null;
        CancelCountdown();
        _headToHead?.CancelPending();
        _headToHead?.CancelGuestPassVote();
        _engine.Pause();
        if (_disposed || _finished || (!_engine.IsRunning && !_initialStartPending)) return;
        _waitingForGuest = true;
        RefreshPauseControls();
        _disconnectPromptOpen = true;
        string reason = _cooperativeAudioError is null ? "The guest disconnected." : $"Guest connection failed: {_cooperativeAudioError}";
        _cooperativeAudioError = null;
        var prompt = _headToHead is null
            ? $"{reason} The quiz is paused.\n\nChoose Yes to wait for them to reconnect, or No to continue alone."
            : $"{reason} The match is paused.\n\nChoose Yes to wait for them to reconnect, or No to end the match.";
        var choice = ChooseOnGuestDisconnect?.Invoke(prompt)
            ?? MessageBox.Show(prompt, "Guest disconnected", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        _disconnectPromptOpen = false;
        if (_disposed || _finished) return;
        if (choice == MessageBoxResult.No)
        {
            if (_headToHead is not null)
            {
                _endedEarly = true;
                _initialStartPending = false;
                _engine.End();
                return;
            }
            _waitingForGuest = false;
            _cooperativeHost?.Dispose();
            _cooperativeHost = null;
            if (_resumeAfterReconnect)
                BeginCountdown(_initialStartPending ? CountdownPhase.Start : CountdownPhase.Resume);
            _resumeAfterReconnect = false;
            RefreshPauseControls();
        }
        else if (_cooperativeHost?.HasIdentifiedGuest == true && _cooperativeHost.Current is { } reconnected)
        {
            OnGuestConnected(reconnected);
        }
    }

    private void OnGuestConnected(PeerConnection peer)
    {
        if (_disposed || _finished || _cooperativeHost?.HasIdentifiedGuest != true
            || !ReferenceEquals(_cooperativeHost.Current, peer))
            return;
        RememberGuestName(_cooperativeHost.CurrentGuestName);
        UpdateScore();
        if (_disconnectPromptOpen) return;
        if (_engine.IsRunning || _initialStartPending) SendCooperativeStart();
        _acceptedGuestSequence = 0;
        _lastGuestSequence = 0;
        _lastGuestActionSequence = 0;
        bool resumed = false;
        if (_waitingForGuest)
        {
            _waitingForGuest = false;
            if (_resumeAfterReconnect)
            {
                BeginCountdown(_initialStartPending ? CountdownPhase.Start : CountdownPhase.Resume);
                resumed = true;
            }

            _resumeAfterReconnect = false;
            RefreshPauseControls();
        }
        if (!resumed && !_initialStartPending) _cooperativePlayback?.SynchronizeGuest();
        if (!resumed && _countdownPhase != CountdownPhase.None && _lastCountdownSeconds > 0)
            SendCountdown(_lastCountdownSeconds, _countdownPhase == CountdownPhase.Start);
        SendCurrentHintArtwork(peer);
        PublishCooperativeState();
    }

    private void SendCooperativeStart()
    {
        if (_cooperativeHost?.HasIdentifiedGuest == true && _cooperativeHost.Current is { } peer)
            peer.TrySend(MessageKind.QuizStarting, QuizMessages.Serialize(new GuestQuizStarting(_cooperativeQuizId)));
    }

    private void RememberGuestName(string? name)
    {
        if (!string.IsNullOrWhiteSpace(name) && !_cooperativeGuestNames.Contains(name, StringComparer.OrdinalIgnoreCase))
            _cooperativeGuestNames.Add(name);
    }

    private void OnStreamingFailed(Exception error)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_disposed || _finished) return;
            if (_cooperativeHost?.Current is { } peer)
            {
                _cooperativeAudioError = error.Message;
                peer.Dispose();
            }
            else
                MessageBox.Show($"Could not stream the current clip to the guest:\n{error.Message}",
                    "Co-op audio failed", MessageBoxButton.OK, MessageBoxImage.Warning);
        });
    }

    private void OnCooperativeFailure(Exception error)
    {
        if (_disposed || _finished) return;
        if (_headToHead is not null)
        {
            MessageBox.Show($"The multiplayer listener stopped:\n{error.Message}\n\nThe match will end.",
                "Head to Head connection", MessageBoxButton.OK, MessageBoxImage.Warning);
            _endedEarly = true;
            CancelCountdown();
            _initialStartPending = false;
            _cooperativeHost?.Dispose();
            _cooperativeHost = null;
            _engine.End();
            return;
        }
        MessageBox.Show($"The co-op listener stopped:\n{error.Message}\n\nThe quiz will continue without the guest.",
            "Co-op connection", MessageBoxButton.OK, MessageBoxImage.Warning);
        _cooperativeHost?.Dispose();
        _cooperativeHost = null;
        if (_waitingForGuest && _resumeAfterReconnect)
            BeginCountdown(_initialStartPending ? CountdownPhase.Start : CountdownPhase.Resume);
        _waitingForGuest = false;
        _resumeAfterReconnect = false;
        RefreshPauseControls();
    }

    private void ShowPlaybackFailure(string message)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
                return;
            _playbackFailureMessage = message;
            FeedbackText.Text = message;
            PlaybackStatusText.Text = "Playback failed. Click Replay to retry, or select another song.";
            PlaybackStatusText.Visibility = Visibility.Visible;
        });
    }

    private void OnPlaybackStatusChanged(object? sender, PlaybackStatusEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
                return;
            if (_playbackFailureMessage is not null
                && string.Equals(FeedbackText.Text, _playbackFailureMessage, StringComparison.Ordinal))
            {
                FeedbackText.Text = string.Empty;
                _playbackFailureMessage = null;
            }
            PlaybackStatusText.Text = e.Message;
            PlaybackStatusText.Visibility = Visibility.Visible;
        });
    }

    private void OnMulliganUsed(object? sender, MulliganUsedEventArgs e)
    {
        _guessGuard.NextSong();
        _albumCoverWindow?.Close();
        var row = FindRow(e.OldSong);
        row.Title = string.Empty;
        row.Artist = string.Empty;
        row.Status = string.Empty;
        row.ReplaceSong(e.NewSong);
        row.Status = "Playing";
        _displayedSong = e.NewSong;
        _songSlots.Remove(e.OldSong.SourcePath);
        if (_songSlots.TryGetValue(e.NewSong.SourcePath, out var existingSlot))
            _gridRows[existingSlot.Row].Cells[existingSlot.Group] = null;
        var index = Array.IndexOf(_rows.ToArray(), row);
        var rowCount = _gridRows.Count;
        var group = index / rowCount;
        var tableRow = index % rowCount;
        _gridRows[tableRow].Cells[group] = row;
        _songSlots[e.NewSong.SourcePath] = (tableRow, group);
        NowPlayingText.Text = $"Song {e.SongNumber} of {_engine.TotalSongs}";
        AnswerText.Clear();
        HintsList.ItemsSource = _hintsBySong.TryGetValue(e.NewSong.SourcePath, out var hints) ? hints.ToArray() : null;
        ClipProgressFill.Width = 0;
        ClipPauseButton.Content = "Ⅱ";
        ClipPauseButton.ToolTip = "Pause only the song clip";
        AutomationProperties.SetName(ClipPauseButton, "Pause only the song clip");
        UpdatePrompt();
        UpdatePowers();
        UpdateScore();
        PublishCooperativeState();
    }

    private void OnHintUsed(object? sender, HintUsedEventArgs e)
    {
        if (_engine.CurrentSong is { } song)
        {
            if (!_hintsBySong.TryGetValue(song.SourcePath, out var hints))
                _hintsBySong[song.SourcePath] = hints = [];
            var artwork = e.CoverArt is null ? null : TakePreparedCoverArt(song.SourcePath, e.CoverArt);
            var hintText = string.IsNullOrWhiteSpace(e.Hint) ? e.Label : $"{e.Label}: {e.Hint}";
            byte[]? sharedArtwork = null;
            if (_headToHead is not null && artwork is not null)
            {
                try { sharedArtwork = EncodeGuestArtwork(artwork); }
                catch (Exception exception) when (exception is IOException or NotSupportedException or COMException)
                {
                    if (_cooperativeHost?.Current is { } peer)
                    {
                        _cooperativeAudioError = $"Album artwork could not be shared: {exception.Message}";
                        peer.Dispose();
                    }
                    else
                        FeedbackText.Text = $"Album artwork could not be shared: {exception.Message}";
                }
            }
            hints.Add(new QuizHintDisplay(hintText, artwork, sharedArtwork));
            if (sharedArtwork is not null && _cooperativeHost?.Current is { } guest)
                SendHintArtwork(guest, hints.Count - 1, sharedArtwork);
            HintsList.ItemsSource = hints.ToArray();
        }
        FeedbackText.Text = string.Join(
            " ",
            new[] { e.FallbackMessage, _coverArtLookupStatus }.Where(message => !string.IsNullOrWhiteSpace(message)));
        _coverArtLookupStatus = null;
        UpdatePowers();
        UpdateScore();
    }

    private static BitmapImage CreateCoverArtImage(byte[] imageData)
    {
        using var stream = new MemoryStream(imageData);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    internal static byte[] EncodeGuestArtwork(BitmapSource source)
    {
        foreach (int dimension in new[] { 512, 256, 128 })
        {
            double scale = Math.Min(1, (double)dimension / Math.Max(source.PixelWidth, source.PixelHeight));
            var resized = scale < 1 ? new TransformedBitmap(source, new ScaleTransform(scale, scale)) : source;
            foreach (int quality in new[] { 85, 60, 35, 15 })
            {
                var encoder = new JpegBitmapEncoder { QualityLevel = quality };
                encoder.Frames.Add(BitmapFrame.Create(resized));
                using var stream = new MemoryStream();
                encoder.Save(stream);
                if (stream.Length <= QuizMessages.MaximumArtworkBytes)
                    return stream.ToArray();
            }
        }
        throw new IOException("The album image could not be reduced to the connection's size limit.");
    }

    private void SendCurrentHintArtwork(PeerConnection peer)
    {
        if (_headToHead is null || _displayedSong is null
            || !_hintsBySong.TryGetValue(_displayedSong.SourcePath, out var hints))
            return;
        for (int index = 0; index < hints.Count; index++)
            if (hints[index].SharedArtwork is { } image)
                SendHintArtwork(peer, index, image);
    }

    private void SendHintArtwork(PeerConnection peer, int index, byte[] image)
        => peer.TrySend(MessageKind.HintArtwork, QuizMessages.Serialize(
            new GuestHintArtwork(_cooperativeQuizId, _guessGuard.SongEpoch, index, image)));

    protected override void OnEnlargeCoverClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: QuizHintDisplay { Artwork: { } artwork } })
            return;

        _albumCoverWindow?.Close();
        var window = new AlbumCoverWindow(artwork) { Owner = Window.GetWindow(this) };
        _albumCoverWindow = window;
        window.Closed += (_, _) => _albumCoverWindow = null;
        window.Show();
    }

    private async void OnQuizEnded(object? sender, QuizEndedEventArgs e)
    {
        if (_finished)
            return;
        _finished = true;
        _albumCoverWindow?.Close();
        _progressTimer.Stop();
        var session = new QuizSession
        {
            Date = DateTime.Now,
            ProfileName = _profileName,
            CooperativeGuestNames = [.. _cooperativeGuestNames],
            HeadToHead = _headToHead is null ? null : _headToHead.CreateResult(!_endedEarly) with
                { GuestName = _cooperativeHost?.MostRecentGuestName ?? string.Empty },
            Config = _config,
            Results = e.Results.ToList(),
            MulligansUsed = _engine.MulligansUsed,
            ExtendersUsed = _engine.ExtendersUsed,
            ClipRerollsUsed = _engine.ClipRerollsUsed,
            HintsUsed = _engine.HintsUsed,
            Duration = e.Duration
        };
        try { await _history.SaveAsync(session); }
        catch (Exception ex)
        {
            MessageBox.Show($"Quiz finished, but history could not be saved:\n{ex.Message}",
                "History save failed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        foreach (var row in _rows.Where(row => string.IsNullOrEmpty(row.Status)))
        {
            row.Title = row.Song.Title;
            row.Artist = row.Song.DisplayArtistYear;
            row.Status = "Missed";
        }
        if (_cooperativeHost?.Current is { } peer)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                while (PublishCooperativeState(final: true) > 0)
                    await peer.SendAndFlushAsync(MessageKind.Heartbeat, [], timeout.Token);
                var rows = ResultsView.CreateSessionRows(session)
                    .Select(row => new GuestResultRow(row.Number, row.Title, row.Artist, row.Guess, row.ArtistGuess,
                        row.Points, row.QuickBonus, row.StarBonus, row.Status)
                        { TitleWinner = row.TitleWinner, ArtistWinner = row.ArtistWinner }).ToArray();
                if (rows.Length is < 1 or > QuizMessages.MaximumResultRows)
                    throw new InvalidDataException("The quiz has too many results to send to the guest.");
                for (int offset = 0; offset < rows.Length;)
                {
                    int count = Math.Min(32, rows.Length - offset);
                    byte[] payload;
                    while (true)
                    {
                        payload = QuizMessages.Serialize(rows.AsSpan(offset, count).ToArray());
                        if (payload.Length <= PeerConnection.MaximumPayloadBytes) break;
                        if (count == 1) throw new InvalidDataException("A quiz result is too large to send to the guest.");
                        count /= 2;
                    }
                    await peer.SendAndFlushAsync(MessageKind.ResultRows, payload, timeout.Token);
                    offset += count;
                }
                var stars = session.StarRating;
                var summary = new GuestQuizResults(session.TotalPoints, session.Percentage, stars.Stars, stars.IsGold,
                    stars.Progress, DisplaySeconds(session.Duration), session.Config.QuickGuessBonusEnabled,
                    session.Config.StarPowerEnabled, rows.Length)
                {
                    Competition = session.HeadToHead is { } result
                        ? new GuestCompetitionResult(result.HostPoints, result.GuestPoints, result.Completed)
                        {
                            HostName = MultiplayerName(session.ProfileName),
                            GuestName = MultiplayerName(result.GuestName)
                        } : null
                };
                await peer.SendAndFlushAsync(MessageKind.Finished, QuizMessages.Serialize(summary), timeout.Token);
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or OperationCanceledException)
            {
                peer.Dispose();
                MessageBox.Show($"Quiz finished, but the guest could not be notified:\n{exception.Message}",
                    "Co-op connection", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        QuizFinished?.Invoke(session);
    }

    private QuizRow FindRow(Song song)
        => _rows.FirstOrDefault(row => string.Equals(row.Song.SourcePath, song.SourcePath, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Song '{song.SourcePath}' is not represented in the quiz grid.");

    private QuizRow EnsureRow(Song song, int songNumber)
    {
        var existing = _rows.FirstOrDefault(row =>
            string.Equals(row.Song.SourcePath, song.SourcePath, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
            return existing;

        var row = _rows.FirstOrDefault(item => item.Number == songNumber);
        if (row is null)
            throw new InvalidOperationException($"Song '{song.SourcePath}' (quiz slot {songNumber}) is not represented in the quiz grid.");

        if (_songSlots.TryGetValue(row.Song.SourcePath, out var slot))
        {
            _songSlots.Remove(row.Song.SourcePath);
            row.Title = string.Empty;
            row.Artist = string.Empty;
            row.Status = string.Empty;
            row.ReplaceSong(song);
            _songSlots[song.SourcePath] = slot;
        }
        return row;
    }

    private void OnProgressTick(object? sender, EventArgs e)
    {
        var duration = _playback.ClipDuration;
        var clipPosition = _playback.CurrentPosition;
        var songDuration = _playback.SongDuration;
        var songPosition = _playback.SongPosition;
        UpdateClipProgress(duration, clipPosition);
        var clipPositionSecond = (long)clipPosition.TotalSeconds;
        var clipDurationSecond = (long)duration.TotalSeconds;
        if (clipPositionSecond != _lastClipPositionSecond || clipDurationSecond != _lastClipDurationSecond)
        {
            ClipTimeText.Text = $"{clipPosition:mm\\:ss} / {duration:mm\\:ss}";
            _lastClipPositionSecond = clipPositionSecond;
            _lastClipDurationSecond = clipDurationSecond;
        }
        var songPositionSecond = (long)songPosition.TotalSeconds;
        var songDurationSecond = (long)songDuration.TotalSeconds;
        if (songPositionSecond != _lastSongPositionSecond || songDurationSecond != _lastSongDurationSecond)
        {
            SongTimeText.Text = $"Song {songPosition:mm\\:ss} / {songDuration:mm\\:ss}";
            _lastSongPositionSecond = songPositionSecond;
            _lastSongDurationSecond = songDurationSecond;
        }
        var canExtend = _headToHead?.CanRequest(HeadToHeadAction.Extender) ?? _engine.CanUseExtender;
        var canReroll = _headToHead?.CanRequest(HeadToHeadAction.Reroll) ?? _engine.CanUseClipReroll;
        if (ExtenderButton.IsEnabled != canExtend)
            ExtenderButton.IsEnabled = canExtend;
        if (ClipRerollButton.IsEnabled != canReroll)
            ClipRerollButton.IsEnabled = canReroll;
        PublishCooperativeState();
    }

    private void OnProgressRendering(object? sender, EventArgs e)
        => UpdateClipProgress(_playback.ClipDuration, _playback.CurrentPosition);

    private void UpdateClipProgress(TimeSpan duration, TimeSpan position)
    {
        var progress = duration <= TimeSpan.Zero ? 0 : Math.Clamp(position.TotalSeconds / duration.TotalSeconds, 0, 1);
        ClipProgressFill.Width = ClipProgress.ActualWidth * progress;
    }

    protected override void OnClipProgressClick(object sender, MouseButtonEventArgs e)
    {
        if (_headToHead is not null) return;
        var duration = _playback.ClipDuration;
        if (ClipProgress.ActualWidth <= 0 || duration <= TimeSpan.Zero
            || (!_playback.IsPlaying && !_playback.IsPaused))
            return;

        var fraction = Math.Clamp(e.GetPosition(ClipProgress).X / ClipProgress.ActualWidth, 0, 1);
        _playback.SeekClip(TimeSpan.FromTicks((long)(duration.Ticks * fraction)));
        OnProgressTick(sender, EventArgs.Empty);
        e.Handled = true;
    }

    private static string FormatTime(int totalSeconds) => $"{totalSeconds / 60:D2}:{totalSeconds % 60:D2}";

    private void UpdatePrompt()
    {
        var canAnswer = _engine.IsRunning && !_engine.IsPaused && !_engine.IsCurrentSongCompleted
            && _headToHead?.IsExecutingAction != true;
        var timerFrozen = _config.TimerMode == TimerMode.PerSong && _engine.IsRevisitingCompletedSong;
        TimerText.Text = timerFrozen
            ? "—"
            : FormatTime(_engine.RemainingSeconds);
        TimerText.ToolTip = timerFrozen ? "The per-song timer is paused while revisiting a correct song." : null;
        AnswerPrompt.Text = _engine.IsCurrentSongCompleted
            ? "Already guessed. Select another song or press Pass."
            : _config.QuizMode switch
        {
            QuizMode.GuessArtist => "Type the artist name.",
            QuizMode.GuessBoth => _engine.GuessBothTitleDone ? "Now guess the artist." :
                _engine.GuessBothArtistDone ? "Now guess the song title." : "Guess the title or artist.",
            _ => "Type the song title."
        };
        if (_engine.IsRunning && _engine.IsCurrentSongCompleted && !_engine.IsPaused && AnswerText.IsKeyboardFocusWithin)
            AnswerPrompt.Focus();
        AnswerText.IsEnabled = canAnswer;
    }

    private void UpdatePowers()
    {
        var hasPowers = _config.MulliganCount > 0 || _config.ExtenderCount > 0
            || _config.ClipRerollCount > 0 || _config.HintCount > 0;
        PowerGroupPanel.Visibility = hasPowers ? Visibility.Visible : Visibility.Collapsed;
        MulliganCountText.Text = _engine.MulligansRemaining.ToString();
        MulliganButton.ToolTip = $"Replace the current song ({_engine.MulligansRemaining} remaining)";
        MulliganButton.IsEnabled = _headToHead?.CanRequest(HeadToHeadAction.Mulligan) ?? _engine.CanUseMulligan;
        MulliganButton.Visibility = _config.MulliganCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        ExtenderCountText.Text = _engine.ExtendersRemaining.ToString();
        ExtenderButton.ToolTip = $"Extend the current song clip ({_engine.ExtendersRemaining} remaining)";
        ExtenderButton.IsEnabled = _headToHead?.CanRequest(HeadToHeadAction.Extender) ?? _engine.CanUseExtender;
        ExtenderButton.Visibility = _config.ExtenderCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        ClipRerollCountText.Text = _engine.ClipRerollsRemaining.ToString();
        ClipRerollButton.ToolTip = $"Choose a non-overlapping clip; requires enough room in the track ({_engine.ClipRerollsRemaining} remaining)";
        ClipRerollButton.IsEnabled = _headToHead?.CanRequest(HeadToHeadAction.Reroll) ?? _engine.CanUseClipReroll;
        ClipRerollButton.Visibility = _config.ClipRerollCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        HintCountText.Text = _engine.HintsRemaining.ToString();
        HintButton.ToolTip = $"Reveal a hint for the current song ({_engine.HintsRemaining} remaining)";
        HintButton.IsEnabled = (_headToHead?.CanRequest(HeadToHeadAction.Hint) ?? _engine.CanUseHint) && !_hintRequestInProgress;
        HintButton.Visibility = _config.HintCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_headToHead is not null)
        {
            PassButton.IsEnabled = _headToHead.CanVotePass(HeadToHeadPlayer.Host);
            PassButton.ToolTip = _headToHead.HostVotedToPass
                ? "You voted to pass this song." : "Vote to pass this song; both players must vote.";
            UpdatePassVoteStatus(_headToHead.HostVotedToPass, _headToHead.GuestVotedToPass, "guest");
        }
    }

    private void UpdateScore()
    {
        if (_headToHead is not null)
            CompetitiveScoreboard.ShowScores(_profileName, _cooperativeHost?.MostRecentGuestName,
                _headToHead.Points(HeadToHeadPlayer.Host), _headToHead.Points(HeadToHeadPlayer.Guest));
        else
        {
            ScoreText.Text = $"{ScoreDisplay.Format(_engine.TotalPoints)} pts";
            Stars.Rating = _engine.StarRating;
        }

    }

    private static string MultiplayerName(string? name)
        => string.Concat((name ?? string.Empty).Where(character => !char.IsControl(character))
            .Take(QuizMessages.MaximumGuestNameLength));

    protected override void OnAnswerTextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsSurfaceInitialized) return;
        if (FeedbackText.Text == "So close! Check your spelling and try again.")
            FeedbackText.Text = string.Empty;
        SubmitAnswer();
    }
    protected override void OnAnswerKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            SubmitAnswer();
            if (_engine.IsNearMiss(AnswerText.Text))
                FeedbackText.Text = "So close! Check your spelling and try again.";
            else if (FeedbackText.Text == "So close! Check your spelling and try again.")
                FeedbackText.Text = string.Empty;
        }
    }
    private void SubmitAnswer()
    {
        if (!AnswerText.IsEnabled)
            return;
        if (_headToHead is null)
            _engine.SubmitGuess(AnswerText.Text);
        else
            _headToHead.SubmitGuess(HeadToHeadPlayer.Host, _guessGuard.SongEpoch, AnswerText.Text);
        PublishCooperativeState();
        if (AnswerText.IsEnabled)
            AnswerText.Focus();
    }
    protected override void OnClipPauseClick(object sender, RoutedEventArgs e)
    {
        if (_engine.IsPaused || _headToHead is not null)
            return;
        if (_playback.IsPaused)
        {
            _playback.Resume();
            ClipPauseButton.Content = "Ⅱ";
        }
        else if (!_playback.IsPlaying)
        {
            return;
        }
        else
        {
            _playback.Pause();
            ClipPauseButton.Content = "▶";
        }
        AutomationProperties.SetName(ClipPauseButton, _playback.IsPaused ? "Resume song clip" : "Pause song clip");
        ClipPauseButton.ToolTip = _playback.IsPaused ? "Resume song clip" : "Pause only the song clip";
        UpdatePowers();
    }

    protected override void OnQuizPauseClick(object sender, RoutedEventArgs e)
    {
        if (_headToHead?.Pending is not null || _headToHead?.IsExecutingAction == true)
        {
            MessageBox.Show("The quiz will resume after the request is answered.",
                "Head to Head paused", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (_waitingForGuest && _cooperativeHost?.HasIdentifiedGuest != true)
        {
            MessageBox.Show("The quiz is waiting for the guest to reconnect.",
                "Co-op paused", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (_countdownPhase != CountdownPhase.None) return;
        if (_engine.IsPaused)
            BeginCountdown(CountdownPhase.Resume);
        else
            _engine.Pause();
        RefreshPauseControls();
        PublishCooperativeState();
    }

    private void RefreshPauseControls()
    {
        QuizPauseButton.Content = _engine.IsPaused ? "▶" : "Ⅱ";
        ClipPauseButton.IsEnabled = _headToHead is null && _engine.IsRunning && !_engine.IsPaused;
        AutomationProperties.SetName(QuizPauseButton, _engine.IsPaused ? "Resume the entire quiz" : "Pause the entire quiz");
        QuizPauseButton.ToolTip = _engine.IsPaused ? "Resume the entire quiz" : "Pause the entire quiz";
        UpdatePrompt();
        UpdatePowers();
    }

    protected override void OnQuizPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_countdownPhase != CountdownPhase.None) { e.Handled = true; return; }
        var modifiers = Keyboard.Modifiers;
        if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.Space)
        {
            OnQuizPauseClick(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (modifiers == ModifierKeys.Control && e.Key == Key.P)
        {
            OnPassClick(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (modifiers == ModifierKeys.Control && e.Key == Key.R)
        {
            OnReplayClick(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (modifiers == ModifierKeys.Control && e.Key == Key.Space)
        {
            OnClipPauseClick(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (modifiers == ModifierKeys.None && e.Key == Key.Tab)
        {
            OnPassClick(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }
    protected override void OnReplayClick(object sender, RoutedEventArgs e)
    {
        if (_headToHead is null) _engine.RestartCurrentSong();
    }
    protected override void OnPassClick(object sender, RoutedEventArgs e)
    {
        if (_headToHead is null) _engine.PassCurrentSong();
        else
        {
            _headToHead.TryVotePass(HeadToHeadPlayer.Host, _guessGuard.SongEpoch);
            UpdatePowers();
            PublishCooperativeState();
        }
    }
    protected override void OnMulliganClick(object sender, RoutedEventArgs e)
    {
        if (_headToHead is null) _engine.UseMulligan();
        else RequestHeadToHeadAction(HeadToHeadAction.Mulligan);
    }
    protected override void OnExtenderClick(object sender, RoutedEventArgs e)
    {
        if (_headToHead is null) _engine.UseExtender();
        else RequestHeadToHeadAction(HeadToHeadAction.Extender);
    }
    protected override void OnClipRerollClick(object sender, RoutedEventArgs e)
    {
        if (_headToHead is null) _engine.UseClipReroll();
        else RequestHeadToHeadAction(HeadToHeadAction.Reroll);
    }

    private void OnClipRerollUsed(object? sender, int remaining)
    {
        ClipPauseButton.Content = _playback.IsPaused ? "▶" : "Ⅱ";
        ClipPauseButton.ToolTip = _playback.IsPaused ? "Resume song clip" : "Pause only the song clip";
        AutomationProperties.SetName(ClipPauseButton, _playback.IsPaused ? "Resume song clip" : "Pause only the song clip");
        OnProgressTick(this, EventArgs.Empty);
        UpdatePowers();
        UpdateScore();
        AnswerText.Focus();
    }
    protected override async void OnHintClick(object sender, RoutedEventArgs e)
    {
        if (_headToHead is not null)
        {
            RequestHeadToHeadAction(HeadToHeadAction.Hint);
            return;
        }
        if (_hintRequestInProgress || _engine.CurrentSong is not { } requestedSong)
            return;

        _hintRequestInProgress = true;
        _coverArtLookupStatus = null;
        FeedbackText.Text = "Preparing hint…";
        UpdatePowers();
        try
        {
            var hintUsed = await _engine.UseHintAsync(
                FetchValidCoverArtAsync,
                _lifetimeCts.Token);
            if (!hintUsed && _engine.CurrentSong?.SourcePath == requestedSong.SourcePath)
                FeedbackText.Text = string.IsNullOrWhiteSpace(_coverArtLookupStatus)
                    ? "No cover art or other unused hint is available for this song."
                    : $"{_coverArtLookupStatus} No other unused hint is available for this song.";
        }
        catch (OperationCanceledException) when (_disposed)
        {
        }
        catch (HttpError exception)
        {
            if (_engine.CurrentSong?.SourcePath == requestedSong.SourcePath)
                FeedbackText.Text = $"Album cover lookup failed: {exception.Message}";
        }
        catch (HttpRequestException exception)
        {
            if (_engine.CurrentSong?.SourcePath == requestedSong.SourcePath)
                FeedbackText.Text = $"Album cover lookup failed: {exception.Message}";
        }
        catch (TaskCanceledException exception)
        {
            if (_engine.CurrentSong?.SourcePath == requestedSong.SourcePath)
                FeedbackText.Text = $"Album cover lookup timed out: {exception.Message}";
        }
        finally
        {
            _hintRequestInProgress = false;
            if (!_disposed)
                UpdatePowers();
        }
    }

    private async Task<byte[]?> FetchValidCoverArtAsync(Song song, CancellationToken cancellationToken)
    {
        var providers = new (string Name, Func<Task<byte[]?>> Fetch)[]
        {
            ("Spotify", () => _spotifyCoverArtHintProvider.GetFrontCoverAsync(song, cancellationToken)),
            ("MusicBrainz", () => _coverArtHintProvider.GetFrontCoverAsync(song, cancellationToken)),
            ("TheAudioDB", () => _audioDbCoverArtProvider.GetAlbumCoverArtAsync(song, cancellationToken))
        };

        var failures = new List<string>();
        foreach (var provider in providers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var imageData = await provider.Fetch().ConfigureAwait(true);
                if (imageData is null)
                {
                    failures.Add(provider.Name);
                    continue;
                }

                try
                {
                    var image = CreateCoverArtImage(imageData);
                    if (_engine.CurrentSong?.SourcePath == song.SourcePath)
                    {
                        _preparedCoverArtSongPath = song.SourcePath;
                        _preparedCoverArtImage = image;
                    }
                    if (failures.Count > 0)
                        _coverArtLookupStatus = $"{provider.Name} artwork was used; {string.Join(", ", failures)} unavailable.";
                    return imageData;
                }
                catch (Exception exception) when (IsImageDecodeException(exception))
                {
                    failures.Add(provider.Name);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception) when (
                exception is HttpError
                    or HttpRequestException
                    or IOException
                    or System.Text.Json.JsonException)
            {
                failures.Add(provider.Name);
            }
        }

        if (failures.Count > 0)
            _coverArtLookupStatus = $"Album artwork unavailable from {string.Join(", ", failures)}.";
        return null;
    }

    private BitmapImage? TakePreparedCoverArt(string songPath, byte[] imageData)
    {
        if (_preparedCoverArtSongPath == songPath)
        {
            _preparedCoverArtSongPath = null;
            var image = _preparedCoverArtImage;
            _preparedCoverArtImage = null;
            return image;
        }

        try
        {
            return CreateCoverArtImage(imageData);
        }
        catch (Exception exception) when (IsImageDecodeException(exception))
        {
            return null;
        }
    }

    private static bool IsImageDecodeException(Exception exception)
        => exception is NotSupportedException
            or IOException
            or ArgumentException
            or COMException
            or System.IO.FileFormatException;
    protected override void OnEndClick(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("End this quiz now?", "End quiz", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            _endedEarly = true;
            _engine.End();
        }
    }

    protected override void OnVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsSurfaceInitialized || _isInitializingVolume)
            return;

        _isMuted = e.NewValue <= 0;
        if (!_isMuted)
            _lastAudibleVolume = (float)e.NewValue;
        _playback.Volume = (float)e.NewValue;
        try
        {
            AppSettings.SaveAudioVolume(e.NewValue);
            _volumeSaveFailed = false;
        }
        catch (Exception exception)
        {
            if (!_volumeSaveFailed)
                MessageBox.Show($"Could not save audio volume:\n{exception.Message}",
                    "Volume save failed", MessageBoxButton.OK, MessageBoxImage.Warning);
            _volumeSaveFailed = true;
        }
        UpdateMuteButton();
    }

    protected override void OnMuteClick(object sender, RoutedEventArgs e)
    {
        if (_isMuted)
            VolumeSlider.Value = _lastAudibleVolume > 0 ? _lastAudibleVolume : 1f;
        else
            VolumeSlider.Value = 0;

        UpdateMuteButton();
    }

    private static double GetNormalizedAudioVolume(double volume)
        => double.IsFinite(volume) ? Math.Clamp(volume, 0.0, 1.0) : 1.0;

    private void UpdateMuteButton()
    {
        MuteButton.Content = _isMuted ? "\uE74F" : "\uE767";
        MuteButton.ToolTip = _isMuted ? "Unmute audio" : "Mute audio";
        AutomationProperties.SetName(MuteButton, _isMuted ? "Unmute audio" : "Mute audio");
    }

    private void ConfigureSongGrid()
    {
        var groupCount = _config.GridColumns switch
        {
            GridColumns.One => 1,
            GridColumns.Two => 2,
            GridColumns.Three => 3,
            GridColumns.Four => 4,
            _ => _rows.Count switch { <= 15 => 1, <= 40 => 2, _ => 3 }
        };
        var rowCount = (int)Math.Ceiling((double)_rows.Count / groupCount);
        for (var rowIndex = 0; rowIndex < rowCount; rowIndex++)
            _gridRows.Add(new QuizGridRow(groupCount));
        for (var index = 0; index < _rows.Count; index++)
        {
            var group = index / rowCount;
            var row = index % rowCount;
            _gridRows[row].Cells[group] = _rows[index];
            _songSlots[_rows[index].Song.SourcePath] = (row, group);
        }

        SongsGrid.Columns.Clear();
        for (var group = 0; group < groupCount; group++)
        {
            var statusPath = $"Cells[{group}].Status";
            var cellStyle = CreateQuizCellStyle(statusPath);
            SongsGrid.Columns.Add(new DataGridTextColumn { Header = "#", Binding = new Binding($"Cells[{group}].Number"), Width = 38, CellStyle = cellStyle });
            SongsGrid.Columns.Add(new DataGridTextColumn { Header = "Title", Binding = new Binding($"Cells[{group}].Title"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), CellStyle = cellStyle });
            SongsGrid.Columns.Add(new DataGridTextColumn { Header = "Artist", Binding = new Binding($"Cells[{group}].Artist"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), CellStyle = cellStyle });
        }
        SongsGrid.ItemsSource = _gridRows;
    }

    internal static Style CreateQuizCellStyle(string statusPath)
    {
        var baseStyle = Application.Current?.TryFindResource(typeof(DataGridCell)) as Style;
        var style = new Style(typeof(DataGridCell), baseStyle);
        AddStatusTrigger(style, statusPath, "Correct", "QuizCorrectSurfaceBrush", "QuizCorrectTextBrush");
        AddStatusTrigger(style, statusPath, "Title guessed", "QuizTitleSurfaceBrush", "QuizTitleTextBrush");
        AddStatusTrigger(style, statusPath, "Artist guessed", "QuizArtistSurfaceBrush", "QuizArtistTextBrush");
        AddStatusTrigger(style, statusPath, "Playing", "QuizPlayingSurfaceBrush", "QuizPlayingTextBrush");
        AddStatusTrigger(style, statusPath, "Missed", "QuizMissedSurfaceBrush", "QuizMissedTextBrush");
        AddStatusTrigger(style, statusPath, "Timed out", "QuizMissedSurfaceBrush", "QuizMissedTextBrush");
        return style;
    }

    private static void AddStatusTrigger(Style style, string statusPath, string status, string background, string foreground)
    {
        var trigger = new DataTrigger
        {
            Binding = new Binding(statusPath),
            Value = status
        };
        trigger.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension(background)));
        trigger.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(foreground)));
        trigger.Setters.Add(new Setter(DataGridCell.BorderBrushProperty, new DynamicResourceExtension("SurfaceBrush")));
        trigger.Setters.Add(new Setter(DataGridCell.BorderThicknessProperty, new Thickness(0, 0, 1, 1)));
        style.Triggers.Add(trigger);
    }

    protected override void OnSongGridMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_headToHead is not null) return;
        DependencyObject? source = e.OriginalSource as DependencyObject;
        while (source is not null and not DataGridCell)
            source = VisualTreeHelper.GetParent(source);
        if (source is not DataGridCell cell
            || ItemsControl.ContainerFromElement(SongsGrid, cell) is not DataGridRow row
            || row.Item is not QuizGridRow gridRow)
            return;

        var group = cell.Column.DisplayIndex / 3;
        if (group < gridRow.Cells.Length && gridRow.Cells[group] is { } songRow)
            _engine.JumpToSong(songRow.Song);
    }

    /// <summary>Stops an abandoned quiz without raising the finished event.</summary>
    public void Abandon()
    {
        _finished = true;
        CancelCountdown();
        _progressTimer.Stop();
        _engine.Dispose();
    }

    /// <summary>Releases the quiz engine, playback, timers, and other view resources.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelCountdown();
        _albumCoverWindow?.Close();
        _lifetimeCts.Cancel();
        _lifetimeCts.Dispose();
        if (GetLocalPlayback() is { } localPlayback)
        {
            localPlayback.PlaybackFailed -= OnLocalPlaybackFailed;
            localPlayback.PlaybackStarted -= OnLocalPlaybackStarted;
        }
        if (_cooperativeHost is not null)
        {
            _cooperativeHost.GuessReceived -= OnGuestGuess;
            _cooperativeHost.ActionRequested -= OnGuestActionRequested;
            _cooperativeHost.ActionResponded -= OnGuestActionResponded;
            _cooperativeHost.GuestDisconnected -= OnGuestDisconnected;
            _cooperativeHost.GuestConnected -= OnGuestConnected;
            _cooperativeHost.ListenerFailed -= OnCooperativeFailure;
        }
        if (_cooperativePlayback is not null)
            _cooperativePlayback.StreamingFailed -= OnStreamingFailed;
        if (_playback is SpotifyPlaybackService spotifyPlayback)
        {
            spotifyPlayback.PlaybackFailed -= OnPlaybackFailed;
            spotifyPlayback.PlaybackStatusChanged -= OnPlaybackStatusChanged;
        }
        CompositionTarget.Rendering -= OnProgressRendering;
        _engine.StreakChanged -= OnStreakChanged;
        StarPowerBackdrop.BeginAnimation(OpacityProperty, null);
        StarPowerIcon.BeginAnimation(OpacityProperty, null);
        StarPowerRotation.BeginAnimation(RotateTransform.AngleProperty, null);
        _progressTimer.Stop();
        _headToHead?.Dispose();
        _engine.Dispose();
        _playback.Dispose();
    }
}
