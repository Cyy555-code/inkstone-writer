using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public sealed record LibraryBackupInfo(
    string Path,
    DateTimeOffset CreatedAt,
    long Size,
    string Reason);

public sealed class LibraryBackupService
{
    public const int DefaultRetentionCount = 30;
    public static readonly TimeSpan DefaultMinimumInterval = TimeSpan.FromMinutes(10);

    private readonly ProjectStorage _storage;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public LibraryBackupService(
        ProjectStorage storage,
        int retentionCount = DefaultRetentionCount,
        TimeSpan? minimumInterval = null,
        string? backupDirectory = null)
    {
        _storage = storage;
        RetentionCount = Math.Max(3, retentionCount);
        MinimumInterval = minimumInterval ?? DefaultMinimumInterval;
        BackupDirectory = string.IsNullOrWhiteSpace(backupDirectory)
            ? System.IO.Path.Combine(storage.DataDirectory, "Backups")
            : System.IO.Path.GetFullPath(backupDirectory);
    }

    public string BackupDirectory { get; }
    public int RetentionCount { get; }
    public TimeSpan MinimumInterval { get; }

    public IReadOnlyList<LibraryBackupInfo> ListBackups()
    {
        if (!Directory.Exists(BackupDirectory)) return [];
        try
        {
            var backups = new List<LibraryBackupInfo>();
            foreach (var path in Directory.EnumerateFiles(
                         BackupDirectory, "library-*.json", SearchOption.TopDirectoryOnly))
            {
                try { backups.Add(ToInfo(path)); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException
                                              or System.Security.SecurityException)
                {
                    // A sync client can briefly move or dehydrate one file while the list is refreshed.
                }
            }
            return backups.OrderByDescending(item => item.CreatedAt).ToList();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
                                      or System.Security.SecurityException)
        {
            return [];
        }
    }

    public async Task<LibraryBackupInfo?> CreateAsync(
        LibraryDocument library,
        string reason = "auto",
        bool force = false,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await CreateCoreAsync(
                library, reason, force, protectedPath: null, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<LibraryDocument> RestoreAsync(LibraryBackupInfo backup, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(backup.Path)) throw new FileNotFoundException("版本文件不存在。", backup.Path);
            return await _storage.RestoreWorkspaceBackupAsync(
                backup.Path, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<LibraryDocument> RestoreWithSafetyBackupAsync(
        LibraryBackupInfo backup,
        LibraryDocument currentLibrary,
        string safetyReason = "before-restore",
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var protectedPath = System.IO.Path.GetFullPath(backup.Path);
            if (!File.Exists(protectedPath))
                throw new FileNotFoundException("版本文件不存在。", protectedPath);

            await CreateCoreAsync(
                currentLibrary,
                safetyReason,
                force: true,
                protectedPath,
                cancellationToken).ConfigureAwait(false);
            return await _storage.RestoreWorkspaceBackupAsync(
                protectedPath, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<LibraryBackupInfo?> CreateCoreAsync(
        LibraryDocument library,
        string reason,
        bool force,
        string? protectedPath,
        CancellationToken cancellationToken)
    {
        var latest = ListBackups().FirstOrDefault();
        if (!force && latest is not null && DateTimeOffset.Now - latest.CreatedAt < MinimumInterval)
            return null;

        Directory.CreateDirectory(BackupDirectory);
        var safeReason = new string(reason
            .Where(character => char.IsLetterOrDigit(character) || character == '-')
            .ToArray());
        if (string.IsNullOrWhiteSpace(safeReason)) safeReason = "manual";

        var timestamp = DateTimeOffset.Now;
        var path = System.IO.Path.Combine(
            BackupDirectory,
            $"library-{timestamp:yyyyMMdd-HHmmss-fffffff}-{safeReason}-{Guid.NewGuid():N}.json");
        await _storage.ExportWorkspaceBackupAsync(library, path, cancellationToken).ConfigureAwait(false);
        PruneOldBackups(protectedPath);
        return ToInfo(path);
    }

    private void PruneOldBackups(string? protectedPath = null)
    {
        var normalizedProtectedPath = string.IsNullOrWhiteSpace(protectedPath)
            ? null
            : System.IO.Path.GetFullPath(protectedPath);
        var retained = 0;
        foreach (var backup in ListBackups())
        {
            if (retained < RetentionCount
                || (normalizedProtectedPath is not null
                    && string.Equals(
                        System.IO.Path.GetFullPath(backup.Path),
                        normalizedProtectedPath,
                        OperatingSystem.IsWindows()
                            ? StringComparison.OrdinalIgnoreCase
                            : StringComparison.Ordinal)))
            {
                retained++;
                continue;
            }
            try
            {
                File.Delete(backup.Path);
            }
            catch (IOException)
            {
                // A locked old snapshot can wait for the next rotation.
            }
            catch (UnauthorizedAccessException)
            {
                // Preserve newer snapshots even if an old file cannot be removed.
            }
        }
    }

    private static LibraryBackupInfo ToInfo(string path)
    {
        var file = new FileInfo(path);
        var parts = System.IO.Path.GetFileNameWithoutExtension(path)
            .Split('-', StringSplitOptions.RemoveEmptyEntries);
        var reason = parts.Length > 5
            ? string.Join('-', parts.Skip(4).SkipLast(1))
            : "auto";
        return new LibraryBackupInfo(path, file.LastWriteTime, file.Length, reason);
    }
}
