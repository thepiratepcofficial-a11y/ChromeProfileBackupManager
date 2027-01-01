using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ChromeProfileBackup.Core;

/// <summary>
/// Creates one .cpb backup package from selected Chrome profiles.
/// Streaming throughout (1 MiB buffers): profile size does not affect RAM use.
/// Original Chrome data is only ever read, never modified. Chrome is never killed:
/// Closed-Chrome mode refuses while Chrome runs; Live mode copies from a Volume
/// Shadow Copy snapshot (preferred) or, only with explicit user confirmation,
/// a shared-read copy with lock retries.
/// Files that cannot be read are collected as errors and the package is marked
/// incomplete in its manifest — nothing is silently skipped.
/// </summary>
public static class BackupEngine
{
    private sealed record FileToBackup(string SourcePath, string EntryPath, string? ProfileDirectory, long Size, DateTime LastWriteUtc);

    public static async Task<BackupReport> CreateBackupAsync(BackupOptions options,
        IProgress<OperationProgress>? progress = null, CancellationToken ct = default)
    {
        var report = new BackupReport { PackagePath = options.DestinationFile };
        var log = new OperationLog();
        var stopwatch = Stopwatch.StartNew();
        string? tempZip = null;
        bool destinationTouched = false;
        string destinationFile = options.DestinationFile;
        IBackupSnapshot? snapshot = null;

        try
        {
            // ---- Validate before touching anything ----
            if (!Directory.Exists(options.UserDataPath))
                throw new DirectoryNotFoundException(
                    $"Chrome User Data folder not found: {options.UserDataPath}. " +
                    "Is Google Chrome installed for this Windows user?");
            if (options.SelectedDirectories.Count == 0)
                throw new InvalidOperationException("No profiles selected. Select at least one profile to back up.");
            if (options.Mode == BackupMode.ClosedChrome &&
                options.CheckChromeRunning && ProfileDetector.IsChromeRunning())
                throw new InvalidOperationException(
                    "Google Chrome is running and Closed-Chrome backup is selected. Close all Chrome " +
                    "windows first, or switch to Live backup (Chrome can stay open). " +
                    "(This app never closes Chrome for you, so no unsaved browser data is lost.)");

            // ---- Destination name: NEVER silently overwrite an existing backup ----
            destinationFile = ResolveDestinationFile(options.DestinationFile);
            if (!destinationFile.Equals(options.DestinationFile, StringComparison.OrdinalIgnoreCase))
            {
                report.DestinationRenamed = true;
                report.PackagePath = destinationFile;
                var note = $"A backup file already exists at {options.DestinationFile} — it was NOT " +
                           $"overwritten. This backup will be written to {destinationFile} instead.";
                report.Warnings.Add(note);
                log.Line("WARNING: " + note);
            }

            // ---- Resolve where files are read from (live snapshot vs real folder) ----
            string readRoot = options.UserDataPath;
            report.BackupMode = BackupModes.ClosedChrome;
            if (options.Mode == BackupMode.Live)
            {
                SnapshotAttempt? attempt = null;
                if (options.SnapshotProvider != null)
                {
                    log.Line("Live backup: creating Volume Shadow Copy snapshot of the User Data volume…");
                    attempt = await options.SnapshotProvider
                        .TryCreateAsync(options.UserDataPath, ct).ConfigureAwait(false);
                }
                if (attempt?.Success == true)
                {
                    snapshot = attempt.Snapshot;
                    readRoot = snapshot!.SnapshotUserDataPath;
                    report.BackupMode = BackupModes.LiveVss;
                    log.Line($"Snapshot ready ({snapshot.Description}). Copying from the snapshot; " +
                             "Chrome can keep running.");
                }
                else if (options.AllowSharedCopyFallback)
                {
                    report.BackupMode = BackupModes.LiveSharedCopy;
                    var why = attempt?.Error ?? "snapshot not available";
                    var warning =
                        $"Live backup WITHOUT snapshot ({why}): using shared-read copy while Chrome runs. " +
                        "Very recent history/tabs may be missing and a database could be inconsistent. " +
                        "SQLite -wal/-shm/-journal sidecars are copied with their databases; unreadable " +
                        "files are listed as errors, never silently skipped.";
                    report.Warnings.Add(warning);
                    log.Line("WARNING: " + warning);
                }
                else
                {
                    throw new InvalidOperationException(
                        "Live backup snapshot could not be created" +
                        (attempt?.Error != null ? $": {attempt.Error}" : " (no snapshot provider)") +
                        ". Nothing was backed up. You can retry, approve the admin (UAC) prompt, " +
                        "confirm the shared-read fallback, or close Chrome and use Closed-Chrome backup.");
                }
            }

            var localStatePath = Path.Combine(readRoot, "Local State");
            if (!File.Exists(localStatePath))
                throw new FileNotFoundException(
                    "Local State file is missing from the Chrome User Data folder. " +
                    "Without it profiles cannot be registered on restore, so backup cannot continue.", localStatePath);
            // Mandatory + must be parseable, otherwise the backup would be unrestorable.
            // Shared-read: in live mode Chrome may hold the file open.
            _ = LocalStateService.ReadRegistrations(LiveCopy.ReadAllBytesShared(localStatePath));

            var destDir = Path.GetDirectoryName(Path.GetFullPath(destinationFile))!;
            Directory.CreateDirectory(destDir);

            // ---- Enumerate exactly what will be backed up ----
            log.Line($"Backup started. Source: {options.UserDataPath} (mode: {report.BackupMode})");
            log.Line($"Selected profiles ({options.SelectedDirectories.Count}): {string.Join(", ", options.SelectedDirectories)}");
            log.Line($"Cache folders: {(options.IncludeCache ? "INCLUDED" : "excluded (regenerable, saves space)")}");
            log.Line($"Encryption: {(string.IsNullOrEmpty(options.Password) ? "OFF — package contains sensitive profile data in plain form!" : "AES-256 ON")}");
            log.Line($"Registry backup: {(options.RegistryFiles.Count == 0 ? "not included (optional module off)" : $"{options.RegistryFiles.Count} key(s)")}");

            var files = new List<FileToBackup>();
            var manifestProfiles = new List<ManifestProfile>();

            // Local State first in the list (written into the zip like any other entry).
            var lsInfo = new FileInfo(localStatePath);
            files.Add(new FileToBackup(localStatePath, PackageIO.LocalStateEntry, null, lsInfo.Length, lsInfo.LastWriteTimeUtc));

            // Helpful top-level files when present (Chrome version marker / first-run flag).
            foreach (var extra in new[] { "Last Version", "First Run" })
            {
                var p = Path.Combine(readRoot, extra);
                if (File.Exists(p))
                {
                    var fi = new FileInfo(p);
                    files.Add(new FileToBackup(p, "userdata/" + extra, null, fi.Length, fi.LastWriteTimeUtc));
                }
            }

            foreach (var dirName in options.SelectedDirectories)
            {
                ct.ThrowIfCancellationRequested();
                var profilePath = Path.Combine(readRoot, dirName);
                if (!Directory.Exists(profilePath))
                {
                    report.Errors.Add($"Profile folder missing, NOT backed up: {dirName}");
                    log.Line($"ERROR: profile folder missing: {profilePath}");
                    continue;
                }

                long profileBytes = 0, profileFiles = 0;
                foreach (var file in EnumerateFilesSafe(profilePath, report, log))
                {
                    var rel = Path.GetRelativePath(profilePath, file);
                    if (!options.IncludeCache && ProfileDetector.IsCachePath(rel)) continue;
                    if (ProfileDetector.ExcludedFileNames.Contains(Path.GetFileName(file))) continue;
                    try
                    {
                        var fi = new FileInfo(file);
                        if (fi.LinkTarget != null)
                        {
                            report.Warnings.Add($"Skipped link (not a real file): {dirName}\\{rel}");
                            log.Line($"WARNING: skipped link {file}");
                            continue;
                        }
                        files.Add(new FileToBackup(file,
                            $"profiles/{dirName}/{rel.Replace(Path.DirectorySeparatorChar, '/')}",
                            dirName, fi.Length, fi.LastWriteTimeUtc));
                        profileBytes += fi.Length;
                        profileFiles++;
                    }
                    catch (Exception ex)
                    {
                        report.Errors.Add($"Could not read file info: {dirName}\\{rel} ({ex.Message})");
                    }
                }

                ChromeProfileInfo? meta = null;
                options.ProfileMetadata?.TryGetValue(dirName, out meta);
                var bookmarks = BookmarksCounter.CountInProfileFolder(profilePath);
                var accountBookmarks = BookmarksCounter.CountAccountInProfileFolder(profilePath);
                manifestProfiles.Add(new ManifestProfile
                {
                    DirectoryName = dirName,
                    DisplayName = meta?.DisplayName ?? dirName,
                    UserName = meta?.UserName ?? "",
                    AvatarIcon = meta?.AvatarIcon ?? "",
                    SizeBytes = profileBytes,
                    FileCount = profileFiles,
                    BookmarkCount = bookmarks.Count,
                    AccountBookmarkCount = accountBookmarks.Count,
                });
                log.Line($"Profile {dirName}: {profileFiles} files, {FormatHelpers.Bytes(profileBytes)}, " +
                         $"{bookmarks.Count} local + {accountBookmarks.Count} account bookmark(s)");
                if (bookmarks.Count == 0 && accountBookmarks.Count == 0)
                {
                    var warning = $"{dirName} ({meta?.DisplayName ?? dirName}): 0 bookmarks — " +
                                  "no local or account bookmarks on the source PC, so no " +
                                  "bookmarks will restore for this profile.";
                    report.Warnings.Add(warning);
                    log.Line("WARNING: " + warning);
                }
                else if (bookmarks.Error != null || accountBookmarks.Error != null)
                {
                    var warning = $"{dirName} ({meta?.DisplayName ?? dirName}): bookmarks could " +
                                  $"not be counted ({bookmarks.Error ?? accountBookmarks.Error}). " +
                                  "The files are still backed up as-is.";
                    report.Warnings.Add(warning);
                    log.Line("WARNING: " + warning);
                }
            }

            if (manifestProfiles.Count == 0)
                throw new InvalidOperationException("None of the selected profile folders exist. Nothing was backed up.");

            foreach (var reg in options.RegistryFiles)
            {
                if (!File.Exists(reg.FilePath))
                {
                    report.Errors.Add($"Registry export file missing, not included: {reg.KeyPath}");
                    continue;
                }
                var fi = new FileInfo(reg.FilePath);
                files.Add(new FileToBackup(reg.FilePath, "registry/" + Path.GetFileName(reg.FilePath),
                    null, fi.Length, fi.LastWriteTimeUtc));
            }

            long totalBytes = files.Sum(f => f.Size);
            log.Line($"Total to back up: {files.Count} files, {FormatHelpers.Bytes(totalBytes)}");

            // ---- Disk space: destination + (temp zip when encrypting) ----
            long freeDest = PackageIO.FreeSpaceBytes(destDir);
            if (freeDest < totalBytes / 2)   // compression usually helps; below half the raw size is a real risk
                report.Warnings.Add(
                    $"Destination has only {FormatHelpers.Bytes(freeDest)} free for about {FormatHelpers.Bytes(totalBytes)} " +
                    "of profile data. The backup may fail if it does not compress enough.");
            log.Line($"Destination free space: {FormatHelpers.Bytes(freeDest)}");

            // ---- Write the zip (to temp first when encrypting, so a cancelled/failed
            //      encryption never leaves a half-written package at the destination) ----
            bool encrypt = !string.IsNullOrEmpty(options.Password);
            string zipTarget;
            if (encrypt)
            {
                var tempDir = string.IsNullOrWhiteSpace(options.TempFolder) ? Path.GetTempPath() : options.TempFolder;
                Directory.CreateDirectory(tempDir);
                tempZip = Path.Combine(tempDir, "cpb-backup-" + Guid.NewGuid().ToString("N") + ".zip");
                zipTarget = tempZip;
                long freeTemp = PackageIO.FreeSpaceBytes(tempDir);
                log.Line($"Temp folder for encryption staging: {tempDir} (free {FormatHelpers.Bytes(freeTemp)})");
                if (freeTemp < totalBytes / 2)
                    report.Warnings.Add("Temp folder free space looks low for an encrypted backup of this size.");
            }
            else
            {
                zipTarget = destinationFile + ".partial";
            }

            var manifest = new BackupManifest
            {
                BackupId = Guid.NewGuid().ToString("N"),
                CreatedUtc = DateTime.UtcNow,
                SourceUserDataPath = options.UserDataPath,
                SourceUserProfilePath = PathRemapper.UserProfileRootOf(options.UserDataPath),
                SourceUserName = PathRemapper.UserNameOf(options.UserDataPath),
                SourceMachineName = Environment.MachineName,
                SourceChromeVersion = options.SourceChromeVersion ?? "",
                Encrypted = encrypt,
                BackupMode = report.BackupMode,
                IncludeCache = options.IncludeCache,
                Profiles = manifestProfiles,
                Registry = options.RegistryFiles
                    .Where(r => File.Exists(r.FilePath))
                    .Select(r => new ManifestRegistryEntry
                    {
                        KeyPath = r.KeyPath,
                        EntryPath = "registry/" + Path.GetFileName(r.FilePath),
                        IsPolicyKey = r.IsPolicyKey,
                    }).ToList(),
            };

            long bytesDone = 0, filesDone = 0;
            var level = PackageIO.ToZipLevel(options.Compression);
            var buffer = new byte[1024 * 1024];

            await using (var zipStream = new FileStream(zipTarget, FileMode.Create, FileAccess.Write,
                             FileShare.None, 1024 * 1024, FileOptions.Asynchronous))
            using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: false))
            {
                foreach (var file in files)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var entry = zip.CreateEntry(file.EntryPath, level);
                        entry.LastWriteTime = new DateTimeOffset(file.LastWriteUtc, TimeSpan.Zero);
                        using var sha = SHA256.Create();
                        long copiedBytes = 0;
                        await using var source = await LiveCopy
                            .OpenReadWithRetryAsync(file.SourcePath, ct).ConfigureAwait(false);
                        await using var entryStream = entry.Open();
                        int read;
                        while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                        {
                            sha.TransformBlock(buffer, 0, read, null, 0);
                            await entryStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                            bytesDone += read;
                            copiedBytes += read;
                        }
                        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                        manifest.Files.Add(new ManifestFile
                        {
                            EntryPath = file.EntryPath,
                            Size = copiedBytes,
                            Sha256 = Convert.ToHexString(sha.Hash!).ToLowerInvariant(),
                            ProfileDirectory = file.ProfileDirectory,
                        });
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        // Locked / unreadable file: record it, mark package incomplete, keep going.
                        report.Errors.Add($"Could not back up file: {file.EntryPath} ({ex.Message})");
                        log.Line($"ERROR reading {file.SourcePath}: {ex.Message}");
                    }
                    filesDone++;
                    progress?.Report(new OperationProgress
                    {
                        Phase = "Backing up",
                        CurrentProfile = file.ProfileDirectory ?? "",
                        FilesDone = filesDone,
                        FilesTotal = files.Count,
                        BytesDone = bytesDone,
                        BytesTotal = totalBytes,
                        Message = file.ProfileDirectory != null
                            ? $"Backing up {file.ProfileDirectory}…"
                            : "Backing up Local State / package data…",
                        Eta = EstimateEta(stopwatch.Elapsed, bytesDone, totalBytes),
                    });
                }

                manifest.Complete = report.Errors.Count == 0;
                manifest.Errors = new List<string>(report.Errors);
                var manifestEntry = zip.CreateEntry(PackageIO.ManifestEntry, CompressionLevel.Optimal);
                await using var ms = manifestEntry.Open();
                var json = JsonSerializer.Serialize(manifest, PackageIO.JsonOptions);
                await ms.WriteAsync(Encoding.UTF8.GetBytes(json), ct).ConfigureAwait(false);
            }

            // ---- Encrypt or move into place ----
            destinationTouched = true;
            if (encrypt)
            {
                progress?.Report(new OperationProgress { Phase = "Encrypting", Message = "Encrypting package (AES-256)…" });
                var partial = destinationFile + ".partial";
                await PackageEncryption.EncryptFileAsync(tempZip!, partial, options.Password!, progress, ct)
                    .ConfigureAwait(false);
                File.Move(partial, destinationFile, overwrite: true);
            }
            else
            {
                File.Move(zipTarget, destinationFile, overwrite: true);
            }

            report.BackupId = manifest.BackupId;
            report.PackageSizeBytes = new FileInfo(destinationFile).Length;
            report.ProfileCount = manifestProfiles.Count;
            report.FileCount = manifest.Files.Count;
            report.BytesBackedUp = bytesDone;
            report.Complete = manifest.Complete;
            log.Line($"Package written: {destinationFile} ({FormatHelpers.Bytes(report.PackageSizeBytes)}), " +
                     $"complete={report.Complete}");

            // ---- Verify what we just wrote ----
            if (options.VerifyAfter != VerifyMode.None)
            {
                progress?.Report(new OperationProgress { Phase = "Verifying", Message = "Verifying backup package…" });
                var verify = await PackageIO.VerifyAsync(destinationFile, options.Password,
                    options.VerifyAfter, options.TempFolder, progress, ct).ConfigureAwait(false);
                report.Verified = verify.Success;
                report.VerifyDetail = verify.Success
                    ? $"{options.VerifyAfter} verification passed ({verify.FilesChecked} file checksums checked)."
                    : "Verification FAILED: " + string.Join("; ", verify.Errors.Take(5));
                log.Line(report.VerifyDetail);
                if (!verify.Success)
                    report.Errors.Add("Backup verification failed — do not rely on this package. " + report.VerifyDetail);
            }
            else
            {
                report.VerifyDetail = "Verification turned off in settings.";
            }

            report.Success = report.Errors.Count == 0 || (manifest.Complete && report.Verified);
            if (!manifest.Complete)
            {
                report.Success = false;
                log.Line("Backup finished but is INCOMPLETE — see errors. The package exists and can be restored, " +
                         "but the listed files are missing from it.");
            }
        }
        catch (OperationCanceledException)
        {
            report.Cancelled = true;
            report.Success = false;
            log.Line("Backup cancelled by user. Partial package removed; original Chrome data untouched.");
            CleanupPartial(destinationFile, destinationTouched);
        }
        catch (Exception ex)
        {
            report.Success = false;
            var destFolder = Path.GetDirectoryName(Path.GetFullPath(destinationFile));
            var message = ex is IOException or DirectoryNotFoundException &&
                          destFolder != null && !Directory.Exists(destFolder)
                ? $"The backup destination drive/folder disappeared during the backup " +
                  $"({destFolder}) — was an external drive unplugged? Partial package removed; " +
                  $"original Chrome data untouched. ({ex.Message})"
                : ex.Message;
            report.Errors.Add(message);
            log.Line("ERROR: " + ex);
            CleanupPartial(destinationFile, destinationTouched);
        }
        finally
        {
            if (snapshot != null)
            {
                try { snapshot.Dispose(); log.Line("Volume Shadow Copy snapshot deleted."); }
                catch (Exception ex) { log.Line("WARNING: could not delete snapshot: " + ex.Message); }
            }
            if (tempZip != null) { try { File.Delete(tempZip); } catch { } }
            stopwatch.Stop();
            report.Duration = stopwatch.Elapsed;
            log.Line($"Finished in {FormatHelpers.Duration(report.Duration)}. Success={report.Success}, Complete={report.Complete}");
            report.LogText = log.Text;
            OperationLog.WriteToFile(options.LogFilePath, report.LogText);
        }
        return report;
    }

    /// <summary>
    /// If the requested .cpb already exists, returns a time-suffixed sibling name
    /// (Chrome_Backup_2027_01_01_143022.cpb, then -2, -3…) so an older backup is
    /// never silently overwritten. Returns the input unchanged when it is free.
    /// </summary>
    public static string ResolveDestinationFile(string destinationFile)
    {
        if (!File.Exists(destinationFile)) return destinationFile;
        var folder = Path.GetDirectoryName(Path.GetFullPath(destinationFile))!;
        var stem = Path.GetFileNameWithoutExtension(destinationFile);
        var ext = Path.GetExtension(destinationFile);
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var candidate = Path.Combine(folder, $"{stem}_{stamp}{ext}");
        int n = 2;
        while (File.Exists(candidate))
            candidate = Path.Combine(folder, $"{stem}_{stamp}-{n++}{ext}");
        return candidate;
    }

    private static void CleanupPartial(string destinationFile, bool destinationTouched)
    {
        try { File.Delete(destinationFile + ".partial"); } catch { }
        // If we already moved a finished package into place, a later failure (e.g. verify
        // error) must not delete it silently — the report says what happened.
        _ = destinationTouched;
    }

    private static IEnumerable<string> EnumerateFilesSafe(string root, BackupReport report, OperationLog log)
    {
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            string[] subDirs;
            try { subDirs = Directory.GetDirectories(dir); }
            catch (Exception ex)
            {
                report.Errors.Add($"Could not open folder: {dir} ({ex.Message})");
                log.Line($"ERROR listing {dir}: {ex.Message}");
                continue;
            }
            foreach (var sub in subDirs) stack.Push(sub);

            string[] dirFiles;
            try { dirFiles = Directory.GetFiles(dir); }
            catch (Exception ex)
            {
                report.Errors.Add($"Could not list files in: {dir} ({ex.Message})");
                continue;
            }
            foreach (var f in dirFiles) yield return f;
        }
    }

    internal static TimeSpan? EstimateEta(TimeSpan elapsed, long done, long total)
    {
        if (done <= 0 || total <= done) return null;
        var rate = done / Math.Max(0.001, elapsed.TotalSeconds);
        return TimeSpan.FromSeconds((total - done) / rate);
    }
}

/// <summary>Timestamped plain-text operation log, shown in the UI and saved to the log folder.</summary>
internal sealed class OperationLog
{
    private readonly StringBuilder _sb = new();
    public void Line(string text) =>
        _sb.AppendLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {text}");
    public string Text => _sb.ToString();

    public static void WriteToFile(string? path, string text)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(path, text);
        }
        catch { /* logging must never break the operation itself */ }
    }
}
