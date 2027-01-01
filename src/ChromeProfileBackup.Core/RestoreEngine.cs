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
///  2. Existing profile folder at destination -> the caller must have an explicit
///     Skip/Overwrite decision per profile, otherwise restore aborts before writing.
///  3. Safety backup (default ON) copies the existing Local State and every profile
///     folder that is about to be overwritten, before anything is changed.
///  4. Original directory names/structure are restored exactly; Local State
///     registrations are merged (see LocalStateService) so profiles appear in
///     Chrome's profile picker with original names/avatars, without duplicates.
///  5. Restored folders/key files are verified and a report + log are produced.
///
/// DPAPI limit (stated in the UI and report): saved passwords, cookies and Gmail
/// login sessions are protected by Windows DPAPI. On a different Windows install
/// they may not decrypt — the user signs in to each account again manually.
/// History, bookmarks, extensions and settings are preserved as files.
/// </summary>
public static class RestoreEngine
{
    /// <summary>Selected profiles whose directory already exists (with files) at the destination.</summary>
    public static List<string> FindConflicts(BackupManifest manifest, IReadOnlyList<string> selected,
        string destinationUserDataPath)
    {
        var conflicts = new List<string>();
        foreach (var dir in selected)
        {
            var path = Path.Combine(destinationUserDataPath, dir);
            if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any())
                conflicts.Add(dir);
        }
        return conflicts;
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
                    "These profiles already exist at the destination and no Skip/Overwrite choice was made: " +
                    string.Join(", ", undecided) + ". Nothing was changed.");

            var toRestore = options.SelectedDirectories
                .Where(d => !conflicts.Contains(d) ||
                            options.ConflictDecisions[d] == ConflictAction.Overwrite)
                .ToList();
            foreach (var skipped in options.SelectedDirectories.Except(toRestore))
            {
                report.SkippedProfiles.Add(skipped);
                log.Line($"Skipped (already exists, your choice): {skipped}");
            }
            if (toRestore.Count == 0)
                throw new InvalidOperationException("All selected profiles were skipped. Nothing was restored.");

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
            // files from the old profile cannot mix into the restored one.
            foreach (var dir in toRestore.Where(conflicts.Contains))
            {
                var path = Path.Combine(options.DestinationUserDataPath, dir);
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
                // profiles/<dir>/<relative...> -> <destination>/<dir>/<relative...>
                var relative = file.EntryPath["profiles/".Length..];
                var target = PackageIO.SafeCombine(options.DestinationUserDataPath, relative);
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
                    CurrentProfile = file.ProfileDirectory ?? "",
                    FilesDone = filesDone,
                    FilesTotal = filesToExtract.Count,
                    BytesDone = bytesDone,
                    BytesTotal = totalBytes,
                    Message = $"Restoring {file.ProfileDirectory}…",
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
                options.DestinationUserDataPath, backupLocalState, toRestore,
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

            // ---- Verify restored profiles ----
            foreach (var dir in toRestore)
            {
                var path = Path.Combine(options.DestinationUserDataPath, dir);
                bool ok = Directory.Exists(path);
                bool prefsInBackup = manifest.Files.Any(f =>
                    f.ProfileDirectory == dir && f.EntryPath == $"profiles/{dir}/Preferences");
                if (ok && prefsInBackup && !File.Exists(Path.Combine(path, "Preferences")))
                {
                    ok = false;
                    report.Errors.Add($"Restored profile {dir} is missing its Preferences file.");
                }
                if (ok)
                {
                    report.RestoredProfiles.Add(dir);
                    var name = manifest.Profiles.First(p => p.DirectoryName == dir).DisplayName;
                    log.Line($"Restored and verified: {dir} ({name})");
                }
                else if (!report.Errors.Any(e => e.Contains(dir)))
                {
                    report.Errors.Add($"Restored profile folder not found after restore: {dir}");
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
