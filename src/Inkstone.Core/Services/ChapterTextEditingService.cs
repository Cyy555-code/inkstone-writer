namespace Inkstone.Core.Services;

public static class ChapterTextEditingService
{
    public const int MaximumMatches = 20000;

    public static IReadOnlyList<int> FindAll(string text, string query, bool caseSensitive = false)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(query)) return [];
        var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var matches = new List<int>();
        var offset = 0;
        while (offset <= text.Length - query.Length && matches.Count < MaximumMatches)
        {
            var index = text.IndexOf(query, offset, comparison);
            if (index < 0) break;
            matches.Add(index);
            offset = index + Math.Max(1, query.Length);
        }
        return matches;
    }

    public static ChapterReplaceResult ReplaceAll(
        string text,
        string query,
        string replacement,
        bool caseSensitive = false)
    {
        var matches = FindAll(text, query, caseSensitive);
        if (matches.Count == 0) return new ChapterReplaceResult(text, 0);
        var result = text;
        for (var index = matches.Count - 1; index >= 0; index--)
            result = result.Remove(matches[index], query.Length).Insert(matches[index], replacement ?? string.Empty);
        return new ChapterReplaceResult(result, matches.Count);
    }
}

public sealed record ChapterReplaceResult(string Text, int ReplacementCount);
