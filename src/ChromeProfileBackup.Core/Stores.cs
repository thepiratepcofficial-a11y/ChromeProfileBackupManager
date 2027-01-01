using System.Text.Json;

namespace ChromeProfileBackup.Core;

/// <summary>User settings, persisted as JSON (app passes %LOCALAPPDATA%\ChromeProfileBackupManager\settings.json).
/// The backup password is NEVER part of settings — it is asked every time and never stored.</summary>
public sealed class AppSettings
{
    public string DefaultBackupFolder { get; set; } = "";
    /// <summary>Auto-select an external drive / other partition for new backups (owner request).
    /// A destination the user explicitly browsed/typed is never overridden.</summary>
    public bool AutoSelectBackupDrive { get; set; } = true;
    public bool BackupDestinationIsAuto { get; set; } = false;       // current folder came from auto-select
    public bool BackupDestinationUserChosen { get; set; } = false;   // user picked it: hands off
    public string DefaultRestoreUserDataPath { get; set; } = "";
    public string CustomUserDataPath { get; set; } = "";       // empty = auto-detect default Chrome path
    public bool EncryptionDefaultOn { get; set; } = true;
    public bool IncludeCacheDefault { get; set; } = false;
    public bool RegistryBackupDefault { get; set; } = false;   // optional module, default OFF (owner decision)
    public bool LiveBackupDefault { get; set; } = true;        // Chrome can stay open (VSS snapshot)
    public CompressionChoice Compression { get; set; } = CompressionChoice.Optimal;
    public VerifyMode VerifyAfterBackup { get; set; } = VerifyMode.Quick;
    public string TempFolder { get; set; } = "";
    public bool AutoNaming { get; set; } = true;
    public bool DarkTheme { get; set; } = true;
    public string LogFolder { get; set; } = "";
}

public static class SettingsStore
{
    public static AppSettings Load(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), PackageIO.JsonOptions)
                       ?? new AppSettings();
        }
        catch { /* corrupted settings must never stop the app opening */ }
        return new AppSettings();
    }

    public static void Save(string path, AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, PackageIO.JsonOptions));
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>One row in Backup History.</summary>
public sealed class HistoryEntry
{
    public string PackagePath { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public int ProfileCount { get; set; }
    public long PackageSizeBytes { get; set; }
    public bool Encrypted { get; set; }
    public bool? Verified { get; set; }          // null = never verified
    public bool Complete { get; set; } = true;
    /// <summary>Manifest BackupId when known (v0.1.3+ packages); empty for older ones.</summary>
    public string BackupId { get; set; } = "";
    public string FileName => Path.GetFileName(PackagePath);
    /// <summary>Package file was moved/deleted since it was recorded.</summary>
    public bool IsMissing => !File.Exists(PackagePath);
}

/// <summary>Local JSON history of backup packages this app created or opened. Local only, no cloud.</summary>
public sealed class HistoryStore
{
    private readonly string _path;
    public List<HistoryEntry> Entries { get; private set; } = new();

    public HistoryStore(string path)
    {
        _path = path;
        try
        {
            if (File.Exists(path))
                Entries = JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(path), PackageIO.JsonOptions)
                          ?? new List<HistoryEntry>();
        }
        catch { Entries = new List<HistoryEntry>(); }
    }

    public void AddOrUpdate(HistoryEntry entry)
    {
        Entries.RemoveAll(e => e.PackagePath.Equals(entry.PackagePath, StringComparison.OrdinalIgnoreCase));
        Entries.Insert(0, entry);
        Save();
    }

    public void Remove(string packagePath)
    {
        Entries.RemoveAll(e => e.PackagePath.Equals(packagePath, StringComparison.OrdinalIgnoreCase));
        Save();
    }

    public void SetVerified(string packagePath, bool verified)
    {
        var entry = Entries.FirstOrDefault(e =>
            e.PackagePath.Equals(packagePath, StringComparison.OrdinalIgnoreCase));
        if (entry != null) { entry.Verified = verified; Save(); }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Entries, PackageIO.JsonOptions));
            File.Move(tmp, _path, overwrite: true);
        }
        catch { /* history is a convenience; never break backup/restore over it */ }
    }
}

/// <summary>
/// Record of the most recent restore, persisted so the user can undo it in one click:
/// previous Local State + overwritten folders live in the safety backup; profiles the
/// restore added are removed again. Only meaningful while the safety backup exists.
/// </summary>
public sealed class LastRestoreRecord
{
    public DateTime RestoredUtc { get; set; }
    public string PackagePath { get; set; } = "";
    public string BackupId { get; set; } = "";
    public string DestinationUserDataPath { get; set; } = "";
    public string? SafetyBackupPath { get; set; }
    /// <summary>Original directory in backup -> directory restored as.</summary>
    public Dictionary<string, string> RestoredDirectoryMap { get; set; } = new();
    /// <summary>Destination folders the restore created (did not exist before): undo deletes them.</summary>
    public List<string> AddedDirectories { get; set; } = new();
    /// <summary>Destination folders the restore overwrote: undo puts the safety copies back.</summary>
    public List<string> OverwrittenDirectories { get; set; } = new();
    public bool HadLocalStateBefore { get; set; }
    public bool Undone { get; set; }
}

public static class LastRestoreStore
{
    public static void Save(string path, LastRestoreRecord record)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(record, PackageIO.JsonOptions));
            File.Move(tmp, path, overwrite: true);
        }
        catch { /* undo is a safety net; failing to record must not fail the restore */ }
    }

    public static LastRestoreRecord? Load(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<LastRestoreRecord>(
                    File.ReadAllText(path), PackageIO.JsonOptions);
        }
        catch { /* corrupted record = no undo, never a crash */ }
        return null;
    }

    public static void Clear(string path)
    {
        try { File.Delete(path); } catch { }
    }
}
