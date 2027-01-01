using System.Diagnostics;
using System.Management;
using System.Security.Principal;
using ChromeProfileBackup.Core;

namespace ChromeProfileBackup.App;

/// <summary>Locates the installed Chrome browser on Windows (for the dashboard status).</summary>
public static class ChromeLocator
{
    public static string? FindChromeExe()
    {
        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Google", "Chrome", "Application", "chrome.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "Google", "Chrome", "Application", "chrome.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Google", "Chrome", "Application", "chrome.exe"),
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>Opens Chrome directly in one profile (post-restore check button).
    /// ArgumentList keeps "--profile-directory=Profile 2" correctly quoted.</summary>
    public static bool OpenProfile(string profileDirectory)
    {
        var exe = FindChromeExe();
        if (exe == null) return false;
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = true };
            psi.ArgumentList.Add("--profile-directory=" + profileDirectory);
            Process.Start(psi);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Opens Chrome's official Password Manager settings (export/import
    /// passwords), optionally inside one restored profile. This is Chrome's own
    /// supported password-transfer route — no extraction or decryption bypass.</summary>
    public static bool OpenPasswordManagerSettings(string? profileDirectory = null)
    {
        var exe = FindChromeExe();
        if (exe == null) return false;
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = true };
            if (!string.IsNullOrEmpty(profileDirectory))
                psi.ArgumentList.Add("--profile-directory=" + profileDirectory);
            psi.ArgumentList.Add(LoginTransferHelp.PasswordManagerSettingsUrl);
            Process.Start(psi);
            return true;
        }
        catch { return false; }
    }

    public static string? ChromeVersion()
    {
        var exe = FindChromeExe();
        if (exe == null) return null;
        try { return FileVersionInfo.GetVersionInfo(exe).FileVersion; }
        catch { return null; }
    }
}

/// <summary>Enumerates real Windows drives/partitions for auto destination selection.
/// Decision logic lives in Core (DriveSelector) so it is unit-tested; this only reads DriveInfo.</summary>
public static class DriveEnumerator
{
    public static List<DriveCandidate> Enumerate(string userDataPath)
    {
        string? systemRoot = DriveSelector.RootOfPath(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        string? userDataRoot = DriveSelector.RootOfPath(userDataPath);
        var result = new List<DriveCandidate>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            bool ready;
            long free = 0, total = 0;
            string label = "";
            try
            {
                ready = drive.IsReady;
                if (ready)
                {
                    free = drive.AvailableFreeSpace;
                    total = drive.TotalSize;
                    label = drive.VolumeLabel ?? "";
                }
            }
            catch { ready = false; }   // a flaky card reader must not break the page
            result.Add(new DriveCandidate
            {
                Root = drive.RootDirectory.FullName,
                Type = drive.DriveType,
                IsReady = ready,
                FreeBytes = free,
                TotalBytes = total,
                IsSystemDrive = systemRoot != null &&
                                DriveSelector.SameRoot(drive.RootDirectory.FullName, systemRoot),
                ContainsUserData = userDataRoot != null &&
                                   DriveSelector.SameRoot(drive.RootDirectory.FullName, userDataRoot),
                VolumeLabel = label,
            });
        }
        return result;
    }
}

/// <summary>Admin/elevation check. The app normally runs asInvoker; only the live-backup
/// snapshot helper is elevated (one UAC prompt), because VSS requires admin.</summary>
public static class Elevation
{
    public static bool IsElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }
}

/// <summary>
/// Live backup snapshot via Windows Volume Shadow Copy (WMI Win32_ShadowCopy).
/// Creates a point-in-time snapshot of the volume holding Chrome User Data and
/// exposes the User Data folder inside it, so locked SQLite/Preferences files are
/// copied consistently while Chrome keeps running. Requires elevation.
/// The snapshot is always deleted on Dispose (engine finally-block, incl. cancel).
/// </summary>
public sealed class VssSnapshotProvider : ISnapshotProvider
{
    public Task<SnapshotAttempt> TryCreateAsync(string userDataPath, CancellationToken ct = default) =>
        Task.Run(() => Create(userDataPath, ct), ct);

    private static SnapshotAttempt Create(string userDataPath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var root = DriveSelector.RootOfPath(userDataPath);
        if (root == null)
            return SnapshotAttempt.Fail($"could not determine the drive of {userDataPath}");
        if (!Elevation.IsElevated())
            return SnapshotAttempt.Fail("Volume Shadow Copy needs administrator rights (UAC prompt was not approved)");

        ManagementObject? shadow = null;
        try
        {
            using var shadowClass = new ManagementClass("Win32_ShadowCopy");
            using var inParams = shadowClass.GetMethodParameters("Create");
            inParams["Volume"] = root;
            inParams["Context"] = "ClientAccessible";
            using var outParams = shadowClass.InvokeMethod("Create", inParams, null);
            uint returnValue = Convert.ToUInt32(outParams["ReturnValue"]);
            if (returnValue != 0)
                return SnapshotAttempt.Fail(
                    $"Win32_ShadowCopy.Create failed for {root}: {Describe(returnValue)} (code {returnValue})");
            string shadowId = Convert.ToString(outParams["ShadowID"]) ?? "";

            using var searcher = new ManagementObjectSearcher(
                $"SELECT * FROM Win32_ShadowCopy WHERE ID='{shadowId}'");
            foreach (ManagementObject obj in searcher.Get())
            {
                shadow = obj;
                break;
            }
            if (shadow == null)
                return SnapshotAttempt.Fail("snapshot was created but could not be found afterwards");

            string deviceObject = Convert.ToString(shadow["DeviceObject"]) ?? "";
            string relative = userDataPath[root.Length..].TrimStart('\\', '/');
            string snapshotUserData = deviceObject.TrimEnd('\\') + "\\" + relative;
            if (!Directory.Exists(snapshotUserData))
            {
                try { shadow.Delete(); } catch { }
                shadow.Dispose();
                return SnapshotAttempt.Fail(
                    $"snapshot created but User Data not readable inside it ({snapshotUserData})");
            }
            return SnapshotAttempt.Ok(new VssSnapshot(shadow, snapshotUserData,
                $"Volume Shadow Copy of {root}, id {shadowId}"));
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException
                                       or System.Runtime.InteropServices.COMException)
        {
            try { shadow?.Delete(); } catch { }
            shadow?.Dispose();
            return SnapshotAttempt.Fail("Volume Shadow Copy error: " + ex.Message);
        }
    }

    private static string Describe(uint code) => code switch
    {
        1 => "access denied",
        2 => "invalid argument",
        3 => "volume not found",
        4 => "volume not supported for shadow copies",
        5 => "unsupported shadow copy context",
        6 => "insufficient storage for the snapshot",
        7 => "volume is in use",
        8 => "maximum number of shadow copies reached",
        9 => "another shadow copy operation is already in progress",
        10 => "shadow copy provider vetoed the operation",
        11 => "shadow copy provider not registered",
        12 => "shadow copy provider failure",
        _ => "unknown error",
    };

    private sealed class VssSnapshot : IBackupSnapshot
    {
        private ManagementObject? _shadow;
        public string SnapshotUserDataPath { get; }
        public string Description { get; }

        public VssSnapshot(ManagementObject shadow, string snapshotUserDataPath, string description)
        {
            _shadow = shadow;
            SnapshotUserDataPath = snapshotUserDataPath;
            Description = description;
        }

        public void Dispose()
        {
            try { _shadow?.Delete(); } catch { /* best effort; engine logs failures */ }
            _shadow?.Dispose();
            _shadow = null;
        }
    }
}

/// <summary>
/// OPTIONAL Windows Registry module for Chrome-related keys (default OFF).
/// Chrome User Data + Local State are the mandatory backup; registry data is extra
/// and is only exported/imported when the user explicitly ticks it, because
/// incompatible registry settings on a fresh Windows can cause problems.
///
/// Uses reg.exe (native Windows tool) for query/export/import.
/// Profile registration does NOT live in the registry — it lives in Local State.
/// This module never substitutes for profile files.
/// </summary>
public static class RegistryService
{
    public sealed record ChromeKey(string KeyPath, bool IsPolicyKey, string FileName);

    public static readonly IReadOnlyList<ChromeKey> KnownKeys = new[]
    {
        new ChromeKey(@"HKEY_CURRENT_USER\Software\Google\Chrome", false, "HKCU-Software-Google-Chrome.reg"),
        new ChromeKey(@"HKEY_LOCAL_MACHINE\Software\Google\Chrome", false, "HKLM-Software-Google-Chrome.reg"),
        new ChromeKey(@"HKEY_LOCAL_MACHINE\Software\WOW6432Node\Google\Chrome", false, "HKLM-WOW6432Node-Google-Chrome.reg"),
        new ChromeKey(@"HKEY_CURRENT_USER\Software\Policies\Google\Chrome", true, "HKCU-Policies-Google-Chrome.reg"),
        new ChromeKey(@"HKEY_LOCAL_MACHINE\Software\Policies\Google\Chrome", true, "HKLM-Policies-Google-Chrome.reg"),
    };

    public sealed record DetectedKey(ChromeKey Key, bool Exists);

    public static List<DetectedKey> DetectKeys() =>
        KnownKeys.Select(k => new DetectedKey(k, KeyExists(k.KeyPath))).ToList();

    public static bool KeyExists(string keyPath)
    {
        var (exit, _, _) = RunReg("query", keyPath);
        return exit == 0;
    }

    /// <summary>Export every existing known key into <paramref name="folder"/>.
    /// Returns the files to include in the package plus report lines. Missing keys are
    /// normal (not every PC has all five) and are reported, not treated as errors.</summary>
    public static (List<RegistryFileToInclude> Files, List<string> Report) ExportExistingKeys(string folder)
    {
        Directory.CreateDirectory(folder);
        var files = new List<RegistryFileToInclude>();
        var report = new List<string>();
        foreach (var detected in DetectKeys())
        {
            if (!detected.Exists)
            {
                report.Add($"Registry key not present (normal): {detected.Key.KeyPath}");
                continue;
            }
            var target = Path.Combine(folder, detected.Key.FileName);
            var (exit, _, error) = RunReg("export", detected.Key.KeyPath, target, "/y");
            if (exit == 0 && File.Exists(target))
            {
                files.Add(new RegistryFileToInclude
                {
                    KeyPath = detected.Key.KeyPath,
                    FilePath = target,
                    IsPolicyKey = detected.Key.IsPolicyKey,
                });
                report.Add($"Registry key exported: {detected.Key.KeyPath}" +
                           (detected.Key.IsPolicyKey ? " (policy key)" : ""));
            }
            else
            {
                report.Add($"Registry key could NOT be exported: {detected.Key.KeyPath} ({error.Trim()})");
            }
        }
        return (files, report);
    }

    /// <summary>
    /// Import extracted .reg files after explicit user confirmation.
    /// Existing keys are safety-exported first. Policy keys are skipped unless
    /// <paramref name="includePolicies"/> is separately ticked (managed-policy warning
    /// is shown by the UI). HKLM failures (needs administrator) are reported and do
    /// not fail the profile restore.
    /// </summary>
    public static List<string> ImportKeys(
        IReadOnlyList<ManifestRegistryEntry> entries,
        string extractFolder,
        bool includePolicies,
        string safetyFolder)
    {
        var report = new List<string>();
        Directory.CreateDirectory(safetyFolder);

        foreach (var entry in entries)
        {
            if (entry.IsPolicyKey && !includePolicies)
            {
                report.Add($"Skipped policy key (not ticked): {entry.KeyPath}");
                continue;
            }
            var regFile = Path.Combine(extractFolder, Path.GetFileName(entry.EntryPath));
            if (!File.Exists(regFile))
            {
                report.Add($"Registry file missing, skipped: {entry.KeyPath}");
                continue;
            }

            // Safety-export the current key before touching it.
            if (KeyExists(entry.KeyPath))
            {
                var safetyFile = Path.Combine(safetyFolder,
                    "before-restore-" + Path.GetFileName(regFile));
                var (sExit, _, sError) = RunReg("export", entry.KeyPath, safetyFile, "/y");
                report.Add(sExit == 0
                    ? $"Safety export of existing key saved: {safetyFile}"
                    : $"WARNING: could not safety-export {entry.KeyPath} ({sError.Trim()}) — import skipped for safety.");
                if (sExit != 0) continue;
            }

            var (exit, _, error) = RunReg("import", regFile);
            if (exit == 0)
            {
                report.Add($"Registry key restored: {entry.KeyPath}" +
                           (entry.IsPolicyKey ? " (policy key — managed settings may now apply)" : ""));
            }
            else
            {
                var adminHint = entry.KeyPath.StartsWith("HKEY_LOCAL_MACHINE", StringComparison.OrdinalIgnoreCase)
                    ? " HKLM keys need the app to run as administrator."
                    : "";
                report.Add($"Registry key could NOT be restored: {entry.KeyPath} ({error.Trim()}).{adminHint} " +
                           "Profile restore is not affected.");
            }
        }
        return report;
    }

    private static (int ExitCode, string StdOut, string StdErr) RunReg(params string[] arguments)
    {
        try
        {
            // ArgumentList: paths with spaces/Unicode (username "Isaac PC") stay intact.
            var psi = new ProcessStartInfo("reg.exe")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (var arg in arguments) psi.ArgumentList.Add(arg);
            using var process = Process.Start(psi)!;
            var stdOut = process.StandardOutput.ReadToEnd();
            var stdErr = process.StandardError.ReadToEnd();
            process.WaitForExit(30_000);
            return (process.ExitCode, stdOut, stdErr);
        }
        catch (Exception ex)
        {
            return (-1, "", ex.Message);
        }
    }
}
