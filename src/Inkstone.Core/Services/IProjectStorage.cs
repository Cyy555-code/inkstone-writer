using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public interface IProjectStorage
{
    Task<LibraryDocument> LoadLibraryAsync(CancellationToken cancellationToken = default);
    Task SaveLibraryAsync(LibraryDocument library, CancellationToken cancellationToken = default);
    Task<AiConfig> LoadAiConfigAsync(CancellationToken cancellationToken = default);
    Task SaveAiConfigAsync(AiConfig config, CancellationToken cancellationToken = default);
    Task ExportBackupAsync(ProjectDocument project, string path, CancellationToken cancellationToken = default);
    Task<ProjectDocument> ImportBackupAsync(string path, CancellationToken cancellationToken = default);
}
