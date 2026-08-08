namespace Inkstone.Core.Services;

public enum SyncState
{
    LocalOnly,
    Synced,
    Offline,
    Conflict,
}

public sealed record SyncResult(SyncState State, string Message);

public interface ISyncService
{
    Task<SyncResult> SynchronizeAsync(CancellationToken cancellationToken = default);
}

public sealed class LocalSyncService : ISyncService
{
    public Task<SyncResult> SynchronizeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new SyncResult(SyncState.LocalOnly, "当前使用本地工作区。"));
    }
}
