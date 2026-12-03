using TrackAttack.Engine;
using TrackAttack.Models;
using TrackAttack.Multiplayer;
using TrackAttack.Services;

namespace TrackAttack.Tests;

public sealed class CooperativeGuessTests
{
    [Fact]
    public void HostAndGuestShareScoreEvenWhenGuestInputPredatesHostAnswer()
    {
        var config = new QuizConfig
        {
            QuizMode = QuizMode.GuessBoth,
            TimerMode = TimerMode.TotalQuiz,
            TotalTime = TimeSpan.FromMinutes(10),
            ClipStartMode = ClipStartMode.Fixed,
            ClipStartTime = TimeSpan.Zero,
            ClipDuration = TimeSpan.FromSeconds(10),
            SkipOnCorrectGuess = true
        };
        var songs = new[]
        {
            new Song { Title = "Blue Moon", Artist = "The Visitors", SourcePath = "first", Duration = TimeSpan.FromMinutes(2) },
            new Song { Title = "Another Day", Artist = "Second Artist", SourcePath = "second", Duration = TimeSpan.FromMinutes(2) }
        };
        using var engine = new QuizEngine(config, songs, [], new FakePlayback());
        var guard = new CooperativeGuessGuard();
        engine.SongChanged += (_, _) => guard.NextSong();
        engine.SongCorrect += (_, _) => guard.AnswerAccepted();
        engine.ArtistBonusGuessed += (_, _) => guard.AnswerAccepted();
        engine.Start();
        long firstEpoch = guard.SongEpoch;
        engine.SubmitGuess("Blue Moon");
        Assert.Equal(1.5, engine.TotalPoints);
        Assert.False(guard.Submit(engine, new GuestGuess(firstEpoch, 2, 1, "The Visitors")));
        Assert.True(guard.Submit(engine, new GuestGuess(firstEpoch, 0, 2, "The Visitors")));
        Assert.Equal(2, engine.TotalPoints);
        Assert.True(guard.SongEpoch > firstEpoch);
        Assert.False(guard.Submit(engine, new GuestGuess(firstEpoch, 1, 3, "Another Day")));
        Assert.Equal(2, engine.TotalPoints);
    }

    private sealed class FakePlayback : IPlaybackService
    {
        public event EventHandler? ClipEnded { add { } remove { } }
        public bool ShouldStopLooping { get; set; }
        public bool IsPlaying => true;
        public bool IsPaused => false;
        public float Volume { get; set; }
        public TimeSpan CurrentPosition => TimeSpan.Zero;
        public TimeSpan ClipDuration => TimeSpan.FromSeconds(10);
        public TimeSpan SongPosition => TimeSpan.Zero;
        public TimeSpan SongDuration => TimeSpan.FromMinutes(2);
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
