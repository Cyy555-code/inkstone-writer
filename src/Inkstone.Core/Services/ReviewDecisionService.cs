using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public static class ReviewDecisionService
{
    public static bool AcceptAsTask(Chapter chapter, IList<ReviewIssue> issues, string issueId)
    {
        ArgumentNullException.ThrowIfNull(chapter);
        ArgumentNullException.ThrowIfNull(issues);
        var issue = issues.FirstOrDefault(item => item.Id == issueId && item.Decision == ReviewIssueDecision.Pending);
        if (issue is null) return false;

        issue.Decision = ReviewIssueDecision.Accepted;
        issue.ResolvedAt = DateTimeOffset.Now;
        var noteParts = new[] { issue.Message, issue.Suggestion }
            .Where(part => !string.IsNullOrWhiteSpace(part));
        RevisionTaskService.Add(
            chapter,
            $"处理建议：{issue.Title}",
            string.Join(Environment.NewLine, noteParts),
            issue.Index,
            issue.Excerpt.Length,
            issue.Type == ReviewIssueType.Style ? RevisionTaskPriority.Normal : RevisionTaskPriority.High);
        return true;
    }

    public static bool Reject(IList<ReviewIssue> issues, string issueId)
    {
        ArgumentNullException.ThrowIfNull(issues);
        var issue = issues.FirstOrDefault(item => item.Id == issueId && item.Decision == ReviewIssueDecision.Pending);
        if (issue is null) return false;
        issue.Decision = ReviewIssueDecision.Rejected;
        issue.ResolvedAt = DateTimeOffset.Now;
        return true;
    }

    public static bool MarkAccepted(IList<ReviewIssue> issues, string issueId)
    {
        ArgumentNullException.ThrowIfNull(issues);
        var issue = issues.FirstOrDefault(item => item.Id == issueId && item.Decision == ReviewIssueDecision.Pending);
        if (issue is null) return false;
        issue.Decision = ReviewIssueDecision.Accepted;
        issue.ResolvedAt = DateTimeOffset.Now;
        return true;
    }
}
