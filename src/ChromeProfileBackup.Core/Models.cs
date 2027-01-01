namespace ChromeProfileBackup.Core;

/// <summary>Single source of truth for product name / version shown in UI, installer and manifest.</summary>
public static class AppInfo
{
    public const string Name = "Chrome Profile Backup & Restore Manager";
    public const string ShortName = "ChromeProfileBackup";
    public const string Version = "0.1.5";
    public const string PackageExtension = ".cpb";
    public const int PackageFormatVersion = 1;
}

public enum CompressionChoice { None, Fastest, Optimal, SmallestSize }
public enum VerifyMode { None, Quick, Full }
/// <summary>What to do when a restored profile's directory already exists at the destination.
/// AddAsNew (recommended when merging into a PC that already has profiles): restore under the
/// next free "Profile N" directory, keeping display name/avatar/account, so the existing
/// profile and the restored profile both appear in Chrome's profile picker.</summary>
public enum ConflictAction { Skip, Overwrite, AddAsNew }
public enum HealthLevel { Ok, Warning, Error }

/// <summary>One detected Chrome profile directory.</summary>
public sealed class ChromeProfileInfo
{
    public required string DirectoryName { get; init; }          // e.g. "Default", "Profile 12" — never renamed
    public required string FullPath { get; init; }
    public string DisplayName { get; set; } = "";                 // from Local State profile.info_cache
    public string UserName { get; set; } = "";                    // signed-in account e-mail if Chrome recorded it
    public string AvatarIcon { get; set; } = "";                  // info_cache avatar_icon value
    public bool IsDefault => DirectoryName.Equals("Default", StringComparison.OrdinalIgnoreCase);
    public bool FolderExists { get; set; } = true;
    public bool Accessible { get; set; } = true;
    public long SizeBytes { get; set; }
    public long FileCount { get; set; }
    public DateTime? LastModifiedUtc { get; set; }
    public bool HasPreferences { get; set; }
    public bool HasBookmarks { get; set; }
    /// <summary>Signed-in Chrome keeps bookmarks in "Account Bookmarks" (shown only
    /// while signed in); restore merges them into local Bookmarks.</summary>
    public bool HasAccountBookmarks { get; set; }
    public bool HasHistory { get; set; }
    public string? GoogleProfilePicturePath { get; set; }
    public List<string> Issues { get; } = new();

    /// <summary>Short health label for the grid.</summary>
    public string HealthLabel =>
        !FolderExists ? "Missing folder" :
        !Accessible ? "Not accessible" :
        Issues.Count > 0 ? "Incomplete" : "OK";

    public bool IsHealthy => FolderExists && Accessible && Issues.Count == 0;
}

public sealed class DetectionResult
{
    public required string UserDataPath { get; init; }
    public required string LocalStatePath { get; init; }
    public bool UserDataExists { get; init; }
    public bool LocalStateExists { get; init; }
    public string? LocalStateError { get; init; }
    public bool ChromeRunning { get; init; }
    public List<ChromeProfileInfo> Profiles { get; init; } = new();
    public long TotalSizeBytes => Profiles.Sum(p => p.SizeBytes);
}

/// <summary>Progress snapshot reported during backup / restore / verify. All counts are real, never estimated percentages of nothing.</summary>
public sealed class OperationProgress
{
    public string Phase { get; init; } = "";
    public string CurrentProfile { get; init; } = "";
    public long FilesDone { get; init; }
    public long FilesTotal { get; init; }
    public long BytesDone { get; init; }
    public long BytesTotal { get; init; }
    public string Message { get; init; } = "";
    public double Percent => BytesTotal > 0 ? Math.Min(100.0, BytesDone * 100.0 / BytesTotal)
                             : FilesTotal > 0 ? Math.Min(100.0, FilesDone * 100.0 / FilesTotal) : 0;
    public TimeSpan? Eta { get; init; }
}

// ---------- Backup package manifest (manifest.json inside the .cpb) ----------

public sealed class ManifestProfile
{
    public string DirectoryName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string UserName { get; set; } = "";
    public string AvatarIcon { get; set; } = "";
    public long SizeBytes { get; set; }
    public long FileCount { get; set; }
    /// <summary>Bookmarks counted in the profile's Bookmarks file at backup time
    /// (v0.1.4+; null in older packages = not counted). 0 can mean the source
    /// profile genuinely had no Bookmarks file / no bookmarks.</summary>
    public int? BookmarkCount { get; set; }
    /// <summary>Bookmarks counted in "Account Bookmarks" at backup time (v0.1.5+;
    /// null in older packages). Merged into local Bookmarks on restore.</summary>
    public int? AccountBookmarkCount { get; set; }
}

public sealed class ManifestFile
{
    public string EntryPath { get; set; } = "";        // zip entry, forward slashes
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";           // lowercase hex of uncompressed content
    public string? ProfileDirectory { get; set; }      // null for Local State / registry / userdata files
}

public sealed class ManifestRegistryEntry
{
    public string KeyPath { get; set; } = "";          // e.g. HKEY_CURRENT_USER\Software\Google\Chrome
    public string EntryPath { get; set; } = "";        // registry/<file>.reg inside the package
    public bool IsPolicyKey { get; set; }
}

public sealed class BackupManifest
{
    public int FormatVersion { get; set; } = AppInfo.PackageFormatVersion;
    public string AppName { get; set; } = AppInfo.Name;
    public string AppVersion { get; set; } = AppInfo.Version;
    public DateTime CreatedUtc { get; set; }
    /// <summary>Unique ID of this backup package (v0.1.3+; empty in older packages).
    /// Lets the app warn when the same backup is restored twice to the same PC.</summary>
    public string BackupId { get; set; } = "";
    public string SourceUserDataPath { get; set; } = "";
    /// <summary>Source Windows user-profile root, e.g. C:\Users\Isaac PC (v0.1.3+).
    /// Every Windows has its own username — restore rewrites old absolute paths to the
    /// destination user's paths. Older packages: derived from SourceUserDataPath.</summary>
    public string SourceUserProfilePath { get; set; } = "";
    public string SourceUserName { get; set; } = "";
    public string SourceMachineName { get; set; } = "";
    public string SourceChromeVersion { get; set; } = "";   // for version-compatibility warnings
    public bool Encrypted { get; set; }
    /// <summary>closed-chrome | live-vss | live-shared-copy (see BackupModes).
    /// Packages from v0.1.0 have no field and were always closed-Chrome.</summary>
    public string BackupMode { get; set; } = BackupModes.ClosedChrome;
    public bool IncludeCache { get; set; }
    public bool Complete { get; set; } = true;         // false when some files could not be read
    public List<ManifestProfile> Profiles { get; set; } = new();
    public List<ManifestFile> Files { get; set; } = new();
    public List<ManifestRegistryEntry> Registry { get; set; } = new();
    public List<string> Errors { get; set; } = new();
    public long TotalProfileBytes => Profiles.Sum(p => p.SizeBytes);
}

// ---------- Options & reports ----------

public sealed class RegistryFileToInclude
{
    public required string KeyPath { get; init; }
    public required string FilePath { get; init; }     // exported .reg file on disk
    public bool IsPolicyKey { get; init; }
}

public sealed class BackupOptions
{
    public required string UserDataPath { get; init; }
    public required IReadOnlyList<string> SelectedDirectories { get; init; }
    public required string DestinationFile { get; init; }
    public string? Password { get; init; }             // null/empty = unencrypted package
    public bool IncludeCache { get; init; }
    public CompressionChoice Compression { get; init; } = CompressionChoice.Optimal;
    public VerifyMode VerifyAfter { get; init; } = VerifyMode.Quick;
    public bool CheckChromeRunning { get; init; } = true;
    /// <summary>Live = Chrome may stay open (VSS snapshot preferred); ClosedChrome = refuse while Chrome runs.</summary>
    public BackupMode Mode { get; init; } = BackupMode.ClosedChrome;
    /// <summary>Snapshot provider for live mode (Windows VSS in the app layer). Null = no snapshot available.</summary>
    public ISnapshotProvider? SnapshotProvider { get; init; }
    /// <summary>Only set after explicit user confirmation: if the snapshot fails/unavailable,
    /// fall back to shared-read copy (recent data may be missing / a database may be inconsistent).</summary>
    public bool AllowSharedCopyFallback { get; init; }
    public string? TempFolder { get; init; }
    public string? LogFilePath { get; init; }
    public IReadOnlyList<RegistryFileToInclude> RegistryFiles { get; init; } = Array.Empty<RegistryFileToInclude>();
    /// <summary>Display metadata (name/e-mail/avatar) per directory, from detection, copied into the manifest.</summary>
    public IReadOnlyDictionary<string, ChromeProfileInfo>? ProfileMetadata { get; init; }
    public string? SourceChromeVersion { get; init; }
}

public sealed class BackupReport
{
    public bool Success { get; set; }
    public bool Complete { get; set; }
    public bool Cancelled { get; set; }
    public string PackagePath { get; set; } = "";
    public long PackageSizeBytes { get; set; }
    public int ProfileCount { get; set; }
    public long FileCount { get; set; }
    public long BytesBackedUp { get; set; }
    public bool Verified { get; set; }
    public string VerifyDetail { get; set; } = "";
    public string BackupMode { get; set; } = BackupModes.ClosedChrome;
    public string BackupId { get; set; } = "";
    /// <summary>True when the requested file name already existed and the package was
    /// written to an auto-suffixed name instead of overwriting the older backup.</summary>
    public bool DestinationRenamed { get; set; }
    public List<string> Errors { get; } = new();
    public List<string> Warnings { get; } = new();
    public string LogText { get; set; } = "";
    public TimeSpan Duration { get; set; }
}

public sealed class RestoreOptions
{
    public required string PackagePath { get; init; }
    public string? Password { get; init; }
    public required string DestinationUserDataPath { get; init; }
    public required IReadOnlyList<string> SelectedDirectories { get; init; }
    /// <summary>Per-profile decision for directories that already exist at the destination
    /// (Skip / Overwrite / AddAsNew-remap). A conflicting profile with no entry here aborts
    /// the restore — never a silent overwrite. AddAsNew may also be set for a non-conflicting
    /// profile to force restoring it under a fresh "Profile N" directory.</summary>
    public IReadOnlyDictionary<string, ConflictAction> ConflictDecisions { get; init; } =
        new Dictionary<string, ConflictAction>();
    public bool CreateSafetyBackup { get; init; } = true;
    public string? SafetyBackupFolder { get; init; }   // default: sibling of destination, timestamped
    public bool CheckChromeRunning { get; init; } = true;
    /// <summary>Only used when the destination has no Local State: keep the backed-up os_crypt key
    /// (right for restoring on the same Windows user) or strip it so Chrome creates a fresh key
    /// (right for a fresh Windows install; old passwords stay undecryptable either way — DPAPI).</summary>
    public bool KeepBackupOsCryptWhenNoDestination { get; init; } = true;
    public string? TempFolder { get; init; }
    public string? LogFilePath { get; init; }
    /// <summary>Where registry/*.reg entries are extracted for the app layer to import (optional module).</summary>
    public string? RegistryExtractFolder { get; init; }
    public bool VerifyRestoredHashes { get; init; }
    /// <summary>Destination Windows user-profile root (C:\Users\<name>) for absolute-path
    /// remapping. Empty = derive from DestinationUserDataPath.</summary>
    public string DestinationUserProfilePath { get; init; } = "";
    /// <summary>Where to persist the last-restore record that powers one-click Undo.
    /// Empty = undo record not saved (undo unavailable).</summary>
    public string? LastRestoreRecordPath { get; init; }
}

/// <summary>One backed-up profile that looks like a profile already at the destination
/// (same account e-mail or same exact display name) — restoring it would create a
/// confusing duplicate in Chrome's profile picker.</summary>
public sealed class DuplicateProfileWarning
{
    public required string DirectoryName { get; init; }
    public required string DisplayName { get; init; }
    public required string Reason { get; init; }
    public required string ExistingDirectory { get; init; }
}

public sealed class RestoreReport
{
    public bool Success { get; set; }
    public bool Cancelled { get; set; }
    /// <summary>Destination directory names actually restored (after any AddAsNew remapping).</summary>
    public List<string> RestoredProfiles { get; } = new();
    public List<string> SkippedProfiles { get; } = new();
    /// <summary>Original directory in the backup -> directory it was restored as.
    /// Identity for normal restores; differs for AddAsNew (e.g. "Default" -> "Profile 2").</summary>
    public Dictionary<string, string> RestoredDirectoryMap { get; } =
        new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Human-readable remap lines, e.g. "Default → Profile 2 (Person Name)".</summary>
    public List<string> RemappedProfiles { get; } = new();
    public long FileCount { get; set; }
    public long BytesRestored { get; set; }
    public string? SafetyBackupPath { get; set; }
    public string LocalStateAction { get; set; } = "";
    public List<ManifestRegistryEntry> RegistryEntriesExtracted { get; } = new();
    public string? RegistryExtractFolder { get; set; }
    /// <summary>Absolute paths rewritten for the destination Windows username/folders.</summary>
    public int PathRewriteCount { get; set; }
    public int PathRewriteFiles { get; set; }
    /// <summary>Bookmarks recounted in each restored folder, keyed by destination
    /// directory — proves what actually landed ("128 restored" vs "0, none in backup").</summary>
    public Dictionary<string, int> RestoredBookmarkCounts { get; } =
        new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Account bookmarks merged into local Bookmarks per destination
    /// directory (so they show without signing in).</summary>
    public Dictionary<string, int> MergedAccountBookmarkCounts { get; } =
        new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Human-readable per-profile bookmark lines for dialog/report.</summary>
    public List<string> BookmarkSummary { get; } = new();
    /// <summary>Destination registrations whose folder is missing/empty (reported, not deleted).</summary>
    public List<string> StaleRegistrations { get; } = new();
    /// <summary>True when a one-click Undo record was saved for this restore.</summary>
    public bool UndoAvailable { get; set; }
    public List<string> Errors { get; } = new();
    public List<string> Warnings { get; } = new();
    public string LogText { get; set; } = "";
    public TimeSpan Duration { get; set; }
}

public sealed class VerifyReport
{
    public bool Success { get; set; }
    public BackupManifest? Manifest { get; set; }
    public long FilesChecked { get; set; }
    public List<string> Errors { get; } = new();
    public List<string> Warnings { get; } = new();
}

public sealed class HealthItem
{
    public required HealthLevel Level { get; init; }
    public required string Text { get; init; }
}

public sealed class HealthReport
{
    public List<HealthItem> Items { get; } = new();
    public long TotalSelectedBytes { get; set; }
    public List<string> IncompleteProfiles { get; } = new();
    public bool CanProceed => Items.All(i => i.Level != HealthLevel.Error);
}

/// <summary>Thrown when an encrypted package cannot be opened with the supplied password.</summary>
public sealed class InvalidPackagePasswordException : Exception
{
    public InvalidPackagePasswordException(string message) : base(message) { }
}

/// <summary>Thrown when a package is structurally invalid (bad magic, missing manifest/Local State, unsupported format).</summary>
public sealed class CorruptPackageException : Exception
{
    public CorruptPackageException(string message) : base(message) { }
    public CorruptPackageException(string message, Exception inner) : base(message, inner) { }
}

public static class FormatHelpers
{
    public static string Bytes(long bytes)
    {
        if (bytes < 0) return "0 B";
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double v = bytes; int u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return u == 0 ? $"{bytes} B" : $"{v:0.##} {units[u]}";
    }

    public static string Duration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m" :
        t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}m {t.Seconds}s" :
        $"{Math.Max(0, (int)Math.Ceiling(t.TotalSeconds))}s";
}
