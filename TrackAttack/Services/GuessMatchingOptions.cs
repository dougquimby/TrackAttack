using TrackAttack.Models;

namespace TrackAttack.Services;

/// <summary>
/// Controls how strict guess matching is. Each property relaxes a different
/// aspect of matching, so new strictness settings can be added over time
/// without changing the AnswerMatcher call sites again. Guess matching is
/// accent-insensitive, so letters such as "ñ" and "ÿ" match "n" and "y".
/// Apostrophes are ignored, and "&amp;" matches "and" in either mode.
/// Song-title matching always ignores known version and featured-artist labels.
/// </summary>
public class GuessMatchingOptions
{
    /// <summary>
    /// When true, non-letter/non-digit characters (including spaces) are
    /// ignored in both the guess and the answer, so "U R", "U.R.", "UR"
    /// and "u r" all match "U R". Whitespace-preceded artist annotations
    /// are also ignored.
    /// </summary>
    public bool IgnorePunctuation { get; set; }

    /// <summary>Gets or sets whether parenthetical song-title text is optional.</summary>
    public bool IgnoreTitleParentheticals { get; set; } = true;

    /// <summary>Gets the shared default matching options.</summary>
    public static GuessMatchingOptions Default { get; } = new();

    /// <summary>
    /// Builds the effective matching options for a quiz run from its config.
    /// </summary>
    /// <param name="config">The quiz configuration.</param>
    /// <returns>The matching options for the quiz.</returns>
    public static GuessMatchingOptions FromConfig(QuizConfig config) => new()
    {
        IgnorePunctuation = config.IgnorePunctuation,
        IgnoreTitleParentheticals = config.IgnoreTitleParentheticals
    };
}
