using TrackAttack.Models;

namespace TrackAttack.Tests;

public sealed class QuizStarRatingTests
{
    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(5.99, 0, false)]
    [InlineData(6, 1, false)]
    [InlineData(13.99, 1, false)]
    [InlineData(14, 2, false)]
    [InlineData(21.99, 2, false)]
    [InlineData(22, 3, false)]
    [InlineData(29.99, 3, false)]
    [InlineData(30, 4, false)]
    [InlineData(35.99, 4, false)]
    [InlineData(36, 5, false)]
    [InlineData(40, 5, false)]
    [InlineData(40.01, 5, true)]
    public void RatingsUseScoreAgainstBasePoints(double score, int expectedStars, bool gold)
    {
        var config = new QuizConfig { SongTitlePoints = 2 };
        var rating = QuizStarRating.Calculate(score, config, 20);
        Assert.Equal(expectedStars, rating.Stars);
        Assert.Equal(gold, rating.IsGold);
    }

    [Fact]
    public void ThresholdsRespectAnswerModeAndIgnoreConfiguredBonuses()
    {
        var config = new QuizConfig
        {
            QuizMode = QuizMode.GuessBoth,
            SongTitlePoints = 2,
            ArtistPoints = 0.5,
            QuickGuessBonusEnabled = true,
            QuickGuessBonusPoints = 10,
            StarPowerEnabled = true,
            StarPowerBonusPoints = 10
        };
        Assert.Equal(5, QuizStarRating.Calculate(22.5, config, 10).Stars);
        Assert.False(QuizStarRating.Calculate(25, config, 10).IsGold);
        Assert.True(QuizStarRating.Calculate(25.5, config, 10).IsGold);
        config.QuizMode = QuizMode.GuessArtist;
        Assert.True(QuizStarRating.Calculate(5.5, config, 10).IsGold);
        config.QuizMode = QuizMode.GuessSongTitle;
        Assert.False(QuizStarRating.Calculate(19, config, 10).IsGold);
    }

    [Fact]
    public void ProgressIsRelativeToTheNextStarAndThenGold()
    {
        var config = new QuizConfig { SongTitlePoints = 1 };
        Assert.Equal(0.5, QuizStarRating.Calculate(7.5, config, 100).Progress, 8);
        Assert.Equal(0.5, QuizStarRating.Calculate(25, config, 100).Progress, 8);
        Assert.Equal(0.5, QuizStarRating.Calculate(95, config, 100).Progress, 8);
        Assert.Equal(1, QuizStarRating.Calculate(100, config, 100).Progress);
    }

    [Fact]
    public void FloatingPointSummationDoesNotAwardUnearnedGold()
    {
        var config = new QuizConfig { SongTitlePoints = 0.1 };
        var score = Enumerable.Repeat(0.1, 20).Sum();
        var rating = QuizStarRating.Calculate(score, config, 20);
        Assert.Equal(5, rating.Stars);
        Assert.False(rating.IsGold);
    }

    [Fact]
    public void MissingBasePointsDoNotCreateStarsFromBonuses()
    {
        var config = new QuizConfig { SongTitlePoints = 0, QuickGuessBonusEnabled = true, QuickGuessBonusPoints = 1 };
        Assert.Equal(default, QuizStarRating.Calculate(20, config, 20));
        Assert.Equal(default, QuizStarRating.Calculate(0, new QuizConfig(), 0));
    }
}
