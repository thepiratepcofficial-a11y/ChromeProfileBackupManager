using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;

namespace ChromeProfileBackup.Core;

/// <summary>
/// Restores selected profiles from a .cpb package into a Chrome User Data folder
/// (default: %LOCALAPPDATA%\Google\Chrome\User Data, or a fresh Windows install's).
///
/// Safety rules, in order:
///  1. Chrome running -> refuse (never killed by this app).
///  2. Existing profile folder (or Local State registration) at destination -> the caller
///     must have an explicit decision per profile, otherwise restore aborts before writing:
///     AddAsNew (recommended when merging — restore under the next free "Profile N" with
///     original name/avatar, existing profile untouched), Overwrite, or Skip.
///  3. Safety backup (default ON) copies the existing Local State and every profile
///     folder that is about to be overwritten, before anything is changed.
///  4. Directory structure is restored exactly; non-colliding profiles keep their original
///     directory name, AddAsNew profiles land in a fresh "Profile N" folder. Local State
///     registrations are merged under the directory actually restored (see
///     LocalStateService) so every profile appears in Chrome's profile picker with its
///     original name/avatar, without duplicates and without touching existing profiles.
///  5. Restored folders/key files are verified and a report + log are produced.
///
/// DPAPI limit (stated in the UI and report): saved passwords, cookies and Gmail
/// login sessions are protected by Windows DPAPI. On a different Windows install
/// they may not decrypt — the user signs in to each account again manually.
/// History, bookmarks, extensions and settings are preserved as files.
/// </summary>
public static class RestoreEngine
{
    /// <summary>
    /// Selected profiles that collide with the destination: the folder already exists with
    /// files, OR the destination Local State already registers that directory (restoring
    /// over it would replace that profile's identity even if its folder is empty/missing).
    /// </summary>
    public static List<string> FindConflicts(BackupManifest manifest, IReadOnlyList<string> selected,
        string destinationUserDataPath)
    {
        var registered = DestinationRegistrations(destinationUserDataPath);
        var conflicts = new List<string>();
        foreach (var dir in selected)
        {
            var path = Path.Combine(destinationUserDataPath, dir);
            bool folderCollision = Directory.Exists(path) &&
                                   Directory.EnumerateFileSystemEntries(path).Any();
            if (folderCollision || registered.Contains(dir))
                conflicts.Add(dir);
        }
        return conflicts;
    }

    private static HashSet<string> DestinationRegistrations(string destinationUserDataPath)
    {
        var registered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var localState = Path.Combine(destinationUserDataPath, "Local State");
        if (!File.Exists(localState)) return registered;
        try
        {
            foreach (var dir in LocalStateService.ReadRegistrations(localState).Keys)
                registered.Add(dir);
        }
        catch { /* unreadable destination Local State: folder collisions still detected;
                   the merge step keeps an unreadable copy aside instead of destroying it */ }
        return registered;
    }

    /// <summary>
    /// Next free "Profile N" directory name for an AddAsNew restore: N starts after the
    /// highest existing profile number at the destination (folders + Local State
    /// registrations), so destination gaps are not reused; names reserved by this restore
    /// plan are skipped if the candidate would land on one, so a planned as-is restore
    /// (e.g. "Profile 42") can never be allocated to a remapped profile.
    /// </summary>
    public static string AllocateProfileDirectory(string destinationUserDataPath,
        IEnumerable<string>? alsoReserved = null)
    {
        var atDestination = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(destinationUserDataPath))
            foreach (var dir in Directory.EnumerateDirectories(destinationUserDataPath))
                atDestination.Add(Path.GetFileName(dir));
        foreach (var dir in DestinationRegistrations(destinationUserDataPath))
            atDestination.Add(dir);

        var used = new HashSet<string>(atDestination, StringComparer.OrdinalIgnoreCase);
        if (alsoReserved != null)
            foreach (var dir in alsoReserved) used.Add(dir);

        // N starts after the highest number already at the destination, so gaps in the
        // destination numbering are not reused. Reserved plan names do not push N up by
        // themselves — they are only skipped if the candidate lands exactly on one.
        int max = 0;
        foreach (var name in atDestination)
            if (TryProfileNumber(name, out var n) && n > max) max = n;
        int candidate = max + 1;
        while (used.Contains($"Profile {candidate}")) candidate++;
        return $"Profile {candidate}";
    }

    private static bool TryProfileNumber(string directoryName, out int number)
    {
        number = 0;
        const string prefix = "Profile ";
        return directoryName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
               int.TryParse(directoryName[prefix.Length..], out number) && number > 0;
    }

    /// <summary>
    /// Plans where each selected profile will land: original directory -> destination
    /// directory, honouring conflict decisions (Skip excluded, AddAsNew remapped to the
    /// next free "Profile N", everything else keeps its original name). Used by the UI to
    /// preview the mapping in the conflict dialog and by RestoreAsync itself, so the
    /// preview and the real restore always agree. Profiles with a conflict but no
    /// decision are planned as-is here; RestoreAsync refuses to run until decided.
    /// </summary>
    public static Dictionary<string, string> PlanDestinationDirectories(
        BackupManifest manifest, IReadOnlyList<string> selected,
        IReadOnlyDictionary<string, ConflictAction> decisions, string destinationUserDataPath)
    {
        var plan = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        ConflictAction? DecisionFor(string dir) =>
            decisions.TryGetValue(dir, out var a) ? a : null;

        // Pass 1: reserve every as-is destination first, so allocation cannot hand a
        // remapped profile a name another selected profile is about to restore into.
        foreach (var dir in selected)
        {
            if (DecisionFor(dir) == ConflictAction.Skip) continue;
            if (DecisionFor(dir) == ConflictAction.AddAsNew) continue;
            plan[dir] = dir;
        }
        // Pass 2: allocate fresh directories for AddAsNew profiles, in selection order.
        var reserved = new HashSet<string>(plan.Values, StringComparer.OrdinalIgnoreCase);
        foreach (var dir in selected)
        {
            if (DecisionFor(dir) != ConflictAction.AddAsNew) continue;
            var allocated = AllocateProfileDirectory(destinationUserDataPath, reserved);
            plan[dir] = allocated;
            reserved.Add(allocated);
        }
        return plan;
    }

    public static async Task<RestoreReport> RestoreAsync(RestoreOptions options,
        IProgress<OperationProgress>? progress = null, CancellationToken ct = default)
    {
        var report = new RestoreReport();
        var log = new OperationLog();
        var stopwatch = Stopwatch.StartNew();

        try
        {
            if (options.SelectedDirectories.Count == 0)
                throw new InvalidOperationException("No profiles selected to restore.");
            if (options.CheckChromeRunning && ProfileDetector.IsChromeRunning())
                throw new InvalidOperationException(
                    "Google Chrome is running. Restore needs Chrome closed: Chrome locks profile " +
                    "files and would overwrite restored data with its in-memory state when it exits. " +
                    "Close all Chrome windows first, then restore. (This app never closes Chrome for you.)");

            log.Line($"Restore started. Package: {options.PackagePath}");
            log.Line($"Destination User Data: {options.DestinationUserDataPath}");
            log.Line("Note: saved passwords/cookies/Gmail sessions are DPAPI-protected by Windows and may " +
                     "not work on a different Windows install. Manual sign-in per account is expected.");

            using var handle = await PackageIO.OpenAsync(options.PackagePath, options.Password,
                options.TempFolder, progress, ct).ConfigureAwait(false);
            var manifest = handle.Manifest;
            log.Line($"Package: {manifest.Profiles.Count} profile(s), created {manifest.CreatedUtc:yyyy-MM-dd HH:mm} UTC, " +
                     $"app v{manifest.AppVersion}, encrypted={handle.IsEncrypted}, complete={manifest.Complete}");
            if (!manifest.Complete)
                report.Warnings.Add("This backup was marked INCOMPLETE when created — some files were missing from it.");

            var manifestDirs = new HashSet<string>(manifest.Profiles.Select(p => p.DirectoryName),
                StringComparer.OrdinalIgnoreCase);
            foreach (var dir in options.SelectedDirectories)
                if (!manifestDirs.Contains(dir))
                    throw new InvalidOperationException($"Profile '{dir}' is not inside this backup package.");

            // ---- Conflicts: explicit decision required, never silent overwrite ----
            var conflicts = FindConflicts(manifest, options.SelectedDirectories, options.DestinationUserDataPath);
            var undecided = conflicts.Where(c => !options.ConflictDecisions.ContainsKey(c)).ToList();
            if (undecided.Count > 0)
                throw new InvalidOperationException(
                    "These profiles already exist at the destination and no Add-as-new/Skip/Overwrite " +
                    "choice was made: " + string.Join(", ", undecided) + ". Nothing was changed.");

            // Original directory -> destination directory (AddAsNew remaps to a fresh
            // "Profile N"; Skip is excluded; everything else keeps its original name).
            var plan = PlanDestinationDirectories(manifest, options.SelectedDirectories,
                options.ConflictDecisions, options.DestinationUserDataPath);
            var toRestore = options.SelectedDirectories.Where(plan.ContainsKey).ToList();
            foreach (var skipped in options.SelectedDirectories.Except(toRestore))
            {
                report.SkippedProfiles.Add(skipped);
                log.Line($"Skipped (already exists, your choice): {skipped}");
            }
            if (toRestore.Count == 0)
                throw new InvalidOperationException("All selected profiles were skipped. Nothing was restored.");
            foreach (var dir in toRestore)
            {
                var destDir = plan[dir];
                report.RestoredDirectoryMap[dir] = destDir;
                var displayName = manifest.Profiles.First(p => p.DirectoryName == dir).DisplayName;
                if (!destDir.Equals(dir, StringComparison.OrdinalIgnoreCase))
                {
                    report.RemappedProfiles.Add($"{dir} → {destDir} ({displayName})");
                    log.Line($"Add as new profile: {dir} ({displayName}) will be restored as {destDir}; " +
                             "the existing profile at the destination stays untouched.");
                }
            }

            // ---- Disk space ----
            long needed = manifest.Files
                .Where(f => f.ProfileDirectory != null && toRestore.Contains(f.ProfileDirectory))
                .Sum(f => f.Size);
            long free = PackageIO.FreeSpaceBytes(options.DestinationUserDataPath);
            log.Line($"Space needed: {FormatHelpers.Bytes(needed)}; free at destination: {FormatHelpers.Bytes(free)}");
            if (free < needed)
                throw new IOException(
                    $"Not enough disk space at the destination. Need about {FormatHelpers.Bytes(needed)}, " +
                    $"only {FormatHelpers.Bytes(free)} free. Nothing was changed.");

            Directory.CreateDirectory(options.DestinationUserDataPath);

            // ---- Safety backup of what we are about to change ----
            if (options.CreateSafetyBackup)
            {
                var safetyFolder = options.SafetyBackupFolder ??
                    Path.Combine(Path.GetDirectoryName(Path.GetFullPath(options.DestinationUserDataPath))!,
                        "ChromeProfileSafetyBackup_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                // Two restores in the same second must not collide into one safety folder.
                if (options.SafetyBackupFolder == null)
                {
                    var candidate = safetyFolder;
                    int n = 2;
                    while (Directory.Exists(candidate)) candidate = safetyFolder + "-" + n++;
                    safetyFolder = candidate;
                }
                progress?.Report(new OperationProgress
                {
                    Phase = "Safety backup",
                    Message = "Creating safety backup of existing Chrome data…",
                });
                CreateSafetyBackup(options.DestinationUserDataPath, conflicts
                    .Where(c => options.ConflictDecisions[c] == ConflictAction.Overwrite).ToList(),
                    safetyFolder, log);
                report.SafetyBackupPath = safetyFolder;
                log.Line($"Safety backup created: {safetyFolder}");
            }
            else
            {
                report.Warnings.Add("Safety backup was turned OFF — overwritten data cannot be recovered from this app.");
                log.Line("WARNING: safety backup disabled by user.");
            }

            // ---- Extract profile files ----
            using var zip = handle.OpenZip();
            var entries = zip.Entries.ToDictionary(e => e.FullName, StringComparer.Ordinal);
            var filesToExtract = manifest.Files
                .Where(f => f.ProfileDirectory != null && toRestore.Contains(f.ProfileDirectory))
                .ToList();
            long totalBytes = filesToExtract.Sum(f => f.Size);
            long bytesDone = 0, filesDone = 0;
            var buffer = new byte[1024 * 1024];

            // Overwrite = remove the old folder first (safety copy already made), so stale
            // files from the old profile cannot mix into the restored one. AddAsNew profiles
            // never touch the existing folder — they extract into their fresh directory.
            foreach (var dir in toRestore.Where(d =>
                         conflicts.Contains(d) &&
                         options.ConflictDecisions.TryGetValue(d, out var a) &&
                         a == ConflictAction.Overwrite))
            {
                var path = Path.Combine(options.DestinationUserDataPath, dir);
                if (!Directory.Exists(path)) continue;
                log.Line($"Replacing existing profile folder (your choice): {dir}");
                Directory.Delete(path, recursive: true);
            }

            foreach (var file in filesToExtract)
            {
                ct.ThrowIfCancellationRequested();
                if (!entries.TryGetValue(file.EntryPath, out var entry))
                {
                    report.Errors.Add($"Missing from package, not restored: {file.EntryPath}");
                    log.Line($"ERROR: entry missing in package: {file.EntryPath}");
                    continue;
                }
                // profiles/<original dir>/<relative...> ->
                // <destination>/<planned dir>/<relative...> (planned dir differs for AddAsNew)
                var originalDir = file.ProfileDirectory!;
                var destDir = plan[originalDir];
                var inner = file.EntryPath[("profiles/" + originalDir + "/").Length..];
                var target = PackageIO.SafeCombine(options.DestinationUserDataPath,
                    destDir + "/" + inner);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);

                using var sha = options.VerifyRestoredHashes ? SHA256.Create() : null;
                await using (var source = entry.Open())
                await using (var dest = new FileStream(target, FileMode.Create, FileAccess.Write,
                                 FileShare.None, 1024 * 1024, FileOptions.Asynchronous))
                {
                    int read;
                    while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                    {
                        sha?.TransformBlock(buffer, 0, read, null, 0);
                        await dest.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        bytesDone += read;
                    }
                }
                try { File.SetLastWriteTimeUtc(target, entry.LastWriteTime.UtcDateTime); } catch { }

                if (sha != null)
                {
                    sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                    var hash = Convert.ToHexString(sha.Hash!).ToLowerInvariant();
                    if (!hash.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                        report.Errors.Add($"Restored file failed checksum: {file.EntryPath}");
                }

                filesDone++;
                progress?.Report(new OperationProgress
                {
                    Phase = "Restoring",
                    CurrentProfile = destDir,
                    FilesDone = filesDone,
                    FilesTotal = filesToExtract.Count,
                    BytesDone = bytesDone,
                    BytesTotal = totalBytes,
                    Message = destDir.Equals(originalDir, StringComparison.OrdinalIgnoreCase)
                        ? $"Restoring {originalDir}…"
                        : $"Restoring {originalDir} as {destDir}…",
                    Eta = BackupEngine.EstimateEta(stopwatch.Elapsed, bytesDone, totalBytes),
                });
            }
            report.FileCount = filesDone;
            report.BytesRestored = bytesDone;

            // Top-level helper files only when the destination does not already have them.
            foreach (var file in manifest.Files.Where(f => f.EntryPath.StartsWith("userdata/", StringComparison.Ordinal)))
            {
                var name = file.EntryPath["userdata/".Length..];
                var target = PackageIO.SafeCombine(options.DestinationUserDataPath, name);
                if (File.Exists(target) || !entries.TryGetValue(file.EntryPath, out var entry)) continue;
                await using var source = entry.Open();
                await using var dest = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
                await source.CopyToAsync(dest, ct).ConfigureAwait(false);
                log.Line($"Restored top-level file: {name}");
            }

            // ---- Remapped profiles: fix absolute old-profile paths inside Preferences ----
            foreach (var dir in toRestore)
            {
                var destDir = plan[dir];
                if (destDir.Equals(dir, StringComparison.OrdinalIgnoreCase)) continue;
                int rewritten = RewriteProfileAbsolutePaths(manifest.SourceUserDataPath, dir,
                    options.DestinationUserDataPath, destDir);
                log.Line(rewritten > 0
                    ? $"Updated {rewritten} absolute path reference(s) in {destDir} Preferences/Secure Preferences " +
                      $"from the old {dir} folder to the new one."
                    : $"No absolute old-folder paths found in {destDir} Preferences (normal — Chrome " +
                      "keeps profile data relative to the profile folder and tolerates the new directory " +
                      "name when Local State registration matches).");
            }

            // ---- Register profiles in Local State (names/avatars in the profile picker) ----
            if (!entries.TryGetValue(PackageIO.LocalStateEntry, out var localStateEntry))
                throw new CorruptPackageException("Package is missing the mandatory Local State file.");
            byte[] backupLocalState;
            await using (var s = localStateEntry.Open())
            using (var ms = new MemoryStream())
            {
                await s.CopyToAsync(ms, ct).ConfigureAwait(false);
                backupLocalState = ms.ToArray();
            }
            report.LocalStateAction = LocalStateService.MergeForRestore(
                options.DestinationUserDataPath, backupLocalState, report.RestoredDirectoryMap,
                options.KeepBackupOsCryptWhenNoDestination);
            log.Line("Local State: " + report.LocalStateAction);

            // ---- Registry entries: extract only. Importing is the app layer's explicit,
            //      separately-confirmed step (optional module, never automatic). ----
            if (manifest.Registry.Count > 0 && !string.IsNullOrWhiteSpace(options.RegistryExtractFolder))
            {
                Directory.CreateDirectory(options.RegistryExtractFolder);
                foreach (var reg in manifest.Registry)
                {
                    if (!entries.TryGetValue(reg.EntryPath, out var entry)) continue;
                    var target = Path.Combine(options.RegistryExtractFolder, Path.GetFileName(reg.EntryPath));
                    await using var source = entry.Open();
                    await using var dest = new FileStream(target, FileMode.Create, FileAccess.Write);
                    await source.CopyToAsync(dest, ct).ConfigureAwait(false);
                    report.RegistryEntriesExtracted.Add(reg);
                }
                report.RegistryExtractFolder = options.RegistryExtractFolder;
                log.Line($"Registry backup files extracted for optional import: {report.RegistryEntriesExtracted.Count}");
            }

            // ---- Verify restored profiles (at their planned destination directories) ----
            foreach (var dir in toRestore)
            {
                var destDir = plan[dir];
                var path = Path.Combine(options.DestinationUserDataPath, destDir);
                bool ok = Directory.Exists(path);
                bool prefsInBackup = manifest.Files.Any(f =>
                    f.ProfileDirectory == dir && f.EntryPath == $"profiles/{dir}/Preferences");
                if (ok && prefsInBackup && !File.Exists(Path.Combine(path, "Preferences")))
                {
                    ok = false;
                    report.Errors.Add($"Restored profile {destDir} (from {dir}) is missing its Preferences file.");
                }
                if (ok)
                {
                    report.RestoredProfiles.Add(destDir);
                    var name = manifest.Profiles.First(p => p.DirectoryName == dir).DisplayName;
                    log.Line(destDir.Equals(dir, StringComparison.OrdinalIgnoreCase)
                        ? $"Restored and verified: {destDir} ({name})"
                        : $"Restored and verified: {dir} → {destDir} ({name})");
                }
                else if (!report.Errors.Any(e => e.Contains(destDir)))
                {
                    report.Errors.Add($"Restored profile folder not found after restore: {destDir} (from {dir})");
                }
            }

            report.Success = report.RestoredProfiles.Count > 0 && report.Errors.Count == 0;
            log.Line($"Restore finished. Restored: {report.RestoredProfiles.Count}, " +
                     $"skipped: {report.SkippedProfiles.Count}, errors: {report.Errors.Count}");
            log.Line("Open Chrome and check the profile picker — restored profiles should appear with their original names. " +
                     "Sign in to each Gmail account manually (DPAPI limit).");
        }
        catch (OperationCanceledException)
        {
            report.Cancelled = true;
            report.Success = false;
            report.Warnings.Add("Restore was cancelled part-way. Profiles already extracted remain at the destination; " +
                                "use the safety backup to go back if needed.");
            log.Line("Restore cancelled by user.");
        }
        catch (Exception ex)
        {
            report.Success = false;
            report.Errors.Add(ex.Message);
            log.Line("ERROR: " + ex);
        }
        finally
        {
            stopwatch.Stop();
            report.Duration = stopwatch.Elapsed;
            report.LogText = log.Text;
            OperationLog.WriteToFile(options.LogFilePath, report.LogText);
        }
        return report;
    }

    /// <summary>
    /// A profile restored under a new directory name (AddAsNew) may carry absolute paths
    /// pointing at its old folder inside Preferences / Secure Preferences (rare — Chrome
    /// stores almost everything relative to the profile folder, extension data is keyed by
    /// extension ID, and the profile name/avatar live in Local State info_cache, which the
    /// merge registers under the new directory). Rewrite exact old-profile-path prefixes
    /// (plain, JSON-escaped and forward-slash spellings) to the new folder. Binary stores
    /// (LevelDB under Local Extension Settings etc.) are left alone: Chrome rebuilds or
    /// tolerates stale paths there. Returns how many references were rewritten.
    /// </summary>
    private static int RewriteProfileAbsolutePaths(string sourceUserDataPath, string originalDir,
        string destinationUserDataPath, string destDir)
    {
        if (string.IsNullOrWhiteSpace(sourceUserDataPath)) return 0;
        var oldPath = Path.Combine(sourceUserDataPath, originalDir);
        var newPath = Path.Combine(destinationUserDataPath, destDir);
        if (oldPath.Equals(newPath, StringComparison.OrdinalIgnoreCase)) return 0;

        var variants = new (string From, string To)[]
        {
            (oldPath.Replace("\\", "\\\\"), newPath.Replace("\\", "\\\\")),   // JSON-escaped
            (oldPath, newPath),                                               // plain
            (oldPath.Replace("\\", "/"), newPath.Replace("\\", "/")),         // forward slashes
        };

        int rewritten = 0;
        foreach (var fileName in new[] { "Preferences", "Secure Preferences" })
        {
            var file = Path.Combine(destinationUserDataPath, destDir, fileName);
            if (!File.Exists(file)) continue;
            string text;
            try { text = File.ReadAllText(file); } catch { continue; }
            var updated = text;
            foreach (var (from, to) in variants)
            {
                if (from.Length == 0) continue;
                int count = 0, index = 0;
                while ((index = updated.IndexOf(from, index, StringComparison.OrdinalIgnoreCase)) >= 0)
                {
                    count++;
                    index += from.Length;
                }
                if (count > 0)
                {
                    updated = updated.Replace(from, to, StringComparison.OrdinalIgnoreCase);
                    rewritten += count;
                }
            }
            if (!updated.Equals(text, StringComparison.Ordinal))
            {
                try { File.WriteAllText(file, updated); }
                catch { /* a failed rewrite must not fail the restore; Chrome tolerates stale paths */ }
            }
        }
        return rewritten;
    }

    private static void CreateSafetyBackup(string destinationUserDataPath,
        IReadOnlyList<string> profileDirsToOverwrite, string safetyFolder, OperationLog log)
    {
        Directory.CreateDirectory(safetyFolder);
        var localState = Path.Combine(destinationUserDataPath, "Local State");
        if (File.Exists(localState))
        {
            File.Copy(localState, Path.Combine(safetyFolder, "Local State"), overwrite: false);
            log.Line("Safety backup: existing Local State copied.");
        }
        foreach (var dir in profileDirsToOverwrite)
        {
            var source = Path.Combine(destinationUserDataPath, dir);
            if (!Directory.Exists(source)) continue;
            CopyDirectory(source, Path.Combine(safetyFolder, dir));
            log.Line($"Safety backup: existing profile copied: {dir}");
        }
        File.WriteAllText(Path.Combine(safetyFolder, "README-SAFETY-BACKUP.txt"),
            "Safety backup created by " + AppInfo.Name + " v" + AppInfo.Version + " on " +
            DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + ".\r\n" +
            "It contains the Chrome Local State and profile folders that existed before a restore overwrote them.\r\n" +
            "WARNING: profile folders contain sensitive data (cookies, history, saved-password files). " +
            "Keep this folder private or delete it once the restore is confirmed good.\r\n" +
            "To undo manually: close Chrome, copy these folders back into the Chrome User Data folder.\r\n");
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            try { File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: false); }
            catch { /* locked cache file in a safety copy must not abort the restore */ }
        }
        foreach (var sub in Directory.EnumerateDirectories(source))
            CopyDirectory(sub, Path.Combine(destination, Path.GetFileName(sub)));
    }
}
