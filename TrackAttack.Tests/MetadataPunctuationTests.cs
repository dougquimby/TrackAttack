using TrackAttack.Models;

namespace TrackAttack.Tests;

public sealed class MetadataPunctuationTests
{
    [Theory]
    [InlineData("Don't Stop", "Artist", true)]
    [InlineData("Title", "Björk – Guest", true)]
    [InlineData("Rock + Roll", "Artist", true)]
    [InlineData("Title", "O\u02BCBrien", true)]
    [InlineData("Title 𝄞", "Artist", true)]
    [InlineData("Beyoncé", "Cafe\u0301", false)]
    [InlineData("", "", false)]
    public void FindsPunctuationAndSymbolsInTitleOrArtist(string title, string artist, bool expected)
    {
        var entry = new MetadataEditEntry { Title = title, Artist = artist };
        Assert.Equal(expected, entry.HasTitleOrArtistPunctuation);
    }

    [Fact]
    public void UnreadableRowsCannotBeInspected()
    {
        var entry = new MetadataEditEntry { IsEditable = false, Title = "Missing!" };
        Assert.False(entry.HasTitleOrArtistPunctuation);
    }
}
