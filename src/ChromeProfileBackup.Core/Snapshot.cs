namespace ChromeProfileBackup.Core;

/// <summary>How a backup reads profile files.</summary>
public enum BackupMode
{
    /// <summary>Chrome stays open. Preferred: Volume Shadow Copy snapshot (point-in-time
    /// consistent). Fallback: shared-read copy, only with explicit user confirmation.</summary>
    Live,
    /// <summary>Chrome must be closed first. Most consistent, no snapshot/admin needed.</summary>
    ClosedChrome,
}

/// <summary>Manifest values recording exactly how a package was captured.</summary>
public static class BackupModes
{
    public const string ClosedChrome = "closed-chrome";
    public const string LiveVss = "live-vss";
    public const string LiveSharedCopy = "live-shared-copy";
}

/// <summary>A point-in-time snapshot of the User Data volume (Windows VSS in the app layer).
/// Dispose MUST delete the snapshot, even after cancel/error.</summary>
public interface IBackupSnapshot : IDisposable
{
    /// <summary>Path of the User Data folder inside the snapshot; read profile files from here.</summary>
    string SnapshotUserDataPath { get; }
    string Description { get; }
}

public sealed class SnapshotAttempt
{
    public IBackupSnapshot? Snapshot { get; init; }
    public string? Error { get; init; }
    public bool Success => Snapshot != null;
    public static SnapshotAttempt Ok(IBackupSnapshot snapshot) => new() { Snapshot = snapshot };
    public static SnapshotAttempt Fail(string error) => new() { Error = error };
}

/// <summary>Creates volume snapshots. Implemented in the Windows app layer (WMI
/// Win32_ShadowCopy, needs elevation); Core stays platform-neutral and testable.</summary>
public interface ISnapshotProvider
{
    Task<SnapshotAttempt> TryCreateAsync(string userDataPath, CancellationToken ct = default);
}

/// <summary>Shared-read file access for live backup: Chrome keeps SQLite databases and
/// Preferences open, so files are opened with FileShare.ReadWrite|Delete and transient
/// locks are retried. A file that still cannot be read is an error, never a silent skip.</summary>
public static class LiveCopy
{
    public static async Task<FileStream> OpenReadWithRetryAsync(
        string path, CancellationToken ct = default, int attempts = 4)
    {
        Exception? last = null;
        for (int attempt = 1; attempt <= attempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 1024 * 1024,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                last = ex;
                if (attempt < attempts)
                    await Task.Delay(400 * attempt, ct).ConfigureAwait(false);
            }
        }
        throw last!;
    }

    public static byte[] ReadAllBytesShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }
}
