using System.Text;
using System.Text.RegularExpressions;

namespace TrackAttack.Services;

/// <summary>Compares player answers against song titles and artists.</summary>
public static class AnswerMatcher
{
    private static readonly Regex PunctuationRegex = new(@"[^\w\s]", RegexOptions.Compiled);
    private static readonly Regex LoosePunctuationRegex = new(@"[^\p{L}\p{N}\s]", RegexOptions.Compiled);
    private static readonly Regex CombiningMarksRegex = new(@"\p{M}", RegexOptions.Compiled);
    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex WhitespaceParenRegex = new(@"\s+\([^()]*\)", RegexOptions.Compiled);
    private static readonly Regex TitleParenRegex = new(@"\([^()]*\)", RegexOptions.Compiled);
    private static readonly Regex OptionalTitleVersionRegex =
        new(@"\(\s*(?:(?:feat(?:uring)?|ft)\.?(?:\s+[^()]*)?|(?:\d{4}\s+)?remaster(?:ed)?(?:\s+\d{4})?|single(?:\s+version)?|remix|new(?:\s+version)?)\s*\)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex AttachedLeadingNApostropheRegex =
        new(@"(?<=\p{L})['\u2018\u2019](?=n(?:['\u2018\u2019]|(?![\p{L}\p{N}])))", RegexOptions.Compiled);
    private static readonly Regex AttachedTrailingNApostropheRegex =
        new(@"(?<![\p{L}\p{N}])n['\u2018\u2019](?=\p{L})", RegexOptions.Compiled);
    private static readonly string[] LeadingArticles = ["the ", "a ", "an "];
    private static readonly HashSet<string> FuzzyStopWords =
        new(["the", "a", "an", "and", "or", "of", "in", "at", "to", "for", "with", "feat", "ft", "vs"]);

    // Overloads without options use the default (strict) behavior so existing
    // call sites keep compiling; QuizEngine passes its configured options.
    /// <summary>Compares two answers using the default matching options.</summary>
    /// <param name="input">The player's answer.</param>
    /// <param name="target">The expected answer.</param>
    /// <returns>Whether the normalized values match.</returns>
    public static bool IsMatch(string input, string target) =>
        IsMatch(input, target, GuessMatchingOptions.Default);

    /// <summary>Compares two answers using the specified matching options.</summary>
    /// <param name="input">The player's answer.</param>
    /// <param name="target">The expected answer.</param>
    /// <param name="options">The normalization options.</param>
    /// <returns>Whether the normalized values match.</returns>
    public static bool IsMatch(string input, string target, GuessMatchingOptions options)
        => IsMatch(input, target, options, options.IgnorePunctuation);

    private static bool IsMatch(string input, string target, GuessMatchingOptions options, bool ignoreArtistParentheticals)
    {
        if (IsMatch(input, target, options, false, false, ignoreArtistParentheticals))
            return true;
        var hasAmpersand = input.Contains('&') || target.Contains('&');
        var hasApostrophe = HasApostrophe(input) || HasApostrophe(target);
        return (hasAmpersand && IsMatch(input, target, options, true, false, ignoreArtistParentheticals))
            || (hasApostrophe && IsMatch(input, target, options, false, true, ignoreArtistParentheticals))
            || (hasAmpersand && hasApostrophe && IsMatch(input, target, options, true, true, ignoreArtistParentheticals));
    }

    private static bool IsMatch(string input, string target, GuessMatchingOptions options, bool expandAmpersand, bool separateElidedN, bool ignoreArtistParentheticals)
        => Normalize(input, options, options.IgnorePunctuation, expandAmpersand, separateElidedN, ignoreArtistParentheticals)
            == Normalize(target, options, options.IgnorePunctuation, expandAmpersand, separateElidedN, ignoreArtistParentheticals);

    /// <summary>Compares a title guess, optionally accepting a matching significant word.</summary>
    /// <param name="input">The player's title guess.</param>
    /// <param name="target">The expected title.</param>
    /// <param name="fuzzy">Whether significant-word matching is enabled.</param>
    /// <param name="options">The normalization options.</param>
    /// <returns>Whether the title guess matches.</returns>
    public static bool IsSongTitleMatch(string input, string target, bool fuzzy, GuessMatchingOptions options)
    {
        if (IsMatch(input, target, options, false))
            return true;

        var titleInput = NormalizeTitleAnnotations(input, options);
        var titleTarget = NormalizeTitleAnnotations(target, options);
        if (IsMatch(titleInput, titleTarget, options, false))
            return true;
        if (!fuzzy)
            return false;

        return HasMatchingSignificantWord(titleInput, titleTarget, options, false);
    }

    private static string NormalizeTitleAnnotations(string title, GuessMatchingOptions options)
    {
        var stripped = OptionalTitleVersionRegex.Replace(title, "");
        if (options.IgnoreTitleParentheticals)
            stripped = RemoveParentheticals(stripped);
        return stripped.Any(char.IsLetterOrDigit) ? stripped : title;
    }

    internal static string RemoveParentheticals(string value)
    {
        var stripped = value;
        string previous;
        do
        {
            previous = stripped;
            stripped = TitleParenRegex.Replace(stripped, "");
        } while (stripped != previous);
        return stripped;
    }

    /// <summary>Checks whether a rejected answer is one spelling edit away from the expected answer.</summary>
    /// <param name="input">The player's answer.</param>
    /// <param name="target">The expected answer.</param>
    /// <param name="options">The configured normalization options.</param>
    /// <param name="isTitle">Whether optional title-version labels should be ignored.</param>
    /// <returns>Whether the answer is a near miss.</returns>
    public static bool IsNearMiss(string input, string target, GuessMatchingOptions options, bool isTitle)
    {
        if (isTitle)
        {
            input = NormalizeTitleAnnotations(input, options);
            target = NormalizeTitleAnnotations(target, options);
        }
        var left = Normalize(input, options, options.IgnorePunctuation, true, true, !isTitle && options.IgnorePunctuation);
        var right = Normalize(target, options, options.IgnorePunctuation, true, true, !isTitle && options.IgnorePunctuation);
        if (right.Length < 4 || left.Length < 3 || Math.Abs(left.Length - right.Length) > 1 || left == right)
            return false;

        var index = 0;
        while (index < left.Length && index < right.Length && left[index] == right[index])
            index++;
        if (left.Length == right.Length && index + 1 < left.Length
            && left[index] == right[index + 1] && left[index + 1] == right[index])
            return left.AsSpan(index + 2).SequenceEqual(right.AsSpan(index + 2));
        if (left.Length == right.Length)
            return left.AsSpan(index + 1).SequenceEqual(right.AsSpan(index + 1));
        return left.Length > right.Length
            ? left.AsSpan(index + 1).SequenceEqual(right.AsSpan(index))
            : left.AsSpan(index).SequenceEqual(right.AsSpan(index + 1));
    }

    // Exact match first; if fuzzy=true, also accept any significant word from input appearing in target
    /// <summary>Compares an artist guess using the default matching options.</summary>
    /// <param name="input">The player's artist guess.</param>
    /// <param name="target">The expected artist.</param>
    /// <param name="fuzzy">Whether significant-word matching is enabled.</param>
    /// <returns>Whether the artist guess matches.</returns>
    public static bool IsArtistMatch(string input, string target, bool fuzzy) =>
        IsArtistMatch(input, target, fuzzy, GuessMatchingOptions.Default);

    /// <summary>Compares an artist guess with the specified matching options.</summary>
    /// <param name="input">The player's artist guess.</param>
    /// <param name="target">The expected artist.</param>
    /// <param name="fuzzy">Whether significant-word matching is enabled.</param>
    /// <param name="options">The normalization options.</param>
    /// <returns>Whether the artist guess matches.</returns>
    public static bool IsArtistMatch(string input, string target, bool fuzzy, GuessMatchingOptions options)
    {
        if (IsMatch(input, target, options)) return true;
        if (!fuzzy) return false;

        return HasMatchingSignificantWord(input, target, options);
    }

    private static bool HasMatchingSignificantWord(string input, string target, GuessMatchingOptions options, bool? ignoreArtistParentheticals = null)
    {
        var ignoreParentheticals = ignoreArtistParentheticals ?? options.IgnorePunctuation;
        if (HasMatchingSignificantWord(input, target, options, false, false, ignoreParentheticals))
            return true;
        var hasAmpersand = input.Contains('&') || target.Contains('&');
        var hasApostrophe = HasApostrophe(input) || HasApostrophe(target);
        return (hasAmpersand && HasMatchingSignificantWord(input, target, options, true, false, ignoreParentheticals))
            || (hasApostrophe && HasMatchingSignificantWord(input, target, options, false, true, ignoreParentheticals))
            || (hasAmpersand && hasApostrophe && HasMatchingSignificantWord(input, target, options, true, true, ignoreParentheticals));
    }

    private static bool HasApostrophe(string value)
        => value.Contains('\'') || value.Contains('\u2018') || value.Contains('\u2019')
            || value.Contains('\u02BC') || value.Contains('\uFF07');

    private static bool HasMatchingSignificantWord(
        string input, string target, GuessMatchingOptions options, bool expandAmpersand, bool separateElidedN, bool ignoreArtistParentheticals)
    {
        var normalizedInput = Normalize(input, options, ignoreWhitespace: false, expandAmpersand, separateElidedN, ignoreArtistParentheticals);
        var normalizedTarget = Normalize(target, options, ignoreWhitespace: false, expandAmpersand, separateElidedN, ignoreArtistParentheticals);
        var inputWords = normalizedInput.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(word => word.Length >= 2 && !FuzzyStopWords.Contains(word));
        if (!inputWords.Any())
            return false;
        var targetWords = normalizedTarget.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        return inputWords.Any(targetWords.Contains);
    }

    private static string Normalize(
        string value, GuessMatchingOptions options, bool ignoreWhitespace, bool expandAmpersand, bool separateElidedN, bool ignoreArtistParentheticals)
    {
        var s = CombiningMarksRegex.Replace(
            value.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD)
                .Replace('\u02BC', '\'').Replace('\uFF07', '\''),
            "");

        if (ignoreArtistParentheticals)
        {
            // Preserve the existing punctuation-based handling of artist annotations.
            var noParens = s;
            while (true)
            {
                var stripped = WhitespaceParenRegex.Replace(noParens, " ");
                if (stripped.Length == noParens.Length) break;
                noParens = stripped;
            }
            // If the whole value was a paren group, keep the original text.
            s = noParens.Trim().Length > 0 ? noParens : s;
        }

        if (expandAmpersand)
            s = s.Replace("&", " and ", StringComparison.Ordinal);
        if (separateElidedN)
        {
            // Separate elided 'n' from adjacent words without splitting contractions like "don't".
            s = AttachedLeadingNApostropheRegex.Replace(s, " ");
            s = AttachedTrailingNApostropheRegex.Replace(s, "n ");
        }

        // Loose mode keeps Unicode letters and digits (so "U.R." and "UR" both
        // become "ur"); strict mode keeps only [a-z0-9_] plus whitespace.
        s = options.IgnorePunctuation ? LoosePunctuationRegex.Replace(s, "") : PunctuationRegex.Replace(s, "");
        s = WhitespaceRegex.Replace(s, " ").Trim();

        // Article stripping must run while whitespace is still present.
        foreach (var article in LeadingArticles)
        {
            if (s.StartsWith(article, StringComparison.Ordinal))
            {
                s = s[article.Length..];
                break;
            }
        }

        if (ignoreWhitespace)
        {
            s = WhitespaceRegex.Replace(s, "");
        }

        return s;
    }
}
