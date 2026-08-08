using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public sealed class ManuscriptImportResult
{
    public required ProjectDocument Project { get; init; }
    public required string SourcePath { get; init; }
    public required string FormatLabel { get; init; }
    public required string EncodingLabel { get; init; }
    public int SourceCharacterCount { get; init; }
    public bool DetectedChapterHeadings { get; init; }
    public List<string> Warnings { get; init; } = [];
}

public static partial class ManuscriptImportService
{
    public const long MaxSourceFileSize = 100L * 1024 * 1024;
    public const int MaxSourceCharacters = 20_000_000;

    private static readonly HashSet<string> SupplementHeadings = new(StringComparer.OrdinalIgnoreCase)
    {
        "故事核心", "情节大纲", "故事时间线", "伏笔管理", "角色弧", "章节意图",
    };

    static ManuscriptImportService() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static async Task<ManuscriptImportResult> ImportAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("请选择要导入的稿件。", nameof(path));
        var file = new FileInfo(path);
        if (!file.Exists) throw new FileNotFoundException("找不到要导入的稿件。", path);
        if (file.Length <= 0) throw new InvalidDataException("稿件文件为空。");
        if (file.Length > MaxSourceFileSize) throw new InvalidDataException("稿件文件超过 100 MB，无法安全导入。");

        var extension = file.Extension.ToLowerInvariant();
        var title = Path.GetFileNameWithoutExtension(file.Name).Trim();
        IReadOnlyList<SourceLine> lines;
        string formatLabel;
        string encodingLabel;
        int characterCount;

        if (extension == ".docx")
        {
            lines = await ReadDocxAsync(path, cancellationToken).ConfigureAwait(false);
            formatLabel = "Word 文档";
            encodingLabel = "Office Open XML";
            characterCount = lines.Sum(line => line.Text.Length);
        }
        else if (extension is ".txt" or ".md" or ".markdown")
        {
            var decoded = await ReadTextAsync(path, cancellationToken).ConfigureAwait(false);
            lines = BuildTextLines(decoded.Text, extension is ".md" or ".markdown");
            formatLabel = extension is ".md" or ".markdown" ? "Markdown" : "纯文本";
            encodingLabel = decoded.EncodingLabel;
            characterCount = decoded.Text.Length;
        }
        else
        {
            throw new InvalidDataException("仅支持 TXT、Markdown 和 DOCX 稿件。");
        }

        if (characterCount > MaxSourceCharacters)
            throw new InvalidDataException("稿件内容超过 2,000 万字符，无法安全导入。");

        return ParseLines(lines, string.IsNullOrWhiteSpace(title) ? "导入的小说" : title, path,
            formatLabel, encodingLabel, characterCount);
    }

    public static ManuscriptImportResult ParseText(
        string content,
        string suggestedTitle,
        bool markdown = false)
    {
        content ??= string.Empty;
        if (content.Length > MaxSourceCharacters)
            throw new InvalidDataException("稿件内容超过 2,000 万字符，无法安全导入。");
        return ParseLines(BuildTextLines(content, markdown), suggestedTitle, string.Empty,
            markdown ? "Markdown" : "纯文本", "UTF-8", content.Length);
    }

    private static ManuscriptImportResult ParseLines(
        IReadOnlyList<SourceLine> lines,
        string suggestedTitle,
        string sourcePath,
        string formatLabel,
        string encodingLabel,
        int characterCount)
    {
        var project = new ProjectDocument
        {
            Title = string.IsNullOrWhiteSpace(suggestedTitle) ? "导入的小说" : suggestedTitle.Trim(),
            Profile = new NovelProfile(),
        };
        var defaultVolume = new Volume { Title = "第一卷" };
        project.Volumes.Add(defaultVolume);
        var currentVolume = defaultVolume;
        Chapter? currentChapter = null;
        var content = new StringBuilder();
        var detectedChapterHeadings = false;
        var consumedDocumentTitle = false;

        void FlushChapter()
        {
            if (currentChapter is null) return;
            currentChapter.Content = content.ToString().Trim('\r', '\n');
            project.Chapters.Add(currentChapter);
            currentChapter = null;
            content.Clear();
        }

        void EnsureContentChapter()
        {
            currentChapter ??= new Chapter { Title = "正文", VolumeId = currentVolume.Id };
        }

        foreach (var sourceLine in lines)
        {
            var line = sourceLine.Text;
            var heading = CleanHeading(line);
            if (sourceLine.HeadingLevel == 1
                && !consumedDocumentTitle
                && currentChapter is null
                && project.Chapters.Count == 0
                && content.Length == 0
                && !TryVolumeHeading(heading, out _)
                && !TryChapterHeading(heading, out _))
            {
                project.Title = heading.Length == 0 ? project.Title : heading;
                consumedDocumentTitle = true;
                continue;
            }

            if (TryVolumeHeading(heading, out var volumeTitle))
            {
                FlushChapter();
                if (project.Volumes.Count == 1
                    && ReferenceEquals(currentVolume, defaultVolume)
                    && project.Chapters.Count == 0)
                {
                    defaultVolume.Title = volumeTitle;
                }
                else
                {
                    currentVolume = new Volume { Title = volumeTitle };
                    project.Volumes.Add(currentVolume);
                }
                currentVolume = project.Volumes[^1];
                continue;
            }

            var isGenericDocumentHeading = sourceLine.HeadingLevel > 0
                && !SupplementHeadings.Contains(heading)
                && !(sourceLine.HeadingLevel == 1 && !consumedDocumentTitle);
            if (TryChapterHeading(heading, out var chapterTitle) || isGenericDocumentHeading)
            {
                FlushChapter();
                currentChapter = new Chapter
                {
                    Title = chapterTitle.Length > 0 ? chapterTitle : heading,
                    VolumeId = currentVolume.Id,
                };
                detectedChapterHeadings = true;
                continue;
            }

            if (currentChapter is not null && TryChapterNote(line, out var note))
            {
                currentChapter.Note = note;
                continue;
            }

            if (currentChapter is null && string.IsNullOrWhiteSpace(line))
                continue;

            EnsureContentChapter();
            content.AppendLine(line);
        }

        FlushChapter();
        if (project.Chapters.Count == 0)
            project.Chapters.Add(new Chapter { Title = "正文", VolumeId = currentVolume.Id });

        var usedVolumeIds = project.Chapters.Select(chapter => chapter.VolumeId).ToHashSet(StringComparer.Ordinal);
        project.Volumes = project.Volumes.Where(volume => usedVolumeIds.Contains(volume.Id)).ToList();
        project.ActiveChapterId = project.Chapters[0].Id;
        project.ActiveVolumeId = project.Chapters[0].VolumeId;

        var warnings = new List<string>();
        if (!detectedChapterHeadings)
            warnings.Add("未检测到明确的章节标题，稿件已完整保留为单章。");
        if (project.Chapters.Any(chapter => string.IsNullOrWhiteSpace(chapter.Content)))
            warnings.Add("部分章节没有正文，请在预览中确认是否需要导入。");

        return new ManuscriptImportResult
        {
            Project = project,
            SourcePath = sourcePath,
            FormatLabel = formatLabel,
            EncodingLabel = encodingLabel,
            SourceCharacterCount = characterCount,
            DetectedChapterHeadings = detectedChapterHeadings,
            Warnings = warnings,
        };
    }

    private static IReadOnlyList<SourceLine> BuildTextLines(string content, bool markdown)
    {
        var normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        return normalized.Split('\n').Select(line =>
        {
            if (!markdown) return new SourceLine(line, 0);
            var match = MarkdownHeadingRegex().Match(line);
            return match.Success
                ? new SourceLine(match.Groups[2].Value.Trim(), match.Groups[1].Value.Length)
                : new SourceLine(line, 0);
        }).ToList();
    }

    private static async Task<DecodedText> ReadTextAsync(string path, CancellationToken cancellationToken)
    {
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        if (bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }))
            return new DecodedText(Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3), "UTF-8");
        if (bytes.AsSpan().StartsWith(new byte[] { 0xFF, 0xFE }))
            return new DecodedText(Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2), "UTF-16 LE");
        if (bytes.AsSpan().StartsWith(new byte[] { 0xFE, 0xFF }))
            return new DecodedText(Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2), "UTF-16 BE");

        try
        {
            return new DecodedText(new UTF8Encoding(false, true).GetString(bytes), "UTF-8");
        }
        catch (DecoderFallbackException)
        {
            var gb18030 = Encoding.GetEncoding("GB18030", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            try { return new DecodedText(gb18030.GetString(bytes), "GB18030 / GBK"); }
            catch (DecoderFallbackException) { throw new InvalidDataException("无法识别稿件编码，请将文件另存为 UTF-8 后重试。"); }
        }
    }

    private static async Task<IReadOnlyList<SourceLine>> ReadDocxAsync(
        string path,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
        var entry = archive.GetEntry("word/document.xml")
            ?? throw new InvalidDataException("Word 文档缺少正文内容。");
        if (entry.Length > MaxSourceFileSize)
            throw new InvalidDataException("Word 正文超过 100 MB，无法安全导入。");

        await using var documentStream = entry.Open();
        using var reader = XmlReader.Create(documentStream, new XmlReaderSettings
        {
            Async = true,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxSourceCharacters * 4L,
        });
        var document = await XDocument.LoadAsync(reader, LoadOptions.None, cancellationToken).ConfigureAwait(false);
        XNamespace word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var lines = new List<SourceLine>();
        foreach (var paragraph in document.Descendants(word + "p"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var builder = new StringBuilder();
            foreach (var node in paragraph.Descendants())
            {
                if (node.Name == word + "t") builder.Append(node.Value);
                else if (node.Name == word + "tab") builder.Append('\t');
                else if (node.Name == word + "br" || node.Name == word + "cr") builder.AppendLine();
            }
            var style = paragraph.Element(word + "pPr")?.Element(word + "pStyle")?.Attribute(word + "val")?.Value;
            lines.Add(new SourceLine(builder.ToString(), HeadingLevel(style)));
        }
        return lines;
    }

    private static int HeadingLevel(string? style)
    {
        if (string.IsNullOrWhiteSpace(style)) return 0;
        var match = HeadingStyleRegex().Match(style);
        return match.Success && int.TryParse(match.Groups[1].Value, out var level)
            ? Math.Clamp(level, 1, 6)
            : 0;
    }

    private static bool TryVolumeHeading(string heading, out string title)
    {
        var match = VolumeHeadingRegex().Match(heading);
        title = match.Success ? heading : string.Empty;
        return match.Success;
    }

    private static bool TryChapterHeading(string heading, out string title)
    {
        var match = ChapterHeadingRegex().Match(heading);
        if (!match.Success) match = SpecialChapterHeadingRegex().Match(heading);
        if (!match.Success)
        {
            title = string.Empty;
            return false;
        }
        var name = match.Groups["name"].Value.Trim();
        title = name.Length > 0 ? name : match.Groups["label"].Value.Trim();
        return true;
    }

    private static bool TryChapterNote(string line, out string note)
    {
        var normalized = line.Trim().TrimStart('>',' ');
        const string prefix = "章节意图：";
        if (!normalized.StartsWith(prefix, StringComparison.Ordinal))
        {
            note = string.Empty;
            return false;
        }
        note = normalized[prefix.Length..].Trim();
        return true;
    }

    private static string CleanHeading(string line) =>
        line.Trim().Trim('【', '】', '[', ']', '#').Trim();

    private sealed record SourceLine(string Text, int HeadingLevel);
    private sealed record DecodedText(string Text, string EncodingLabel);

    [GeneratedRegex(@"^\s*(#{1,6})\s+(.+?)\s*#*\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownHeadingRegex();

    [GeneratedRegex(@"^(?<label>(?:第[零〇一二三四五六七八九十百千万两0-9０-９]+[卷部篇集册季]|卷[零〇一二三四五六七八九十百千万两0-9０-９]+))(?:\s*[：:·\-—]\s*|\s+)?(?<name>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex VolumeHeadingRegex();

    [GeneratedRegex(@"^(?<label>第[零〇一二三四五六七八九十百千万两0-9０-９]+[章节回幕话])(?:\s*[：:·\-—]\s*|\s+)?(?<name>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex ChapterHeadingRegex();

    [GeneratedRegex(@"^(?<label>序章|楔子|引子|序言|前言|终章|尾声|后记|番外(?:\s*[零〇一二三四五六七八九十百千万两0-9０-９]+)?)(?:\s*[：:·\-—]\s*|\s+)?(?<name>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex SpecialChapterHeadingRegex();

    [GeneratedRegex(@"(?:Heading|标题)\s*([1-6])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HeadingStyleRegex();
}
