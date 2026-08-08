using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public static class ChapterSnapshotService
{
    public static ChapterSnapshot Create(Chapter chapter, string name, string note = "")
    {
        ArgumentNullException.ThrowIfNull(chapter);
        name = string.IsNullOrWhiteSpace(name) ? $"快照 · {DateTime.Now:MM-dd HH:mm}" : name.Trim();
        return new ChapterSnapshot
        {
            Name = name,
            Title = chapter.Title,
            Content = chapter.Content,
            Note = note?.Trim() ?? string.Empty,
            WordCount = ProofreadingService.CountWords(chapter.Content),
        };
    }

    public static ChapterSnapshot CreateAndAdd(Chapter chapter, string name, string note = "")
    {
        var snapshot = Create(chapter, name, note);
        chapter.Snapshots ??= [];
        chapter.Snapshots.Insert(0, snapshot);
        return snapshot;
    }

    public static SnapshotComparison Compare(ChapterSnapshot snapshot, Chapter chapter)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(chapter);
        var oldText = snapshot.Content ?? string.Empty;
        var currentText = chapter.Content ?? string.Empty;
        var prefixLength = CommonPrefix(oldText, currentText);
        var suffixLength = CommonSuffix(oldText, currentText, prefixLength);
        var oldChangedLength = oldText.Length - prefixLength - suffixLength;
        var currentChangedLength = currentText.Length - prefixLength - suffixLength;
        return new SnapshotComparison(
            snapshot.Id,
            snapshot.Name,
            !string.Equals(snapshot.Title, chapter.Title, StringComparison.Ordinal),
            snapshot.Title,
            chapter.Title,
            oldText.Substring(prefixLength, Math.Max(0, oldChangedLength)),
            currentText.Substring(prefixLength, Math.Max(0, currentChangedLength)),
            prefixLength,
            oldChangedLength,
            currentChangedLength,
            string.Equals(snapshot.Title, chapter.Title, StringComparison.Ordinal) && string.Equals(oldText, currentText, StringComparison.Ordinal));
    }

    private static int CommonPrefix(string oldText, string currentText)
    {
        var length = Math.Min(oldText.Length, currentText.Length);
        var index = 0;
        while (index < length && oldText[index] == currentText[index]) index++;
        return index;
    }

    private static int CommonSuffix(string oldText, string currentText, int prefixLength)
    {
        var maximum = Math.Min(oldText.Length, currentText.Length) - prefixLength;
        var length = 0;
        while (length < maximum && oldText[^(length + 1)] == currentText[^(length + 1)]) length++;
        return length;
    }
}

public sealed record SnapshotComparison(
    string SnapshotId,
    string SnapshotName,
    bool TitleChanged,
    string OldTitle,
    string CurrentTitle,
    string RemovedText,
    string AddedText,
    int ChangeStart,
    int RemovedLength,
    int AddedLength,
    bool IsIdentical)
{
    public bool HasTextChanges => RemovedLength > 0 || AddedLength > 0;
}
