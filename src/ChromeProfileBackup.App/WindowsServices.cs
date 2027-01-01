using System.Diagnostics;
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

    public static string? ChromeVersion()
    {
        var exe = FindChromeExe();
        if (exe == null) return null;
        try { return FileVersionInfo.GetVersionInfo(exe).FileVersion; }
        catch { return null; }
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
        var (exit, _, _) = RunReg($"query \"{keyPath}\"");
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
            var (exit, _, error) = RunReg($"export \"{detected.Key.KeyPath}\" \"{target}\" /y");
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
                var (sExit, _, sError) = RunReg($"export \"{entry.KeyPath}\" \"{safetyFile}\" /y");
                report.Add(sExit == 0
                    ? $"Safety export of existing key saved: {safetyFile}"
                    : $"WARNING: could not safety-export {entry.KeyPath} ({sError.Trim()}) — import skipped for safety.");
                if (sExit != 0) continue;
            }

            var (exit, _, error) = RunReg($"import \"{regFile}\"");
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

    private static (int ExitCode, string StdOut, string StdErr) RunReg(string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo("reg.exe", arguments)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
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
