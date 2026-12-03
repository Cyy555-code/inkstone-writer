using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

internal sealed class WorkspaceLibraryBackupDocument
{
    public const int CurrentFormatVersion = 2;
    public string Kind { get; set; } = "inkstone-workspace-backup";
    public int BackupFormatVersion { get; set; } = CurrentFormatVersion;
    public string WorkspaceId { get; set; } = string.Empty;
    public WorkspaceChangeStamp Head { get; set; } = new();
    public List<WorkspaceChangeStamp> Revisions { get; set; } = [];
    public LibraryDocument Library { get; set; } = new();
}

public sealed class ProjectStorage : IProjectStorage
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public ProjectStorage(string? dataDirectory = null)
    {
        DataDirectory = Path.GetFullPath(dataDirectory
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Inkstone"));
        ProjectFilePath = Path.Combine(DataDirectory, "project.json");
        LibraryFilePath = Path.Combine(DataDirectory, "library.json");
        ConfigFilePath = Path.Combine(DataDirectory, "ai-config.json");
        DeviceIdFilePath = Path.Combine(DataDirectory, "device-id.txt");
        WorkspaceDirectory = Path.Combine(DataDirectory, "Workspace");
        WorkspaceManifestPath = Path.Combine(WorkspaceDirectory, WorkspaceFormat.ManifestFileName);
        _workspaceStore = new WorkspaceStore(JsonOptions);
        var gateKey = DataDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        _workspaceGate = WorkspaceGates.GetOrAdd(gateKey, _ => new SemaphoreSlim(1, 1));
    }

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> WorkspaceGates = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly WorkspaceStore _workspaceStore;
    private readonly SemaphoreSlim _workspaceGate;

    public string DataDirectory { get; }
    public string ProjectFilePath { get; }
    public string LibraryFilePath { get; }
    public string ConfigFilePath { get; }
    public string DeviceIdFilePath { get; }
    public string WorkspaceDirectory { get; }
    public string WorkspaceManifestPath { get; }
    public Exception? LastMigrationError { get; private set; }

    public async Task<LibraryDocument> LoadLibraryAsync(CancellationToken cancellationToken = default)
    {
        await _workspaceGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _workspaceStore.RecoverInterruptedCommit(WorkspaceDirectory);
            if (Directory.Exists(WorkspaceDirectory))
                return await _workspaceStore.LoadAsync(
                    WorkspaceDirectory,
                    GetOrCreateDeviceId(),
                    cancellationToken).ConfigureAwait(false);

            var library = await LoadLegacyLibraryAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (!Directory.Exists(WorkspaceDirectory))
                    await CreateWorkspaceAsync(library, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                LastMigrationError = error;
            }
            return library;
        }
        finally
        {
            _workspaceGate.Release();
        }
    }

    private async Task<LibraryDocument> LoadLegacyLibraryAsync(CancellationToken cancellationToken)
    {
        if (File.Exists(LibraryFilePath))
        {
            try
            {
                await using var stream = File.OpenRead(LibraryFilePath);
                var library = await JsonSerializer.DeserializeAsync<LibraryDocument>(stream, JsonOptions, cancellationToken);
                if (library is not null) return NormalizeLibrary(library);
            }
            catch (JsonException)
            {
                // Fall back to the last single-project file when the library cannot be read.
            }
        }

        return LibraryDocument.FromProject(await LoadProjectAsync(cancellationToken));
    }

    public async Task SaveLibraryAsync(LibraryDocument library, CancellationToken cancellationToken = default)
    {
        await _workspaceGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(DataDirectory);
            _workspaceStore.RecoverInterruptedCommit(WorkspaceDirectory);
            TouchLibrary(library);
            if (!Directory.Exists(WorkspaceDirectory))
            {
                await CreateWorkspaceAsync(library, cancellationToken).ConfigureAwait(false);
                return;
            }
            await _workspaceStore.SaveAsync(WorkspaceDirectory, library, GetOrCreateDeviceId(), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _workspaceGate.Release();
        }
    }

    internal async Task AdoptWorkspaceAsync(
        LibraryDocument library,
        string workspaceId,
        WorkspaceChangeStamp incomingHead,
        CancellationToken cancellationToken = default)
    {
        await _workspaceGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(DataDirectory);
            _workspaceStore.RecoverInterruptedCommit(WorkspaceDirectory);
            await _workspaceStore.AdoptAsync(
                WorkspaceDirectory,
                library,
                workspaceId,
                incomingHead,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _workspaceGate.Release();
        }
    }

    private async Task RestoreWorkspaceAsync(
        LibraryDocument library,
        string workspaceId,
        WorkspaceChangeStamp head,
        IReadOnlyList<WorkspaceChangeStamp> revisions,
        CancellationToken cancellationToken)
    {
        await _workspaceGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(DataDirectory);
            _workspaceStore.RecoverInterruptedCommit(WorkspaceDirectory);
            await _workspaceStore.AdoptAsync(
                WorkspaceDirectory,
                library,
                workspaceId,
                head,
                revisions,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _workspaceGate.Release();
        }
    }

    public void SaveLibrary(LibraryDocument library)
    {
        _workspaceGate.Wait();
        try
        {
            Directory.CreateDirectory(DataDirectory);
            _workspaceStore.RecoverInterruptedCommit(WorkspaceDirectory);
            TouchLibrary(library);
            if (!Directory.Exists(WorkspaceDirectory))
            {
                CreateWorkspace(library);
                return;
            }
            _workspaceStore.Save(WorkspaceDirectory, library, GetOrCreateDeviceId());
        }
        finally
        {
            _workspaceGate.Release();
        }
    }

    public async Task<ProjectDocument> LoadProjectAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(ProjectFilePath)) return ProjectDocument.CreateSample();

        try
        {
            await using var stream = File.OpenRead(ProjectFilePath);
            var project = await JsonSerializer.DeserializeAsync<ProjectDocument>(stream, JsonOptions, cancellationToken);
            return project is null ? ProjectDocument.CreateSample() : NormalizeProject(project);
        }
        catch (JsonException)
        {
            return ProjectDocument.CreateSample();
        }
    }

    public async Task SaveProjectAsync(ProjectDocument project, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(DataDirectory);
        project.UpdatedAt = DateTimeOffset.Now;
        await WriteAtomicallyAsync(ProjectFilePath, JsonSerializer.Serialize(project, JsonOptions), cancellationToken);
    }

    public void SaveProject(ProjectDocument project)
    {
        Directory.CreateDirectory(DataDirectory);
        project.UpdatedAt = DateTimeOffset.Now;
        WriteAtomically(ProjectFilePath, JsonSerializer.Serialize(project, JsonOptions));
    }

    public async Task<AiConfig> LoadAiConfigAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(ConfigFilePath)) return new AiConfig();
        try
        {
            await using var stream = File.OpenRead(ConfigFilePath);
            var config = await JsonSerializer.DeserializeAsync<AiConfig>(stream, JsonOptions, cancellationToken) ?? new AiConfig();
            if (string.Equals(config.Provider, "DeepSeek", StringComparison.OrdinalIgnoreCase)
                && string.Equals(config.Model, "deepseek-v4flash", StringComparison.OrdinalIgnoreCase))
                config.Model = AiConfig.DefaultDeepSeekModel;
            config.AutoReviewIntervalMinutes = AiConfig.NormalizeAutoReviewInterval(config.AutoReviewIntervalMinutes);
            config.Pricing = AiPricingConfig.Normalize(config.Pricing);
            config.TaskProfiles = AiTaskProfiles.Normalize(config.TaskProfiles);
            return config;
        }
        catch (JsonException)
        {
            return new AiConfig();
        }
    }

    public async Task SaveAiConfigAsync(AiConfig config, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(DataDirectory);
        config.AutoReviewIntervalMinutes = AiConfig.NormalizeAutoReviewInterval(config.AutoReviewIntervalMinutes);
        config.Pricing = AiPricingConfig.Normalize(config.Pricing);
        config.TaskProfiles = AiTaskProfiles.Normalize(config.TaskProfiles);
        await WriteAtomicallyAsync(ConfigFilePath, JsonSerializer.Serialize(config, JsonOptions), cancellationToken);
    }

    public async Task ExportBackupAsync(ProjectDocument project, string path, CancellationToken cancellationToken = default) =>
        await File.WriteAllTextAsync(path, SerializeForBackup(project), new UTF8Encoding(true), cancellationToken);

    public async Task<ProjectDocument> ImportBackupAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = File.OpenRead(path);
        var project = await JsonSerializer.DeserializeAsync<ProjectDocument>(stream, JsonOptions, cancellationToken)
            ?? throw new InvalidDataException("备份文件中没有项目数据。");
        if (project.Chapters is null || project.Chapters.Count == 0) throw new InvalidDataException("备份文件中没有章节数据。");
        return NormalizeProject(project);
    }

    public async Task ExportLibraryBackupAsync(LibraryDocument library, string path, CancellationToken cancellationToken = default)
    {
        TouchLibrary(library);
        await WriteAtomicallyAsync(path, JsonSerializer.Serialize(library, JsonOptions), cancellationToken);
    }

    public async Task<LibraryDocument> ImportLibraryBackupAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = File.OpenRead(path);
        var library = await JsonSerializer.DeserializeAsync<LibraryDocument>(stream, JsonOptions, cancellationToken)
            ?? throw new InvalidDataException("版本文件中没有书库数据。");
        return NormalizeLibrary(library);
    }

    internal async Task ExportWorkspaceBackupAsync(
        LibraryDocument library,
        string path,
        CancellationToken cancellationToken = default)
    {
        await _workspaceGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var backupLibrary = JsonSerializer.Deserialize<LibraryDocument>(
                    JsonSerializer.Serialize(library, JsonOptions), JsonOptions)
                ?? throw new InvalidDataException("无法创建书库安全版本。");
            TouchLibrary(backupLibrary);

            string workspaceId;
            WorkspaceChangeStamp head;
            List<WorkspaceChangeStamp> revisions;
            if (Directory.Exists(WorkspaceDirectory))
            {
                _workspaceStore.RecoverInterruptedCommit(WorkspaceDirectory);
                (workspaceId, head) = await _workspaceStore.ReadHeadAsync(
                    WorkspaceDirectory, cancellationToken).ConfigureAwait(false);
                revisions = (await _workspaceStore.ReadRevisionChainAsync(
                        WorkspaceDirectory, head.RevisionId, cancellationToken).ConfigureAwait(false))
                    .ToList();
            }
            else
            {
                workspaceId = Guid.NewGuid().ToString("N");
                head = new WorkspaceChangeStamp();
                revisions = [];
            }

            var contentHash = _workspaceStore.ComputeContentHash(backupLibrary);
            if (!string.Equals(contentHash, head.ContentHash, StringComparison.OrdinalIgnoreCase))
            {
                head = new WorkspaceChangeStamp
                {
                    RevisionId = Guid.NewGuid().ToString("N"),
                    ParentRevisionId = revisions.FirstOrDefault()?.RevisionId ?? string.Empty,
                    DeviceId = GetOrCreateDeviceId(),
                    ContentHash = contentHash,
                    CreatedAt = DateTimeOffset.Now,
                };
                revisions.Insert(0, head);
            }

            var document = new WorkspaceLibraryBackupDocument
            {
                WorkspaceId = workspaceId,
                Head = head,
                Revisions = revisions,
                Library = backupLibrary,
            };
            await WriteAtomicallyAsync(
                path, JsonSerializer.Serialize(document, JsonOptions), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _workspaceGate.Release();
        }
    }

    internal async Task<LibraryDocument> RestoreWorkspaceBackupAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        await using var stream = File.OpenRead(path);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!json.RootElement.TryGetProperty(nameof(WorkspaceLibraryBackupDocument.BackupFormatVersion), out _))
        {
            var legacy = await ImportLibraryBackupAsync(path, cancellationToken).ConfigureAwait(false);
            await SaveLibraryAsync(legacy, cancellationToken).ConfigureAwait(false);
            return legacy;
        }

        var document = json.RootElement.Deserialize<WorkspaceLibraryBackupDocument>(JsonOptions)
            ?? throw new InvalidDataException("安全版本中没有书库数据。");
        if (!string.Equals(document.Kind, "inkstone-workspace-backup", StringComparison.Ordinal)
            || document.BackupFormatVersion <= 0)
            throw new InvalidDataException("安全版本格式无效。");
        if (document.BackupFormatVersion > WorkspaceLibraryBackupDocument.CurrentFormatVersion)
            throw new NotSupportedException(
                $"安全版本格式 {document.BackupFormatVersion} 高于当前支持的 {WorkspaceLibraryBackupDocument.CurrentFormatVersion}。");
        if (string.IsNullOrWhiteSpace(document.WorkspaceId)
            || document.Head is null
            || string.IsNullOrWhiteSpace(document.Head.RevisionId)
            || string.IsNullOrWhiteSpace(document.Head.ContentHash)
            || document.Library is null
            || (document.BackupFormatVersion >= 2
                && document.Revisions is not { Count: > 0 }))
            throw new InvalidDataException("安全版本缺少书库修订信息。");

        var library = NormalizeLibrary(document.Library);
        var contentHash = _workspaceStore.ComputeContentHash(library);
        if (!string.Equals(contentHash, document.Head.ContentHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("安全版本内容与修订校验值不一致。");

        if (document.BackupFormatVersion >= 2)
        {
            await RestoreWorkspaceAsync(
                library,
                document.WorkspaceId,
                document.Head,
                document.Revisions,
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            // Version 1 stored only the head stamp. Restore it as a readable baseline instead of
            // rejecting safety versions created by the previous release.
            await AdoptWorkspaceAsync(
                library,
                document.WorkspaceId,
                document.Head,
                cancellationToken).ConfigureAwait(false);
        }
        return library;
    }

    public static async Task ExportPlainTextAsync(ProjectDocument project, string path, CancellationToken cancellationToken = default)
    {
        var builder = new StringBuilder().AppendLine(project.Title).AppendLine();
        var chapterNumber = 0;
        var volumes = project.Volumes.Count > 0
            ? project.Volumes
            : [new Volume { Id = "legacy-volume", Title = "第一卷" }];
        foreach (var volume in volumes)
        {
            var chapters = project.Chapters
                .Where(chapter => chapter.VolumeId == volume.Id
                    || project.Volumes.Count == 0)
                .ToList();
            if (chapters.Count == 0) continue;

            builder.AppendLine(volume.Title).AppendLine();
            foreach (var chapter in chapters)
            {
                chapterNumber++;
                builder.AppendLine(WorkTypeCatalog.FormatUnitHeading(project.WorkType, chapterNumber, chapter.Title)).AppendLine();
                builder.AppendLine(chapter.Content).AppendLine().AppendLine();
            }
        }
        await File.WriteAllTextAsync(path, builder.ToString(), new UTF8Encoding(true), cancellationToken);
    }

    private static async Task WriteAtomicallyAsync(string path, string content, CancellationToken cancellationToken)
    {
        var temporaryPath = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(
                temporaryPath, content, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            File.Move(temporaryPath, path, true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    private static void WriteAtomically(string path, string content)
    {
        var temporaryPath = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporaryPath, content, new UTF8Encoding(false));
            File.Move(temporaryPath, path, true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    internal static LibraryDocument NormalizeLibrary(LibraryDocument library)
    {
        EnsureSupportedSchema(library.SchemaVersion, "书库");
        library.SchemaVersion = DocumentSchema.CurrentVersion;
        library.Projects ??= [];
        library.WritingStatistics ??= new WritingStatistics();
        WritingStatisticsService.Normalize(library.WritingStatistics);
        library.AiUsageStatistics ??= new AiUsageStatistics();
        AiUsageStatisticsService.Normalize(library.AiUsageStatistics);
        library.AiTasks ??= [];
        AiTaskCenterService.Normalize(library.AiTasks);
        library.Series ??= [];
        library.Series = library.Series
            .Where(series => series is not null)
            .ToList();
        var usedSeriesIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var series in library.Series)
        {
            if (string.IsNullOrWhiteSpace(series.Id) || !usedSeriesIds.Add(series.Id))
            {
                series.Id = Guid.NewGuid().ToString("N");
                usedSeriesIds.Add(series.Id);
            }
            NormalizeSeries(series);
        }
        library.Projects = library.Projects
            .Where(project => project is not null)
            .Select(NormalizeProject)
            .ToList();
        if (library.Projects.Count == 0) library.Projects.Add(ProjectDocument.CreateSample());
        ReconcileSeriesMembership(library);
        if (library.Projects.All(project => project.Id != library.ActiveProjectId))
            library.ActiveProjectId = library.Projects[0].Id;
        if (library.Series.All(series => series.Id != library.ActiveSeriesId))
        {
            library.ActiveSeriesId = library.Series.FirstOrDefault(series =>
                    series.Id == library.ActiveProject.SeriesId)?.Id
                ?? library.Series.FirstOrDefault()?.Id
                ?? string.Empty;
        }
        return library;
    }

    private static ProjectDocument NormalizeProject(ProjectDocument project)
    {
        EnsureSupportedSchema(project.SchemaVersion, "作品");
        project.SchemaVersion = DocumentSchema.CurrentVersion;
        if (string.IsNullOrWhiteSpace(project.Id)) project.Id = Guid.NewGuid().ToString("N");
        project.SeriesId ??= string.Empty;
        if (!Enum.IsDefined(project.WorkType)) project.WorkType = WorkType.Novel;
        project.Volumes ??= [];
        project.Chapters ??= [];
        project.DeletedChapters ??= [];
        project.Outline ??= [];
        project.ReviewByChapter ??= [];
        project.KnowledgeEntries ??= [];
        project.Inspirations ??= [];
        project.Profile ??= new NovelProfile();
        project.ProofreadingSettings ??= new ProofreadingSettings();
        project.CreativePlan ??= new CreativePlan();
        NormalizeNovelProfile(project.Profile);
        NormalizeProofreadingSettings(project.ProofreadingSettings);
        if (project.LastConsistencyReport is not null)
            project.LastConsistencyReport.Issues ??= [];
        project.Volumes = project.Volumes.Where(volume => volume is not null).ToList();
        if (project.Volumes.Count == 0) project.Volumes.Add(new Volume { Title = "第一卷" });
        for (var index = 0; index < project.Volumes.Count; index++)
        {
            var volume = project.Volumes[index];
            if (string.IsNullOrWhiteSpace(volume.Id)) volume.Id = Guid.NewGuid().ToString("N");
            if (string.IsNullOrWhiteSpace(volume.Title)) volume.Title = $"第{index + 1}卷";
        }

        var firstVolumeId = project.Volumes[0].Id;
        if (project.Chapters.Count == 0)
            project.Chapters.Add(new Chapter { Title = "第一章", VolumeId = firstVolumeId });
        var volumeIds = project.Volumes.Select(volume => volume.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var chapter in project.Chapters)
        {
            if (string.IsNullOrWhiteSpace(chapter.Id)) chapter.Id = Guid.NewGuid().ToString("N");
            if (!volumeIds.Contains(chapter.VolumeId)) chapter.VolumeId = firstVolumeId;
            chapter.TitleImageData ??= string.Empty;
            chapter.TitleImageMimeType ??= string.Empty;
            if (chapter.TitleImageData.Length > Chapter.MaxTitleImageDataLength)
            {
                chapter.TitleImageData = string.Empty;
                chapter.TitleImageMimeType = string.Empty;
            }
            chapter.DetailedOutline ??= new ChapterOutline();
            NormalizeChapterOutline(chapter.DetailedOutline);
            chapter.Scenes ??= [];
            foreach (var scene in chapter.Scenes)
            {
                if (string.IsNullOrWhiteSpace(scene.Id)) scene.Id = Guid.NewGuid().ToString("N");
                scene.Title = string.IsNullOrWhiteSpace(scene.Title) ? "未命名场景" : scene.Title.Trim();
                scene.PovCharacter ??= string.Empty;
                scene.Location ??= string.Empty;
                scene.StoryTime ??= string.Empty;
                scene.Goal ??= string.Empty;
                scene.Conflict ??= string.Empty;
                scene.Outcome ??= string.Empty;
                scene.Notes ??= string.Empty;
            }
            NormalizeChapterRevisionData(chapter);
        }

        NormalizeCreativePlan(project.CreativePlan, project.Chapters);

        var chapterIds = project.Chapters.Select(chapter => chapter.Id).ToHashSet(StringComparer.Ordinal);
        project.Outline = project.Outline.Where(item => item is not null).ToList();
        foreach (var item in project.Outline)
        {
            if (string.IsNullOrWhiteSpace(item.Id)) item.Id = Guid.NewGuid().ToString("N");
            item.Title = string.IsNullOrWhiteSpace(item.Title) ? "未命名情节点" : item.Title.Trim();
            item.Description = item.Description?.Trim() ?? string.Empty;
            item.ChapterId = chapterIds.Contains(item.ChapterId) ? item.ChapterId : string.Empty;
            if (!Enum.IsDefined(item.Stage)) item.Stage = OutlineStage.Setup;
            if (!Enum.IsDefined(item.Status)) item.Status = OutlineBeatStatus.Planned;
        }

        project.ReviewByChapter = project.ReviewByChapter
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Key))
            .ToDictionary(entry => entry.Key, entry => NormalizeReviewIssues(entry.Value), StringComparer.Ordinal);

        project.DeletedChapters = project.DeletedChapters
            .Where(entry => entry is not null && entry.Chapter is not null)
            .OrderByDescending(entry => entry.DeletedAt)
            .ToList();
        foreach (var entry in project.DeletedChapters)
        {
            if (string.IsNullOrWhiteSpace(entry.Id)) entry.Id = Guid.NewGuid().ToString("N");
            if (string.IsNullOrWhiteSpace(entry.Chapter.Id)) entry.Chapter.Id = Guid.NewGuid().ToString("N");
            entry.ReviewIssues = NormalizeReviewIssues(entry.ReviewIssues);
            entry.Chapter.DetailedOutline ??= new ChapterOutline();
            entry.Chapter.TitleImageData ??= string.Empty;
            entry.Chapter.TitleImageMimeType ??= string.Empty;
            if (entry.Chapter.TitleImageData.Length > Chapter.MaxTitleImageDataLength)
            {
                entry.Chapter.TitleImageData = string.Empty;
                entry.Chapter.TitleImageMimeType = string.Empty;
            }
            NormalizeChapterOutline(entry.Chapter.DetailedOutline);
            NormalizeChapterRevisionData(entry.Chapter);
        }

        project.KnowledgeEntries = NormalizeKnowledgeEntries(project.KnowledgeEntries);

        project.Inspirations = project.Inspirations
            .Where(item => item is not null)
            .OrderByDescending(item => item.CreatedAt)
            .ToList();
        foreach (var item in project.Inspirations)
        {
            if (string.IsNullOrWhiteSpace(item.Id)) item.Id = Guid.NewGuid().ToString("N");
            item.KnowledgeEntryIds ??= [];
        }

        if (project.Chapters.All(chapter => chapter.Id != project.ActiveChapterId))
            project.ActiveChapterId = project.Chapters[0].Id;
        project.ActiveVolumeId = project.ActiveChapter.VolumeId;
        return project;
    }

    private static List<ReviewIssue> NormalizeReviewIssues(List<ReviewIssue>? issues)
    {
        var normalized = issues?.Where(issue => issue is not null).ToList() ?? [];
        foreach (var issue in normalized)
        {
            if (string.IsNullOrWhiteSpace(issue.Id)) issue.Id = Guid.NewGuid().ToString("N");
            issue.Title ??= string.Empty;
            issue.Message ??= string.Empty;
            issue.Suggestion ??= string.Empty;
            issue.Excerpt ??= string.Empty;
            issue.Source = string.IsNullOrWhiteSpace(issue.Source) ? "local" : issue.Source.Trim();
            if (!Enum.IsDefined(issue.Decision)) issue.Decision = ReviewIssueDecision.Pending;
        }
        return normalized;
    }

    private static void NormalizeSeries(SeriesDocument series)
    {
        series.Name = string.IsNullOrWhiteSpace(series.Name) ? "未命名系列" : series.Name.Trim();
        series.Description = series.Description?.Trim() ?? string.Empty;
        series.ProjectIds = (series.ProjectIds ?? [])
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        series.KnowledgeEntries = NormalizeKnowledgeEntries(series.KnowledgeEntries);

        var knowledgeIds = series.KnowledgeEntries
            .Select(entry => entry.Id)
            .ToHashSet(StringComparer.Ordinal);
        series.Relationships = (series.Relationships ?? [])
            .Where(relationship => relationship is not null
                && !string.IsNullOrWhiteSpace(relationship.SourceEntryId)
                && !string.IsNullOrWhiteSpace(relationship.TargetEntryId)
                && relationship.SourceEntryId != relationship.TargetEntryId
                && knowledgeIds.Contains(relationship.SourceEntryId)
                && knowledgeIds.Contains(relationship.TargetEntryId))
            .ToList();
        var usedRelationshipIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var relationship in series.Relationships)
        {
            if (string.IsNullOrWhiteSpace(relationship.Id) || !usedRelationshipIds.Add(relationship.Id))
            {
                relationship.Id = Guid.NewGuid().ToString("N");
                usedRelationshipIds.Add(relationship.Id);
            }
            relationship.Label = relationship.Label?.Trim() ?? string.Empty;
            relationship.Notes = relationship.Notes?.Trim() ?? string.Empty;
            if (!Enum.IsDefined(relationship.Type)) relationship.Type = KnowledgeRelationshipType.Other;
        }
    }

    private static List<KnowledgeEntry> NormalizeKnowledgeEntries(List<KnowledgeEntry>? entries)
    {
        var result = (entries ?? [])
            .Where(entry => entry is not null)
            .ToList();
        var usedEntryIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in result)
        {
            if (string.IsNullOrWhiteSpace(entry.Id) || !usedEntryIds.Add(entry.Id))
            {
                entry.Id = Guid.NewGuid().ToString("N");
                usedEntryIds.Add(entry.Id);
            }
            entry.Name = entry.Name?.Trim() ?? string.Empty;
            entry.Summary = entry.Summary?.Trim() ?? string.Empty;
            entry.Notes = entry.Notes?.Trim() ?? string.Empty;
            entry.Aliases = (entry.Aliases ?? [])
                .Where(alias => !string.IsNullOrWhiteSpace(alias))
                .Select(alias => alias.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            entry.Tags = (entry.Tags ?? [])
                .Where(tag => !string.IsNullOrWhiteSpace(tag))
                .Select(tag => tag.Trim())
                .Where(tag => tag.Length <= 24)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(20)
                .ToList();
            entry.CustomFields = (entry.CustomFields ?? [])
                .Where(field => field is not null && !string.IsNullOrWhiteSpace(field.Name))
                .ToList();
            var usedFieldIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in entry.CustomFields)
            {
                if (string.IsNullOrWhiteSpace(field.Id) || !usedFieldIds.Add(field.Id))
                {
                    field.Id = Guid.NewGuid().ToString("N");
                    usedFieldIds.Add(field.Id);
                }
                field.Name = field.Name.Trim();
                field.Value = field.Value?.Trim() ?? string.Empty;
            }
            entry.RelatedChapterIds = (entry.RelatedChapterIds ?? [])
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            entry.AvatarImageData ??= string.Empty;
            entry.AvatarImageMimeType ??= string.Empty;
            if (entry.AvatarImageData.Length > KnowledgeEntry.MaxAvatarDataLength)
            {
                entry.AvatarImageData = string.Empty;
                entry.AvatarImageMimeType = string.Empty;
            }
            if (!Enum.IsDefined(entry.Type)) entry.Type = KnowledgeEntryType.Character;
        }
        return result;
    }

    private static void ReconcileSeriesMembership(LibraryDocument library)
    {
        var seriesById = library.Series.ToDictionary(series => series.Id, StringComparer.Ordinal);
        var projectsById = library.Projects.ToDictionary(project => project.Id, StringComparer.Ordinal);

        foreach (var project in library.Projects)
            if (!seriesById.ContainsKey(project.SeriesId)) project.SeriesId = string.Empty;

        foreach (var series in library.Series)
        {
            foreach (var projectId in series.ProjectIds)
            {
                if (projectsById.TryGetValue(projectId, out var project)
                    && string.IsNullOrWhiteSpace(project.SeriesId))
                    project.SeriesId = series.Id;
            }
        }

        foreach (var series in library.Series)
        {
            var members = library.Projects
                .Where(project => project.SeriesId == series.Id)
                .Select(project => project.Id)
                .ToHashSet(StringComparer.Ordinal);
            series.ProjectIds = series.ProjectIds
                .Where(members.Contains)
                .Concat(library.Projects
                    .Where(project => project.SeriesId == series.Id)
                    .Select(project => project.Id))
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }
    }

    private static void NormalizeChapterRevisionData(Chapter chapter)
    {
        chapter.Title = chapter.Title?.Trim() ?? "未命名章节";
        chapter.Content ??= string.Empty;
        chapter.Note ??= string.Empty;
        chapter.Annotations = (chapter.Annotations ?? [])
            .Where(annotation => annotation is not null)
            .ToList();
        foreach (var annotation in chapter.Annotations)
        {
            if (string.IsNullOrWhiteSpace(annotation.Id)) annotation.Id = Guid.NewGuid().ToString("N");
            annotation.Start = Math.Clamp(annotation.Start, 0, chapter.Content.Length);
            annotation.Length = Math.Clamp(annotation.Length, 0, chapter.Content.Length - annotation.Start);
            annotation.Quote ??= string.Empty;
            annotation.Note = annotation.Note?.Trim() ?? string.Empty;
            annotation.Color = string.IsNullOrWhiteSpace(annotation.Color) ? "Teal" : annotation.Color.Trim();
            if (annotation.Quote.Length == 0 && annotation.Length > 0)
                annotation.Quote = chapter.Content.Substring(annotation.Start, annotation.Length);
        }

        chapter.RevisionTasks = (chapter.RevisionTasks ?? [])
            .Where(task => task is not null)
            .ToList();
        foreach (var task in chapter.RevisionTasks)
        {
            if (string.IsNullOrWhiteSpace(task.Id)) task.Id = Guid.NewGuid().ToString("N");
            task.Title = task.Title?.Trim() ?? string.Empty;
            task.Note = task.Note?.Trim() ?? string.Empty;
            task.AnnotationId ??= string.Empty;
            task.Start = task.Start < 0 ? -1 : Math.Clamp(task.Start, 0, chapter.Content.Length);
            task.Length = task.Start < 0 ? 0 : Math.Clamp(task.Length, 0, chapter.Content.Length - task.Start);
        }

        chapter.Snapshots = (chapter.Snapshots ?? [])
            .Where(snapshot => snapshot is not null)
            .OrderByDescending(snapshot => snapshot.CreatedAt)
            .ToList();
        foreach (var snapshot in chapter.Snapshots)
        {
            if (string.IsNullOrWhiteSpace(snapshot.Id)) snapshot.Id = Guid.NewGuid().ToString("N");
            snapshot.Name = string.IsNullOrWhiteSpace(snapshot.Name) ? "未命名快照" : snapshot.Name.Trim();
            snapshot.Title ??= string.Empty;
            snapshot.Content ??= string.Empty;
            snapshot.Note = snapshot.Note?.Trim() ?? string.Empty;
            snapshot.WordCount = Math.Max(0, snapshot.WordCount);
        }
    }

    private static void NormalizeNovelProfile(NovelProfile profile)
    {
        profile.Author = profile.Author?.Trim() ?? string.Empty;
        profile.Genre = profile.Genre?.Trim() ?? string.Empty;
        profile.SerializationStatus = string.IsNullOrWhiteSpace(profile.SerializationStatus)
            ? "连载中"
            : profile.SerializationStatus.Trim();
        profile.Synopsis = profile.Synopsis?.Trim() ?? string.Empty;
        profile.TargetWordCount = Math.Clamp(profile.TargetWordCount, 0, NovelProfile.MaxTargetWordCount);
        if (profile.Deadline is { } deadline
            && (deadline.Year < 2000 || deadline.Year > 2200))
            profile.Deadline = null;
        profile.Tags ??= [];
        profile.Tags = profile.Tags
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Select(tag => tag.Trim())
            .Where(tag => tag.Length <= 24)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .ToList();
        profile.CoverImageData ??= string.Empty;
        profile.CoverImageMimeType ??= string.Empty;
        if (profile.CoverImageData.Length > NovelProfile.MaxCoverDataLength)
        {
            profile.CoverImageData = string.Empty;
            profile.CoverImageMimeType = string.Empty;
        }
    }

    private static void NormalizeProofreadingSettings(ProofreadingSettings settings)
    {
        settings.LongSentenceThreshold = ProofreadingSettings.NormalizeLongSentenceThreshold(settings.LongSentenceThreshold);
        settings.Dictionary ??= [];
        settings.Dictionary = settings.Dictionary
            .Where(entry => entry is not null && !string.IsNullOrWhiteSpace(entry.Term))
            .GroupBy(entry => (entry.Type, entry.Term.Trim()))
            .Select(group => group.First())
            .ToList();
        foreach (var entry in settings.Dictionary)
        {
            if (string.IsNullOrWhiteSpace(entry.Id)) entry.Id = Guid.NewGuid().ToString("N");
            entry.Term = entry.Term.Trim();
            entry.Replacement = entry.Replacement?.Trim() ?? string.Empty;
            entry.Note = entry.Note?.Trim() ?? string.Empty;
        }
    }

    private static void NormalizeCreativePlan(CreativePlan plan, IReadOnlyCollection<Chapter> chapters)
    {
        plan.Timeline ??= [];
        plan.Foreshadowing ??= [];
        plan.CharacterArcs ??= [];
        plan.Timeline = plan.Timeline.Where(item => item is not null).OrderBy(item => item.SortOrder).ToList();
        plan.Foreshadowing = plan.Foreshadowing.Where(item => item is not null).ToList();
        plan.CharacterArcs = plan.CharacterArcs.Where(item => item is not null).ToList();
        foreach (var item in plan.Timeline)
            if (string.IsNullOrWhiteSpace(item.Id)) item.Id = Guid.NewGuid().ToString("N");
        foreach (var item in plan.Foreshadowing)
        {
            if (string.IsNullOrWhiteSpace(item.Id)) item.Id = Guid.NewGuid().ToString("N");
            item.Title = string.IsNullOrWhiteSpace(item.Title) ? "未命名伏笔" : item.Title.Trim();
            item.Setup = item.Setup?.Trim() ?? string.Empty;
            item.Payoff = item.Payoff?.Trim() ?? string.Empty;
            item.Purpose = item.Purpose?.Trim() ?? string.Empty;
            item.ReaderClue = item.ReaderClue?.Trim() ?? string.Empty;
            item.Notes = item.Notes?.Trim() ?? string.Empty;
            if (!Enum.IsDefined(item.Status)) item.Status = PlanningItemStatus.Planned;
        }
        var chapterIds = chapters.Select(chapter => chapter.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var item in plan.Timeline)
            if (!chapterIds.Contains(item.ChapterId)) item.ChapterId = string.Empty;
        foreach (var item in plan.Foreshadowing)
        {
            if (!chapterIds.Contains(item.SetupChapterId)) item.SetupChapterId = string.Empty;
            if (!chapterIds.Contains(item.PayoffChapterId)) item.PayoffChapterId = string.Empty;
        }
        foreach (var item in plan.CharacterArcs)
        {
            if (string.IsNullOrWhiteSpace(item.Id)) item.Id = Guid.NewGuid().ToString("N");
            item.RelatedChapterIds ??= [];
        }
    }

    private static void NormalizeChapterOutline(ChapterOutline outline)
    {
        outline.Purpose = outline.Purpose?.Trim() ?? string.Empty;
        outline.Summary = outline.Summary?.Trim() ?? string.Empty;
        outline.PovCharacter = outline.PovCharacter?.Trim() ?? string.Empty;
        outline.StoryTime = outline.StoryTime?.Trim() ?? string.Empty;
        outline.Opening = outline.Opening?.Trim() ?? string.Empty;
        outline.Development = outline.Development?.Trim() ?? string.Empty;
        outline.TurningPoint = outline.TurningPoint?.Trim() ?? string.Empty;
        outline.EndingHook = outline.EndingHook?.Trim() ?? string.Empty;
        if (!Enum.IsDefined(outline.Status)) outline.Status = PlanningItemStatus.Planned;
    }

    private static void TouchLibrary(LibraryDocument library)
    {
        NormalizeLibrary(library);
        var now = DateTimeOffset.Now;
        library.SchemaVersion = DocumentSchema.CurrentVersion;
        library.UpdatedAt = now;
        library.ActiveProject.SchemaVersion = DocumentSchema.CurrentVersion;
        library.ActiveProject.UpdatedAt = now;
    }

    private static string SerializeForBackup(ProjectDocument project)
    {
        project.SchemaVersion = DocumentSchema.CurrentVersion;
        project.UpdatedAt = DateTimeOffset.Now;
        return JsonSerializer.Serialize(project, JsonOptions);
    }

    private static void EnsureSupportedSchema(int version, string documentName)
    {
        if (version > DocumentSchema.CurrentVersion)
            throw new InvalidDataException($"{documentName}数据版本 {version} 高于当前支持的 {DocumentSchema.CurrentVersion}。请升级砚台后再试。");
    }

    private async Task CreateWorkspaceAsync(LibraryDocument library, CancellationToken cancellationToken)
    {
        var stagingDirectory = Path.Combine(DataDirectory, $".workspace-migrating-{Guid.NewGuid():N}");
        try
        {
            await _workspaceStore.SaveAsync(stagingDirectory, library, GetOrCreateDeviceId(), cancellationToken).ConfigureAwait(false);
            var reloaded = await _workspaceStore.LoadAsync(stagingDirectory, cancellationToken).ConfigureAwait(false);
            _workspaceStore.ValidateRoundTrip(library, reloaded);
            Directory.Move(stagingDirectory, WorkspaceDirectory);
            LastMigrationError = null;
        }
        finally
        {
            TryDeleteStagingDirectory(stagingDirectory);
        }
    }

    private void CreateWorkspace(LibraryDocument library)
    {
        var stagingDirectory = Path.Combine(DataDirectory, $".workspace-migrating-{Guid.NewGuid():N}");
        try
        {
            _workspaceStore.Save(stagingDirectory, library, GetOrCreateDeviceId());
            var reloaded = _workspaceStore.LoadAsync(stagingDirectory).GetAwaiter().GetResult();
            _workspaceStore.ValidateRoundTrip(library, reloaded);
            Directory.Move(stagingDirectory, WorkspaceDirectory);
            LastMigrationError = null;
        }
        finally
        {
            TryDeleteStagingDirectory(stagingDirectory);
        }
    }

    private static void TryDeleteStagingDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    internal string GetOrCreateDeviceId()
    {
        if (File.Exists(DeviceIdFilePath))
        {
            var existing = File.ReadAllText(DeviceIdFilePath).Trim();
            if (Guid.TryParseExact(existing, "N", out _)) return existing;
        }

        Directory.CreateDirectory(DataDirectory);
        var deviceId = Guid.NewGuid().ToString("N");
        WriteAtomically(DeviceIdFilePath, deviceId);
        return deviceId;
    }
}
