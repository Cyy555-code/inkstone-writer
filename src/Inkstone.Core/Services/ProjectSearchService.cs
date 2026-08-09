using System.Text;
using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public enum ProjectSearchField
{
    ChapterTitle,
    ChapterContent,
    ChapterNote,
}

public sealed record ProjectSearchMatch(
    string ChapterId,
    ProjectSearchField Field,
    string Location,
    string Excerpt,
    int Index,
    int Length);

public sealed record ProjectReplaceResult(int ReplacementCount, IReadOnlyCollection<string> AffectedChapterIds);

public static class ProjectSearchService
{
    public static IReadOnlyList<ProjectSearchMatch> Search(
        ProjectDocument project,
        string query,
        bool caseSensitive = false,
        int maximumResults = 500)
    {
        if (string.IsNullOrEmpty(query) || maximumResults <= 0) return [];
        var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var results = new List<ProjectSearchMatch>();

        for (var chapterIndex = 0; chapterIndex < project.Chapters.Count && results.Count < maximumResults; chapterIndex++)
        {
            var chapter = project.Chapters[chapterIndex];
            AddMatches(chapter.Title, chapter, chapterIndex, ProjectSearchField.ChapterTitle, "标题", query, comparison, maximumResults, results);
            AddMatches(chapter.Content, chapter, chapterIndex, ProjectSearchField.ChapterContent, "正文", query, comparison, maximumResults, results);
            AddMatches(chapter.Note, chapter, chapterIndex, ProjectSearchField.ChapterNote, "章节意图", query, comparison, maximumResults, results);
        }

        return results;
    }

    public static ProjectReplaceResult ReplaceAll(
        ProjectDocument project,
        string query,
        string replacement,
        bool caseSensitive = false)
    {
        if (string.IsNullOrEmpty(query)) return new ProjectReplaceResult(0, []);
        var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var affected = new HashSet<string>(StringComparer.Ordinal);
        var total = 0;

        foreach (var chapter in project.Chapters)
        {
            var titleResult = Replace(chapter.Title, query, replacement, comparison);
            var contentResult = Replace(chapter.Content, query, replacement, comparison);
            var noteResult = Replace(chapter.Note, query, replacement, comparison);
            chapter.Title = titleResult.Text;
            chapter.Content = contentResult.Text;
            chapter.Note = noteResult.Text;
            var chapterCount = titleResult.Count + contentResult.Count + noteResult.Count;
            if (chapterCount == 0) continue;

            total += chapterCount;
            affected.Add(chapter.Id);
            project.ReviewByChapter.Remove(chapter.Id);
        }

        return new ProjectReplaceResult(total, affected);
    }

    private static void AddMatches(
        string text,
        Chapter chapter,
        int chapterIndex,
        ProjectSearchField field,
        string fieldLabel,
        string query,
        StringComparison comparison,
        int maximumResults,
        List<ProjectSearchMatch> results)
    {
        var searchIndex = 0;
        while (searchIndex <= text.Length - query.Length && results.Count < maximumResults)
        {
            var index = text.IndexOf(query, searchIndex, comparison);
            if (index < 0) break;
            results.Add(new ProjectSearchMatch(
                chapter.Id,
                field,
                $"第{chapterIndex + 1}章 · {chapter.Title} · {fieldLabel}",
                CreateExcerpt(text, index, query.Length),
                index,
                query.Length));
            searchIndex = index + Math.Max(1, query.Length);
        }
    }

    private static string CreateExcerpt(string text, int index, int length)
    {
        const int context = 28;
        var start = Math.Max(0, index - context);
        var end = Math.Min(text.Length, index + length + context);
        var excerpt = text[start..end]
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Trim();
        return (start > 0 ? "…" : string.Empty) + excerpt + (end < text.Length ? "…" : string.Empty);
    }

    private static (string Text, int Count) Replace(
        string text,
        string query,
        string replacement,
        StringComparison comparison)
    {
        var first = text.IndexOf(query, comparison);
        if (first < 0) return (text, 0);

        var builder = new StringBuilder(text.Length);
        var sourceIndex = 0;
        var count = 0;
        while (first >= 0)
        {
            builder.Append(text, sourceIndex, first - sourceIndex);
            builder.Append(replacement);
            sourceIndex = first + query.Length;
            count++;
            first = text.IndexOf(query, sourceIndex, comparison);
        }
        builder.Append(text, sourceIndex, text.Length - sourceIndex);
        return (builder.ToString(), count);
    }
}
