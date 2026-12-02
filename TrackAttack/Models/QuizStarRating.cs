namespace TrackAttack.Models;

/// <summary>Represents earned stars and progress toward the next rating.</summary>
/// <param name="Stars">The number of regular stars earned, from zero to five.</param>
/// <param name="IsGold">Whether the player earned gold stars.</param>
/// <param name="Progress">Progress from zero to one toward the next star or gold.</param>
public readonly record struct QuizStarRating(int Stars, bool IsGold, double Progress)
{
    private static readonly double[] Thresholds = [0.15, 0.35, 0.55, 0.75, 0.90];

    /// <summary>Calculates a rating using answer points before bonuses and penalties as the baseline.</summary>
    /// <param name="score">The points earned after bonuses and penalties.</param>
    /// <param name="config">The quiz's answer mode and point values.</param>
    /// <param name="songCount">The number of quiz slots.</param>
    /// <returns>The earned stars and progress toward the next rating.</returns>
    public static QuizStarRating Calculate(double score, QuizConfig config, int songCount)
    {
        var pointsPerSong = config.QuizMode switch
        {
            QuizMode.GuessArtist => config.ArtistPoints ?? 1.0,
            QuizMode.GuessBoth => (config.SongTitlePoints ?? 1.5) + (config.ArtistPoints ?? 0.5),
            _ => config.SongTitlePoints ?? 1.0
        };
        var baseline = pointsPerSong * songCount;
        if (baseline <= 0 || !double.IsFinite(baseline) || !double.IsFinite(score))
            return default;

        var fraction = Math.Round(Math.Max(0, score / baseline), 12);
        if (fraction > 1)
            return new QuizStarRating(5, true, 1);
        var stars = Thresholds.Count(threshold => fraction >= threshold);
        var previous = stars == 0 ? 0 : Thresholds[stars - 1];
        var next = stars == 5 ? 1 : Thresholds[stars];
        return new QuizStarRating(stars, false, Math.Clamp((fraction - previous) / (next - previous), 0, 1));
    }
}
