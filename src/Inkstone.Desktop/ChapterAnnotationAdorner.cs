using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Inkstone.Core.Models;

namespace Inkstone.Desktop;

public sealed class ChapterAnnotationAdorner : Adorner
{
    private readonly TextBox _editor;
    private IReadOnlyList<ChapterAnnotation> _annotations = [];

    public ChapterAnnotationAdorner(TextBox editor) : base(editor)
    {
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        IsHitTestVisible = false;
        ClipToBounds = true;
    }

    public void UpdateAnnotations(IEnumerable<ChapterAnnotation>? annotations)
    {
        _annotations = annotations?.Where(annotation => annotation.Status != AnnotationStatus.Resolved && annotation.Length > 0).ToList() ?? [];
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        if (_annotations.Count == 0 || _editor.Text.Length == 0 || ActualWidth <= 0 || ActualHeight <= 0) return;

        drawingContext.PushClip(new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight)));
        foreach (var annotation in _annotations)
        {
            var start = Math.Clamp(annotation.Start, 0, _editor.Text.Length);
            var end = Math.Clamp(start + annotation.Length, start, _editor.Text.Length);
            if (end <= start) continue;
            DrawAnnotation(drawingContext, annotation, start, end);
        }
        drawingContext.Pop();
    }

    private void DrawAnnotation(DrawingContext drawingContext, ChapterAnnotation annotation, int start, int end)
    {
        var lineRects = new List<Rect>();
        Rect? currentLine = null;
        for (var index = start; index < end; index++)
        {
            var leading = _editor.GetRectFromCharacterIndex(index, trailingEdge: false);
            var trailing = _editor.GetRectFromCharacterIndex(index, trailingEdge: true);
            if (leading.IsEmpty || trailing.IsEmpty || leading.Height <= 0) continue;

            var left = Math.Min(leading.X, trailing.X);
            var right = Math.Max(leading.X, trailing.X);
            if (right - left < 1 || Math.Abs(leading.Y - trailing.Y) > 2) continue;
            var characterRect = new Rect(left, leading.Y + 1, right - left, Math.Max(2, leading.Height - 2));
            if (currentLine is { } line && Math.Abs(line.Y - characterRect.Y) < 2)
            {
                currentLine = Rect.Union(line, characterRect);
            }
            else
            {
                if (currentLine is { } completed) lineRects.Add(completed);
                currentLine = characterRect;
            }
        }
        if (currentLine is { } finalLine) lineRects.Add(finalLine);

        var color = annotation.Color switch
        {
            "Amber" => Color.FromRgb(222, 169, 62),
            "Accent" => Color.FromRgb(214, 80, 63),
            _ => Color.FromRgb(44, 148, 134),
        };
        var fill = new SolidColorBrush(Color.FromArgb(annotation.Status == AnnotationStatus.NeedsReview ? (byte)30 : (byte)42, color.R, color.G, color.B));
        var underline = new Pen(new SolidColorBrush(Color.FromArgb(150, color.R, color.G, color.B)), annotation.Status == AnnotationStatus.NeedsReview ? 1.4 : 1.1)
        {
            DashStyle = annotation.Status == AnnotationStatus.NeedsReview ? DashStyles.Dash : DashStyles.Solid,
        };
        foreach (var rect in lineRects)
        {
            drawingContext.DrawRoundedRectangle(fill, null, rect, 2, 2);
            drawingContext.DrawLine(underline, new Point(rect.Left, rect.Bottom - 1), new Point(rect.Right, rect.Bottom - 1));
        }
    }
}
