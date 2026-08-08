using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public static class ReviewIssuePrecision
{
    private const int MaximumTypoLength = 4;
    private const int MaximumReplacementLength = 6;

    private static readonly string[] ExplanatoryMarkers =
    [
        "建议", "改为", "可改", "可以", "或者", "或“", "请", "结合语境", "；", "。",
    ];

    public static bool Normalize(ReviewIssue issue)
    {
        if (issue.Type != ReviewIssueType.Typo
            || !string.Equals(issue.Source, "ai", StringComparison.OrdinalIgnoreCase)
            || issue.Excerpt.Length <= MaximumTypoLength)
            return false;

        var replacement = ReadDirectReplacement(issue.Suggestion);
        if (replacement is not null
            && TryFindLocalizedChange(issue.Excerpt, replacement, out var offset, out var excerpt, out var suggestion))
        {
            issue.Index = issue.Index < 0 ? issue.Index : issue.Index + offset;
            issue.Excerpt = excerpt;
            issue.Suggestion = suggestion;
            return true;
        }

        // A sentence-level rewrite is still useful editorial feedback, but it is not a typo.
        issue.Type = ReviewIssueType.Style;
        return true;
    }

    private static string? ReadDirectReplacement(string suggestion)
    {
        var value = suggestion.Trim();
        if (value.Length == 0 || value.Length > 80) return null;
        if (ExplanatoryMarkers.Any(marker => value.Contains(marker, StringComparison.Ordinal))) return null;

        if (value.Length >= 2 && value[0] == '“' && value[^1] == '”')
            value = value[1..^1].Trim();
        return value.Length == 0 ? null : value;
    }

    private static bool TryFindLocalizedChange(
        string original,
        string replacement,
        out int offset,
        out string excerpt,
        out string suggestion)
    {
        offset = 0;
        excerpt = string.Empty;
        suggestion = string.Empty;
        if (original.Length == 0 || string.Equals(original, replacement, StringComparison.Ordinal)) return false;

        var prefixLength = 0;
        var comparableLength = Math.Min(original.Length, replacement.Length);
        while (prefixLength < comparableLength && original[prefixLength] == replacement[prefixLength])
            prefixLength++;

        var suffixLength = 0;
        var maximumSuffix = comparableLength - prefixLength;
        while (suffixLength < maximumSuffix
               && original[original.Length - suffixLength - 1] == replacement[replacement.Length - suffixLength - 1])
            suffixLength++;

        var originalChangeLength = original.Length - prefixLength - suffixLength;
        var replacementChangeLength = replacement.Length - prefixLength - suffixLength;
        if (originalChangeLength > MaximumTypoLength
            || replacementChangeLength > MaximumReplacementLength)
            return false;

        if (originalChangeLength == 0)
        {
            if (replacementChangeLength == 0) return false;
            var inserted = replacement.Substring(prefixLength, replacementChangeLength);
            if (prefixLength > 0)
            {
                offset = prefixLength - 1;
                excerpt = original.Substring(offset, 1);
                suggestion = excerpt + inserted;
            }
            else
            {
                excerpt = original[..1];
                suggestion = inserted + excerpt;
            }
            return true;
        }

        offset = prefixLength;
        excerpt = original.Substring(prefixLength, originalChangeLength);
        suggestion = replacement.Substring(prefixLength, replacementChangeLength);
        return true;
    }
}
