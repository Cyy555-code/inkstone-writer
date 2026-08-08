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

    public IReadOnlyList<LibraryBackupInfo> ListBackups() =>
        Directory.Exists(BackupDirectory)
            ? Directory.EnumerateFiles(BackupDirectory, "library-*.json", SearchOption.TopDirectoryOnly)
                .Select(ToInfo)
                .OrderByDescending(item => item.CreatedAt)
                .ToList()
            : [];

    public async Task<LibraryBackupInfo?> CreateAsync(
        LibraryDocument library,
        string reason = "auto",
        bool force = false,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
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
            await _storage.ExportLibraryBackupAsync(library, path, cancellationToken);
            PruneOldBackups();
            return ToInfo(path);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<LibraryDocument> RestoreAsync(LibraryBackupInfo backup, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(backup.Path)) throw new FileNotFoundException("版本文件不存在。", backup.Path);
        var library = await _storage.ImportLibraryBackupAsync(backup.Path, cancellationToken);
        await _storage.SaveLibraryAsync(library, cancellationToken);
        return library;
    }

    private void PruneOldBackups()
    {
        foreach (var backup in ListBackups().Skip(RetentionCount))
        {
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
