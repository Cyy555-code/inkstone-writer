using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public sealed class ReviewReplacementHistory
{
    private const int HistoryLimit = 50;
    private readonly Dictionary<ChapterKey, List<ReviewReplacementState>> _states = [];

    public void Remember(
        string projectId,
        string chapterId,
        string beforeContent,
        string afterContent,
        IEnumerable<ReviewIssue> beforeIssues)
    {
        var key = new ChapterKey(projectId, chapterId);
        if (!_states.TryGetValue(key, out var states))
        {
            states = [];
            _states[key] = states;
        }

        states.Add(new ReviewReplacementState(
            beforeContent,
            afterContent,
            beforeIssues.Select(CloneIssue).ToList()));
        if (states.Count > HistoryLimit) states.RemoveRange(0, states.Count - HistoryLimit);
    }

    public bool CanUndo(string projectId, string chapterId, string currentContent)
    {
        var key = new ChapterKey(projectId, chapterId);
        return _states.TryGetValue(key, out var states)
            && states.Count > 0
            && string.Equals(states[^1].AfterContent, currentContent, StringComparison.Ordinal);
    }

    public bool TryUndo(
        string projectId,
        string chapterId,
        string currentContent,
        out string restoredContent,
        out List<ReviewIssue> restoredIssues)
    {
        var key = new ChapterKey(projectId, chapterId);
        if (!_states.TryGetValue(key, out var states)
            || states.Count == 0
            || !string.Equals(states[^1].AfterContent, currentContent, StringComparison.Ordinal))
        {
            restoredContent = currentContent;
            restoredIssues = [];
            return false;
        }

        var state = states[^1];
        states.RemoveAt(states.Count - 1);
        if (states.Count == 0) _states.Remove(key);
        restoredContent = state.BeforeContent;
        restoredIssues = state.BeforeIssues.Select(CloneIssue).ToList();
        return true;
    }

    public void Forget(string projectId, string chapterId) =>
        _states.Remove(new ChapterKey(projectId, chapterId));

    public void Clear() => _states.Clear();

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
    };

    private readonly record struct ChapterKey(string ProjectId, string ChapterId);
    private sealed record ReviewReplacementState(
        string BeforeContent,
        string AfterContent,
        List<ReviewIssue> BeforeIssues);
}
