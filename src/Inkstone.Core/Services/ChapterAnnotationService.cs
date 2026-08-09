using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public static class ChapterAnnotationService
{
    public static ChapterAnnotation? Add(
        Chapter chapter,
        int start,
        int length,
        string note,
        string color = "Teal")
    {
        ArgumentNullException.ThrowIfNull(chapter);
        chapter.Annotations ??= [];
        start = Math.Clamp(start, 0, chapter.Content.Length);
        length = Math.Clamp(length, 0, chapter.Content.Length - start);
        if (length == 0) return null;

        var annotation = new ChapterAnnotation
        {
            Start = start,
            Length = length,
            Quote = chapter.Content.Substring(start, length),
            Note = note?.Trim() ?? string.Empty,
            Color = string.IsNullOrWhiteSpace(color) ? "Teal" : color.Trim(),
        };
        chapter.Annotations.Add(annotation);
        Sort(chapter);
        return annotation;
    }

    public static bool Remove(Chapter chapter, string annotationId)
    {
        ArgumentNullException.ThrowIfNull(chapter);
        return chapter.Annotations.RemoveAll(annotation => annotation.Id == annotationId) > 0;
    }

    public static bool SetStatus(Chapter chapter, string annotationId, AnnotationStatus status)
    {
        ArgumentNullException.ThrowIfNull(chapter);
        var annotation = chapter.Annotations.FirstOrDefault(item => item.Id == annotationId);
        if (annotation is null) return false;
        annotation.Status = status;
        annotation.UpdatedAt = DateTimeOffset.Now;
        return true;
    }

    public static int RebaseAfterEdit(Chapter chapter, string previousText, string currentText)
    {
        ArgumentNullException.ThrowIfNull(chapter);
        if (string.Equals(previousText, currentText, StringComparison.Ordinal)) return 0;
        chapter.Annotations ??= [];

        var changeStart = FindCommonPrefixLength(previousText, currentText);
        var commonSuffixLength = FindCommonSuffixLength(previousText, currentText, changeStart);
        var previousChangeEnd = previousText.Length - commonSuffixLength;
        var currentChangeEnd = currentText.Length - commonSuffixLength;
        var offsetDelta = currentChangeEnd - previousChangeEnd;
        var touched = 0;

        foreach (var annotation in chapter.Annotations)
        {
            var annotationEnd = annotation.Start + annotation.Length;
            if (annotationEnd <= changeStart)
            {
                if (!Matches(annotation, currentText)) annotation.Status = AnnotationStatus.NeedsReview;
                continue;
            }

            if (annotation.Start >= previousChangeEnd)
            {
                annotation.Start = Math.Clamp(annotation.Start + offsetDelta, 0, currentText.Length);
                annotation.UpdatedAt = DateTimeOffset.Now;
                if (!Matches(annotation, currentText)) annotation.Status = AnnotationStatus.NeedsReview;
                continue;
            }

            annotation.Start = Math.Clamp(changeStart, 0, currentText.Length);
            annotation.Length = 0;
            annotation.Status = AnnotationStatus.NeedsReview;
            annotation.UpdatedAt = DateTimeOffset.Now;
            touched++;
        }

        Sort(chapter);
        return touched;
    }

    private static bool Matches(ChapterAnnotation annotation, string text) =>
        annotation.Length > 0
        && annotation.Start >= 0
        && annotation.Start + annotation.Length <= text.Length
        && text.AsSpan(annotation.Start, annotation.Length).SequenceEqual(annotation.Quote.AsSpan());

    private static void Sort(Chapter chapter) =>
        chapter.Annotations = chapter.Annotations.OrderBy(annotation => annotation.Start).ThenBy(annotation => annotation.CreatedAt).ToList();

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
}
