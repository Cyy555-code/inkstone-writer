using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public static class ReviewIssueTracker
{
    public static int RebaseAfterEdit(IList<ReviewIssue> issues, string previousText, string currentText)
    {
        if (issues.Count == 0 || string.Equals(previousText, currentText, StringComparison.Ordinal)) return 0;

        var changeStart = FindCommonPrefixLength(previousText, currentText);
        var commonSuffixLength = FindCommonSuffixLength(previousText, currentText, changeStart);
        var previousChangeEnd = previousText.Length - commonSuffixLength;
        var currentChangeEnd = currentText.Length - commonSuffixLength;
        var offsetDelta = currentChangeEnd - previousChangeEnd;
        var removedCount = 0;

        for (var index = issues.Count - 1; index >= 0; index--)
        {
            var issue = issues[index];
            if (issue.Decision != ReviewIssueDecision.Pending) continue;
            if (issue.Index < 0) continue;

            var issueLength = Math.Max(1, issue.Excerpt.Length);
            var issueEnd = issue.Index + issueLength;
            if (issueEnd <= changeStart)
            {
                if (!StillMatches(issue, currentText))
                {
                    issues.RemoveAt(index);
                    removedCount++;
                }
                continue;
            }

            if (issue.Index >= previousChangeEnd)
            {
                issue.Index += offsetDelta;
                if (!StillMatches(issue, currentText))
                {
                    issues.RemoveAt(index);
                    removedCount++;
                }
                continue;
            }

            issues.RemoveAt(index);
            removedCount++;
        }

        return removedCount;
    }

    private static int FindCommonPrefixLength(string previousText, string currentText)
    {
        var length = Math.Min(previousText.Length, currentText.Length);
        var index = 0;
        while (index < length && previousText[index] == currentText[index]) index++;
        return index;
    }

    private static int FindCommonSuffixLength(string previousText, string currentText, int prefixLength)
    {
        var maximumLength = Math.Min(previousText.Length, currentText.Length) - prefixLength;
        var length = 0;
        while (length < maximumLength
               && previousText[previousText.Length - length - 1] == currentText[currentText.Length - length - 1])
            length++;
        return length;
    }

    private static bool StillMatches(ReviewIssue issue, string text)
    {
        if (issue.Index < 0 || issue.Index > text.Length) return false;
        if (string.IsNullOrEmpty(issue.Excerpt)) return issue.Index < text.Length;
        return issue.Index + issue.Excerpt.Length <= text.Length
               && text.AsSpan(issue.Index, issue.Excerpt.Length).SequenceEqual(issue.Excerpt.AsSpan());
    }
}
