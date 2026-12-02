using TrackAttack.Models;
using TrackAttack.Services;

namespace TrackAttack.Tests;

public sealed class AnswerMatcherTests
{
    [Theory]
    [InlineData("Don't Look Back in Anger", "Don't Look Back in Anger (Remastered)")]
    [InlineData("Song", "Song (2011 Remastered)")]
    [InlineData("Song", "Song (Remastered 2011)")]
    [InlineData("I Remember Everything", "I Remember Everything (feat. Kacey Musgraves)")]
    [InlineData("Song", "Song (featuring Someone)")]
    [InlineData("Song", "Song (ft. Someone)")]
    [InlineData("Song", "Song (Single Version)")]
    [InlineData("Song", "Song (Single)")]
    [InlineData("Song", "Song (Remix)")]
    [InlineData("Song", "Song (New Version)")]
    [InlineData("Song", "Song (New)")]
    [InlineData("Song", "Song(feat. Someone)")]
    public void KnownAnnotationsAreOptionalWithoutFuzzyMatching(string guess, string target)
    {
        foreach (var punctuation in new[] { false, true })
        foreach (var parentheticals in new[] { false, true })
        {
            var options = new GuessMatchingOptions { IgnorePunctuation = punctuation, IgnoreTitleParentheticals = parentheticals };
            Assert.True(AnswerMatcher.IsSongTitleMatch(guess, target, false, options));
            Assert.True(AnswerMatcher.IsSongTitleMatch(target, target, false, options));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SubtitleOptionIsIndependentOfPunctuation(bool punctuation)
    {
        var options = new GuessMatchingOptions { IgnorePunctuation = punctuation, IgnoreTitleParentheticals = false };
        Assert.False(AnswerMatcher.IsSongTitleMatch("Drops of Jupiter", "Drops of Jupiter (Tell Me)", false, options));
        Assert.True(AnswerMatcher.IsSongTitleMatch("Drops of Jupiter (Tell Me)", "Drops of Jupiter (Tell Me)", false, options));
        options.IgnoreTitleParentheticals = true;
        Assert.True(AnswerMatcher.IsSongTitleMatch("Drops of Jupiter", "Drops of Jupiter (Tell Me)", false, options));
        Assert.True(AnswerMatcher.IsSongTitleMatch("Austin", "Austin (Boots Stop Workin')", false, options));
        Assert.True(AnswerMatcher.IsSongTitleMatch("Song", "Song(Live (Acoustic))", false, options));
        Assert.True(AnswerMatcher.IsSongTitleMatch("Ordinary", "(O)rdinary", false, options));
        Assert.True(AnswerMatcher.IsSongTitleMatch("rdinary", "(O)rdinary", false, options));
        Assert.True(AnswerMatcher.IsSongTitleMatch("foobar", "foo(Live (Acoustic))bar", false, options));
        Assert.False(AnswerMatcher.IsSongTitleMatch("anything", "(Song)", false, options));
        Assert.False(AnswerMatcher.IsSongTitleMatch("", "(Song)", false, options));
        Assert.True(AnswerMatcher.IsSongTitleMatch("Song", "(Song)", false, options));
        Assert.False(AnswerMatcher.IsSongTitleMatch("Song", "(Remastered) (Song)", false, options));
        Assert.False(AnswerMatcher.IsSongTitleMatch("Acoustic", "foo(Live (Acoustic))bar", true, options));
    }

    [Fact]
    public void VersionWordsDoNotMatchFuzzyTitlesAndOrdinarySubtitlesAreRetainedWhenDisabled()
    {
        var options = new GuessMatchingOptions { IgnorePunctuation = true, IgnoreTitleParentheticals = false };
        Assert.False(AnswerMatcher.IsSongTitleMatch("Kacey", "I Remember Everything (feat. Kacey Musgraves)", true, options));
        Assert.False(AnswerMatcher.IsSongTitleMatch("Song", "Song (Single Life)", false, options));
        Assert.True(AnswerMatcher.IsSongTitleMatch("Tell Me", "Drops of Jupiter (Tell Me)", true, options));
        options.IgnoreTitleParentheticals = true;
        Assert.False(AnswerMatcher.IsSongTitleMatch("Tell Me", "Drops of Jupiter (Tell Me)", true, options));
    }

    [Fact]
    public void NearMissUsesTheSameTitleAnnotationRules()
    {
        var options = new GuessMatchingOptions { IgnorePunctuation = true, IgnoreTitleParentheticals = false };
        Assert.True(AnswerMatcher.IsNearMiss("Snog", "Song (Remastered)", options, true));
        Assert.False(AnswerMatcher.IsNearMiss("Snog", "Song (Subtitle)", options, true));
        options.IgnoreTitleParentheticals = true;
        Assert.True(AnswerMatcher.IsNearMiss("Snog", "Song (Subtitle)", options, true));
    }

    [Fact]
    public void ParentheticalTitleOptionDoesNotChangeArtistMatching()
    {
        var options = new GuessMatchingOptions { IgnorePunctuation = false, IgnoreTitleParentheticals = true };
        Assert.False(AnswerMatcher.IsArtistMatch("Artist", "Artist (Band)", false, options));
        options.IgnorePunctuation = true;
        Assert.True(AnswerMatcher.IsArtistMatch("Artist", "Artist (Band)", false, options));
    }

    [Fact]
    public void DefaultQuizOptionsIgnoreTitleParentheticals()
    {
        Assert.True(GuessMatchingOptions.FromConfig(new QuizConfig()).IgnoreTitleParentheticals);
    }
}
