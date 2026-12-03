using TrackAttack.Engine;
using TrackAttack.Models;
using TrackAttack.Multiplayer;
using TrackAttack.Services;

namespace TrackAttack.Tests;

public sealed class HeadToHeadCoordinatorTests
{
    private static readonly Func<Song, CancellationToken, Task<byte[]?>> NoArtwork =
        (_, _) => Task.FromResult<byte[]?>(null);

    [Fact]
    public async Task HostAudioDelayDoesNotConsumeThePerSongCountdown()
    {
        var config = Rules();
        config.TimePerSong = TimeSpan.FromMilliseconds(300);
        using var engine = new QuizEngine(config, [Song(1)], [], new FakePlayback(),
            perSongStartDelay: TimeSpan.FromMilliseconds(800));
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.QuizEnded += (_, _) => ended.TrySetResult();
        engine.Start();
        await Task.Delay(600);
        Assert.False(ended.Task.IsCompleted);
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(4));
    }

    [Fact]
    public void CompetingAnswersAreAttributedBeforeAdvancingAndStaleGuessesAreRejected()
    {
        var config = Rules();
        using var engine = new QuizEngine(config, [Song(1), Song(2)], [], new FakePlayback());
        using var match = new HeadToHeadCoordinator(engine, config);
        engine.Start();
        var epoch = match.SongEpoch;
        Assert.True(match.SubmitGuess(HeadToHeadPlayer.Host, epoch, "Title 1"));
        Assert.True(match.SubmitGuess(HeadToHeadPlayer.Guest, epoch, "Artist 1"));
        Assert.Equal(1.5, match.Points(HeadToHeadPlayer.Host));
        Assert.Equal(0.5, match.Points(HeadToHeadPlayer.Guest));
        Assert.NotEqual(epoch, match.SongEpoch);
        Assert.False(match.SubmitGuess(HeadToHeadPlayer.Guest, epoch, "Title 2"));
        Assert.Equal(1.5, match.Points(HeadToHeadPlayer.Host));
    }

    [Theory]
    [InlineData(HeadToHeadPlayer.Guest, HeadToHeadPlayer.Host)]
    [InlineData(HeadToHeadPlayer.Host, HeadToHeadPlayer.Guest)]
    public void PassVotesDoNotPauseAndBothRetireTheSongWithPartialCredit(HeadToHeadPlayer first, HeadToHeadPlayer second)
    {
        var config = Rules();
        var playback = new FakePlayback();
        using var engine = new QuizEngine(config, [Song(1), Song(2)], [], playback);
        using var match = new HeadToHeadCoordinator(engine, config);
        IReadOnlyList<SongResult>? results = null;
        engine.QuizEnded += (_, e) => results = e.Results;
        engine.Start();
        var epoch = match.SongEpoch;
        match.SubmitGuess(HeadToHeadPlayer.Host, epoch, "Title 1");
        Assert.True(match.TryVotePass(first, epoch));
        Assert.False(engine.IsPaused);
        Assert.False(playback.IsPaused);
        Assert.True(playback.IsPlaying);
        Assert.Equal(first == HeadToHeadPlayer.Guest, match.GuestVotedToPass);
        Assert.Equal(first == HeadToHeadPlayer.Host, match.HostVotedToPass);
        Assert.False(match.TryVotePass(first, epoch));
        Assert.True(match.SubmitGuess(HeadToHeadPlayer.Host, epoch, "wrong answer"));
        Assert.True(match.TryVotePass(second, epoch));
        Assert.Equal("Title 2", engine.CurrentSong!.Title);
        Assert.False(match.HostVotedToPass);
        Assert.False(match.GuestVotedToPass);
        Assert.False(match.TryVotePass(HeadToHeadPlayer.Host, epoch));
        match.SubmitGuess(HeadToHeadPlayer.Guest, match.SongEpoch, "Title 2");
        match.SubmitGuess(HeadToHeadPlayer.Guest, match.SongEpoch, "Artist 2");
        Assert.False(engine.IsRunning);
        Assert.Equal(2, results!.Count);
        Assert.True(results[0].IsCorrect);
        Assert.False(results[0].ArtistCorrect);
        Assert.Equal(1.5, match.Points(HeadToHeadPlayer.Host));
        Assert.Equal(2, match.Points(HeadToHeadPlayer.Guest));
    }

    [Fact]
    public async Task DeclinedAndStaleRequestsDoNotSpendPowers()
    {
        var config = Rules();
        config.HintCount = 1;
        config.HintPenalty = 0.25;
        config.EnabledHintTypes = [HintType.ArtistInitial];
        using var engine = new QuizEngine(config, [Song(1)], [], new FakePlayback());
        using var match = new HeadToHeadCoordinator(engine, config);
        engine.Start();
        var epoch = match.SongEpoch;
        Assert.True(match.TryRequest(HeadToHeadPlayer.Host, epoch, HeadToHeadAction.Hint, out var request));
        Assert.False(match.TryVotePass(HeadToHeadPlayer.Guest, epoch));
        Assert.Equal(HeadToHeadResolution.Stale,
            await match.ResolveAsync(Guid.NewGuid(), epoch, HeadToHeadPlayer.Guest, true, NoArtwork));
        Assert.Equal(HeadToHeadResolution.Declined,
            await match.ResolveAsync(request!.Id, epoch, HeadToHeadPlayer.Guest, false, NoArtwork));
        Assert.Equal(1, engine.HintsRemaining);
        Assert.False(engine.IsPaused);
        Assert.True(match.TryRequest(HeadToHeadPlayer.Guest, epoch, HeadToHeadAction.Hint, out request));
        Assert.Equal(HeadToHeadResolution.Approved,
            await match.ResolveAsync(request!.Id, epoch, HeadToHeadPlayer.Host, true, NoArtwork));
        Assert.Equal(0, engine.HintsRemaining);
        match.SubmitGuess(HeadToHeadPlayer.Host, epoch, "Title 1");
        match.SubmitGuess(HeadToHeadPlayer.Guest, epoch, "Artist 1");
        Assert.Equal(1.25, match.Points(HeadToHeadPlayer.Host));
        Assert.Equal(0.25, match.Points(HeadToHeadPlayer.Guest));
    }

    [Fact]
    public async Task ApprovedMulliganClearsClaimsAndCarriesAllPenalties()
    {
        var config = Rules();
        config.MulliganCount = 1;
        config.MulliganPenalty = 0.5;
        using var engine = new QuizEngine(config, [Song(1)], [Song(2)], new FakePlayback());
        using var match = new HeadToHeadCoordinator(engine, config);
        engine.Start();
        var epoch = match.SongEpoch;
        match.SubmitGuess(HeadToHeadPlayer.Host, epoch, "Title 1");
        Assert.True(match.TryRequest(HeadToHeadPlayer.Host, epoch, HeadToHeadAction.Mulligan, out var request));
        Assert.Equal(HeadToHeadResolution.Approved,
            await match.ResolveAsync(request!.Id, epoch, HeadToHeadPlayer.Guest, true, NoArtwork));
        Assert.NotEqual(epoch, match.SongEpoch);
        Assert.Equal(0, match.Points(HeadToHeadPlayer.Host));
        match.SubmitGuess(HeadToHeadPlayer.Guest, match.SongEpoch, "Title 2");
        Assert.Equal(1, match.Points(HeadToHeadPlayer.Guest));
    }

    [Fact]
    public async Task PassVotesResetOnMulliganAndGuestDisconnect()
    {
        var config = Rules();
        config.MulliganCount = 1;
        using var engine = new QuizEngine(config, [Song(1)], [Song(2)], new FakePlayback());
        using var match = new HeadToHeadCoordinator(engine, config);
        engine.Start();
        var epoch = match.SongEpoch;
        Assert.True(match.TryVotePass(HeadToHeadPlayer.Guest, epoch));
        match.CancelGuestPassVote();
        Assert.False(match.GuestVotedToPass);
        Assert.True(match.TryVotePass(HeadToHeadPlayer.Host, epoch));
        Assert.True(match.TryRequest(HeadToHeadPlayer.Guest, epoch, HeadToHeadAction.Mulligan, out var request));
        Assert.Equal(HeadToHeadResolution.Approved,
            await match.ResolveAsync(request!.Id, epoch, HeadToHeadPlayer.Host, true, NoArtwork));
        Assert.False(match.HostVotedToPass);
        Assert.False(match.GuestVotedToPass);
        Assert.False(match.TryVotePass(HeadToHeadPlayer.Guest, epoch));
    }

    [Fact]
    public async Task ASinglePassVoteDoesNotStopTheSongTimer()
    {
        var config = Rules();
        config.TimePerSong = TimeSpan.FromMilliseconds(300);
        using var engine = new QuizEngine(config, [Song(1), Song(2)], [], new FakePlayback());
        using var match = new HeadToHeadCoordinator(engine, config);
        var next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.SongChanged += (_, e) => { if (e.SongNumber == 2) next.TrySetResult(); };
        engine.Start();
        Assert.True(match.TryVotePass(HeadToHeadPlayer.Host, match.SongEpoch));
        await next.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(match.HostVotedToPass);
        Assert.False(engine.IsPaused);
    }

    private static QuizConfig Rules() => new()
    {
        QuizMode = QuizMode.GuessBoth,
        TimerMode = TimerMode.PerSong,
        TimePerSong = TimeSpan.FromMinutes(5),
        ClipPlaybackMode = ClipPlaybackMode.Loop,
        SkipOnCorrectGuess = true,
        FuzzySongTitleMatching = false,
        FuzzyArtistMatching = false,
        ClipStartMode = ClipStartMode.Fixed,
        ClipStartTime = TimeSpan.Zero
    };

    private static Song Song(int number) => new()
    {
        Title = $"Title {number}", Artist = $"Artist {number}", SourcePath = $"song{number}",
        Duration = TimeSpan.FromMinutes(2)
    };

    private sealed class FakePlayback : IPlaybackService
    {
        public event EventHandler? ClipEnded { add { } remove { } }
        public bool ShouldStopLooping { get; set; }
        public bool IsPlaying { get; private set; }
        public bool IsPaused { get; private set; }
        public float Volume { get; set; }
        public TimeSpan CurrentPosition => TimeSpan.Zero;
        public TimeSpan ClipDuration { get; private set; }
        public TimeSpan SongPosition => TimeSpan.Zero;
        public TimeSpan SongDuration => TimeSpan.FromMinutes(2);
        public void PlayClip(Song song, TimeSpan startTime, TimeSpan duration, ClipPlaybackMode mode)
        { IsPlaying = true; IsPaused = false; ClipDuration = duration; }
        public void Stop() { IsPlaying = false; IsPaused = false; }
        public void Pause() { IsPlaying = false; IsPaused = true; }
        public void Resume() { IsPlaying = true; IsPaused = false; }
        public void RestartClip() { }
        public void SeekClip(TimeSpan position) { }
        public void ExtendClip(TimeSpan newDuration) => ClipDuration = newDuration;
        public void Dispose() { }
    }
}
