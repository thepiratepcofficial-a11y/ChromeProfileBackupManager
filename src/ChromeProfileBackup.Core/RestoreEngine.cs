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
    public const string ChromeRunningMessage =
        "Google Chrome is running. Restore needs Chrome fully closed: Chrome locks profile " +
        "files and would overwrite restored data with its in-memory state when it exits.\n\n" +
        "Close all Chrome windows first. Note: Chrome can keep running in the background " +
        "even with no window open — check the system tray (bottom-right, ^ arrow) for the " +
        "Chrome icon, right-click it and choose Exit; or turn off Chrome Settings > System > " +
        "\"Continue running background apps when Google Chrome is closed\". Then restore. " +
        "(This app never closes Chrome for you.)";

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

    /// <summary>
    /// Backed-up profiles that look like a profile already at the destination: same
    /// account e-mail (info_cache user_name) or same exact display name. Restoring one
    /// creates a second, confusingly identical entry in Chrome's profile picker (the
    /// classic "I restored the same backup twice" trap with 100 profiles). The UI warns
    /// and offers Add anyway / Skip those / Cancel. A profile restoring over its own
    /// directory (Overwrite) is not a duplicate — that is the conflict flow.
    /// </summary>
    public static List<DuplicateProfileWarning> FindDuplicates(BackupManifest manifest,
        IReadOnlyList<string> selected, string destinationUserDataPath)
    {
        var warnings = new List<DuplicateProfileWarning>();
        Dictionary<string, LocalStateService.ProfileRegistration> existing;
        var localState = Path.Combine(destinationUserDataPath, "Local State");
        if (!File.Exists(localState)) return warnings;
        try { existing = LocalStateService.ReadRegistrations(localState); }
        catch { return warnings; }   // corrupt destination Local State handled in merge

        foreach (var dir in selected)
        {
            var profile = manifest.Profiles.FirstOrDefault(p => p.DirectoryName == dir);
            if (profile == null) continue;
            foreach (var (existingDir, reg) in existing)
            {
                if (existingDir.Equals(dir, StringComparison.OrdinalIgnoreCase)) continue;
                string? reason = null;
                if (!string.IsNullOrWhiteSpace(profile.UserName) &&
                    profile.UserName.Equals(reg.UserName, StringComparison.OrdinalIgnoreCase))
                    reason = $"same account ({profile.UserName}) already exists as {existingDir} ({reg.Name})";
                else if (!string.IsNullOrWhiteSpace(profile.DisplayName) &&
                         profile.DisplayName.Equals(reg.Name, StringComparison.OrdinalIgnoreCase))
                    reason = $"same profile name \"{profile.DisplayName}\" already exists as {existingDir}";
                if (reason != null)
                {
                    warnings.Add(new DuplicateProfileWarning
                    {
                        DirectoryName = dir,
                        DisplayName = profile.DisplayName,
                        Reason = reason,
                        ExistingDirectory = existingDir,
                    });
                    break;
                }
            }
        }
        return warnings;
    }

    /// <summary>
    /// Destination Local State registrations whose profile folder is missing or empty.
    /// Reported to the user, never silently deleted (Chrome itself may still list them
    /// in the picker as broken entries; removing them is the user's call in Chrome).
    /// </summary>
    public static List<string> FindStaleRegistrations(string destinationUserDataPath)
    {
        var stale = new List<string>();
        var localState = Path.Combine(destinationUserDataPath, "Local State");
        if (!File.Exists(localState)) return stale;
        Dictionary<string, LocalStateService.ProfileRegistration> regs;
        try { regs = LocalStateService.ReadRegistrations(localState); }
        catch { return stale; }
        foreach (var (dir, reg) in regs)
        {
            var folder = Path.Combine(destinationUserDataPath, dir);
            bool missing = !Directory.Exists(folder) ||
                           !Directory.EnumerateFileSystemEntries(folder).Any();
            if (missing)
                stale.Add($"{dir} ({reg.Name}) — registered in Local State but its folder is " +
                          (Directory.Exists(folder) ? "empty" : "missing"));
        }
        return stale;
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
                throw new InvalidOperationException(ChromeRunningMessage);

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

            // ---- Disk space: extracted profiles + safety backup + temp decrypted zip ----
            long extractedBytes = manifest.Files
                .Where(f => f.ProfileDirectory != null && toRestore.Contains(f.ProfileDirectory))
                .Sum(f => f.Size);
            long safetyBytes = 0;
            if (options.CreateSafetyBackup)
            {
                var ls = Path.Combine(options.DestinationUserDataPath, "Local State");
                if (File.Exists(ls)) safetyBytes += new FileInfo(ls).Length;
                foreach (var dir in conflicts.Where(c =>
                             options.ConflictDecisions.TryGetValue(c, out var a) &&
                             a == ConflictAction.Overwrite))
                    safetyBytes += DirectorySize(Path.Combine(options.DestinationUserDataPath, dir));
            }
            long tempBytes = handle.IsEncrypted
                ? new FileInfo(options.PackagePath).Length : 0;
            var tempFolder = string.IsNullOrWhiteSpace(options.TempFolder)
                ? Path.GetTempPath() : options.TempFolder;
            bool tempSameDrive = SameDrive(tempFolder, options.DestinationUserDataPath);
            long neededAtDestination = extractedBytes + safetyBytes +
                                       (tempSameDrive ? tempBytes : 0);
            long free = PackageIO.FreeSpaceBytes(options.DestinationUserDataPath);
            log.Line($"Space: profiles {FormatHelpers.Bytes(extractedBytes)} + safety backup " +
                     $"{FormatHelpers.Bytes(safetyBytes)}" +
                     (tempBytes > 0
                         ? $" + temp decrypted package {FormatHelpers.Bytes(tempBytes)}" +
                           (tempSameDrive ? " (same drive)" : $" (temp folder {tempFolder})")
                         : "") +
                     $"; free at destination: {FormatHelpers.Bytes(free)}");
            if (free < neededAtDestination)
                throw new IOException(
                    $"Not enough disk space at the destination. Need about " +
                    $"{FormatHelpers.Bytes(neededAtDestination)} (profiles " +
                    $"{FormatHelpers.Bytes(extractedBytes)} + safety backup " +
                    $"{FormatHelpers.Bytes(safetyBytes)}" +
                    (tempSameDrive && tempBytes > 0
                        ? $" + temp decrypted package {FormatHelpers.Bytes(tempBytes)}" : "") +
                    $"), only {FormatHelpers.Bytes(free)} free. Nothing was changed.");
            if (!tempSameDrive && tempBytes > 0)
            {
                long freeTemp = PackageIO.FreeSpaceBytes(tempFolder);
                if (freeTemp < tempBytes)
                    throw new IOException(
                        $"Not enough disk space in the temp folder ({tempFolder}) to decrypt this " +
                        $"package. Need about {FormatHelpers.Bytes(tempBytes)}, only " +
                        $"{FormatHelpers.Bytes(freeTemp)} free. Nothing was changed.");
            }

            // Stale destination registrations: report only, never silently delete.
            report.StaleRegistrations.AddRange(FindStaleRegistrations(options.DestinationUserDataPath));
            foreach (var stale in report.StaleRegistrations)
            {
                report.Warnings.Add("Stale profile registration at destination: " + stale +
                    ". It was left as-is; remove it in Chrome if it shows as a broken profile.");
                log.Line("WARNING stale registration: " + stale);
            }

            // Snapshot of destination state for the one-click Undo record.
            bool hadLocalStateBefore = File.Exists(
                Path.Combine(options.DestinationUserDataPath, "Local State"));
            var preExistingDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(options.DestinationUserDataPath))
                foreach (var d in Directory.EnumerateDirectories(options.DestinationUserDataPath))
                    preExistingDirs.Add(Path.GetFileName(d));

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

            // ---- Username / folder path remapping ----
            // Every Windows has its own username: absolute paths inside profile files
            // still point at C:\\Users\\<old name>\\... and at the old profile folder.
            // Rewrite them to this PC's user folder + the folder actually restored as,
            // for EVERY restored profile (not only remapped ones).
            foreach (var dir in toRestore)
            {
                var destDir = plan[dir];
                var mappings = PathRemapper.BuildMappings(
                    manifest.SourceUserDataPath, dir,
                    options.DestinationUserDataPath, destDir,
                    manifest.SourceUserProfilePath, options.DestinationUserProfilePath);
                var (filesChanged, paths) = PathRemapper.RewriteProfileFolder(
                    Path.Combine(options.DestinationUserDataPath, destDir), mappings);
                report.PathRewriteFiles += filesChanged;
                report.PathRewriteCount += paths;
                if (paths > 0)
                    log.Line($"Path remap {dir} -> {destDir}: {paths} absolute path reference(s) " +
                             $"in {filesChanged} file(s) updated to this Windows user/folder.");
            }
            if (report.PathRewriteCount == 0)
                log.Line("Path remap: no old absolute paths found in profile text files (normal — " +
                         "Chrome keeps most profile data relative to the profile folder).");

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
            {
                // Merged registrations can carry absolute paths from the source PC too.
                var lsMappings = PathRemapper.BuildMappings(
                    manifest.SourceUserDataPath, "",
                    options.DestinationUserDataPath, "",
                    manifest.SourceUserProfilePath, options.DestinationUserProfilePath)
                    .Where(m => !m.From.EndsWith("\\") && m.From.Length > 3).ToList();
                // BuildMappings with empty dirs adds User Data + user-root mappings only
                // when they differ; drop any accidental profile-folder mapping.
                int lsPaths = PathRemapper.RewriteFile(
                    Path.Combine(options.DestinationUserDataPath, "Local State"), lsMappings);
                if (lsPaths > 0)
                {
                    report.PathRewriteCount += lsPaths;
                    report.PathRewriteFiles += 1;
                    log.Line($"Path remap Local State: {lsPaths} absolute path reference(s) updated.");
                }
            }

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

            // ---- Merge account bookmarks into local Bookmarks ----
            // Signed-in Chrome keeps bookmarks in "Account Bookmarks", shown only
            // while signed in; merging makes them show WITHOUT login (owner test:
            // bar was empty until sign-in, then everything appeared).
            foreach (var dir in toRestore)
            {
                var destDir = plan[dir];
                var path = Path.Combine(options.DestinationUserDataPath, destDir);
                if (!Directory.Exists(path)) continue;
                var merge = BookmarksMerge.MergeAccountIntoLocal(path);
                if (merge.Added > 0)
                    report.MergedAccountBookmarkCounts[destDir] = merge.Added;
                if (merge.AccountFilePresent)
                    log.Line($"Bookmarks merge {dir} -> {destDir}: {merge.Summary} " +
                             $"(account {merge.AccountCount}, local before {merge.LocalCountBefore}, " +
                             $"final {merge.FinalCount}).");
                if (merge.Error != null)
                    report.Warnings.Add($"{dir} ({destDir}): {merge.Error}");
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
                    var manifestProfile = manifest.Profiles.First(p => p.DirectoryName == dir);
                    var name = manifestProfile.DisplayName;
                    log.Line(destDir.Equals(dir, StringComparison.OrdinalIgnoreCase)
                        ? $"Restored and verified: {destDir} ({name})"
                        : $"Restored and verified: {dir} → {destDir} ({name})");

                    // Bookmarks proof: recount in the restored folder and compare
                    // with the count recorded at backup time, so "bookmarks did
                    // not appear" can be told apart from "none were in the backup".
                    var recount = BookmarksCounter.CountInProfileFolder(path);
                    report.RestoredBookmarkCounts[destDir] = recount.Count;
                    int mergedHere = report.MergedAccountBookmarkCounts
                        .GetValueOrDefault(destDir);
                    string bookmarkLine = recount.Count > 0
                        ? $"{name} — {recount.Count} bookmark(s) restored" +
                          (mergedHere > 0
                              ? $" ({mergedHere} account bookmark(s) merged — " +
                                "bookmarks now show without login)"
                              : "")
                        : manifestProfile.BookmarkCount == 0 &&
                          (manifestProfile.AccountBookmarkCount ?? 0) == 0
                            ? $"{name} — 0 bookmarks (none in backup: the source profile had " +
                              "no local or account bookmarks at backup time)"
                            : $"{name} — 0 bookmarks found after restore";
                    report.BookmarkSummary.Add(bookmarkLine);
                    log.Line("Bookmarks: " + bookmarkLine +
                             (manifestProfile.BookmarkCount is int inBackup
                                 ? $" (backup recorded {inBackup} local + " +
                                   $"{manifestProfile.AccountBookmarkCount ?? 0} account)"
                                 : " (older package: not counted at backup)"));
                    if (recount.Error != null)
                        report.Warnings.Add($"{name} ({destDir}): {recount.Error}");
                    else if (manifestProfile.BookmarkCount is int expectedLocal &&
                             recount.Count < expectedLocal)
                        report.Warnings.Add(
                            $"{name} ({destDir}): bookmark count differs — backup recorded " +
                            $"{expectedLocal} local bookmark(s), restored folder has " +
                            $"{recount.Count}.");
                }
                else if (!report.Errors.Any(e => e.Contains(destDir)))
                {
                    report.Errors.Add($"Restored profile folder not found after restore: {destDir} (from {dir})");
                }
            }

            // ---- One-click Undo record (needs the safety backup to go back to) ----
            if (report.RestoredProfiles.Count > 0 &&
                !string.IsNullOrWhiteSpace(options.LastRestoreRecordPath) &&
                report.SafetyBackupPath != null)
            {
                LastRestoreStore.Save(options.LastRestoreRecordPath, new LastRestoreRecord
                {
                    RestoredUtc = DateTime.UtcNow,
                    PackagePath = options.PackagePath,
                    BackupId = manifest.BackupId,
                    DestinationUserDataPath = options.DestinationUserDataPath,
                    SafetyBackupPath = report.SafetyBackupPath,
                    RestoredDirectoryMap = new Dictionary<string, string>(report.RestoredDirectoryMap),
                    AddedDirectories = report.RestoredProfiles
                        .Where(d => !preExistingDirs.Contains(d)).ToList(),
                    OverwrittenDirectories = conflicts
                        .Where(c => options.ConflictDecisions.TryGetValue(c, out var a) &&
                                    a == ConflictAction.Overwrite &&
                                    report.RestoredProfiles.Contains(c))
                        .ToList(),
                    HadLocalStateBefore = hadLocalStateBefore,
                });
                report.UndoAvailable = true;
                log.Line("Undo record saved — 'Undo Last Restore' can put this PC back as it was.");
            }

            report.Success = report.RestoredProfiles.Count > 0 && report.Errors.Count == 0;
            log.Line($"Restore finished. Restored: {report.RestoredProfiles.Count}, " +
                     $"skipped: {report.SkippedProfiles.Count}, errors: {report.Errors.Count}");
            log.Line("Open Chrome and check the profile picker — restored profiles should appear with their original names. " +
                     "Sign in to each Gmail account manually (DPAPI limit).");
            log.Line(BookmarksCounter.VisibilityNote);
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

    private static long DirectorySize(string path)
    {
        if (!Directory.Exists(path)) return 0;
        long total = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try { total += new FileInfo(file).Length; } catch { }
            }
        }
        catch { /* estimate only */ }
        return total;
    }

    private static bool SameDrive(string a, string b)
    {
        try
        {
            var ra = Path.GetPathRoot(Path.GetFullPath(a));
            var rb = Path.GetPathRoot(Path.GetFullPath(b));
            return ra != null && rb != null &&
                   ra.Equals(rb, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public sealed class UndoReport
    {
        public bool Success { get; set; }
        public List<string> Lines { get; } = new();
        public List<string> Errors { get; } = new();
    }

    /// <summary>
    /// Undoes the last restore recorded at <paramref name="recordPath"/>: removes the
    /// profile folders that restore added, puts back overwritten folders and the
    /// previous Local State from the safety backup. Chrome must be closed. The record
    /// is cleared on success so Undo cannot run twice.
    /// </summary>
    public static UndoReport UndoLastRestore(string recordPath, bool checkChromeRunning = true)
    {
        var report = new UndoReport();
        var record = LastRestoreStore.Load(recordPath);
        if (record == null || record.Undone)
        {
            report.Errors.Add("No undoable restore is recorded on this PC.");
            return report;
        }
        if (checkChromeRunning && ProfileDetector.IsChromeRunning())
        {
            report.Errors.Add(ChromeRunningMessage);
            return report;
        }
        if (string.IsNullOrWhiteSpace(record.SafetyBackupPath) ||
            !Directory.Exists(record.SafetyBackupPath))
        {
            report.Errors.Add(
                $"The safety backup for that restore no longer exists ({record.SafetyBackupPath}), " +
                "so it cannot be undone automatically. Nothing was changed.");
            return report;
        }
        var dest = record.DestinationUserDataPath;
        try
        {
            foreach (var dir in record.AddedDirectories)
            {
                var path = Path.Combine(dest, dir);
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                    report.Lines.Add($"Removed profile added by the restore: {dir}");
                }
            }
            foreach (var dir in record.OverwrittenDirectories)
            {
                var current = Path.Combine(dest, dir);
                var safetyCopy = Path.Combine(record.SafetyBackupPath, dir);
                if (!Directory.Exists(safetyCopy))
                {
                    report.Errors.Add($"Safety copy missing for overwritten profile {dir} — left as restored.");
                    continue;
                }
                if (Directory.Exists(current)) Directory.Delete(current, recursive: true);
                CopyDirectory(safetyCopy, current);
                report.Lines.Add($"Restored overwritten profile from safety backup: {dir}");
            }
            var localState = Path.Combine(dest, "Local State");
            var safetyLocalState = Path.Combine(record.SafetyBackupPath, "Local State");
            if (File.Exists(safetyLocalState))
            {
                File.Copy(safetyLocalState, localState, overwrite: true);
                report.Lines.Add("Previous Local State restored (profile registrations back as before).");
            }
            else if (!record.HadLocalStateBefore && File.Exists(localState))
            {
                File.Delete(localState);
                report.Lines.Add("Removed the Local State created by the restore (none existed before).");
            }
            report.Success = report.Errors.Count == 0;
            if (report.Success)
            {
                LastRestoreStore.Clear(recordPath);
                report.Lines.Add("Undo complete. Open Chrome and check the profile picker.");
            }
        }
        catch (Exception ex)
        {
            report.Errors.Add("Undo failed part-way: " + ex.Message);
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
