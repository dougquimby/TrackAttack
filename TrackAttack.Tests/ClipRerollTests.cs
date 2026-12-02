using TrackAttack.Engine;
using TrackAttack.Models;
using TrackAttack.Services;

namespace TrackAttack.Tests;

public sealed class ClipRerollTests
{
    [Theory]
    [InlineData(0, 15)]
    [InlineData(15, 0)]
    public void RerollAllowsExactFitOnEitherSide(int initialSeconds, int expectedSeconds)
    {
        var playback = new RecordingPlayback();
        using var engine = CreateEngine(playback, songSeconds: 30, clipSeconds: 15, startSeconds: initialSeconds);
        engine.Start();
        Assert.True(engine.CanUseClipReroll);
        engine.UseClipReroll();
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), playback.ClipStartPosition);
        Assert.Equal(0, engine.ClipRerollsRemaining);
    }

    [Fact]
    public void RerollsNeverOverlapTheImmediatelyPreviousClip()
    {
        var playback = new RecordingPlayback();
        using var engine = CreateEngine(playback, songSeconds: 120, clipSeconds: 15, startSeconds: 50, rerolls: 100);
        engine.Start();
        for (var index = 0; index < 100; index++)
        {
            var oldStart = playback.ClipStartPosition;
            Assert.True(engine.CanUseClipReroll);
            engine.UseClipReroll();
            var newStart = playback.ClipStartPosition;
            Assert.True(newStart + playback.ClipDuration <= oldStart
                || newStart >= oldStart + playback.ClipDuration);
            Assert.True(newStart + playback.ClipDuration <= playback.SongDuration);
        }
        Assert.Equal(0, engine.ClipRerollsRemaining);
    }

    [Theory]
    [InlineData(29, 0)]
    [InlineData(35, 10)]
    public void UnavailableRerollDoesNotConsumePowerOrPenalty(int songSeconds, int startSeconds)
    {
        var playback = new RecordingPlayback();
        using var engine = CreateEngine(playback, songSeconds, clipSeconds: 15, startSeconds);
        IReadOnlyList<SongResult>? results = null;
        var events = 0;
        engine.QuizEnded += (_, e) => results = e.Results;
        engine.ClipRerollUsed += (_, _) => events++;
        engine.Start();
        Assert.False(engine.CanUseClipReroll);
        engine.UseClipReroll();
        Assert.Equal(1, engine.ClipRerollsRemaining);
        Assert.Equal(0, events);
        Assert.Equal(TimeSpan.FromSeconds(startSeconds), playback.ClipStartPosition);
        engine.End();
        Assert.Equal(0, Assert.Single(results!).PowerPenalty);
    }

    [Fact]
    public void ExtenderCanMakeRerollUnavailable()
    {
        var playback = new RecordingPlayback();
        using var engine = CreateEngine(playback, songSeconds: 50, clipSeconds: 15, startSeconds: 0, extenders: 1);
        engine.Start();
        Assert.True(engine.CanUseClipReroll);
        engine.UseExtender();
        Assert.False(engine.CanUseClipReroll);
        engine.UseClipReroll();
        Assert.Equal(1, engine.ClipRerollsRemaining);
    }

    [Fact]
    public void SuccessfulRerollRecordsPenaltyAndRaisesEvent()
    {
        var playback = new RecordingPlayback();
        using var engine = CreateEngine(playback, songSeconds: 30, clipSeconds: 15, startSeconds: 0);
        IReadOnlyList<SongResult>? results = null;
        var events = 0;
        engine.QuizEnded += (_, e) => results = e.Results;
        engine.ClipRerollUsed += (_, remaining) => { events++; Assert.Equal(0, remaining); };
        engine.Start();
        engine.UseClipReroll();
        engine.End();
        Assert.Equal(1, events);
        Assert.Equal(1, Assert.Single(results!).PowerPenalty);
    }

    [Fact]
    public void ExtendedClipUsesItsFullDurationAndPreservesPauseAndRetry()
    {
        var playback = new RecordingPlayback();
        using var engine = CreateEngine(playback, songSeconds: 90, clipSeconds: 15, startSeconds: 40, extenders: 1);
        engine.Start();
        engine.UseExtender();
        playback.Pause();
        var oldStart = playback.ClipStartPosition;
        engine.UseClipReroll();
        var newStart = playback.ClipStartPosition;
        Assert.True(newStart + TimeSpan.FromSeconds(30) <= oldStart
            || newStart >= oldStart + TimeSpan.FromSeconds(30));
        Assert.Equal(TimeSpan.FromSeconds(30), playback.ClipDuration);
        Assert.True(playback.IsPaused);
        engine.PassCurrentSong();
        Assert.Equal(newStart, playback.ClipStartPosition);
        Assert.Equal(TimeSpan.FromSeconds(30), playback.ClipDuration);
    }

    [Fact]
    public void UsesActualClampedPlaybackStartAndDuration()
    {
        var playback = new RecordingPlayback { ActualSongDuration = TimeSpan.FromSeconds(40) };
        using var engine = CreateEngine(playback, songSeconds: 120, clipSeconds: 15, startSeconds: 100);
        engine.Start();
        Assert.Equal(TimeSpan.FromSeconds(25), playback.ClipStartPosition);
        Assert.True(engine.CanUseClipReroll);
        engine.UseClipReroll();
        Assert.True(playback.ClipStartPosition + playback.ClipDuration <= TimeSpan.FromSeconds(25));
    }

    private static QuizEngine CreateEngine(RecordingPlayback playback, int songSeconds, int clipSeconds,
        int startSeconds, int rerolls = 1, int extenders = 0)
    {
        var config = new QuizConfig
        {
            ClipStartMode = ClipStartMode.Fixed,
            ClipStartTime = TimeSpan.FromSeconds(startSeconds),
            ClipDuration = TimeSpan.FromSeconds(clipSeconds),
            ClipRerollCount = rerolls,
            ClipRerollPenalty = 1,
            ExtenderCount = extenders
        };
        var song = new Song { Title = "Song", Artist = "Artist", SourcePath = "song.mp3",
            Duration = TimeSpan.FromSeconds(songSeconds) };
        return new QuizEngine(config, [song], [], playback);
    }

    private sealed class RecordingPlayback : IPlaybackService
    {
        public TimeSpan? ActualSongDuration { get; set; }
        public event EventHandler? ClipEnded { add { } remove { } }
        public bool ShouldStopLooping { get; set; }
        public bool IsPlaying { get; private set; }
        public bool IsPaused { get; private set; }
        public float Volume { get; set; }
        public TimeSpan CurrentPosition => TimeSpan.Zero;
        public TimeSpan ClipStartPosition { get; private set; }
        public TimeSpan ClipDuration { get; private set; }
        public TimeSpan SongPosition => ClipStartPosition;
        public TimeSpan SongDuration { get; private set; }
        public void PlayClip(Song song, TimeSpan startTime, TimeSpan duration, ClipPlaybackMode mode)
        {
            SongDuration = ActualSongDuration ?? song.Duration;
            ClipDuration = duration;
            ClipStartPosition = startTime + duration > SongDuration
                ? (SongDuration > duration ? SongDuration - duration : TimeSpan.Zero) : startTime;
            IsPlaying = true;
            IsPaused = false;
        }
        public void Stop() { IsPlaying = false; IsPaused = false; }
        public void Pause() { IsPlaying = false; IsPaused = true; }
        public void Resume() { IsPlaying = true; IsPaused = false; }
        public void RestartClip() { }
        public void SeekClip(TimeSpan position) { }
        public void ExtendClip(TimeSpan newDuration) => ClipDuration = newDuration;
        public void Dispose() { }
    }
}
