using System.Reflection;
using TrackAttack.Models;
using TrackAttack.Services;

namespace TrackAttack.Tests;

public sealed class SongIdentityTests
{
    private static readonly Type IdentityType = typeof(AnswerMatcher).Assembly.GetType("TrackAttack.Services.SongIdentity", true)!;
    private static readonly MethodInfo QuizKeyMethod = IdentityType.GetMethod("QuizKey")!;
    private static readonly MethodInfo DistinctMethod = IdentityType.GetMethod("Distinct")!;

    [Theory]
    [InlineData("Don't Stop", "Artist", "Dont Stop (2011 Remastered)", "artist")]
    [InlineData("Drops of Jupiter", "Train", "Drops of Jupiter (Tell Me)", "Train")]
    [InlineData("Song", "Artist", "Song (Live (Acoustic))", "Artist (Band)")]
    [InlineData("Song", "Artist", "Song - 2011 Remaster", "Artist")]
    [InlineData("Song", "Artist", "Song - Radio Edit - Single Version", "Artist")]
    [InlineData("Song", "Artist", "Song - Single Version; Remastered", "Artist")]
    [InlineData("Song", "Artist", "Song [Remix/Edit]", "Artist")]
    [InlineData("Song", "Artist", "Song - Live", "Artist")]
    [InlineData("Song", "Artist", "Song - 1995", "Artist")]
    [InlineData("Song", "Artist", "Song [Remastered 2011]", "Artist")]
    [InlineData("Song", "Artist", "Song feat. Guest", "Artist featuring Guest")]
    [InlineData("Song", "Artist", "Song [ft. Guest]", "Artist")]
    [InlineData("Caf\u00e9", "Artist", "Cafe\u0301 (Edit)", "Artist")]
    public void EquivalentTracksShareQuizIdentity(string title, string artist, string otherTitle, string otherArtist)
        => Assert.Equal(QuizKey(Song(title, artist, @"C:\first.mp3")),
            QuizKey(Song(otherTitle, otherArtist, @"C:\second.mp3")), ignoreCase: true);

    [Fact]
    public void DistinctTracksAndMissingMetadataDoNotCollapse()
    {
        var first = Song("Single Life", "Artist", @"C:\first.mp3");
        var otherTitle = Song("Single", "Artist", @"C:\second.mp3");
        var otherArtist = Song("Single Life", "Other Artist", @"C:\third.mp3");
        var missingTitle = Song("!!!", "Artist", @"C:\fourth.mp3");
        var otherMissingTitle = Song("...", "Artist", @"C:\fifth.mp3");
        Assert.NotEqual(QuizKey(first), QuizKey(otherTitle));
        Assert.NotEqual(QuizKey(first), QuizKey(otherArtist));
        Assert.NotEqual(QuizKey(Song("Cafe", "Artist", @"C:\a.mp3")),
            QuizKey(Song("Caf\u00e9", "Artist", @"C:\b.mp3")));
        Assert.Null(QuizKey(missingTitle));
        Assert.Null(QuizKey(otherMissingTitle));
        Assert.NotEqual(QuizKey(Song("(First)", "Artist", @"C:\a.mp3")),
            QuizKey(Song("(Second)", "Artist", @"C:\b.mp3")));
        Assert.Equal(5, Distinct([first, otherTitle, otherArtist, missingTitle, otherMissingTitle]).Count);
    }

    [Fact]
    public void QuizDeduplicationAndExclusionUseTheSameIdentityAndPaths()
    {
        var original = Song("Don't Stop", "Artist", @"C:\album.mp3");
        var compilation = Song("Dont Stop (Remastered)", "artist", @"C:\compilation.mp3");
        var changedTags = Song("Changed title", "Changed artist", @"c:\ALBUM.mp3");
        var unrelated = Song("Different song", "Artist", @"C:\other.mp3");

        Assert.Equal(new[] { original, unrelated }, Distinct([original, compilation, unrelated]));
        Assert.Equal(new[] { unrelated }, Distinct([compilation, changedTags, unrelated], [original]));
    }

    private static string? QuizKey(Song song) => (string?)QuizKeyMethod.Invoke(null, [song]);

    private static List<Song> Distinct(IEnumerable<Song> songs, IEnumerable<Song>? excluded = null)
        => Assert.IsAssignableFrom<IEnumerable<Song>>(DistinctMethod.Invoke(null, [songs, excluded])).ToList();

    private static Song Song(string title, string artist, string path)
        => new() { Title = title, Artist = artist, SourcePath = path };
}
