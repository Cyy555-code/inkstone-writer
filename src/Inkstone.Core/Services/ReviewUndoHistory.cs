using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public sealed class ReviewUndoHistory
{
    private const int HistoryLimit = 201;
    private readonly Dictionary<ChapterKey, List<ReviewState>> _states = [];

    public void Remember(
        string projectId,
        string chapterId,
        string content,
        bool hasReview,
        IEnumerable<ReviewIssue> issues)
    {
        var key = new ChapterKey(projectId, chapterId);
        if (!_states.TryGetValue(key, out var states))
        {
            states = [];
            _states[key] = states;
        }

        var fingerprint = ContentFingerprint.Create(content);
        states.RemoveAll(state => state.Fingerprint == fingerprint);
        states.Add(new ReviewState(fingerprint, hasReview, issues.Select(CloneIssue).ToList()));
        if (states.Count > HistoryLimit) states.RemoveRange(0, states.Count - HistoryLimit);
    }

    public bool TryRestore(
        string projectId,
        string chapterId,
        string content,
        out bool hasReview,
        out List<ReviewIssue> issues)
    {
        var key = new ChapterKey(projectId, chapterId);
        var fingerprint = ContentFingerprint.Create(content);
        var state = _states.TryGetValue(key, out var states)
            ? states.LastOrDefault(item => item.Fingerprint == fingerprint)
            : null;
        if (state is null)
        {
            hasReview = false;
            issues = [];
            return false;
        }

        hasReview = state.HasReview;
        issues = state.Issues.Select(CloneIssue).ToList();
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
        Decision = issue.Decision,
        ResolvedAt = issue.ResolvedAt,
    };

    private readonly record struct ChapterKey(string ProjectId, string ChapterId);

    private sealed record ReviewState(ContentFingerprint Fingerprint, bool HasReview, List<ReviewIssue> Issues);

    private readonly record struct ContentFingerprint(int Length, ulong PrimaryHash, ulong SecondaryHash)
    {
        public static ContentFingerprint Create(string content)
        {
            const ulong primaryOffset = 14695981039346656037;
            const ulong primaryPrime = 1099511628211;
            const ulong secondaryOffset = 5381;
            var primary = primaryOffset;
            var secondary = secondaryOffset;
            foreach (var character in content)
            {
                primary ^= character;
                primary *= primaryPrime;
                secondary = ((secondary << 5) + secondary) ^ character;
            }
            return new ContentFingerprint(content.Length, primary, secondary);
        }
    }
}
