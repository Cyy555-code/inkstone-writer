using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

internal static class WorkspaceFormat
{
    public const int CurrentVersion = 2;
    public const string ManifestFileName = "manifest.json";
}

internal sealed class WorkspaceManifest
{
    public int FormatVersion { get; set; } = WorkspaceFormat.CurrentVersion;
    public int SchemaVersion { get; set; } = DocumentSchema.CurrentVersion;
    public string ActiveProjectId { get; set; } = string.Empty;
    public List<string> ProjectIds { get; set; } = [];
    public string ActiveSeriesId { get; set; } = string.Empty;
    public List<string> SeriesIds { get; set; } = [];
    public string WorkspaceId { get; set; } = string.Empty;
    public string HeadRevisionId { get; set; } = string.Empty;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

internal sealed class WorkspaceChangeStamp
{
    public string RevisionId { get; set; } = string.Empty;
    public string ParentRevisionId { get; set; } = string.Empty;
    public string DeviceId { get; set; } = string.Empty;
    public string ContentHash { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
}

internal sealed class WorkspaceProjectMetadata
{
    public int SchemaVersion { get; set; } = DocumentSchema.CurrentVersion;
    public string Id { get; set; } = string.Empty;
    public string SeriesId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Premise { get; set; } = string.Empty;
    public NovelProfile Profile { get; set; } = new();
    public string ActiveVolumeId { get; set; } = string.Empty;
    public string ActiveChapterId { get; set; } = string.Empty;
    public List<Volume> Volumes { get; set; } = [];
    public List<string> ChapterIds { get; set; } = [];
    public List<string> DeletedChapterIds { get; set; } = [];
    public List<OutlineBeat> Outline { get; set; } = [];
    public List<string> ReviewedChapterIds { get; set; } = [];
    public bool HasConsistencyReport { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

internal sealed class WorkspaceSeriesMetadata
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public List<string> ProjectIds { get; set; } = [];
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

internal sealed class WorkspaceTransactionJournal
{
    public List<WorkspaceTransactionEntry> Entries { get; set; } = [];
}

internal sealed class WorkspaceTransactionEntry
{
    public string RelativePath { get; set; } = string.Empty;
    public bool Existed { get; set; }
}

internal sealed class WorkspaceStore
{
    private const string TransactionJournalFileName = "journal.json";
    private const string TransactionCommittedFileName = "committed";
    private const string TransactionFilesDirectoryName = "files";
    private readonly JsonSerializerOptions _jsonOptions;

    public WorkspaceStore(JsonSerializerOptions jsonOptions)
    {
        _jsonOptions = jsonOptions;
    }

    public Task<LibraryDocument> LoadAsync(
        string root,
        CancellationToken cancellationToken = default) =>
        LoadAsync(root, repairDeviceId: null, cancellationToken);

    public async Task<LibraryDocument> LoadAsync(
        string root,
        string? repairDeviceId,
        CancellationToken cancellationToken = default)
    {
        RecoverInterruptedCommit(root);
        var manifestPath = Path.Combine(root, WorkspaceFormat.ManifestFileName);
        var manifest = await ReadRequiredAsync<WorkspaceManifest>(manifestPath, cancellationToken).ConfigureAwait(false);
        if (manifest.FormatVersion > WorkspaceFormat.CurrentVersion)
            throw new NotSupportedException(
                $"Workspace format {manifest.FormatVersion} is newer than supported version {WorkspaceFormat.CurrentVersion}.");
        if (manifest.FormatVersion <= 0)
            throw new InvalidDataException("Workspace format version is invalid.");
        if (manifest.ProjectIds is null || manifest.ProjectIds.Count == 0)
            throw new InvalidDataException("Workspace manifest does not contain any projects.");

        manifest.SeriesIds ??= [];
        EnsureUniqueIds(manifest.ProjectIds, "project");
        EnsureUniqueIds(manifest.SeriesIds, "series");
        var loadedWithCompatibilityDefaults = HasMissingCompatibilityFiles(root, manifest);
        var library = new LibraryDocument
        {
            SchemaVersion = manifest.SchemaVersion,
            ActiveProjectId = manifest.ActiveProjectId,
            ActiveSeriesId = manifest.ActiveSeriesId,
            UpdatedAt = manifest.UpdatedAt,
        };
        library.WritingStatistics = await ReadOptionalAsync<WritingStatistics>(
            Path.Combine(root, "writing-stats.json"), cancellationToken).ConfigureAwait(false) ?? new WritingStatistics();
        library.AiUsageStatistics = await ReadOptionalAsync<AiUsageStatistics>(
            Path.Combine(root, "ai-usage.json"), cancellationToken).ConfigureAwait(false) ?? new AiUsageStatistics();
        library.AiTasks = await ReadOptionalAsync<List<AiTaskRecord>>(
            Path.Combine(root, "ai-tasks.json"), cancellationToken).ConfigureAwait(false) ?? [];

        foreach (var seriesId in manifest.SeriesIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            library.Series.Add(await LoadSeriesAsync(root, seriesId, cancellationToken).ConfigureAwait(false));
        }

        foreach (var projectId in manifest.ProjectIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            library.Projects.Add(await LoadProjectAsync(root, projectId, cancellationToken).ConfigureAwait(false));
        }

        var normalized = ProjectStorage.NormalizeLibrary(library);
        if (string.IsNullOrWhiteSpace(manifest.WorkspaceId) || string.IsNullOrWhiteSpace(manifest.HeadRevisionId))
            throw new InvalidDataException("Workspace synchronization metadata is missing.");

        var head = await ReadRequiredAsync<WorkspaceChangeStamp>(
            GetRevisionPath(root, manifest.HeadRevisionId), cancellationToken).ConfigureAwait(false);
        if (!string.Equals(head.RevisionId, manifest.HeadRevisionId, StringComparison.Ordinal))
            throw new InvalidDataException("Workspace head revision does not match its manifest.");
        if (string.IsNullOrWhiteSpace(head.ContentHash))
            throw new InvalidDataException("Workspace head revision content hash is missing.");

        var contentHash = ComputeContentHash(normalized);
        if (manifest.FormatVersion < WorkspaceFormat.CurrentVersion)
        {
            if (string.IsNullOrWhiteSpace(repairDeviceId))
                throw new InvalidDataException("A device identity is required to upgrade this workspace format.");
            var migratedHead = new WorkspaceChangeStamp
            {
                RevisionId = Guid.NewGuid().ToString("N"),
                ParentRevisionId = head.RevisionId,
                DeviceId = repairDeviceId,
                ContentHash = contentHash,
            };
            var migratedFiles = BuildFileSet(
                root,
                normalized,
                migratedHead.DeviceId,
                manifest.WorkspaceId,
                migratedHead);
            await CommitFileSetAsync(root, migratedFiles, cancellationToken).ConfigureAwait(false);
            return normalized;
        }

        if (!string.Equals(contentHash, head.ContentHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Workspace content does not match its recorded synchronization revision.");
        if (loadedWithCompatibilityDefaults && !string.IsNullOrWhiteSpace(repairDeviceId))
            await SaveAsync(root, normalized, repairDeviceId, cancellationToken).ConfigureAwait(false);
        return normalized;
    }

    public void Save(string root, LibraryDocument library, string deviceId)
    {
        RecoverInterruptedCommit(root);
        var files = BuildFileSet(root, library, deviceId);
        Directory.CreateDirectory(root);
        CommitFileSet(root, files);
    }

    public async Task SaveAsync(
        string root,
        LibraryDocument library,
        string deviceId,
        CancellationToken cancellationToken = default)
    {
        RecoverInterruptedCommit(root);
        var files = BuildFileSet(root, library, deviceId);
        Directory.CreateDirectory(root);
        await CommitFileSetAsync(root, files, cancellationToken).ConfigureAwait(false);
    }

    public Task AdoptAsync(
        string root,
        LibraryDocument library,
        string workspaceId,
        WorkspaceChangeStamp incomingHead,
        CancellationToken cancellationToken = default) =>
        AdoptAsync(root, library, workspaceId, incomingHead, revisionHistory: null, cancellationToken);

    public async Task AdoptAsync(
        string root,
        LibraryDocument library,
        string workspaceId,
        WorkspaceChangeStamp incomingHead,
        IReadOnlyList<WorkspaceChangeStamp>? revisionHistory,
        CancellationToken cancellationToken = default)
    {
        RecoverInterruptedCommit(root);
        if (string.IsNullOrWhiteSpace(workspaceId))
            throw new InvalidDataException("The adopted workspace id is missing.");
        if (string.IsNullOrWhiteSpace(incomingHead.RevisionId)
            || string.IsNullOrWhiteSpace(incomingHead.ContentHash))
            throw new InvalidDataException("The adopted workspace revision is incomplete.");

        var contentHash = ComputeContentHash(library);
        if (!string.Equals(contentHash, incomingHead.ContentHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The adopted workspace content does not match its revision hash.");

        // A package carries content-hash ancestry but not every revision record. The adopted
        // head therefore becomes the new local baseline instead of retaining an unreadable parent.
        var committedHead = revisionHistory is { Count: > 0 }
            ? ValidateRevisionHistory(incomingHead, revisionHistory)
            : new WorkspaceChangeStamp
            {
                RevisionId = incomingHead.RevisionId,
                ParentRevisionId = string.Empty,
                DeviceId = incomingHead.DeviceId,
                ContentHash = incomingHead.ContentHash,
                CreatedAt = incomingHead.CreatedAt,
            };
        var files = BuildFileSet(root, library, committedHead.DeviceId, workspaceId, committedHead);
        if (revisionHistory is { Count: > 0 })
        {
            foreach (var revision in revisionHistory)
            {
                files[Path.Combine("changes", $"{GetSafePathSegment(revision.RevisionId)}.json")] =
                    JsonSerializer.Serialize(revision, _jsonOptions);
            }
        }
        Directory.CreateDirectory(root);
        await CommitFileSetAsync(root, files, cancellationToken).ConfigureAwait(false);
    }

    public void ValidateRoundTrip(LibraryDocument expected, LibraryDocument actual)
    {
        var expectedJson = JsonSerializer.Serialize(ProjectStorage.NormalizeLibrary(expected), _jsonOptions);
        var actualJson = JsonSerializer.Serialize(ProjectStorage.NormalizeLibrary(actual), _jsonOptions);
        if (!string.Equals(expectedJson, actualJson, StringComparison.Ordinal))
            throw new InvalidDataException("Workspace validation failed because the migrated data differs from the source library.");
    }

    public async Task<(string WorkspaceId, WorkspaceChangeStamp Head)> ReadHeadAsync(
        string root,
        CancellationToken cancellationToken = default)
    {
        var manifest = await ReadRequiredAsync<WorkspaceManifest>(
            Path.Combine(root, WorkspaceFormat.ManifestFileName), cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(manifest.WorkspaceId) || string.IsNullOrWhiteSpace(manifest.HeadRevisionId))
            throw new InvalidDataException("Workspace synchronization metadata is missing.");
        var head = await ReadRequiredAsync<WorkspaceChangeStamp>(
            GetRevisionPath(root, manifest.HeadRevisionId), cancellationToken).ConfigureAwait(false);
        if (!string.Equals(head.RevisionId, manifest.HeadRevisionId, StringComparison.Ordinal))
            throw new InvalidDataException("Workspace head revision does not match its manifest.");
        return (manifest.WorkspaceId, head);
    }

    public async Task<IReadOnlyList<WorkspaceChangeStamp>> ReadRevisionChainAsync(
        string root,
        string? headRevisionId = null,
        CancellationToken cancellationToken = default)
    {
        WorkspaceChangeStamp head;
        if (string.IsNullOrWhiteSpace(headRevisionId))
            (_, head) = await ReadHeadAsync(root, cancellationToken).ConfigureAwait(false);
        else
            head = await ReadRequiredAsync<WorkspaceChangeStamp>(
                GetRevisionPath(root, headRevisionId), cancellationToken).ConfigureAwait(false);

        var revisions = new List<WorkspaceChangeStamp>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var current = head;
        while (current is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!visited.Add(current.RevisionId))
                throw new InvalidDataException("Workspace revision history contains a cycle.");
            revisions.Add(current);
            if (string.IsNullOrWhiteSpace(current.ParentRevisionId)) break;
            current = await ReadRequiredAsync<WorkspaceChangeStamp>(
                GetRevisionPath(root, current.ParentRevisionId), cancellationToken).ConfigureAwait(false);
        }
        return revisions;
    }

    public string ComputeContentHash(LibraryDocument library)
    {
        var clone = JsonSerializer.Deserialize<LibraryDocument>(
            JsonSerializer.Serialize(ProjectStorage.NormalizeLibrary(library), _jsonOptions), _jsonOptions)
            ?? throw new InvalidDataException("Library content could not be normalized for synchronization.");
        clone.UpdatedAt = default;
        foreach (var project in clone.Projects) project.UpdatedAt = default;
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(clone, _jsonOptions)));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static WorkspaceChangeStamp ValidateRevisionHistory(
        WorkspaceChangeStamp incomingHead,
        IReadOnlyList<WorkspaceChangeStamp> revisions)
    {
        if (revisions.Count == 0)
            throw new InvalidDataException("Workspace revision history is empty.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var pathSegments = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < revisions.Count; index++)
        {
            var revision = revisions[index]
                ?? throw new InvalidDataException("Workspace revision history contains an empty entry.");
            if (string.IsNullOrWhiteSpace(revision.RevisionId)
                || string.IsNullOrWhiteSpace(revision.ContentHash)
                || !ids.Add(revision.RevisionId)
                || !pathSegments.Add(GetSafePathSegment(revision.RevisionId)))
                throw new InvalidDataException("Workspace revision history contains an invalid or duplicate revision.");
            var expectedParent = index + 1 < revisions.Count
                ? revisions[index + 1].RevisionId
                : string.Empty;
            if (!string.Equals(revision.ParentRevisionId, expectedParent, StringComparison.Ordinal))
                throw new InvalidDataException("Workspace revision history is incomplete or out of order.");
        }

        var head = revisions[0];
        if (!string.Equals(head.RevisionId, incomingHead.RevisionId, StringComparison.Ordinal)
            || !string.Equals(head.ContentHash, incomingHead.ContentHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Workspace backup head does not match its revision history.");
        return head;
    }

    private async Task<ProjectDocument> LoadProjectAsync(
        string root,
        string expectedProjectId,
        CancellationToken cancellationToken)
    {
        var projectRoot = GetProjectRoot(root, expectedProjectId);
        var metadata = await ReadRequiredAsync<WorkspaceProjectMetadata>(
            Path.Combine(projectRoot, "project.json"), cancellationToken).ConfigureAwait(false);
        if (!string.Equals(metadata.Id, expectedProjectId, StringComparison.Ordinal))
            throw new InvalidDataException($"Workspace project id mismatch for '{expectedProjectId}'.");

        metadata.ChapterIds ??= [];
        metadata.DeletedChapterIds ??= [];
        metadata.ReviewedChapterIds ??= [];
        EnsureUniqueIds(metadata.ChapterIds, $"chapter in project {expectedProjectId}");
        EnsureUniqueIds(metadata.DeletedChapterIds, $"recycled chapter in project {expectedProjectId}");
        EnsureUniqueIds(metadata.ReviewedChapterIds, $"review in project {expectedProjectId}");

        var project = new ProjectDocument
        {
            SchemaVersion = metadata.SchemaVersion,
            Id = metadata.Id,
            SeriesId = metadata.SeriesId,
            Title = metadata.Title,
            Premise = metadata.Premise,
            Profile = metadata.Profile ?? new NovelProfile(),
            ActiveVolumeId = metadata.ActiveVolumeId,
            ActiveChapterId = metadata.ActiveChapterId,
            Volumes = metadata.Volumes ?? [],
            Outline = metadata.Outline ?? [],
            UpdatedAt = metadata.UpdatedAt,
        };
        project.KnowledgeEntries = await ReadOptionalAsync<List<KnowledgeEntry>>(
            Path.Combine(projectRoot, "knowledge.json"), cancellationToken).ConfigureAwait(false) ?? [];
        project.Inspirations = await ReadOptionalAsync<List<InspirationItem>>(
            Path.Combine(projectRoot, "inspirations.json"), cancellationToken).ConfigureAwait(false) ?? [];
        project.ProofreadingSettings = await ReadOptionalAsync<ProofreadingSettings>(
            Path.Combine(projectRoot, "review-settings.json"), cancellationToken).ConfigureAwait(false) ?? new ProofreadingSettings();
        project.CreativePlan = await ReadOptionalAsync<CreativePlan>(
            Path.Combine(projectRoot, "planning.json"), cancellationToken).ConfigureAwait(false) ?? new CreativePlan();
        if (metadata.HasConsistencyReport)
        {
            project.LastConsistencyReport = await ReadRequiredAsync<ConsistencyReport>(
                Path.Combine(projectRoot, "consistency.json"), cancellationToken).ConfigureAwait(false);
        }

        foreach (var chapterId in metadata.ChapterIds)
        {
            var chapter = await ReadRequiredAsync<Chapter>(
                Path.Combine(projectRoot, "chapters", GetEntityFileName(chapterId)), cancellationToken).ConfigureAwait(false);
            if (!string.Equals(chapter.Id, chapterId, StringComparison.Ordinal))
                throw new InvalidDataException($"Workspace chapter id mismatch for '{chapterId}'.");
            project.Chapters.Add(chapter);
        }

        foreach (var deletedId in metadata.DeletedChapterIds)
        {
            var deleted = await ReadRequiredAsync<DeletedChapter>(
                Path.Combine(projectRoot, "recycle", GetEntityFileName(deletedId)), cancellationToken).ConfigureAwait(false);
            if (!string.Equals(deleted.Id, deletedId, StringComparison.Ordinal))
                throw new InvalidDataException($"Workspace recycle id mismatch for '{deletedId}'.");
            project.DeletedChapters.Add(deleted);
        }

        foreach (var chapterId in metadata.ReviewedChapterIds)
        {
            project.ReviewByChapter[chapterId] = await ReadRequiredAsync<List<ReviewIssue>>(
                Path.Combine(projectRoot, "reviews", GetEntityFileName(chapterId)), cancellationToken).ConfigureAwait(false);
        }

        return project;
    }

    private async Task<SeriesDocument> LoadSeriesAsync(
        string root,
        string expectedSeriesId,
        CancellationToken cancellationToken)
    {
        var seriesRoot = GetSeriesRoot(root, expectedSeriesId);
        var metadata = await ReadRequiredAsync<WorkspaceSeriesMetadata>(
            Path.Combine(seriesRoot, "series.json"), cancellationToken).ConfigureAwait(false);
        if (!string.Equals(metadata.Id, expectedSeriesId, StringComparison.Ordinal))
            throw new InvalidDataException($"Workspace series id mismatch for '{expectedSeriesId}'.");

        return new SeriesDocument
        {
            Id = metadata.Id,
            Name = metadata.Name,
            Description = metadata.Description,
            ProjectIds = metadata.ProjectIds ?? [],
            KnowledgeEntries = await ReadOptionalAsync<List<KnowledgeEntry>>(
                Path.Combine(seriesRoot, "knowledge.json"), cancellationToken).ConfigureAwait(false) ?? [],
            Relationships = await ReadOptionalAsync<List<KnowledgeRelationship>>(
                Path.Combine(seriesRoot, "relationships.json"), cancellationToken).ConfigureAwait(false) ?? [],
            UpdatedAt = metadata.UpdatedAt,
        };
    }

    private Dictionary<string, string> BuildFileSet(
        string root,
        LibraryDocument library,
        string deviceId,
        string? workspaceIdOverride = null,
        WorkspaceChangeStamp? headOverride = null)
    {
        ProjectStorage.NormalizeLibrary(library);
        EnsureUniqueIds(library.Projects.Select(project => project.Id), "project");

        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        files.Add(
            "writing-stats.json",
            JsonSerializer.Serialize(library.WritingStatistics, _jsonOptions));
        files.Add(
            "ai-usage.json",
            JsonSerializer.Serialize(library.AiUsageStatistics, _jsonOptions));
        files.Add(
            "ai-tasks.json",
            JsonSerializer.Serialize(library.AiTasks, _jsonOptions));
        foreach (var series in library.Series)
        {
            var seriesDirectory = Path.Combine("series", GetSafePathSegment(series.Id));
            files.Add(
                Path.Combine(seriesDirectory, "series.json"),
                JsonSerializer.Serialize(new WorkspaceSeriesMetadata
                {
                    Id = series.Id,
                    Name = series.Name,
                    Description = series.Description,
                    ProjectIds = series.ProjectIds,
                    UpdatedAt = series.UpdatedAt,
                }, _jsonOptions));
            files.Add(
                Path.Combine(seriesDirectory, "knowledge.json"),
                JsonSerializer.Serialize(series.KnowledgeEntries, _jsonOptions));
            files.Add(
                Path.Combine(seriesDirectory, "relationships.json"),
                JsonSerializer.Serialize(series.Relationships, _jsonOptions));
        }
        foreach (var project in library.Projects)
        {
            EnsureUniqueIds(project.Chapters.Select(chapter => chapter.Id), $"chapter in project {project.Id}");
            EnsureUniqueIds(project.DeletedChapters.Select(deleted => deleted.Id), $"recycled chapter in project {project.Id}");
            EnsureUniqueIds(project.ReviewByChapter.Keys, $"review in project {project.Id}");

            var projectDirectory = Path.Combine("projects", GetSafePathSegment(project.Id));
            foreach (var chapter in project.Chapters)
            {
                files.Add(
                    Path.Combine(projectDirectory, "chapters", GetEntityFileName(chapter.Id)),
                    JsonSerializer.Serialize(chapter, _jsonOptions));
            }

            foreach (var deleted in project.DeletedChapters)
            {
                files.Add(
                    Path.Combine(projectDirectory, "recycle", GetEntityFileName(deleted.Id)),
                    JsonSerializer.Serialize(deleted, _jsonOptions));
            }

            foreach (var review in project.ReviewByChapter)
            {
                files.Add(
                    Path.Combine(projectDirectory, "reviews", GetEntityFileName(review.Key)),
                    JsonSerializer.Serialize(review.Value ?? [], _jsonOptions));
            }

            files.Add(
                Path.Combine(projectDirectory, "knowledge.json"),
                JsonSerializer.Serialize(project.KnowledgeEntries, _jsonOptions));
            files.Add(
                Path.Combine(projectDirectory, "inspirations.json"),
                JsonSerializer.Serialize(project.Inspirations, _jsonOptions));
            files.Add(
                Path.Combine(projectDirectory, "review-settings.json"),
                JsonSerializer.Serialize(project.ProofreadingSettings, _jsonOptions));
            files.Add(
                Path.Combine(projectDirectory, "planning.json"),
                JsonSerializer.Serialize(project.CreativePlan, _jsonOptions));
            if (project.LastConsistencyReport is not null)
            {
                files.Add(
                    Path.Combine(projectDirectory, "consistency.json"),
                    JsonSerializer.Serialize(project.LastConsistencyReport, _jsonOptions));
            }

            var metadata = new WorkspaceProjectMetadata
            {
                SchemaVersion = project.SchemaVersion,
                Id = project.Id,
                SeriesId = project.SeriesId,
                Title = project.Title,
                Premise = project.Premise,
                Profile = project.Profile,
                ActiveVolumeId = project.ActiveVolumeId,
                ActiveChapterId = project.ActiveChapterId,
                Volumes = project.Volumes,
                ChapterIds = project.Chapters.Select(chapter => chapter.Id).ToList(),
                DeletedChapterIds = project.DeletedChapters.Select(deleted => deleted.Id).ToList(),
                Outline = project.Outline,
                ReviewedChapterIds = project.ReviewByChapter.Keys.ToList(),
                HasConsistencyReport = project.LastConsistencyReport is not null,
                UpdatedAt = project.UpdatedAt,
            };
            files.Add(
                Path.Combine(projectDirectory, "project.json"),
                JsonSerializer.Serialize(metadata, _jsonOptions));
        }

        var previousManifest = headOverride is null
            ? TryRead<WorkspaceManifest>(Path.Combine(root, WorkspaceFormat.ManifestFileName))
            : null;
        var previousHead = previousManifest is null || string.IsNullOrWhiteSpace(previousManifest.HeadRevisionId)
            ? null
            : TryRead<WorkspaceChangeStamp>(GetRevisionPath(root, previousManifest.HeadRevisionId));
        var contentHash = ComputeContentHash(library);
        var head = headOverride
            ?? (previousHead is not null
                && string.Equals(previousHead.ContentHash, contentHash, StringComparison.OrdinalIgnoreCase)
                    ? previousHead
                    : new WorkspaceChangeStamp
                    {
                        RevisionId = Guid.NewGuid().ToString("N"),
                        ParentRevisionId = previousHead?.RevisionId ?? string.Empty,
                        DeviceId = deviceId,
                        ContentHash = contentHash,
                    });
        files[Path.Combine("changes", $"{GetSafePathSegment(head.RevisionId)}.json")] =
            JsonSerializer.Serialize(head, _jsonOptions);
        files[Path.Combine("changes", "head.json")] = JsonSerializer.Serialize(head, _jsonOptions);

        var manifest = new WorkspaceManifest
        {
            FormatVersion = WorkspaceFormat.CurrentVersion,
            SchemaVersion = library.SchemaVersion,
            ActiveProjectId = library.ActiveProjectId,
            ProjectIds = library.Projects.Select(project => project.Id).ToList(),
            ActiveSeriesId = library.ActiveSeriesId,
            SeriesIds = library.Series.Select(series => series.Id).ToList(),
            WorkspaceId = !string.IsNullOrWhiteSpace(workspaceIdOverride)
                ? workspaceIdOverride
                : string.IsNullOrWhiteSpace(previousManifest?.WorkspaceId)
                    ? Guid.NewGuid().ToString("N")
                    : previousManifest.WorkspaceId,
            HeadRevisionId = head.RevisionId,
            UpdatedAt = library.UpdatedAt,
        };
        files.Add(WorkspaceFormat.ManifestFileName, JsonSerializer.Serialize(manifest, _jsonOptions));
        return files;
    }

    private static IEnumerable<KeyValuePair<string, string>> OrderedForCommit(Dictionary<string, string> files) =>
        files.Where(file => !string.Equals(file.Key, WorkspaceFormat.ManifestFileName, StringComparison.OrdinalIgnoreCase))
            .Append(files.Single(file => string.Equals(file.Key, WorkspaceFormat.ManifestFileName, StringComparison.OrdinalIgnoreCase)));

    private static bool HasMissingCompatibilityFiles(string root, WorkspaceManifest manifest)
    {
        if (!File.Exists(Path.Combine(root, "writing-stats.json"))
            || !File.Exists(Path.Combine(root, "ai-usage.json"))
            || !File.Exists(Path.Combine(root, "ai-tasks.json")))
            return true;

        foreach (var seriesId in manifest.SeriesIds)
        {
            var seriesRoot = GetSeriesRoot(root, seriesId);
            if (!File.Exists(Path.Combine(seriesRoot, "knowledge.json"))
                || !File.Exists(Path.Combine(seriesRoot, "relationships.json")))
                return true;
        }

        foreach (var projectId in manifest.ProjectIds)
        {
            var projectRoot = GetProjectRoot(root, projectId);
            if (!File.Exists(Path.Combine(projectRoot, "knowledge.json"))
                || !File.Exists(Path.Combine(projectRoot, "inspirations.json"))
                || !File.Exists(Path.Combine(projectRoot, "review-settings.json"))
                || !File.Exists(Path.Combine(projectRoot, "planning.json")))
                return true;
        }

        return false;
    }

    internal void RecoverInterruptedCommit(string root)
    {
        TryDeleteRetiredTransactions(root);
        var transactionRoot = GetTransactionRoot(root);
        if (!Directory.Exists(transactionRoot)) return;

        if (File.Exists(Path.Combine(transactionRoot, TransactionCommittedFileName)))
        {
            RetireTransaction(transactionRoot);
            return;
        }

        var journalPath = Path.Combine(transactionRoot, TransactionJournalFileName);
        if (!File.Exists(journalPath))
        {
            RetireTransaction(transactionRoot);
            return;
        }

        WorkspaceTransactionJournal journal;
        try
        {
            journal = JsonSerializer.Deserialize<WorkspaceTransactionJournal>(
                    File.ReadAllText(journalPath), _jsonOptions)
                ?? throw new InvalidDataException("Workspace transaction journal is empty.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Workspace transaction journal is invalid.", error);
        }

        foreach (var entry in journal.Entries)
        {
            var targetPath = ResolveRelativePath(root, entry.RelativePath);
            if (entry.Existed)
            {
                var backupPath = ResolveRelativePath(
                    Path.Combine(transactionRoot, TransactionFilesDirectoryName),
                    entry.RelativePath);
                if (!File.Exists(backupPath))
                    throw new InvalidDataException(
                        $"Workspace transaction backup is missing: {entry.RelativePath}");
                CopyFileAtomically(backupPath, targetPath);
            }
            else if (File.Exists(targetPath))
            {
                File.Delete(targetPath);
            }
        }

        RetireTransaction(transactionRoot);
    }

    private void CommitFileSet(string root, Dictionary<string, string> files)
    {
        var changedFiles = OrderedForCommit(files)
            .Where(file => IsChanged(Path.Combine(root, file.Key), file.Value))
            .ToList();
        if (changedFiles.Count == 0) return;

        var transactionRoot = PrepareTransaction(root, changedFiles);
        try
        {
            foreach (var file in changedFiles)
                WriteFileAtomically(Path.Combine(root, file.Key), file.Value);
            WriteFileAtomically(
                Path.Combine(transactionRoot, TransactionCommittedFileName),
                DateTimeOffset.UtcNow.ToString("O"));
        }
        catch
        {
            RecoverInterruptedCommit(root);
            throw;
        }

        TryRetireCommittedTransaction(transactionRoot);
    }

    private async Task CommitFileSetAsync(
        string root,
        Dictionary<string, string> files,
        CancellationToken cancellationToken)
    {
        var changedFiles = new List<KeyValuePair<string, string>>();
        foreach (var file in OrderedForCommit(files))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await IsChangedAsync(Path.Combine(root, file.Key), file.Value, cancellationToken).ConfigureAwait(false))
                changedFiles.Add(file);
        }
        if (changedFiles.Count == 0) return;

        var transactionRoot = PrepareTransaction(root, changedFiles);
        try
        {
            foreach (var file in changedFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await WriteFileAtomicallyAsync(
                    Path.Combine(root, file.Key), file.Value, cancellationToken).ConfigureAwait(false);
            }
            await WriteFileAtomicallyAsync(
                Path.Combine(transactionRoot, TransactionCommittedFileName),
                DateTimeOffset.UtcNow.ToString("O"),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            RecoverInterruptedCommit(root);
            throw;
        }

        TryRetireCommittedTransaction(transactionRoot);
    }

    private string PrepareTransaction(
        string root,
        IReadOnlyList<KeyValuePair<string, string>> changedFiles)
    {
        RecoverInterruptedCommit(root);
        var transactionRoot = GetTransactionRoot(root);
        var backupRoot = Path.Combine(transactionRoot, TransactionFilesDirectoryName);
        Directory.CreateDirectory(backupRoot);
        var journal = new WorkspaceTransactionJournal();
        try
        {
            foreach (var file in changedFiles)
            {
                var targetPath = ResolveRelativePath(root, file.Key);
                var existed = File.Exists(targetPath);
                journal.Entries.Add(new WorkspaceTransactionEntry
                {
                    RelativePath = file.Key,
                    Existed = existed,
                });
                if (!existed) continue;

                var backupPath = ResolveRelativePath(backupRoot, file.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
                File.Copy(targetPath, backupPath, true);
            }

            WriteFileAtomically(
                Path.Combine(transactionRoot, TransactionJournalFileName),
                JsonSerializer.Serialize(journal, _jsonOptions));
            return transactionRoot;
        }
        catch
        {
            TryRetireUnpreparedTransaction(transactionRoot);
            throw;
        }
    }

    private static bool IsChanged(string path, string content) =>
        !File.Exists(path) || !string.Equals(File.ReadAllText(path), content, StringComparison.Ordinal);

    private static async Task<bool> IsChangedAsync(
        string path,
        string content,
        CancellationToken cancellationToken) =>
        !File.Exists(path)
        || !string.Equals(
            await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false),
            content,
            StringComparison.Ordinal);

    private async Task<T> ReadRequiredAsync<T>(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path)) throw new InvalidDataException($"Workspace file is missing: {path}");
        await using var stream = File.OpenRead(path);
        try
        {
            return await JsonSerializer.DeserializeAsync<T>(stream, _jsonOptions, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException($"Workspace file is empty: {path}");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException($"Workspace file is invalid: {path}", error);
        }
    }

    private async Task<T?> ReadOptionalAsync<T>(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path)) return default;
        return await ReadRequiredAsync<T>(path, cancellationToken).ConfigureAwait(false);
    }

    private T? TryRead<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), _jsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string GetProjectRoot(string root, string projectId) =>
        Path.Combine(root, "projects", GetSafePathSegment(projectId));

    private static string GetSeriesRoot(string root, string seriesId) =>
        Path.Combine(root, "series", GetSafePathSegment(seriesId));

    private static string GetEntityFileName(string id) => $"{GetSafePathSegment(id)}.json";

    private static string GetRevisionPath(string root, string revisionId) =>
        Path.Combine(root, "changes", $"{GetSafePathSegment(revisionId)}.json");

    private static string GetSafePathSegment(string id)
    {
        if (!string.IsNullOrWhiteSpace(id)
            && id.Length <= 100
            && id.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
            return id;

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(id ?? string.Empty));
        return $"id-{Convert.ToHexString(bytes).ToLowerInvariant()}";
    }

    private static void EnsureUniqueIds(IEnumerable<string> ids, string entityName)
    {
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in ids)
        {
            if (string.IsNullOrWhiteSpace(id))
                throw new InvalidDataException($"Workspace {entityName} id cannot be empty.");
            if (!unique.Add(id))
                throw new InvalidDataException($"Workspace contains duplicate {entityName} id '{id}'.");
        }
    }

    private static string GetTransactionRoot(string root) => root + ".transaction";

    private static string ResolveRelativePath(string root, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
            throw new InvalidDataException("Workspace transaction contains an invalid relative path.");

        var fullRoot = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(root, relativePath));
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!fullPath.StartsWith(fullRoot, comparison))
            throw new InvalidDataException("Workspace transaction path escapes its storage directory.");
        return fullPath;
    }

    private static void CopyFileAtomically(string sourcePath, string targetPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
        var temporaryPath = targetPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(sourcePath, temporaryPath, true);
            File.Move(temporaryPath, targetPath, true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    private static void WriteFileAtomically(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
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

    private static async Task WriteFileAtomicallyAsync(
        string path,
        string content,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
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

    private static void RetireTransaction(string transactionRoot)
    {
        if (!Directory.Exists(transactionRoot)) return;
        var retiredRoot = transactionRoot + $".cleanup-{Guid.NewGuid():N}";
        Directory.Move(transactionRoot, retiredRoot);
        TryDeleteDirectory(retiredRoot);
    }

    private static void TryRetireCommittedTransaction(string transactionRoot)
    {
        try
        {
            RetireTransaction(transactionRoot);
        }
        catch (IOException)
        {
            // The committed marker remains in place, so startup recovery cannot roll this save back.
        }
        catch (UnauthorizedAccessException)
        {
            // A later startup can retry the atomic retirement.
        }
    }

    private static void TryRetireUnpreparedTransaction(string transactionRoot)
    {
        try
        {
            RetireTransaction(transactionRoot);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteRetiredTransactions(string root)
    {
        var transactionRoot = GetTransactionRoot(root);
        var parent = Path.GetDirectoryName(transactionRoot);
        if (string.IsNullOrWhiteSpace(parent) || !Directory.Exists(parent)) return;
        var prefix = Path.GetFileName(transactionRoot) + ".cleanup-";
        foreach (var path in Directory.EnumerateDirectories(parent, prefix + "*", SearchOption.TopDirectoryOnly))
            TryDeleteDirectory(path);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, true);
        }
        catch (IOException)
        {
            // A retired transaction is never considered for rollback and can be cleaned later.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
