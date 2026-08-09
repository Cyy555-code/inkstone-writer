using System.Text;
using System.Text.Json;
using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public sealed class PublishingStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly SemaphoreSlim _gate = new(1, 1);

    public PublishingStateStore(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        FilePath = Path.Combine(dataDirectory, "publishing-state.json");
    }

    public string FilePath { get; }

    public async Task<PublishingProjectState> LoadProjectAsync(
        string projectId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var document = await LoadDocumentCoreAsync(cancellationToken).ConfigureAwait(false);
            var state = document.Projects.FirstOrDefault(project => project.ProjectId == projectId)?.Copy()
                        ?? new PublishingProjectState { ProjectId = projectId };
            return PublishingService.NormalizeProjectState(state, projectId);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveProjectAsync(
        PublishingProjectState projectState,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(projectState);
        if (string.IsNullOrWhiteSpace(projectState.ProjectId))
            throw new InvalidDataException("发布状态缺少作品 ID。");

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var document = await LoadDocumentCoreAsync(cancellationToken).ConfigureAwait(false);
            var normalized = PublishingService.NormalizeProjectState(projectState.Copy(), projectState.ProjectId);
            var index = document.Projects.FindIndex(project => project.ProjectId == normalized.ProjectId);
            if (index >= 0) document.Projects[index] = normalized;
            else document.Projects.Add(normalized);
            await SaveDocumentCoreAsync(document, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<PublishingLibraryState> LoadDocumentCoreAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(FilePath)) return new PublishingLibraryState();
        await using var stream = File.OpenRead(FilePath);
        var document = await JsonSerializer.DeserializeAsync<PublishingLibraryState>(
                           stream, JsonOptions, cancellationToken).ConfigureAwait(false)
                       ?? new PublishingLibraryState();
        if (document.SchemaVersion > PublishingLibraryState.CurrentSchemaVersion)
            throw new InvalidDataException($"发布状态版本 {document.SchemaVersion} 高于当前支持版本。");
        document.SchemaVersion = PublishingLibraryState.CurrentSchemaVersion;
        document.Projects = (document.Projects ?? [])
            .Where(project => project is not null && !string.IsNullOrWhiteSpace(project.ProjectId))
            .GroupBy(project => project.ProjectId, StringComparer.Ordinal)
            .Select(group => PublishingService.NormalizeProjectState(group.Last(), group.Key))
            .ToList();
        return document;
    }

    private async Task SaveDocumentCoreAsync(
        PublishingLibraryState document,
        CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        var temporaryPath = FilePath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            var json = JsonSerializer.Serialize(document, JsonOptions);
            await File.WriteAllTextAsync(
                temporaryPath, json, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            File.Move(temporaryPath, FilePath, true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }
}
