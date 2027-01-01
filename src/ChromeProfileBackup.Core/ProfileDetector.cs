using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ChromeProfileBackup.Core;

/// <summary>
/// Detects Chrome profiles in a User Data directory.
/// A profile is: the "Default" folder, any "Profile N" folder, or any folder that
/// Chrome registered in Local State -> profile.info_cache. System folders that live
/// beside profiles (Crashpad, ShaderCache, ...) are never listed as profiles.
/// No limit on profile count — built for 100+ profiles.
/// </summary>
public static partial class ProfileDetector
{
    /// <summary>Folders inside User Data that are NOT user profiles.</summary>
    public static readonly IReadOnlySet<string> SystemFolderNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Crashpad", "ShaderCache", "GrShaderCache", "GraphiteDawnCache", "System Profile",
        "Guest Profile", "BrowserMetrics", "CertificateRevocation", "OriginTrials",
        "SSLErrorAssistant", "FileTypePolicies", "MEIPreload", "ZxcvbnData",
        "segmentation_platform", "component_crx_cache", "extensions_crx_cache",
        "Safe Browsing", "PrivacySandboxAttestationsPreloaded", "OnDeviceHeadSuggestModel",
        "OptimizationHints", "PKIMetadata", "TrustTokenKeyCommitments", "Subresource Filter",
        "WidevineCdm", "hyphen-data", "Crowd Deny", "FirstPartySetsPreloaded",
        "AmountExtractionHeuristicRegexes", "AutofillStates", "TpcdMetadata",
    };

    /// <summary>Regenerable cache folders inside a profile. Excluded from backup by default
    /// (they can be many GB and Chrome rebuilds them); user can tick "Include cache".</summary>
    public static readonly IReadOnlySet<string> CacheFolderNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache",
        "ShaderCache", "GrShaderCache", "Media Cache", "CacheStorage", "ScriptCache",
        "Application Cache", "blob_storage",
    };

    /// <summary>Lock/singleton files that must never be copied into a backup.</summary>
    public static readonly IReadOnlySet<string> ExcludedFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "SingletonLock", "SingletonCookie", "SingletonSocket", "lockfile",
    };

    [GeneratedRegex(@"^Profile \d+$", RegexOptions.IgnoreCase)]
    private static partial Regex ProfileFolderRegex();

    public static bool IsProfileDirectoryName(string name) =>
        name.Equals("Default", StringComparison.OrdinalIgnoreCase) || ProfileFolderRegex().IsMatch(name);

    /// <summary>Default Chrome User Data path for the current OS/user.</summary>
    public static string DefaultUserDataPath()
    {
        if (OperatingSystem.IsWindows())
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(local, "Google", "Chrome", "User Data");
        }
        if (OperatingSystem.IsMacOS())
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Library", "Application Support", "Google", "Chrome");
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".config", "google-chrome");
    }

    public static bool IsChromeRunning()
    {
        try { return Process.GetProcessesByName("chrome").Length > 0; }
        catch { return false; }
    }

    public static async Task<DetectionResult> DetectAsync(string userDataPath, CancellationToken ct = default)
    {
        var localStatePath = Path.Combine(userDataPath, "Local State");
        var result = new DetectionResult
        {
            UserDataPath = userDataPath,
            LocalStatePath = localStatePath,
            UserDataExists = Directory.Exists(userDataPath),
            LocalStateExists = File.Exists(localStatePath),
            ChromeRunning = IsChromeRunning(),
        };
        if (!result.UserDataExists) return result;

        // 1) Read profile registrations (names / e-mails / avatars) from Local State.
        var infoCache = new Dictionary<string, LocalStateService.ProfileRegistration>(StringComparer.OrdinalIgnoreCase);
        if (result.LocalStateExists)
        {
            try { infoCache = LocalStateService.ReadRegistrations(localStatePath); }
            catch (Exception ex)
            {
                // Corrupted Local State: still list folders, but say clearly what is wrong.
                var withError = new DetectionResult
                {
                    UserDataPath = userDataPath,
                    LocalStatePath = localStatePath,
                    UserDataExists = true,
                    LocalStateExists = true,
                    LocalStateError = $"Local State file could not be read ({ex.Message}). " +
                                      "Profile folders are listed, but names/avatars may be missing and backup is blocked until this is fixed.",
                    ChromeRunning = result.ChromeRunning,
                };
                await FillProfilesAsync(withError, infoCache, ct).ConfigureAwait(false);
                return withError;
            }
        }

        await FillProfilesAsync(result, infoCache, ct).ConfigureAwait(false);
        return result;
    }

    private static async Task FillProfilesAsync(DetectionResult result,
        Dictionary<string, LocalStateService.ProfileRegistration> infoCache, CancellationToken ct)
    {
        var dirs = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(result.UserDataPath))
            {
                var name = Path.GetFileName(dir);
                if (SystemFolderNames.Contains(name)) continue;
                if (IsProfileDirectoryName(name) || infoCache.ContainsKey(name))
                    dirs.Add(name);
            }
        }
        catch (Exception ex)
        {
            result.Profiles.Add(new ChromeProfileInfo
            {
                DirectoryName = "(User Data)",
                FullPath = result.UserDataPath,
                DisplayName = "User Data folder is not accessible",
                Accessible = false,
            });
            result.Profiles[0].Issues.Add(ex.Message);
            return;
        }

        // Registered in Local State but folder missing -> show it, flagged, never silently dropped.
        foreach (var name in infoCache.Keys)
            if (!SystemFolderNames.Contains(name)) dirs.Add(name);

        var profiles = new List<ChromeProfileInfo>();
        foreach (var name in dirs)
        {
            ct.ThrowIfCancellationRequested();
            var full = Path.Combine(result.UserDataPath, name);
            infoCache.TryGetValue(name, out var reg);
            var p = new ChromeProfileInfo
            {
                DirectoryName = name,
                FullPath = full,
                DisplayName = !string.IsNullOrWhiteSpace(reg?.Name) ? reg!.Name : name,
                UserName = reg?.UserName ?? "",
                AvatarIcon = reg?.AvatarIcon ?? "",
                FolderExists = Directory.Exists(full),
            };
            if (!p.FolderExists)
            {
                p.Accessible = false;
                p.Issues.Add("Registered in Local State but the profile folder is missing.");
            }
            profiles.Add(p);
        }

        // Size / health scan in parallel (100+ profiles, each can be GBs — enumeration only, no file reads
        // except a Preferences JSON sanity parse).
        await Task.Run(() =>
        {
            Parallel.ForEach(profiles, new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Min(8, Environment.ProcessorCount * 2),
                CancellationToken = ct,
            }, p => ScanProfile(p));
        }, ct).ConfigureAwait(false);

        // Default first, then Profile 1, 2, 3 ... in numeric order, then anything else A-Z.
        profiles.Sort((a, b) =>
        {
            int ka = SortKey(a.DirectoryName), kb = SortKey(b.DirectoryName);
            return ka != kb ? ka.CompareTo(kb)
                            : string.Compare(a.DirectoryName, b.DirectoryName, StringComparison.OrdinalIgnoreCase);
        });
        result.Profiles.AddRange(profiles);
    }

    private static int SortKey(string dir)
    {
        if (dir.Equals("Default", StringComparison.OrdinalIgnoreCase)) return 0;
        if (dir.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(dir.AsSpan(8), out var n)) return n + 1;
        return int.MaxValue;
    }

    private static void ScanProfile(ChromeProfileInfo p)
    {
        if (!p.FolderExists) return;
        try
        {
            long size = 0, count = 0;
            DateTime? lastMod = null;
            foreach (var file in Directory.EnumerateFiles(p.FullPath, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var fi = new FileInfo(file);
                    size += fi.Length;
                    count++;
                }
                catch { /* one unreadable file must not hide the whole profile; backup reports it precisely */ }
            }
            p.SizeBytes = size;
            p.FileCount = count;

            var prefs = Path.Combine(p.FullPath, "Preferences");
            p.HasPreferences = File.Exists(prefs);
            p.HasBookmarks = File.Exists(Path.Combine(p.FullPath, "Bookmarks"));
            p.HasAccountBookmarks = File.Exists(Path.Combine(p.FullPath, "Account Bookmarks"));
            p.HasHistory = File.Exists(Path.Combine(p.FullPath, "History"));
            if (p.HasPreferences)
            {
                lastMod = File.GetLastWriteTimeUtc(prefs);
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllBytes(prefs));
                }
                catch { p.Issues.Add("Preferences file is not valid JSON (profile may be corrupted)."); }
            }
            else p.Issues.Add("Preferences file is missing (incomplete profile).");
            if (!p.HasBookmarks && !p.HasAccountBookmarks)
                p.Issues.Add("Bookmarks file is missing.");
            if (!p.HasHistory) p.Issues.Add("History file is missing.");
            p.LastModifiedUtc = lastMod ?? Directory.GetLastWriteTimeUtc(p.FullPath);

            var pic = Path.Combine(p.FullPath, "Google Profile Picture.png");
            if (File.Exists(pic)) p.GoogleProfilePicturePath = pic;
        }
        catch (Exception ex)
        {
            p.Accessible = false;
            p.Issues.Add($"Profile folder is not accessible: {ex.Message}");
        }
    }

    /// <summary>True when any path segment is a regenerable cache folder.</summary>
    public static bool IsCachePath(string relativePath)
    {
        foreach (var segment in relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            if (CacheFolderNames.Contains(segment)) return true;
        return false;
    }
}
