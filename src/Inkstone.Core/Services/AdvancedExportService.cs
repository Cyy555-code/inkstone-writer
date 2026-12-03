using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public enum AdvancedExportFormat
{
    PlainText,
    Markdown,
    Docx,
    Epub,
    Pdf,
    Fountain,
}

public enum AdvancedExportScope
{
    EntireBook,
    SelectedVolumes,
    SelectedChapters,
}

public sealed class AdvancedExportOptions
{
    public AdvancedExportFormat Format { get; set; } = AdvancedExportFormat.Docx;
    public AdvancedExportScope Scope { get; set; } = AdvancedExportScope.EntireBook;
    public List<string> VolumeIds { get; set; } = [];
    public List<string> ChapterIds { get; set; } = [];
    public bool IncludeTitle { get; set; } = true;
    public bool IncludePremise { get; set; }
    public bool IncludeChapterNotes { get; set; }
    public bool IncludeOutline { get; set; }
    public bool IncludeCreativePlan { get; set; }
    public bool IncludeEmptyChapters { get; set; }
    public bool IncludeTitlePage { get; set; }
    public bool IncludeCopyrightPage { get; set; }
    public bool IncludeChapterTitleImages { get; set; }
    public string CopyrightText { get; set; } = string.Empty;
}

public sealed record AdvancedExportResult(int ChapterCount, int WordCount, string Path);

public static class AdvancedExportService
{
    private static readonly XNamespace WordNs = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace PackageRelationshipsNs = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace ContentTypesNs = "http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly XNamespace OpfNs = "http://www.idpf.org/2007/opf";
    private static readonly XNamespace DcNs = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace XhtmlNs = "http://www.w3.org/1999/xhtml";
    private static readonly XNamespace EpubContainerNs = "urn:oasis:names:tc:opendocument:xmlns:container";

    public static async Task<AdvancedExportResult> ExportAsync(
        ProjectDocument project,
        string path,
        AdvancedExportOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(options);

        var chapters = SelectChapters(project, options);
        if (chapters.Count == 0) throw new InvalidOperationException("当前导出范围没有可用章节。");
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);

        switch (options.Format)
        {
            case AdvancedExportFormat.PlainText:
                await WriteTextAsync(path, BuildPlainText(project, chapters, options), cancellationToken).ConfigureAwait(false);
                break;
            case AdvancedExportFormat.Markdown:
                await WriteTextAsync(path, BuildMarkdown(project, chapters, options), cancellationToken).ConfigureAwait(false);
                break;
            case AdvancedExportFormat.Docx:
                await WriteDocxAsync(project, chapters, options, path, cancellationToken).ConfigureAwait(false);
                break;
            case AdvancedExportFormat.Epub:
                await WriteEpubAsync(project, chapters, options, path, cancellationToken).ConfigureAwait(false);
                break;
            case AdvancedExportFormat.Pdf:
                throw new NotSupportedException("PDF 导出需要使用桌面端出版预览。 ");
            case AdvancedExportFormat.Fountain:
                await WriteTextAsync(path, FountainExportService.Build(
                    project,
                    chapters,
                    includeTitle: options.IncludeTitle,
                    includePremise: options.IncludePremise), cancellationToken).ConfigureAwait(false);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(options.Format));
        }

        return new AdvancedExportResult(
            chapters.Count,
            chapters.Sum(chapter => ProofreadingService.CountWords(chapter.Content)),
            path);
    }

    public static IReadOnlyList<Chapter> SelectChapters(ProjectDocument project, AdvancedExportOptions options)
    {
        IEnumerable<Chapter> selected = project.Chapters;
        if (options.Scope == AdvancedExportScope.SelectedVolumes)
        {
            var volumeIds = options.VolumeIds.ToHashSet(StringComparer.Ordinal);
            selected = selected.Where(chapter => volumeIds.Contains(chapter.VolumeId));
        }
        else if (options.Scope == AdvancedExportScope.SelectedChapters)
        {
            var chapterIds = options.ChapterIds.ToHashSet(StringComparer.Ordinal);
            selected = selected.Where(chapter => chapterIds.Contains(chapter.Id));
        }

        return selected
            .Where(chapter => options.IncludeEmptyChapters || !string.IsNullOrWhiteSpace(chapter.Content))
            .ToList();
    }

    private static string BuildPlainText(ProjectDocument project, IReadOnlyList<Chapter> chapters, AdvancedExportOptions options)
    {
        var builder = new StringBuilder();
        if (options.IncludeTitle) builder.AppendLine(project.Title).AppendLine();
        AppendSupplementText(builder, project, options, markdown: false);
        AppendChapters(builder, project, chapters, options, markdown: false);
        return builder.ToString().TrimEnd() + Environment.NewLine;
    }

    private static string BuildMarkdown(ProjectDocument project, IReadOnlyList<Chapter> chapters, AdvancedExportOptions options)
    {
        var builder = new StringBuilder();
        if (options.IncludeTitle) builder.Append("# ").AppendLine(project.Title).AppendLine();
        AppendSupplementText(builder, project, options, markdown: true);
        AppendChapters(builder, project, chapters, options, markdown: true);
        return builder.ToString().TrimEnd() + Environment.NewLine;
    }

    private static void AppendSupplementText(StringBuilder builder, ProjectDocument project, AdvancedExportOptions options, bool markdown)
    {
        if (options.IncludePremise && !string.IsNullOrWhiteSpace(project.Premise))
        {
            var premiseLabel = WorkTypeCatalog.Get(project.WorkType).PremiseLabel;
            builder.AppendLine(markdown ? $"## {premiseLabel}" : $"【{premiseLabel}】");
            builder.AppendLine(project.Premise).AppendLine();
        }
        if (options.IncludeOutline && project.Outline.Count > 0)
        {
            builder.AppendLine(markdown ? "## 总大纲" : "【总大纲】");
            foreach (var item in project.Outline)
                builder.Append(markdown ? "- **" : "- ").Append(item.Title).Append(markdown ? "**：" : "：").AppendLine(item.Description);
            builder.AppendLine();
        }
        if (options.IncludeCreativePlan)
        {
            var plan = project.CreativePlan;
            if (plan.Timeline.Count > 0)
            {
                builder.AppendLine(markdown ? "## 故事时间线" : "【故事时间线】");
                foreach (var item in plan.Timeline.OrderBy(item => item.SortOrder))
                    builder.Append("- ").Append(item.TimeLabel).Append(" · ").Append(item.Title).Append("：").AppendLine(item.Description);
                builder.AppendLine();
            }
            if (plan.Foreshadowing.Count > 0)
            {
                builder.AppendLine(markdown ? "## 伏笔管理" : "【伏笔管理】");
                foreach (var item in plan.Foreshadowing)
                    builder.Append("- ").Append(item.Title).Append("：").AppendLine(FormatForeshadowing(item));
                builder.AppendLine();
            }
            if (plan.CharacterArcs.Count > 0)
            {
                builder.AppendLine(markdown ? "## 角色弧" : "【角色弧】");
                foreach (var item in plan.CharacterArcs)
                    builder.Append("- ").Append(item.CharacterName).Append("：").Append(item.StartState).Append(" → ").Append(item.TurningPoint).Append(" → ").AppendLine(item.EndState);
                builder.AppendLine();
            }
        }
    }

    private static void AppendChapters(
        StringBuilder builder,
        ProjectDocument project,
        IReadOnlyList<Chapter> chapters,
        AdvancedExportOptions options,
        bool markdown)
    {
        var selectedIds = chapters.Select(chapter => chapter.Id).ToHashSet(StringComparer.Ordinal);
        var chapterNumber = 0;
        foreach (var volume in project.Volumes)
        {
            var volumeChapters = project.Chapters.Where(chapter =>
                chapter.VolumeId == volume.Id && selectedIds.Contains(chapter.Id)).ToList();
            if (volumeChapters.Count == 0) continue;
            builder.Append(markdown ? "## " : "【").Append(volume.Title).AppendLine(markdown ? string.Empty : "】").AppendLine();
            foreach (var chapter in volumeChapters)
            {
                chapterNumber++;
                builder.Append(markdown ? "### " : string.Empty).AppendLine(WorkTypeCatalog.FormatUnitHeading(project.WorkType, chapterNumber, chapter.Title)).AppendLine();
                if (options.IncludeOutline && OutlinePlanningService.SummarizeChapter(chapter.DetailedOutline).HasContent)
                {
                    var outlineLabel = WorkTypeCatalog.UnitOutlineLabel(project.WorkType);
                    builder.AppendLine(markdown ? $"#### {outlineLabel}" : $"【{outlineLabel}】");
                    foreach (var entry in ChapterOutlineEntries(chapter.DetailedOutline))
                        builder.Append(markdown ? "- **" : "- ").Append(entry.Label).Append(markdown ? "**：" : "：").AppendLine(entry.Value);
                    builder.AppendLine();
                }
                if (options.IncludeChapterNotes && !string.IsNullOrWhiteSpace(chapter.Note))
                {
                    builder.Append(markdown ? $"> {WorkTypeCatalog.UnitIntentLabel(project.WorkType)}：" : $"{WorkTypeCatalog.UnitIntentLabel(project.WorkType)}：").AppendLine(chapter.Note).AppendLine();
                }
                builder.AppendLine(chapter.Content).AppendLine();
            }
        }
    }

    private static async Task WriteTextAsync(string path, string content, CancellationToken cancellationToken)
    {
        var temporaryPath = path + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporaryPath, content, new UTF8Encoding(true), cancellationToken).ConfigureAwait(false);
            File.Move(temporaryPath, path, true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    private static async Task WriteDocxAsync(
        ProjectDocument project,
        IReadOnlyList<Chapter> chapters,
        AdvancedExportOptions options,
        string path,
        CancellationToken cancellationToken)
    {
        var temporaryPath = path + ".tmp";
        try
        {
            await using (var stream = File.Create(temporaryPath))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false, Encoding.UTF8))
            {
                WriteXmlEntry(archive, "[Content_Types].xml", new XDocument(
                    new XElement(ContentTypesNs + "Types",
                        new XElement(ContentTypesNs + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                        new XElement(ContentTypesNs + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
                        new XElement(ContentTypesNs + "Override", new XAttribute("PartName", "/word/document.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml")),
                        new XElement(ContentTypesNs + "Override", new XAttribute("PartName", "/word/styles.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml")))));
                WriteXmlEntry(archive, "_rels/.rels", new XDocument(
                    new XElement(PackageRelationshipsNs + "Relationships",
                        new XElement(PackageRelationshipsNs + "Relationship",
                            new XAttribute("Id", "rId1"),
                            new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"),
                            new XAttribute("Target", "word/document.xml")))));
                WriteXmlEntry(archive, "word/styles.xml", BuildWordStyles());
                WriteXmlEntry(archive, "word/document.xml", BuildWordDocument(project, chapters, options));
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, path, true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    private static XDocument BuildWordDocument(ProjectDocument project, IReadOnlyList<Chapter> chapters, AdvancedExportOptions options)
    {
        var body = new XElement(WordNs + "body");
        if (options.IncludeTitle) body.Add(WordParagraph(project.Title, "Title"));
        if (options.IncludePremise && !string.IsNullOrWhiteSpace(project.Premise))
        {
            body.Add(WordParagraph(WorkTypeCatalog.Get(project.WorkType).PremiseLabel, "Heading1"));
            body.Add(WordParagraph(project.Premise));
        }
        if (options.IncludeOutline && project.Outline.Count > 0)
        {
            body.Add(WordParagraph("总大纲", "Heading1"));
            foreach (var item in project.Outline) body.Add(WordParagraph($"{item.Title}：{item.Description}"));
        }
        if (options.IncludeCreativePlan)
        {
            if (project.CreativePlan.Timeline.Count > 0)
            {
                body.Add(WordParagraph("故事时间线", "Heading1"));
                foreach (var item in project.CreativePlan.Timeline.OrderBy(item => item.SortOrder))
                    body.Add(WordParagraph($"{item.TimeLabel} · {item.Title}：{item.Description}"));
            }
            if (project.CreativePlan.Foreshadowing.Count > 0)
            {
                body.Add(WordParagraph("伏笔管理", "Heading1"));
                foreach (var item in project.CreativePlan.Foreshadowing)
                    body.Add(WordParagraph($"{item.Title}：{FormatForeshadowing(item)}"));
            }
            if (project.CreativePlan.CharacterArcs.Count > 0)
            {
                body.Add(WordParagraph("角色弧", "Heading1"));
                foreach (var item in project.CreativePlan.CharacterArcs)
                    body.Add(WordParagraph($"{item.CharacterName}：{item.StartState} → {item.TurningPoint} → {item.EndState}"));
            }
        }

        var selectedIds = chapters.Select(chapter => chapter.Id).ToHashSet(StringComparer.Ordinal);
        var chapterNumber = 0;
        foreach (var volume in project.Volumes)
        {
            var volumeChapters = project.Chapters.Where(chapter => chapter.VolumeId == volume.Id && selectedIds.Contains(chapter.Id)).ToList();
            if (volumeChapters.Count == 0) continue;
            body.Add(WordParagraph(volume.Title, "Heading1"));
            foreach (var chapter in volumeChapters)
            {
                body.Add(WordParagraph(WorkTypeCatalog.FormatUnitHeading(project.WorkType, ++chapterNumber, chapter.Title), "Heading2"));
                if (options.IncludeOutline && OutlinePlanningService.SummarizeChapter(chapter.DetailedOutline).HasContent)
                {
                    body.Add(WordParagraph(WorkTypeCatalog.UnitOutlineLabel(project.WorkType), "Heading2"));
                    foreach (var entry in ChapterOutlineEntries(chapter.DetailedOutline))
                        body.Add(WordParagraph($"{entry.Label}：{entry.Value}", "Note"));
                }
                if (options.IncludeChapterNotes && !string.IsNullOrWhiteSpace(chapter.Note))
                    body.Add(WordParagraph($"{WorkTypeCatalog.UnitIntentLabel(project.WorkType)}：{chapter.Note}", "Note"));
                foreach (var paragraph in SplitParagraphs(chapter.Content)) body.Add(WordParagraph(paragraph));
            }
        }
        body.Add(new XElement(WordNs + "sectPr",
            new XElement(WordNs + "pgSz", new XAttribute(WordNs + "w", "11906"), new XAttribute(WordNs + "h", "16838")),
            new XElement(WordNs + "pgMar", new XAttribute(WordNs + "top", "1440"), new XAttribute(WordNs + "right", "1440"), new XAttribute(WordNs + "bottom", "1440"), new XAttribute(WordNs + "left", "1440"))));
        return new XDocument(new XElement(WordNs + "document", new XAttribute(XNamespace.Xmlns + "w", WordNs), body));
    }

    private static XDocument BuildWordStyles() => new(
        new XElement(WordNs + "styles", new XAttribute(XNamespace.Xmlns + "w", WordNs),
            WordStyle("Normal", "正文", "22", false),
            WordStyle("Title", "标题", "36", true),
            WordStyle("Heading1", "一级标题", "30", true),
            WordStyle("Heading2", "二级标题", "26", true),
            WordStyle("Note", "章节意图", "19", false, "65736C")));

    private static XElement WordStyle(string id, string name, string size, bool bold, string? color = null)
    {
        var runProperties = new XElement(WordNs + "rPr",
            new XElement(WordNs + "rFonts", new XAttribute(WordNs + "ascii", "Microsoft YaHei"), new XAttribute(WordNs + "eastAsia", "Microsoft YaHei")),
            new XElement(WordNs + "sz", new XAttribute(WordNs + "val", size)));
        if (bold) runProperties.Add(new XElement(WordNs + "b"));
        if (color is not null) runProperties.Add(new XElement(WordNs + "color", new XAttribute(WordNs + "val", color)));
        return new XElement(WordNs + "style", new XAttribute(WordNs + "type", "paragraph"), new XAttribute(WordNs + "styleId", id),
            new XElement(WordNs + "name", new XAttribute(WordNs + "val", name)), runProperties);
    }

    private static XElement WordParagraph(string text, string? style = null)
    {
        var paragraph = new XElement(WordNs + "p");
        if (style is not null)
            paragraph.Add(new XElement(WordNs + "pPr", new XElement(WordNs + "pStyle", new XAttribute(WordNs + "val", style))));
        paragraph.Add(new XElement(WordNs + "r", new XElement(WordNs + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text ?? string.Empty)));
        return paragraph;
    }

    private static async Task WriteEpubAsync(
        ProjectDocument project,
        IReadOnlyList<Chapter> chapters,
        AdvancedExportOptions options,
        string path,
        CancellationToken cancellationToken)
    {
        var temporaryPath = path + ".tmp";
        try
        {
            await using (var stream = File.Create(temporaryPath))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false, Encoding.UTF8))
            {
                WriteTextEntry(archive, "mimetype", "application/epub+zip", CompressionLevel.NoCompression);
                WriteXmlEntry(archive, "META-INF/container.xml", new XDocument(
                    new XElement(EpubContainerNs + "container", new XAttribute("version", "1.0"),
                        new XElement(EpubContainerNs + "rootfiles", new XElement(EpubContainerNs + "rootfile", new XAttribute("full-path", "OEBPS/content.opf"), new XAttribute("media-type", "application/oebps-package+xml"))))));
                WriteTextEntry(archive, "OEBPS/styles.css", "body{font-family:serif;line-height:1.8;margin:6%;}h1,h2{line-height:1.35;}p{text-indent:2em;margin:.5em 0}.note{color:#65736c;font-size:.9em}");

                var chapterFiles = new List<(string Id, string FileName, string Title)>();
                if (options.IncludeTitle || options.IncludePremise || options.IncludeOutline || options.IncludeCreativePlan)
                {
                    chapterFiles.Add(("front", "front.xhtml", "作品信息"));
                    WriteXmlEntry(archive, "OEBPS/front.xhtml", BuildEpubFront(project, options));
                }
                for (var index = 0; index < chapters.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var chapter = chapters[index];
                    var fileName = $"text/chapter-{index + 1:000}.xhtml";
                    chapterFiles.Add(($"chapter-{index + 1}", fileName, chapter.Title));
                    WriteXmlEntry(archive, "OEBPS/" + fileName, BuildEpubChapter(project, chapter, index + 1, options));
                }
                WriteXmlEntry(archive, "OEBPS/nav.xhtml", BuildEpubNavigation(project, chapterFiles));
                WriteXmlEntry(archive, "OEBPS/content.opf", BuildEpubPackage(project, chapterFiles));
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, path, true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    private static XDocument BuildEpubChapter(ProjectDocument project, Chapter chapter, int chapterNumber, AdvancedExportOptions options)
    {
        var body = new XElement(XhtmlNs + "body", new XElement(XhtmlNs + "h1", WorkTypeCatalog.FormatUnitHeading(project.WorkType, chapterNumber, chapter.Title)));
        if (options.IncludeOutline && OutlinePlanningService.SummarizeChapter(chapter.DetailedOutline).HasContent)
        {
            body.Add(new XElement(XhtmlNs + "h2", WorkTypeCatalog.UnitOutlineLabel(project.WorkType)));
            body.Add(new XElement(XhtmlNs + "ul", ChapterOutlineEntries(chapter.DetailedOutline)
                .Select(entry => new XElement(XhtmlNs + "li", $"{entry.Label}：{entry.Value}"))));
        }
        if (options.IncludeChapterNotes && !string.IsNullOrWhiteSpace(chapter.Note))
            body.Add(new XElement(XhtmlNs + "p", new XAttribute("class", "note"), $"{WorkTypeCatalog.UnitIntentLabel(project.WorkType)}：{chapter.Note}"));
        foreach (var paragraph in SplitParagraphs(chapter.Content)) body.Add(new XElement(XhtmlNs + "p", paragraph));
        return BuildXhtmlDocument(chapter.Title, body, "../styles.css");
    }

    private static XDocument BuildEpubFront(ProjectDocument project, AdvancedExportOptions options)
    {
        var body = new XElement(XhtmlNs + "body");
        if (options.IncludeTitle) body.Add(new XElement(XhtmlNs + "h1", project.Title));
        if (options.IncludePremise && !string.IsNullOrWhiteSpace(project.Premise))
        {
            body.Add(new XElement(XhtmlNs + "h2", WorkTypeCatalog.Get(project.WorkType).PremiseLabel));
            body.Add(new XElement(XhtmlNs + "p", project.Premise));
        }
        if (options.IncludeOutline && project.Outline.Count > 0)
        {
            body.Add(new XElement(XhtmlNs + "h2", "总大纲"));
            body.Add(new XElement(XhtmlNs + "ul", project.Outline.Select(item => new XElement(XhtmlNs + "li", $"{item.Title}：{item.Description}"))));
        }
        if (options.IncludeCreativePlan)
        {
            if (project.CreativePlan.Timeline.Count > 0)
            {
                body.Add(new XElement(XhtmlNs + "h2", "故事时间线"));
                body.Add(new XElement(XhtmlNs + "ul", project.CreativePlan.Timeline.OrderBy(item => item.SortOrder).Select(item => new XElement(XhtmlNs + "li", $"{item.TimeLabel} · {item.Title}：{item.Description}"))));
            }
            if (project.CreativePlan.Foreshadowing.Count > 0)
            {
                body.Add(new XElement(XhtmlNs + "h2", "伏笔管理"));
                body.Add(new XElement(XhtmlNs + "ul", project.CreativePlan.Foreshadowing.Select(item => new XElement(XhtmlNs + "li", $"{item.Title}：{FormatForeshadowing(item)}"))));
            }
            if (project.CreativePlan.CharacterArcs.Count > 0)
            {
                body.Add(new XElement(XhtmlNs + "h2", "角色弧"));
                body.Add(new XElement(XhtmlNs + "ul", project.CreativePlan.CharacterArcs.Select(item => new XElement(XhtmlNs + "li", $"{item.CharacterName}：{item.StartState} → {item.TurningPoint} → {item.EndState}"))));
            }
        }
        return BuildXhtmlDocument(project.Title, body, "styles.css");
    }

    private static XDocument BuildEpubNavigation(ProjectDocument project, IEnumerable<(string Id, string FileName, string Title)> chapters)
    {
        XNamespace epub = "http://www.idpf.org/2007/ops";
        var list = new XElement(XhtmlNs + "ol", chapters.Select(chapter =>
            new XElement(XhtmlNs + "li", new XElement(XhtmlNs + "a", new XAttribute("href", chapter.FileName), chapter.Title))));
        var body = new XElement(XhtmlNs + "body", new XElement(XhtmlNs + "nav", new XAttribute(epub + "type", "toc"), new XElement(XhtmlNs + "h1", "目录"), list));
        return BuildXhtmlDocument(project.Title, body, "styles.css", epub);
    }

    private static XDocument BuildXhtmlDocument(string title, XElement body, string stylesheetHref, XNamespace? epub = null)
    {
        var html = new XElement(XhtmlNs + "html", new XAttribute(XNamespace.Xml + "lang", "zh-CN"));
        if (epub is not null) html.Add(new XAttribute(XNamespace.Xmlns + "epub", epub));
        html.Add(new XElement(XhtmlNs + "head",
            new XElement(XhtmlNs + "meta", new XAttribute("charset", "utf-8")),
            new XElement(XhtmlNs + "title", title),
            new XElement(XhtmlNs + "link", new XAttribute("rel", "stylesheet"), new XAttribute("href", stylesheetHref))));
        html.Add(body);
        return new XDocument(new XDocumentType("html", null, null, null), html);
    }

    private static XDocument BuildEpubPackage(ProjectDocument project, IReadOnlyList<(string Id, string FileName, string Title)> chapters)
    {
        var manifest = new XElement(OpfNs + "manifest",
            new XElement(OpfNs + "item", new XAttribute("id", "nav"), new XAttribute("href", "nav.xhtml"), new XAttribute("media-type", "application/xhtml+xml"), new XAttribute("properties", "nav")),
            new XElement(OpfNs + "item", new XAttribute("id", "css"), new XAttribute("href", "styles.css"), new XAttribute("media-type", "text/css")));
        foreach (var chapter in chapters)
            manifest.Add(new XElement(OpfNs + "item", new XAttribute("id", chapter.Id), new XAttribute("href", chapter.FileName), new XAttribute("media-type", "application/xhtml+xml")));
        var spine = new XElement(OpfNs + "spine", chapters.Select(chapter => new XElement(OpfNs + "itemref", new XAttribute("idref", chapter.Id))));
        return new XDocument(new XElement(OpfNs + "package", new XAttribute("version", "3.0"), new XAttribute("unique-identifier", "book-id"),
            new XElement(OpfNs + "metadata", new XAttribute(XNamespace.Xmlns + "dc", DcNs),
                new XElement(DcNs + "identifier", new XAttribute("id", "book-id"), $"urn:uuid:{project.Id}"),
                new XElement(DcNs + "title", project.Title),
                new XElement(DcNs + "language", "zh-CN"),
                new XElement(OpfNs + "meta", new XAttribute("property", "dcterms:modified"), DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"))),
            manifest,
            spine));
    }

    private static IEnumerable<string> SplitParagraphs(string text) =>
        (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n')
            .Select(paragraph => paragraph.Trim())
            .Where(paragraph => paragraph.Length > 0);

    private static IEnumerable<(string Label, string Value)> ChapterOutlineEntries(ChapterOutline outline)
    {
        var entries = new (string Label, string Value)[]
        {
            ("章节作用", outline.Purpose),
            ("本章概述", outline.Summary),
            ("视角人物", outline.PovCharacter),
            ("故事时间", outline.StoryTime),
            ("开场与切入", outline.Opening),
            ("冲突推进", outline.Development),
            ("关键转折", outline.TurningPoint),
            ("章末结果与钩子", outline.EndingHook),
        };
        return entries.Where(entry => !string.IsNullOrWhiteSpace(entry.Value));
    }

    private static string FormatForeshadowing(ForeshadowingItem item) => string.Join("；", new[]
    {
        string.IsNullOrWhiteSpace(item.Purpose) ? null : $"目的 {item.Purpose}",
        string.IsNullOrWhiteSpace(item.Setup) ? null : $"埋设 {item.Setup}",
        string.IsNullOrWhiteSpace(item.ReaderClue) ? null : $"读者线索 {item.ReaderClue}",
        string.IsNullOrWhiteSpace(item.Payoff) ? null : $"回收 {item.Payoff}",
        string.IsNullOrWhiteSpace(item.Notes) ? null : $"备注 {item.Notes}",
    }.Where(value => value is not null));

    private static void WriteXmlEntry(ZipArchive archive, string name, XDocument document) =>
        WriteTextEntry(archive, name, document.Declaration is null
            ? "<?xml version=\"1.0\" encoding=\"utf-8\"?>" + document.ToString(SaveOptions.DisableFormatting)
            : document.ToString(SaveOptions.DisableFormatting));

    private static void WriteTextEntry(ZipArchive archive, string name, string content, CompressionLevel compression = CompressionLevel.Optimal)
    {
        var entry = archive.CreateEntry(name, compression);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }
}
