using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Inkstone.Core.Models;
using Inkstone.Core.Services;

namespace Inkstone.Desktop;

internal static class PublicationPreviewDocumentBuilder
{
    public static FlowDocument Build(ProjectDocument project, AdvancedExportOptions options)
    {
        var chapters = AdvancedExportService.SelectChapters(project, options);
        var document = new FlowDocument
        {
            PageWidth = 793.7,
            PageHeight = 1122.5,
            PagePadding = new Thickness(88, 78, 82, 76),
            ColumnWidth = double.PositiveInfinity,
            FontFamily = new FontFamily("Microsoft YaHei"),
            FontSize = 15,
            Foreground = new SolidColorBrush(Color.FromRgb(48, 52, 49)),
            LineHeight = 27,
        };

        if (options.IncludeTitlePage)
        {
            AddTitlePage(document, project);
            AddPageBreak(document);
        }
        if (options.IncludeCopyrightPage)
        {
            AddCopyrightPage(document, project, options);
            AddPageBreak(document);
        }
        if (options.IncludePremise && !string.IsNullOrWhiteSpace(project.Premise))
        {
            AddHeading(document, "故事核心", 24);
            AddBody(document, project.Premise, false);
        }
        if (options.IncludeOutline && project.Outline.Count > 0)
        {
            AddHeading(document, "总大纲", 24);
            foreach (var item in project.Outline) AddBody(document, $"{item.Title}：{item.Description}", false);
        }

        var selectedIds = chapters.Select(chapter => chapter.Id).ToHashSet(StringComparer.Ordinal);
        var chapterNumber = 0;
        foreach (var volume in project.Volumes)
        {
            var volumeChapters = project.Chapters
                .Where(chapter => chapter.VolumeId == volume.Id && selectedIds.Contains(chapter.Id))
                .ToList();
            if (volumeChapters.Count == 0) continue;
            var volumeHeading = AddHeading(document, volume.Title, 28);
            volumeHeading.BreakPageBefore = chapterNumber > 0;
            foreach (var chapter in volumeChapters)
            {
                chapterNumber++;
                var heading = AddHeading(document, $"第{chapterNumber}章  {chapter.Title}", 23);
                heading.BreakPageBefore = true;
                if (options.IncludeChapterTitleImages && NovelCoverImage.Decode(chapter.TitleImageData) is { } chapterImage)
                    AddImage(document, chapterImage, 550, 230);
                if (options.IncludeChapterNotes && !string.IsNullOrWhiteSpace(chapter.Note))
                {
                    var note = new Paragraph(new Run($"章节意图：{chapter.Note}"))
                    {
                        FontSize = 12,
                        Foreground = new SolidColorBrush(Color.FromRgb(92, 108, 101)),
                        Margin = new Thickness(12, 0, 0, 16),
                    };
                    document.Blocks.Add(note);
                }
                foreach (var paragraph in SplitParagraphs(chapter.Content)) AddBody(document, paragraph, true);
            }
        }
        return document;
    }

    private static void AddTitlePage(FlowDocument document, ProjectDocument project)
    {
        document.Blocks.Add(new Paragraph { Margin = new Thickness(0, 40, 0, 20) });
        if (NovelCoverImage.Decode(project.Profile.CoverImageData) is { } cover)
            AddImage(document, cover, 315, 470);
        else
            document.Blocks.Add(new Paragraph { Margin = new Thickness(0, 0, 0, 220) });
        var title = new Paragraph(new Run(project.Title))
        {
            FontFamily = new FontFamily("STSong, SimSun"),
            FontSize = 38,
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 20, 0, 15),
            LineHeight = 50,
        };
        document.Blocks.Add(title);
        if (!string.IsNullOrWhiteSpace(project.Profile.Author))
        {
            document.Blocks.Add(new Paragraph(new Run(project.Profile.Author))
            {
                FontSize = 16,
                TextAlignment = TextAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromRgb(92, 101, 96)),
            });
        }
    }

    private static void AddCopyrightPage(FlowDocument document, ProjectDocument project, AdvancedExportOptions options)
    {
        document.Blocks.Add(new Paragraph { Margin = new Thickness(0, 0, 0, 330) });
        AddHeading(document, "版权信息", 24);
        var text = string.IsNullOrWhiteSpace(options.CopyrightText)
            ? $"版权所有 © {DateTime.Now.Year} {(string.IsNullOrWhiteSpace(project.Profile.Author) ? project.Title : project.Profile.Author)}"
            : options.CopyrightText.Trim();
        AddBody(document, text, false);
        AddBody(document, "本文件由砚台生成。未经著作权人许可，不得以任何形式复制、传播或公开发布。", false);
    }

    private static Paragraph AddHeading(FlowDocument document, string text, double size)
    {
        var paragraph = new Paragraph(new Run(text))
        {
            FontFamily = new FontFamily("STSong, SimSun"),
            FontSize = size,
            FontWeight = FontWeights.Bold,
            Foreground = size >= 27
                ? new SolidColorBrush(Color.FromRgb(40, 70, 62))
                : document.Foreground,
            Margin = new Thickness(0, 8, 0, 20),
            KeepWithNext = true,
        };
        document.Blocks.Add(paragraph);
        return paragraph;
    }

    private static void AddBody(FlowDocument document, string text, bool indent)
    {
        document.Blocks.Add(new Paragraph(new Run(text))
        {
            TextAlignment = TextAlignment.Justify,
            TextIndent = indent ? 30 : 0,
            Margin = new Thickness(0, 0, 0, 8),
        });
    }

    private static void AddImage(FlowDocument document, ImageSource source, double maxWidth, double maxHeight)
    {
        var image = new Image
        {
            Source = source,
            MaxWidth = maxWidth,
            MaxHeight = maxHeight,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        document.Blocks.Add(new BlockUIContainer(image) { TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 8, 0, 22) });
    }

    private static void AddPageBreak(FlowDocument document) =>
        document.Blocks.Add(new Paragraph { BreakPageBefore = true, FontSize = 1, Margin = new Thickness(0) });

    private static IEnumerable<string> SplitParagraphs(string text) =>
        (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n')
            .Select(paragraph => paragraph.Trim())
            .Where(paragraph => paragraph.Length > 0);
}
