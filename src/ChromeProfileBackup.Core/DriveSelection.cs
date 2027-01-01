namespace ChromeProfileBackup.Core;

/// <summary>One drive/partition the app could put a backup package on.
/// The app layer fills this from DriveInfo; Core only decides, so the choice
/// logic is unit-testable without real drives.</summary>
public sealed class DriveCandidate
{
    public required string Root { get; init; }              // e.g. "C:\", "E:\"
    public DriveType Type { get; init; } = DriveType.Fixed;
    public bool IsReady { get; init; } = true;
    public long FreeBytes { get; init; }
    public long TotalBytes { get; init; }
    public bool IsSystemDrive { get; init; }                // holds Windows
    public bool ContainsUserData { get; init; }             // holds Chrome User Data
    public string VolumeLabel { get; init; } = "";
}

public enum DriveChoiceKind
{
    ExternalDrive,      // removable/external drive with enough space (best)
    OtherPartition,     // fixed non-system partition with enough space
    InsufficientSpace,  // best non-system drive, but free space is short
    FallbackSameDrive,  // nothing better exists; current default folder
}

/// <summary>Result of auto destination selection.</summary>
public sealed class DriveChoice
{
    public required string Folder { get; init; }            // <root>\ChromeProfileBackups (or fallback folder)
    public required string Root { get; init; }
    public required DriveChoiceKind Kind { get; init; }
    public required string Reason { get; init; }
    public long FreeBytes { get; init; }
    public long RequiredBytes { get; init; }                // estimate + safety margin
    public bool EnoughSpace { get; init; }
    public bool SameDriveAsUserData { get; init; }
}

/// <summary>
/// Picks where a backup package should go (owner request, 2027-01-01):
/// a backup on the same drive as Windows/Chrome is lost with a Windows
/// reinstall or drive failure, so prefer (a) an external/removable drive,
/// then (b) another partition of the same disk, then (c) the best
/// non-system drive even if space is short (flagged), and only then
/// (d) fall back to the current default folder (flagged same-drive).
/// </summary>
public static class DriveSelector
{
    public const string BackupFolderName = "ChromeProfileBackups";

    /// <summary>Estimate + 5% safety margin.</summary>
    public static long RequiredBytes(long estimatedBytes) =>
        estimatedBytes <= 0 ? 0 : estimatedBytes + estimatedBytes / 20;

    public static DriveChoice Choose(
        IReadOnlyList<DriveCandidate> candidates,
        long estimatedBytes,
        string fallbackFolder,
        string? userDataPath = null)
    {
        long required = RequiredBytes(estimatedBytes);
        string? userDataRoot = userDataPath != null ? RootOfPath(userDataPath) : null;
        bool SameAsUserData(DriveCandidate c) =>
            c.ContainsUserData || (userDataRoot != null && SameRoot(c.Root, userDataRoot));

        var ready = candidates
            .Where(c => c.IsReady && c.Type is DriveType.Removable or DriveType.Fixed or DriveType.Network)
            .ToList();
        bool Enough(DriveCandidate c) => c.FreeBytes >= required;

        // (a) External/removable drive with enough space, most free first.
        var external = ready
            .Where(c => c.Type == DriveType.Removable && !SameAsUserData(c) && Enough(c))
            .OrderByDescending(c => c.FreeBytes).FirstOrDefault();
        if (external != null)
            return Make(external, DriveChoiceKind.ExternalDrive, required, sameDrive: false,
                $"external/removable drive {DisplayRoot(external.Root)}" +
                LabelSuffix(external) + $", {FormatHelpers.Bytes(external.FreeBytes)} free");

        // (b) Fixed partition that is neither the system drive nor the
        //     User Data drive, with enough space, most free first.
        var partition = ready
            .Where(c => c.Type == DriveType.Fixed && !c.IsSystemDrive && !SameAsUserData(c) && Enough(c))
            .OrderByDescending(c => c.FreeBytes).FirstOrDefault();
        if (partition != null)
            return Make(partition, DriveChoiceKind.OtherPartition, required, sameDrive: false,
                $"other partition {DisplayRoot(partition.Root)}" +
                LabelSuffix(partition) + $", {FormatHelpers.Bytes(partition.FreeBytes)} free");

        // (c) Best non-system, non-User-Data candidate even if space is
        //     short (or only a network drive qualifies) — flagged so the
        //     UI/health check can warn instead of silently using C:.
        var best = ready
            .Where(c => !c.IsSystemDrive && !SameAsUserData(c))
            .OrderByDescending(c => c.FreeBytes).FirstOrDefault();
        if (best != null)
        {
            bool enough = Enough(best);
            string what = best.Type switch
            {
                DriveType.Removable => "external/removable drive",
                DriveType.Network => "network drive",
                _ => "other partition",
            };
            return Make(best,
                enough ? (best.Type == DriveType.Removable
                            ? DriveChoiceKind.ExternalDrive : DriveChoiceKind.OtherPartition)
                       : DriveChoiceKind.InsufficientSpace,
                required, sameDrive: false,
                $"{what} {DisplayRoot(best.Root)}" + LabelSuffix(best) +
                $", {FormatHelpers.Bytes(best.FreeBytes)} free" +
                (enough ? "" : $" — less than the estimated {FormatHelpers.Bytes(required)} needed"));
        }

        // (d) Only the system/User Data drive exists: keep the current
        //     default folder and flag it, never pretend it is safe.
        string fallbackRoot = RootOfPath(fallbackFolder) ?? fallbackFolder;
        var fallbackDrive = ready.FirstOrDefault(c => SameRoot(c.Root, fallbackRoot));
        return new DriveChoice
        {
            Folder = fallbackFolder,
            Root = fallbackRoot,
            Kind = DriveChoiceKind.FallbackSameDrive,
            Reason = "no external drive or other partition found — using the current folder " +
                     "on the same drive as Windows/Chrome",
            FreeBytes = fallbackDrive?.FreeBytes ?? 0,
            RequiredBytes = required,
            EnoughSpace = fallbackDrive != null && Enough(fallbackDrive),
            SameDriveAsUserData = userDataRoot == null || SameRoot(fallbackRoot, userDataRoot),
        };
    }

    private static DriveChoice Make(DriveCandidate c, DriveChoiceKind kind, long required,
                                    bool sameDrive, string reason) => new()
    {
        Folder = CombineRoot(c.Root, BackupFolderName),
        Root = c.Root,
        Kind = kind,
        Reason = reason,
        FreeBytes = c.FreeBytes,
        RequiredBytes = required,
        EnoughSpace = c.FreeBytes >= required,
        SameDriveAsUserData = sameDrive,
    };

    private static string LabelSuffix(DriveCandidate c) =>
        string.IsNullOrWhiteSpace(c.VolumeLabel) ? "" : $" ({c.VolumeLabel.Trim()})";

    public static string DisplayRoot(string root) =>
        root.EndsWith('\\') || root.EndsWith('/') ? root : root + "\\";

    /// <summary>Join a drive root and folder name, Windows-style for drive-letter roots
    /// (also correct in tests running on Linux).</summary>
    public static string CombineRoot(string root, string folder)
    {
        if (root.Length >= 2 && char.IsLetter(root[0]) && root[1] == ':')
            return root.TrimEnd('\\', '/') + "\\" + folder;
        return Path.Combine(root, folder);
    }

    /// <summary>Drive root of a path: "C:\" for C:\Users\..., "\\server\share" for UNC,
    /// "/" for POSIX paths. Null when it cannot be determined.</summary>
    public static string? RootOfPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        path = path.Trim();
        if (path.Length >= 2 && char.IsLetter(path[0]) && path[1] == ':')
            return char.ToUpperInvariant(path[0]) + ":\\";
        if (path.StartsWith(@"\\"))
        {
            var parts = path.TrimStart('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 2 ? $@"\\{parts[0]}\{parts[1]}" : null;
        }
        if (path.StartsWith('/')) return "/";
        var root = Path.GetPathRoot(path);
        return string.IsNullOrEmpty(root) ? null : root;
    }

    public static bool SameRoot(string? a, string? b)
    {
        var ra = RootOfPath(a) ?? a;
        var rb = RootOfPath(b) ?? b;
        if (string.IsNullOrEmpty(ra) || string.IsNullOrEmpty(rb)) return false;
        return ra.TrimEnd('\\', '/').Equals(rb.TrimEnd('\\', '/'),
                                            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True when two paths live on the same drive/volume root.</summary>
    public static bool IsSameDrive(string? pathA, string? pathB) =>
        pathA != null && pathB != null && SameRoot(pathA, pathB);
}
