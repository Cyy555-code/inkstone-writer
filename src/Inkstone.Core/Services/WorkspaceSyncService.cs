using System.Text;
using System.Text.Json;
using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public sealed class WorkspaceSyncSnapshot
{
    public int FormatVersion { get; set; } = 1;
    public string WorkspaceId { get; set; } = string.Empty;
    public string RevisionId { get; set; } = string.Empty;
    public string ParentRevisionId { get; set; } = string.Empty;
    public string SourceDeviceId { get; set; } = string.Empty;
    public string RevisionDeviceId { get; set; } = string.Empty;
    public string ContentHash { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public List<string> RevisionContentHashes { get; set; } = [];
    public LibraryDocument Library { get; set; } = new();
}

public enum WorkspaceSyncPrediction
{
    DifferentWorkspace,
    NoChange,
    FastForward,
    LocalAhead,
    Diverged,
}

public enum WorkspaceSyncDeviceDataPolicy
{
    PreserveLocalFilesOutsideLibrary,
}

public sealed record WorkspaceSyncInspection(
    WorkspaceSyncSnapshot Snapshot,
    WorkspaceSyncPrediction Prediction,
    string LocalWorkspaceId,
    string LocalContentHash)
{
    public string SourceDeviceId => Snapshot.SourceDeviceId;
    public DateTimeOffset CreatedAt => Snapshot.CreatedAt;
    public int ProjectCount => Snapshot.Library.Projects.Count;
    public int SeriesCount => Snapshot.Library.Series.Count;
    public bool IsSameWorkspace => string.Equals(
        LocalWorkspaceId,
        Snapshot.WorkspaceId,
        StringComparison.Ordinal);
    public bool RequiresExplicitAdoption => Prediction == WorkspaceSyncPrediction.DifferentWorkspace;
    public WorkspaceSyncDeviceDataPolicy DeviceDataPolicy =>
        WorkspaceSyncDeviceDataPolicy.PreserveLocalFilesOutsideLibrary;
}

public enum WorkspaceSyncOutcome
{
    NoChange,
    FastForward,
    LocalAhead,
    ConflictsPreserved,
    WorkspaceAdopted,
}

public enum WorkspaceSyncDivergenceDataPolicy
{
    PreserveLocalStatisticsAndUsageMergeTaskHistory,
}

public sealed record WorkspaceSyncResult(
    WorkspaceSyncOutcome Outcome,
    int ImportedProjects,
    int ConflictCopies,
    LibraryDocument Library)
{
    public int ImportedSeries { get; init; }
    public int SeriesConflictCopies { get; init; }
    public int InterruptedTasks { get; init; }
    public WorkspaceSyncDeviceDataPolicy DeviceDataPolicy =>
        WorkspaceSyncDeviceDataPolicy.PreserveLocalFilesOutsideLibrary;
    public WorkspaceSyncDivergenceDataPolicy DivergenceDataPolicy =>
        WorkspaceSyncDivergenceDataPolicy.PreserveLocalStatisticsAndUsageMergeTaskHistory;
}

public sealed class WorkspaceSyncService
{
    public const int CurrentSnapshotFormatVersion = 1;

    private const string RecoveryBaseContentHashParameter = "__inkstone_sync_recovery_base_content_hash";
    private const string RecoveryBaseLibraryHashParameter = "__inkstone_sync_recovery_base_library_hash";
    private const string RecoveryTaskStateHashParameter = "__inkstone_sync_recovery_task_state_hash";

    private readonly ProjectStorage _storage;
    private readonly WorkspaceStore _workspaceStore = new(ProjectStorage.JsonOptions);

    public WorkspaceSyncService(ProjectStorage storage)
    {
        _storage = storage;
    }

    public async Task<WorkspaceSyncSnapshot> CreateSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var library = await _storage.LoadLibraryAsync(cancellationToken).ConfigureAwait(false);
        var (workspaceId, head) = await _workspaceStore.ReadHeadAsync(
            _storage.WorkspaceDirectory, cancellationToken).ConfigureAwait(false);
        var revisions = await _workspaceStore.ReadRevisionChainAsync(
            _storage.WorkspaceDirectory, head.RevisionId, cancellationToken).ConfigureAwait(false);
        var contentHash = _workspaceStore.ComputeContentHash(library);
        if (!string.Equals(contentHash, head.ContentHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Workspace content does not match its recorded synchronization revision.");

        return new WorkspaceSyncSnapshot
        {
            WorkspaceId = workspaceId,
            RevisionId = head.RevisionId,
            ParentRevisionId = head.ParentRevisionId,
            SourceDeviceId = _storage.GetOrCreateDeviceId(),
            RevisionDeviceId = head.DeviceId,
            ContentHash = head.ContentHash,
            CreatedAt = head.CreatedAt,
            RevisionContentHashes = revisions
                .Select(revision => revision.ContentHash)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            Library = Clone(library),
        };
    }

    public async Task ExportSnapshotAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        var snapshot = await CreateSnapshotAsync(cancellationToken).ConfigureAwait(false);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        var temporaryPath = path + $".{Guid.NewGuid():N}.tmp";
        await File.WriteAllTextAsync(
            temporaryPath,
            JsonSerializer.Serialize(snapshot, ProjectStorage.JsonOptions),
            new UTF8Encoding(false),
            cancellationToken).ConfigureAwait(false);
        File.Move(temporaryPath, path, true);
    }

    public async Task<WorkspaceSyncSnapshot> ImportSnapshotAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var stream = File.OpenRead(path);
            var snapshot = await JsonSerializer.DeserializeAsync<WorkspaceSyncSnapshot>(
                stream, ProjectStorage.JsonOptions, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException("Synchronization package is empty.");
            ValidateSnapshot(snapshot);
            return snapshot;
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Synchronization package contains invalid JSON.", error);
        }
    }

    public async Task<WorkspaceSyncInspection> InspectSnapshotAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        var snapshot = await ImportSnapshotAsync(path, cancellationToken).ConfigureAwait(false);
        return await InspectValidatedSnapshotAsync(snapshot, cancellationToken).ConfigureAwait(false);
    }

    public async Task<WorkspaceSyncInspection> InspectSnapshotAsync(
        WorkspaceSyncSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        var candidate = Clone(snapshot);
        ValidateSnapshot(candidate);
        return await InspectValidatedSnapshotAsync(candidate, cancellationToken).ConfigureAwait(false);
    }

    public Task<WorkspaceSyncResult> ApplySnapshotAsync(
        WorkspaceSyncSnapshot incoming,
        CancellationToken cancellationToken = default) =>
        ApplySnapshotAsync(incoming, adoptDifferentWorkspace: false, cancellationToken);

    public async Task<WorkspaceSyncResult> ApplySnapshotAsync(
        WorkspaceSyncSnapshot incoming,
        bool adoptDifferentWorkspace,
        CancellationToken cancellationToken = default)
    {
        var candidate = Clone(incoming);
        ValidateSnapshot(candidate);
        var inspection = await InspectValidatedSnapshotAsync(candidate, cancellationToken).ConfigureAwait(false);

        if (inspection.Prediction == WorkspaceSyncPrediction.DifferentWorkspace)
        {
            if (!adoptDifferentWorkspace)
            {
                throw new InvalidDataException(
                    "The synchronization package belongs to a different library. Explicit adoption is required.");
            }
            return await AdoptWorkspaceAsync(candidate, cancellationToken).ConfigureAwait(false);
        }

        var local = await _storage.LoadLibraryAsync(cancellationToken).ConfigureAwait(false);
        switch (inspection.Prediction)
        {
            case WorkspaceSyncPrediction.NoChange:
                return new WorkspaceSyncResult(WorkspaceSyncOutcome.NoChange, 0, 0, local);

            case WorkspaceSyncPrediction.FastForward:
            {
                var accepted = Clone(candidate.Library);
                // Commit the remote content hash first so it remains a common ancestor.
                await _storage.SaveLibraryAsync(accepted, cancellationToken).ConfigureAwait(false);
                var interruptedTasks = RecoverImportedTasks(accepted, candidate);
                if (interruptedTasks > 0)
                    await _storage.SaveLibraryAsync(accepted, cancellationToken).ConfigureAwait(false);
                return new WorkspaceSyncResult(WorkspaceSyncOutcome.FastForward, 0, 0, accepted)
                {
                    InterruptedTasks = interruptedTasks,
                };
            }

            case WorkspaceSyncPrediction.LocalAhead:
                return new WorkspaceSyncResult(WorkspaceSyncOutcome.LocalAhead, 0, 0, local);

            case WorkspaceSyncPrediction.Diverged:
            {
                var merged = MergeDivergedLibrary(local, candidate);
                await _storage.SaveLibraryAsync(local, cancellationToken).ConfigureAwait(false);
                return new WorkspaceSyncResult(
                    WorkspaceSyncOutcome.ConflictsPreserved,
                    merged.ImportedProjects,
                    merged.ProjectConflictCopies,
                    local)
                {
                    ImportedSeries = merged.ImportedSeries,
                    SeriesConflictCopies = merged.SeriesConflictCopies,
                    InterruptedTasks = merged.InterruptedTasks,
                };
            }

            default:
                throw new InvalidOperationException("Unsupported synchronization prediction.");
        }
    }

    private async Task<WorkspaceSyncInspection> InspectValidatedSnapshotAsync(
        WorkspaceSyncSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        var local = await _storage.LoadLibraryAsync(cancellationToken).ConfigureAwait(false);
        var (workspaceId, localHead) = await _workspaceStore.ReadHeadAsync(
            _storage.WorkspaceDirectory, cancellationToken).ConfigureAwait(false);

        if (!string.Equals(workspaceId, snapshot.WorkspaceId, StringComparison.Ordinal))
        {
            return new WorkspaceSyncInspection(
                snapshot,
                WorkspaceSyncPrediction.DifferentWorkspace,
                workspaceId,
                localHead.ContentHash);
        }

        if (string.Equals(localHead.ContentHash, snapshot.ContentHash, StringComparison.OrdinalIgnoreCase))
        {
            return new WorkspaceSyncInspection(
                snapshot,
                WorkspaceSyncPrediction.NoChange,
                workspaceId,
                localHead.ContentHash);
        }

        if (snapshot.RevisionContentHashes.Contains(localHead.ContentHash, StringComparer.OrdinalIgnoreCase))
        {
            return new WorkspaceSyncInspection(
                snapshot,
                WorkspaceSyncPrediction.FastForward,
                workspaceId,
                localHead.ContentHash);
        }

        var localHistory = await _workspaceStore.ReadRevisionChainAsync(
            _storage.WorkspaceDirectory, localHead.RevisionId, cancellationToken).ConfigureAwait(false);
        if (localHistory.Any(revision => string.Equals(
                revision.ContentHash,
                snapshot.ContentHash,
                StringComparison.OrdinalIgnoreCase)))
        {
            return new WorkspaceSyncInspection(
                snapshot,
                WorkspaceSyncPrediction.LocalAhead,
                workspaceId,
                localHead.ContentHash);
        }

        var prediction = IsRuntimeRecoveryOnlyFork(local, snapshot)
            ? WorkspaceSyncPrediction.FastForward
            : WorkspaceSyncPrediction.Diverged;
        return new WorkspaceSyncInspection(snapshot, prediction, workspaceId, localHead.ContentHash);
    }

    private async Task<WorkspaceSyncResult> AdoptWorkspaceAsync(
        WorkspaceSyncSnapshot incoming,
        CancellationToken cancellationToken)
    {
        var accepted = Clone(incoming.Library);
        await _storage.AdoptWorkspaceAsync(
            accepted,
            incoming.WorkspaceId,
            new WorkspaceChangeStamp
            {
                RevisionId = incoming.RevisionId,
                ParentRevisionId = string.Empty,
                DeviceId = string.IsNullOrWhiteSpace(incoming.RevisionDeviceId)
                    ? incoming.SourceDeviceId
                    : incoming.RevisionDeviceId,
                ContentHash = incoming.ContentHash,
                CreatedAt = incoming.CreatedAt,
            },
            cancellationToken).ConfigureAwait(false);

        var interruptedTasks = RecoverImportedTasks(accepted, incoming);
        if (interruptedTasks > 0)
            await _storage.SaveLibraryAsync(accepted, cancellationToken).ConfigureAwait(false);

        return new WorkspaceSyncResult(
            WorkspaceSyncOutcome.WorkspaceAdopted,
            accepted.Projects.Count,
            0,
            accepted)
        {
            ImportedSeries = accepted.Series.Count,
            InterruptedTasks = interruptedTasks,
        };
    }

    private static DivergedMergeResult MergeDivergedLibrary(
        LibraryDocument local,
        WorkspaceSyncSnapshot incoming)
    {
        var deviceLabel = DeviceLabel(incoming.SourceDeviceId);
        var conflictSuffix = $"sync conflict {deviceLabel}, {incoming.CreatedAt:MM-dd HH:mm}";
        var seriesIdMap = new Dictionary<string, string>(StringComparer.Ordinal);
        var seriesWithConflictingContent = new HashSet<string>(StringComparer.Ordinal);
        var importedSeries = 0;
        var seriesConflictCopies = 0;

        foreach (var incomingSeries in incoming.Library.Series)
        {
            var existing = local.Series.FirstOrDefault(series => series.Id == incomingSeries.Id);
            if (existing is null)
            {
                var imported = Clone(incomingSeries);
                imported.ProjectIds = [];
                local.Series.Add(imported);
                seriesIdMap[incomingSeries.Id] = imported.Id;
                importedSeries++;
                continue;
            }

            if (string.Equals(
                    ComputeSeriesHash(existing),
                    ComputeSeriesHash(incomingSeries),
                    StringComparison.OrdinalIgnoreCase))
            {
                seriesIdMap[incomingSeries.Id] = existing.Id;
                continue;
            }

            var conflict = Clone(incomingSeries);
            conflict.Id = Guid.NewGuid().ToString("N");
            conflict.Name = $"{incomingSeries.Name} ({conflictSuffix})";
            conflict.ProjectIds = [];
            local.Series.Add(conflict);
            seriesIdMap[incomingSeries.Id] = conflict.Id;
            seriesWithConflictingContent.Add(incomingSeries.Id);
            seriesConflictCopies++;
        }

        var projectIdMap = new Dictionary<string, string>(StringComparer.Ordinal);
        var importedProjects = 0;
        var projectConflictCopies = 0;
        foreach (var incomingProject in incoming.Library.Projects)
        {
            var targetSeriesId = string.IsNullOrWhiteSpace(incomingProject.SeriesId)
                ? string.Empty
                : seriesIdMap.GetValueOrDefault(incomingProject.SeriesId, string.Empty);
            var existing = local.Projects.FirstOrDefault(project => project.Id == incomingProject.Id);
            if (existing is null)
            {
                var imported = Clone(incomingProject);
                imported.SeriesId = targetSeriesId;
                local.Projects.Add(imported);
                projectIdMap[incomingProject.Id] = imported.Id;
                importedProjects++;
                continue;
            }

            var seriesRequiresCopy = seriesWithConflictingContent.Contains(incomingProject.SeriesId);
            if (!seriesRequiresCopy
                && string.Equals(
                    ComputeProjectHash(existing),
                    ComputeProjectHash(incomingProject),
                    StringComparison.OrdinalIgnoreCase))
            {
                projectIdMap[incomingProject.Id] = existing.Id;
                continue;
            }

            var conflict = Clone(incomingProject);
            conflict.Id = Guid.NewGuid().ToString("N");
            conflict.SeriesId = targetSeriesId;
            conflict.Title = $"{incomingProject.Title} ({conflictSuffix})";
            local.Projects.Add(conflict);
            projectIdMap[incomingProject.Id] = conflict.Id;
            projectConflictCopies++;
        }

        foreach (var incomingSeries in incoming.Library.Series)
        {
            if (!seriesIdMap.TryGetValue(incomingSeries.Id, out var targetSeriesId)) continue;
            var target = local.Series.First(series => series.Id == targetSeriesId);
            var mappedMembers = incomingSeries.ProjectIds
                .Where(projectIdMap.ContainsKey)
                .Select(projectId => projectIdMap[projectId]);
            target.ProjectIds = target.ProjectIds
                .Concat(mappedMembers)
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }

        var importedTasks = new List<AiTaskRecord>();
        foreach (var incomingTask in incoming.Library.AiTasks)
        {
            var existingIndex = local.AiTasks.FindIndex(task => string.Equals(
                task.Id,
                incomingTask.Id,
                StringComparison.Ordinal));
            if (existingIndex >= 0)
            {
                var existing = local.AiTasks[existingIndex];
                if (IsRecoveredImportedTask(existing)
                    && incomingTask.Status is not (AiTaskStatus.Running or AiTaskStatus.Queued)
                    && !string.Equals(ComputeHash(existing), ComputeHash(incomingTask), StringComparison.OrdinalIgnoreCase))
                {
                    var replacement = Clone(incomingTask);
                    RemapTaskLocation(replacement, projectIdMap, local);
                    local.AiTasks[existingIndex] = replacement;
                }
                continue;
            }

            var imported = Clone(incomingTask);
            RemapTaskLocation(imported, projectIdMap, local);
            importedTasks.Add(imported);
        }
        var interruptedTasks = AiTaskCenterService.RecoverInterruptedTasks(importedTasks);
        local.AiTasks.AddRange(importedTasks);
        AiTaskCenterService.Normalize(local.AiTasks);

        return new DivergedMergeResult(
            importedProjects,
            projectConflictCopies,
            importedSeries,
            seriesConflictCopies,
            interruptedTasks);
    }

    private int RecoverImportedTasks(
        LibraryDocument library,
        WorkspaceSyncSnapshot source)
    {
        var activeTasks = library.AiTasks
            .Where(task => task.Status is AiTaskStatus.Running or AiTaskStatus.Queued)
            .ToList();
        if (activeTasks.Count == 0) return 0;

        var baseLibraryHash = ComputeLibraryWithoutTasksHash(library);
        foreach (var task in activeTasks)
        {
            task.Parameters ??= [];
            task.Parameters[RecoveryBaseContentHashParameter] = source.ContentHash;
            task.Parameters[RecoveryBaseLibraryHashParameter] = baseLibraryHash;
            task.Parameters.Remove(RecoveryTaskStateHashParameter);
        }

        var interruptedTasks = AiTaskCenterService.RecoverInterruptedTasks(library.AiTasks);
        var taskStateHash = ComputeRecoveryTaskStateHash(library.AiTasks);
        foreach (var task in activeTasks)
            task.Parameters[RecoveryTaskStateHashParameter] = taskStateHash;
        return interruptedTasks;
    }

    private bool IsRuntimeRecoveryOnlyFork(
        LibraryDocument local,
        WorkspaceSyncSnapshot incoming)
    {
        var localLibraryHash = ComputeLibraryWithoutTasksHash(local);
        var localTaskStateHash = ComputeRecoveryTaskStateHash(local.AiTasks);
        foreach (var task in local.AiTasks)
        {
            if (!TryGetRecoveryMarker(
                    task,
                    out var baseContentHash,
                    out var baseLibraryHash,
                    out var taskStateHash))
                continue;
            if (!incoming.RevisionContentHashes.Contains(baseContentHash, StringComparer.OrdinalIgnoreCase))
                continue;
            if (!string.Equals(localLibraryHash, baseLibraryHash, StringComparison.OrdinalIgnoreCase))
                continue;
            if (string.Equals(localTaskStateHash, taskStateHash, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private string ComputeLibraryWithoutTasksHash(LibraryDocument library)
    {
        var clone = Clone(library);
        clone.AiTasks = [];
        return _workspaceStore.ComputeContentHash(clone);
    }

    private static string ComputeRecoveryTaskStateHash(IEnumerable<AiTaskRecord> tasks)
    {
        var clones = tasks.Select(Clone).ToList();
        foreach (var task in clones)
            task.Parameters.Remove(RecoveryTaskStateHashParameter);
        return ComputeHash(clones);
    }

    private static bool TryGetRecoveryMarker(
        AiTaskRecord task,
        out string baseContentHash,
        out string baseLibraryHash,
        out string taskStateHash)
    {
        baseContentHash = string.Empty;
        baseLibraryHash = string.Empty;
        taskStateHash = string.Empty;
        if (task.Status != AiTaskStatus.Interrupted
            || !task.Parameters.TryGetValue(RecoveryBaseContentHashParameter, out var contentHash)
            || !task.Parameters.TryGetValue(RecoveryBaseLibraryHashParameter, out var libraryHash)
            || !task.Parameters.TryGetValue(RecoveryTaskStateHashParameter, out var stateHash))
            return false;

        baseContentHash = contentHash ?? string.Empty;
        baseLibraryHash = libraryHash ?? string.Empty;
        taskStateHash = stateHash ?? string.Empty;
        return !string.IsNullOrWhiteSpace(baseContentHash)
            && !string.IsNullOrWhiteSpace(baseLibraryHash)
            && !string.IsNullOrWhiteSpace(taskStateHash);
    }

    private static bool IsRecoveredImportedTask(AiTaskRecord task) =>
        task.Status == AiTaskStatus.Interrupted
        && task.Parameters.ContainsKey(RecoveryBaseContentHashParameter);

    private static void RemapTaskLocation(
        AiTaskRecord task,
        IReadOnlyDictionary<string, string> projectIdMap,
        LibraryDocument targetLibrary)
    {
        if (!projectIdMap.TryGetValue(task.ProjectId, out var targetProjectId)) return;

        task.ProjectId = targetProjectId;
        if (string.IsNullOrWhiteSpace(task.ChapterId)) return;

        // Conflict projects are whole-document copies, so chapter ids normally remain stable.
        var targetProject = targetLibrary.Projects.FirstOrDefault(project => project.Id == targetProjectId);
        if (targetProject is not null
            && targetProject.Chapters.All(chapter => chapter.Id != task.ChapterId))
            task.ChapterId = string.Empty;
    }

    private void ValidateSnapshot(WorkspaceSyncSnapshot snapshot)
    {
        if (snapshot.FormatVersion > CurrentSnapshotFormatVersion)
            throw new NotSupportedException(
                $"Synchronization package format {snapshot.FormatVersion} is newer than supported version {CurrentSnapshotFormatVersion}.");
        if (snapshot.FormatVersion <= 0
            || string.IsNullOrWhiteSpace(snapshot.WorkspaceId)
            || string.IsNullOrWhiteSpace(snapshot.RevisionId)
            || string.IsNullOrWhiteSpace(snapshot.ContentHash))
            throw new InvalidDataException("Synchronization package metadata is incomplete.");
        if (snapshot.Library is null)
            throw new InvalidDataException("Synchronization package does not contain a library.");

        ProjectStorage.NormalizeLibrary(snapshot.Library);
        var actualHash = _workspaceStore.ComputeContentHash(snapshot.Library);
        if (!string.Equals(actualHash, snapshot.ContentHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Synchronization package content hash is invalid.");
        snapshot.RevisionContentHashes = (snapshot.RevisionContentHashes ?? [])
            .Where(hash => !string.IsNullOrWhiteSpace(hash))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (!snapshot.RevisionContentHashes.Contains(snapshot.ContentHash, StringComparer.OrdinalIgnoreCase))
            snapshot.RevisionContentHashes.Insert(0, snapshot.ContentHash);
    }

    private static string ComputeProjectHash(ProjectDocument project)
    {
        var clone = Clone(project);
        clone.UpdatedAt = default;
        return ComputeHash(clone);
    }

    private static string ComputeSeriesHash(SeriesDocument series)
    {
        var clone = Clone(series);
        clone.ProjectIds = [];
        clone.UpdatedAt = default;
        return ComputeHash(clone);
    }

    private static string ComputeHash<T>(T value) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, ProjectStorage.JsonOptions))))
        .ToLowerInvariant();

    private static string DeviceLabel(string sourceDeviceId) =>
        string.IsNullOrWhiteSpace(sourceDeviceId)
            ? "other device"
            : sourceDeviceId[..Math.Min(6, sourceDeviceId.Length)];

    private static WorkspaceSyncSnapshot Clone(WorkspaceSyncSnapshot snapshot) =>
        JsonSerializer.Deserialize<WorkspaceSyncSnapshot>(
            JsonSerializer.Serialize(snapshot, ProjectStorage.JsonOptions), ProjectStorage.JsonOptions)
        ?? throw new InvalidDataException("Synchronization package could not be cloned.");

    private static LibraryDocument Clone(LibraryDocument library) =>
        JsonSerializer.Deserialize<LibraryDocument>(
            JsonSerializer.Serialize(library, ProjectStorage.JsonOptions), ProjectStorage.JsonOptions)
        ?? throw new InvalidDataException("Library could not be cloned.");

    private static ProjectDocument Clone(ProjectDocument project) =>
        JsonSerializer.Deserialize<ProjectDocument>(
            JsonSerializer.Serialize(project, ProjectStorage.JsonOptions), ProjectStorage.JsonOptions)
        ?? throw new InvalidDataException("Project could not be cloned.");

    private static SeriesDocument Clone(SeriesDocument series) =>
        JsonSerializer.Deserialize<SeriesDocument>(
            JsonSerializer.Serialize(series, ProjectStorage.JsonOptions), ProjectStorage.JsonOptions)
        ?? throw new InvalidDataException("Series could not be cloned.");

    private static AiTaskRecord Clone(AiTaskRecord task) =>
        JsonSerializer.Deserialize<AiTaskRecord>(
            JsonSerializer.Serialize(task, ProjectStorage.JsonOptions), ProjectStorage.JsonOptions)
        ?? throw new InvalidDataException("AI task could not be cloned.");

    private sealed record DivergedMergeResult(
        int ImportedProjects,
        int ProjectConflictCopies,
        int ImportedSeries,
        int SeriesConflictCopies,
        int InterruptedTasks);
}
