using System.IO;
using System.Text;
using Inkstone.Core.Models;
using Inkstone.Core.Services;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Shapes;
using MigraDoc.Rendering;
using PdfSharp.Fonts;

namespace Inkstone.Desktop;

public static class PublicationPdfService
{
    private const string BodyFont = "Inkstone CJK";
    private static readonly object FontGate = new();
    private static bool _fontConfigured;

    public static Task<AdvancedExportResult> ExportAsync(
        ProjectDocument project,
        string path,
        AdvancedExportOptions options,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => Export(project, path, options, cancellationToken), cancellationToken);

    private static AdvancedExportResult Export(
        ProjectDocument project,
        string path,
        AdvancedExportOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var chapters = AdvancedExportService.SelectChapters(project, options);
        if (chapters.Count == 0) throw new InvalidOperationException("当前导出范围没有可用章节。");

        ConfigureFonts();
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        var temporaryPath = path + ".tmp";
        var imageDirectory = Path.Combine(Path.GetTempPath(), "Inkstone", "publication", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(imageDirectory);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var document = BuildDocument(project, chapters, options, imageDirectory, cancellationToken);
            var renderer = new PdfDocumentRenderer { Document = document };
            renderer.RenderDocument();
            renderer.PdfDocument.Info.Title = project.Title;
            renderer.PdfDocument.Info.Author = project.Profile.Author;
            renderer.PdfDocument.Info.Subject = "砚台小说出版稿";
            renderer.PdfDocument.Save(temporaryPath);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, path, true);
            return new AdvancedExportResult(
                chapters.Count,
                chapters.Sum(chapter => ProofreadingService.CountWords(chapter.Content)),
                path);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
            try { if (Directory.Exists(imageDirectory)) Directory.Delete(imageDirectory, true); }
            catch { }
        }
    }

    private static Document BuildDocument(
        ProjectDocument project,
        IReadOnlyList<Chapter> chapters,
        AdvancedExportOptions options,
        string imageDirectory,
        CancellationToken cancellationToken)
    {
        var document = new Document();
        document.Info.Title = project.Title;
        document.Info.Author = project.Profile.Author;
        ConfigureStyles(document);
        var section = document.AddSection();
        ConfigurePage(section);
        AddHeaderAndFooter(section, project, options.IncludeTitlePage);

        if (options.IncludeTitlePage)
        {
            AddTitlePage(section, project, imageDirectory);
            section.AddPageBreak();
        }
        if (options.IncludeCopyrightPage)
        {
            AddCopyrightPage(section, project, options);
            section.AddPageBreak();
        }
        if (options.IncludePremise && !string.IsNullOrWhiteSpace(project.Premise))
        {
            AddHeading(section, "故事核心", 1);
            AddBodyParagraph(section, project.Premise, indent: false);
        }
        if (options.IncludeOutline && project.Outline.Count > 0)
        {
            AddHeading(section, "总大纲", 1);
            foreach (var item in project.Outline)
                AddBodyParagraph(section, $"{item.Title}：{item.Description}", indent: false);
        }

        var selectedIds = chapters.Select(chapter => chapter.Id).ToHashSet(StringComparer.Ordinal);
        var chapterNumber = 0;
        var volumeNumber = 0;
        var hasSupplement = options.IncludePremise && !string.IsNullOrWhiteSpace(project.Premise)
            || options.IncludeOutline && project.Outline.Count > 0;
        foreach (var volume in project.Volumes)
        {
            var volumeChapters = project.Chapters
                .Where(chapter => chapter.VolumeId == volume.Id && selectedIds.Contains(chapter.Id))
                .ToList();
            if (volumeChapters.Count == 0) continue;
            cancellationToken.ThrowIfCancellationRequested();
            volumeNumber++;
            var volumeHeading = AddHeading(section, volume.Title, 1);
            volumeHeading.Format.PageBreakBefore = volumeNumber > 1 || hasSupplement;
            volumeHeading.Format.SpaceAfter = Unit.FromCentimeter(1.2);

            for (var volumeChapterIndex = 0; volumeChapterIndex < volumeChapters.Count; volumeChapterIndex++)
            {
                var chapter = volumeChapters[volumeChapterIndex];
                cancellationToken.ThrowIfCancellationRequested();
                chapterNumber++;
                var heading = AddHeading(section, $"第{chapterNumber}章  {chapter.Title}", 2);
                heading.Format.PageBreakBefore = volumeChapterIndex > 0;
                if (options.IncludeChapterTitleImages && !string.IsNullOrWhiteSpace(chapter.TitleImageData))
                {
                    var imagePath = WriteImage(imageDirectory, $"chapter-{chapterNumber}", chapter.TitleImageData, chapter.TitleImageMimeType);
                    if (imagePath is not null)
                    {
                        var image = section.AddImage(imagePath);
                        image.LockAspectRatio = true;
                        image.Width = Unit.FromCentimeter(14.5);
                        image.Height = Unit.FromCentimeter(6.2);
                        image.Top = ShapePosition.Top;
                        image.Left = ShapePosition.Center;
                    }
                }
                if (options.IncludeChapterNotes && !string.IsNullOrWhiteSpace(chapter.Note))
                {
                    var note = section.AddParagraph(WithCjkBreakOpportunities($"章节意图：{chapter.Note}"));
                    note.Style = "Note";
                }
                foreach (var paragraphText in SplitParagraphs(chapter.Content))
                    AddBodyParagraph(section, paragraphText, indent: true);
            }
        }
        return document;
    }

    private static void ConfigureStyles(Document document)
    {
        var normal = document.Styles["Normal"]!;
        normal.Font.Name = BodyFont;
        normal.Font.Size = Unit.FromPoint(11.5);
        normal.ParagraphFormat.LineSpacingRule = LineSpacingRule.OnePtFive;
        normal.ParagraphFormat.SpaceAfter = Unit.FromPoint(5);
        normal.ParagraphFormat.Alignment = ParagraphAlignment.Justify;

        var title = document.Styles.AddStyle("BookTitle", "Normal");
        title.Font.Name = BodyFont;
        title.Font.Size = Unit.FromPoint(29);
        title.Font.Bold = true;
        title.ParagraphFormat.Alignment = ParagraphAlignment.Center;
        title.ParagraphFormat.SpaceAfter = Unit.FromPoint(18);

        var heading1 = document.Styles["Heading1"]!;
        heading1.Font.Name = BodyFont;
        heading1.Font.Size = Unit.FromPoint(20);
        heading1.Font.Bold = true;
        heading1.Font.Color = Color.FromRgb(40, 70, 62);
        heading1.ParagraphFormat.SpaceAfter = Unit.FromPoint(14);
        heading1.ParagraphFormat.KeepWithNext = true;

        var heading2 = document.Styles["Heading2"]!;
        heading2.Font.Name = BodyFont;
        heading2.Font.Size = Unit.FromPoint(17);
        heading2.Font.Bold = true;
        heading2.ParagraphFormat.SpaceAfter = Unit.FromPoint(18);
        heading2.ParagraphFormat.KeepWithNext = true;

        var note = document.Styles.AddStyle("Note", "Normal");
        note.Font.Name = BodyFont;
        note.Font.Size = Unit.FromPoint(9.5);
        note.Font.Color = Color.FromRgb(92, 108, 101);
        note.ParagraphFormat.LeftIndent = Unit.FromCentimeter(0.5);
        note.ParagraphFormat.SpaceAfter = Unit.FromPoint(12);
    }

    private static void ConfigurePage(Section section)
    {
        section.PageSetup.PageFormat = PageFormat.A4;
        section.PageSetup.TopMargin = Unit.FromCentimeter(2.4);
        section.PageSetup.BottomMargin = Unit.FromCentimeter(2.3);
        section.PageSetup.LeftMargin = Unit.FromCentimeter(2.45);
        section.PageSetup.RightMargin = Unit.FromCentimeter(2.25);
        section.PageSetup.HeaderDistance = Unit.FromCentimeter(1.1);
        section.PageSetup.FooterDistance = Unit.FromCentimeter(1.1);
    }

    private static void AddHeaderAndFooter(Section section, ProjectDocument project, bool suppressFirstPage)
    {
        section.PageSetup.DifferentFirstPageHeaderFooter = suppressFirstPage;
        var header = section.Headers.Primary.AddParagraph(WithCjkBreakOpportunities(project.Title));
        header.Format.Alignment = ParagraphAlignment.Right;
        header.Format.Font.Name = BodyFont;
        header.Format.Font.Size = Unit.FromPoint(8);
        header.Format.Font.Color = Color.FromRgb(130, 137, 133);
        var footer = section.Footers.Primary.AddParagraph();
        footer.Format.Alignment = ParagraphAlignment.Center;
        footer.Format.Font.Name = BodyFont;
        footer.Format.Font.Size = Unit.FromPoint(8);
        footer.AddPageField();
    }

    private static void AddTitlePage(Section section, ProjectDocument project, string imageDirectory)
    {
        section.AddParagraph().Format.SpaceAfter = Unit.FromCentimeter(1.5);
        var coverPath = WriteImage(imageDirectory, "cover", project.Profile.CoverImageData, project.Profile.CoverImageMimeType);
        if (coverPath is not null)
        {
            var cover = section.AddImage(coverPath);
            cover.LockAspectRatio = true;
            cover.Height = Unit.FromCentimeter(11.5);
            cover.Left = ShapePosition.Center;
            var gap = section.AddParagraph();
            gap.Format.Font.Size = Unit.FromPoint(1);
            gap.Format.SpaceAfter = Unit.FromCentimeter(0.45);
        }
        else
        {
            section.AddParagraph().Format.SpaceAfter = Unit.FromCentimeter(4.8);
        }
        var title = section.AddParagraph(WithCjkBreakOpportunities(project.Title));
        title.Style = "BookTitle";
        if (!string.IsNullOrWhiteSpace(project.Profile.Author))
        {
            var author = section.AddParagraph(project.Profile.Author);
            author.Format.Alignment = ParagraphAlignment.Center;
            author.Format.Font.Name = BodyFont;
            author.Format.Font.Size = Unit.FromPoint(12);
            author.Format.SpaceAfter = Unit.FromPoint(8);
        }
        var meta = section.AddParagraph(string.IsNullOrWhiteSpace(project.Profile.Genre) ? "原创小说" : project.Profile.Genre);
        meta.Format.Alignment = ParagraphAlignment.Center;
        meta.Format.Font.Name = BodyFont;
        meta.Format.Font.Size = Unit.FromPoint(9);
        meta.Format.Font.Color = Color.FromRgb(110, 118, 113);
    }

    private static void AddCopyrightPage(Section section, ProjectDocument project, AdvancedExportOptions options)
    {
        section.AddParagraph().Format.SpaceAfter = Unit.FromCentimeter(7);
        AddHeading(section, "版权信息", 1);
        var copyright = string.IsNullOrWhiteSpace(options.CopyrightText)
            ? $"版权所有 © {DateTime.Now.Year} {(string.IsNullOrWhiteSpace(project.Profile.Author) ? project.Title : project.Profile.Author)}"
            : options.CopyrightText.Trim();
        AddBodyParagraph(section, copyright, indent: false);
        AddBodyParagraph(section, "本文件由砚台生成。未经著作权人许可，不得以任何形式复制、传播或公开发布。", indent: false);
    }

    private static Paragraph AddHeading(Section section, string text, int level)
    {
        var paragraph = section.AddParagraph(WithCjkBreakOpportunities(text));
        paragraph.Style = level == 1 ? "Heading1" : "Heading2";
        return paragraph;
    }

    private static void AddBodyParagraph(Section section, string text, bool indent)
    {
        var paragraph = section.AddParagraph(WithCjkBreakOpportunities(text));
        if (indent) paragraph.Format.FirstLineIndent = Unit.FromCentimeter(0.74);
    }

    private static string WithCjkBreakOpportunities(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var builder = new StringBuilder(text.Length * 2);
        for (var index = 0; index < text.Length; index++)
        {
            var current = text[index];
            builder.Append(current);
            if (index + 1 >= text.Length) continue;
            var next = text[index + 1];
            if (!char.IsWhiteSpace(current)
                && !char.IsWhiteSpace(next)
                && !CannotEndLine(current)
                && !CannotStartLine(next)
                && (IsCjk(current) || IsCjk(next)))
            {
                builder.Append('\u200B');
            }
        }
        return builder.ToString();
    }

    private static bool IsCjk(char value) =>
        value is >= '\u2E80' and <= '\uA4CF'
        or >= '\uF900' and <= '\uFAFF'
        or >= '\uFE30' and <= '\uFE4F'
        or >= '\uFF00' and <= '\uFFEF';

    private static bool CannotStartLine(char value) =>
        "，。！？；：、）》】」』”’…—,.;:!?)]}".Contains(value);

    private static bool CannotEndLine(char value) =>
        "（《【「『“‘([{".Contains(value);

    private static IEnumerable<string> SplitParagraphs(string text) =>
        (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n')
            .Select(paragraph => paragraph.Trim())
            .Where(paragraph => paragraph.Length > 0);

    private static string? WriteImage(string directory, string name, string? data, string? mimeType)
    {
        if (string.IsNullOrWhiteSpace(data)) return null;
        try
        {
            var extension = string.Equals(mimeType, "image/png", StringComparison.OrdinalIgnoreCase) ? ".png" : ".jpg";
            var path = Path.Combine(directory, name + extension);
            File.WriteAllBytes(path, Convert.FromBase64String(data));
            return path;
        }
        catch
        {
            return null;
        }
    }

    private static void ConfigureFonts()
    {
        lock (FontGate)
        {
            if (_fontConfigured) return;
            GlobalFontSettings.FontResolver = new WindowsChineseFontResolver();
            _fontConfigured = true;
        }
    }
}
