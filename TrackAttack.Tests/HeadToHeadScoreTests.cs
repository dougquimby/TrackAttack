using TrackAttack.Models;
using TrackAttack.Multiplayer;
using TrackAttack.Services;

namespace TrackAttack.Tests;

public sealed class HeadToHeadScoreTests
{
    [Fact]
    public void FirstPlayerWinsEachAnswerAndBothPayTheCappedPenalty()
    {
        var score = new HeadToHeadScore(new QuizConfig
        {
            QuizMode = QuizMode.GuessBoth, SongTitlePoints = 1.5, ArtistPoints = 0.5, MaxPowerPenaltyPerSong = 1
        });
        Assert.True(score.TryAward(1, HeadToHeadAnswer.Title, HeadToHeadPlayer.Host));
        Assert.False(score.TryAward(1, HeadToHeadAnswer.Title, HeadToHeadPlayer.Guest));
        Assert.True(score.TryAward(1, HeadToHeadAnswer.Artist, HeadToHeadPlayer.Guest));
        score.AddPenalty(1, 0.25);
        Assert.Equal(1.25, score.Points(HeadToHeadPlayer.Host));
        Assert.Equal(0.25, score.Points(HeadToHeadPlayer.Guest));
        var result = score.CreateResult(completed: true);
        Assert.Equal(1.25, result.HostPoints);
        Assert.Equal(0.25, result.GuestPoints);
        Assert.Equal(new HeadToHeadSlot(1, HeadToHeadPlayer.Host, HeadToHeadPlayer.Guest, 0.25), Assert.Single(result.Slots));
        score.AddPenalty(1, 3);
        Assert.Equal(0.5, score.Points(HeadToHeadPlayer.Host));
        Assert.Equal(0, score.Points(HeadToHeadPlayer.Guest));
        Assert.Equal(0.25, Assert.Single(result.Slots).Penalty);
    }

    [Fact]
    public void ReplacingASongRemovesItsClaimsButCarriesItsPenalty()
    {
        var score = new HeadToHeadScore(new QuizConfig
        {
            QuizMode = QuizMode.GuessSongTitle, SongTitlePoints = 2, MaxPowerPenaltyPerSong = 1
        });
        score.TryAward(1, HeadToHeadAnswer.Title, HeadToHeadPlayer.Host);
        score.AddPenalty(1, 0.5);
        score.ReplaceSong(1);
        Assert.Equal(0, score.Points(HeadToHeadPlayer.Host));
        Assert.True(score.TryAward(1, HeadToHeadAnswer.Title, HeadToHeadPlayer.Guest));
        Assert.Equal(1.5, score.Points(HeadToHeadPlayer.Guest));
    }

    [Fact]
    public void ConsentRequiresOtherPlayerAndRejectsStaleResponses()
    {
        var consent = new HeadToHeadConsent();
        var request = consent.Request(1, HeadToHeadPlayer.Host, HeadToHeadAction.Hint);
        Assert.False(consent.TryResolve(request.Id, 1, HeadToHeadPlayer.Host, out _));
        Assert.False(consent.TryResolve(request.Id, 2, HeadToHeadPlayer.Guest, out _));
        Assert.Throws<InvalidOperationException>(() => consent.Request(1, HeadToHeadPlayer.Guest, HeadToHeadAction.Hint));
        Assert.True(consent.TryResolve(request.Id, 1, HeadToHeadPlayer.Guest, out var resolved));
        Assert.Equal(request, resolved);
        Assert.False(consent.TryResolve(request.Id, 1, HeadToHeadPlayer.Guest, out _));
        consent.Request(2, HeadToHeadPlayer.Guest, HeadToHeadAction.Hint);
        consent.Cancel();
        Assert.Null(consent.Pending);
    }
}
