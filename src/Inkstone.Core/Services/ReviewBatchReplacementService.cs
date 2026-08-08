using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public static class ReviewBatchReplacementService
{
    public static int CountApplicableTypos(string content, IEnumerable<ReviewIssue> issues) =>
        CreatePlan(content, issues).Count;

    public static bool CanReplaceTypo(string content, ReviewIssue issue) =>
        IsApplicable(content, issue);

    public static ReviewBatchReplacementResult ReplaceTypos(string content, IEnumerable<ReviewIssue> issues)
        => ReplaceTypos(content, issues, issueIds: null);

    public static ReviewBatchReplacementResult ReplaceTypos(
        string content,
        IEnumerable<ReviewIssue> issues,
        IEnumerable<string>? issueIds)
    {
        var remainingIssues = issues.Select(CloneIssue).ToList();
        var selectedIds = issueIds is null
            ? null
            : issueIds.ToHashSet(StringComparer.Ordinal);
        var replacementIssues = selectedIds is null
            ? remainingIssues
            : remainingIssues.Where(issue => selectedIds.Contains(issue.Id));
        var replacements = CreatePlan(content, replacementIssues);
        var acceptedIssues = replacements
            .Select(replacement => remainingIssues.First(issue => issue.Id == replacement.IssueId))
            .Select(CloneIssue)
            .ToList();
        foreach (var acceptedIssue in acceptedIssues)
        {
            acceptedIssue.Decision = ReviewIssueDecision.Accepted;
            acceptedIssue.ResolvedAt = DateTimeOffset.Now;
        }
        var updatedContent = content;

        foreach (var replacement in replacements)
        {
            var previousContent = updatedContent;
            var replacementEnd = replacement.Index + replacement.Length;
            remainingIssues.RemoveAll(issue => issue.Index >= 0
                && issue.Index < replacementEnd
                && issue.Index + Math.Max(1, issue.Excerpt.Length) > replacement.Index);
            updatedContent = previousContent.Remove(replacement.Index, replacement.Length)
                .Insert(replacement.Index, replacement.Replacement);
            ReviewIssueTracker.RebaseAfterEdit(remainingIssues, previousContent, updatedContent);
        }

        return new ReviewBatchReplacementResult(updatedContent, remainingIssues, replacements, acceptedIssues);
    }

    private static List<ReviewTextReplacement> CreatePlan(string content, IEnumerable<ReviewIssue> issues)
    {
        var candidates = issues
            .Where(issue => IsApplicable(content, issue))
            .Select(issue => new ReviewTextReplacement(
                issue.Id,
                issue.Index,
                issue.Excerpt.Length,
                issue.Excerpt,
                issue.Suggestion.Trim()))
            .OrderByDescending(replacement => replacement.Index)
            .ThenByDescending(replacement => replacement.Length)
            .ToList();

        var plan = new List<ReviewTextReplacement>();
        foreach (var candidate in candidates)
        {
            var candidateEnd = candidate.Index + candidate.Length;
            if (plan.Any(existing => candidate.Index < existing.Index + existing.Length
                                     && candidateEnd > existing.Index))
                continue;

            plan.Add(candidate);
        }

        return plan;
    }

    private static bool IsApplicable(string content, ReviewIssue issue)
    {
        if (issue.Decision != ReviewIssueDecision.Pending
            || issue.Type != ReviewIssueType.Typo
            || issue.Index < 0
            || issue.Excerpt.Length is 0 or > 4
            || string.IsNullOrWhiteSpace(issue.Suggestion)
            || issue.Suggestion.Length > 6
            || string.Equals(issue.Excerpt, issue.Suggestion.Trim(), StringComparison.Ordinal)
            || issue.Index + issue.Excerpt.Length > content.Length)
            return false;

        var suggestion = issue.Suggestion.Trim();
        if (suggestion.Contains("建议", StringComparison.Ordinal)
            || suggestion.Contains("改为", StringComparison.Ordinal)
            || suggestion.Contains("或者", StringComparison.Ordinal)
            || suggestion.Contains('；')
            || suggestion.Contains('。'))
            return false;

        return content.AsSpan(issue.Index, issue.Excerpt.Length).SequenceEqual(issue.Excerpt.AsSpan());
    }

    private static ReviewIssue CloneIssue(ReviewIssue issue) => new()
    {
        Id = issue.Id,
        Type = issue.Type,
        Title = issue.Title,
        Message = issue.Message,
        Suggestion = issue.Suggestion,
        Excerpt = issue.Excerpt,
        Index = issue.Index,
        Source = issue.Source,
        Decision = issue.Decision,
        ResolvedAt = issue.ResolvedAt,
    };
}

public sealed record ReviewTextReplacement(
    string IssueId,
    int Index,
    int Length,
    string Excerpt,
    string Replacement);

public sealed record ReviewBatchReplacementResult(
    string Content,
    IReadOnlyList<ReviewIssue> RemainingIssues,
    IReadOnlyList<ReviewTextReplacement> Replacements,
    IReadOnlyList<ReviewIssue> AcceptedIssues);
