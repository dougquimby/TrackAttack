using System.Text;
using System.Text.RegularExpressions;
using TrackAttack.Models;

namespace TrackAttack.Services;

internal static class SongIdentity
{
    private const string VersionLabel =
        @"(?:(?:\d{4}\s+)?(?:remaster(?:ed)?(?:\s+version)?|single(?:\s+version)?|(?:radio\s+)?edit(?:\s+version)?|remix|new(?:\s+version)?|live(?:\s+version)?)(?:\s+\d{4})?|\d{4})";
    private static readonly Regex MetadataSuffix = new(
        $@"\s*[-\u2013\u2014;/]\s*{VersionLabel}\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex BracketedMetadata = new(
        $@"\[\s*(?:(?:feat(?:uring)?|ft)\.?\s+[^\[\]]+|{VersionLabel}(?:\s*[;/,]\s*{VersionLabel})*)\s*\]",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex FeaturedArtist = new(
        @"\s+(?:feat(?:uring)?|ft)\.?\s+.+$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex NonAlphanumeric = new(@"[^\p{L}\p{N}\p{M}]+", RegexOptions.Compiled);

    public static string? Key(Song song)
        => string.IsNullOrWhiteSpace(song.Title) || string.IsNullOrWhiteSpace(song.Artist)
            ? null
            : $"{song.Title.Trim()}\0{song.Artist.Trim()}";

    public static string? QuizKey(Song song)
    {
        var title = Normalize(song.Title, isTitle: true);
        var artist = Normalize(song.Artist, isTitle: false);
        return title.Length == 0 || artist.Length == 0 ? null : $"{title}\0{artist}";
    }

    private static string Normalize(string value, bool isTitle)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var stripped = AnswerMatcher.RemoveParentheticals(value);
        stripped = BracketedMetadata.Replace(stripped, "");
        stripped = FeaturedArtist.Replace(stripped, "");
        if (isTitle)
        {
            string previous;
            do
            {
                previous = stripped;
                stripped = MetadataSuffix.Replace(stripped, "");
            } while (stripped != previous);
        }

        var normalized = NonAlphanumeric.Replace(stripped.Normalize(NormalizationForm.FormC), "");
        if (!normalized.Any(char.IsLetterOrDigit))
            normalized = NonAlphanumeric.Replace(value.Normalize(NormalizationForm.FormC), "");
        return normalized.Any(char.IsLetterOrDigit) ? normalized : string.Empty;
    }

    public static IEnumerable<Song> Distinct(IEnumerable<Song> songs, IEnumerable<Song>? excluded = null)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var song in excluded ?? [])
        {
            if (!string.IsNullOrWhiteSpace(song.SourcePath))
                paths.Add(song.SourcePath);
            if (QuizKey(song) is { } key)
                identities.Add(key);
        }

        foreach (var song in songs)
        {
            var key = QuizKey(song);
            if ((!string.IsNullOrWhiteSpace(song.SourcePath) && paths.Contains(song.SourcePath))
                || (key is not null && identities.Contains(key)))
                continue;

            if (!string.IsNullOrWhiteSpace(song.SourcePath))
                paths.Add(song.SourcePath);
            if (key is not null)
                identities.Add(key);
            yield return song;
        }
    }
}
