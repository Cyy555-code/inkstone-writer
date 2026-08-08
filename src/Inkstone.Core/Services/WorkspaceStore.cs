using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

internal static class WorkspaceFormat
{
    public const int CurrentVersion = 1;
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

internal sealed class WorkspaceStore
{
    private readonly JsonSerializerOptions _jsonOptions;

    public WorkspaceStore(JsonSerializerOptions jsonOptions)
    {
        _jsonOptions = jsonOptions;
    }

    public async Task<LibraryDocument> LoadAsync(string root, CancellationToken cancellationToken = default)
    {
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

        return ProjectStorage.NormalizeLibrary(library);
    }

    public void Save(string root, LibraryDocument library, string deviceId)
    {
        var files = BuildFileSet(root, library, deviceId);
        Directory.CreateDirectory(root);
        foreach (var file in OrderedForCommit(files))
            WriteIfChanged(Path.Combine(root, file.Key), file.Value);
    }

    public async Task SaveAsync(
        string root,
        LibraryDocument library,
        string deviceId,
        CancellationToken cancellationToken = default)
    {
        var files = BuildFileSet(root, library, deviceId);
        Directory.CreateDirectory(root);
        foreach (var file in OrderedForCommit(files))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await WriteIfChangedAsync(Path.Combine(root, file.Key), file.Value, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task AdoptAsync(
        string root,
        LibraryDocument library,
        string workspaceId,
        WorkspaceChangeStamp incomingHead,
        CancellationToken cancellationToken = default)
    {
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
        var baseline = new WorkspaceChangeStamp
        {
            RevisionId = incomingHead.RevisionId,
            ParentRevisionId = string.Empty,
            DeviceId = incomingHead.DeviceId,
            ContentHash = incomingHead.ContentHash,
            CreatedAt = incomingHead.CreatedAt,
        };
        var files = BuildFileSet(root, library, baseline.DeviceId, workspaceId, baseline);
        Directory.CreateDirectory(root);
        foreach (var file in OrderedForCommit(files))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await WriteIfChangedAsync(Path.Combine(root, file.Key), file.Value, cancellationToken).ConfigureAwait(false);
        }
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

    private static void WriteIfChanged(string path, string content)
    {
        if (File.Exists(path) && string.Equals(File.ReadAllText(path), content, StringComparison.Ordinal)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = path + $".{Guid.NewGuid():N}.tmp";
        File.WriteAllText(temporaryPath, content, new UTF8Encoding(false));
        File.Move(temporaryPath, path, true);
    }

    private static async Task WriteIfChangedAsync(string path, string content, CancellationToken cancellationToken)
    {
        if (File.Exists(path)
            && string.Equals(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false), content, StringComparison.Ordinal))
            return;

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = path + $".{Guid.NewGuid():N}.tmp";
        await File.WriteAllTextAsync(temporaryPath, content, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        File.Move(temporaryPath, path, true);
    }
}
