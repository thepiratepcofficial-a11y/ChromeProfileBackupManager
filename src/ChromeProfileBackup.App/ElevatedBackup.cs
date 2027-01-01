using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using ChromeProfileBackup.Core;

namespace ChromeProfileBackup.App;

/// <summary>
/// Live-backup elevation route (chosen for reliability):
/// the main window stays asInvoker. For a VSS snapshot it relaunches THIS exe
/// elevated ("--elevated-backup &lt;jobfile&gt;", one UAC prompt) and the helper
/// performs the whole backup. The job file NEVER contains the backup password —
/// the password is sent over a one-time named pipe (random name, same user).
/// Progress streams back through a temp progress file the main window polls;
/// cancel is requested through a cancel file the helper checks.
/// </summary>
public sealed class ElevatedBackupJob
{
    public string UserDataPath { get; set; } = "";
    public List<string> SelectedDirectories { get; set; } = new();
    public string DestinationFile { get; set; } = "";
    public bool IncludeCache { get; set; }
    public int Compression { get; set; }
    public int VerifyAfter { get; set; }
    public string? TempFolder { get; set; }
    public string? LogFilePath { get; set; }
    public List<JobRegistryFile> RegistryFiles { get; set; } = new();
    public List<JobProfileMeta> ProfileMetadata { get; set; } = new();
    public string? SourceChromeVersion { get; set; }
    public string ProgressFile { get; set; } = "";
    public string ResultFile { get; set; } = "";
    public string CancelFile { get; set; } = "";
    public string PipeName { get; set; } = "";
    // NOTE: no password field here, ever. See class summary.
}

public sealed class JobRegistryFile
{
    public string KeyPath { get; set; } = "";
    public string FilePath { get; set; } = "";
    public bool IsPolicyKey { get; set; }
}

public sealed class JobProfileMeta
{
    public string DirectoryName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string UserName { get; set; } = "";
    public string AvatarIcon { get; set; } = "";
}

public sealed class ElevatedBackupResult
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
    public string BackupMode { get; set; } = "";
    public string BackupId { get; set; } = "";
    public bool DestinationRenamed { get; set; }
    public List<string> Errors { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public string LogText { get; set; } = "";
    public double DurationSeconds { get; set; }
    public string? FatalError { get; set; }

    public BackupReport ToReport()
    {
        var report = new BackupReport
        {
            Success = Success, Complete = Complete, Cancelled = Cancelled,
            PackagePath = PackagePath, PackageSizeBytes = PackageSizeBytes,
            ProfileCount = ProfileCount, FileCount = FileCount,
            BytesBackedUp = BytesBackedUp, Verified = Verified,
            VerifyDetail = VerifyDetail, BackupMode = BackupMode,
            BackupId = BackupId, DestinationRenamed = DestinationRenamed,
            LogText = LogText, Duration = TimeSpan.FromSeconds(DurationSeconds),
        };
        report.Errors.AddRange(Errors);
        report.Warnings.AddRange(Warnings);
        if (FatalError != null) report.Errors.Add(FatalError);
        return report;
    }
}

public static class ElevatedBackup
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public sealed record ClientOutcome(BackupReport? Report, string? Error, bool UacDeclined);

    /// <summary>Main-window side: launch the elevated helper and stream its progress.</summary>
    public static async Task<ClientOutcome> RunClientAsync(
        ElevatedBackupJob job, string? password,
        IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var workDir = Path.Combine(Path.GetTempPath(), "cpb-elevated-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        job.ProgressFile = Path.Combine(workDir, "progress.jsonl");
        job.ResultFile = Path.Combine(workDir, "result.json");
        job.CancelFile = Path.Combine(workDir, "cancel.flag");
        job.PipeName = "cpb-pw-" + Guid.NewGuid().ToString("N");
        var jobPath = Path.Combine(workDir, "job.json");
        await File.WriteAllTextAsync(jobPath, JsonSerializer.Serialize(job, Json), ct);

        using var pipe = new NamedPipeServerStream(job.PipeName, PipeDirection.Out, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        Process? helper = null;
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = HelperExePath(),
                // ArgumentList: correct quoting even when the Windows username / temp
                // path contains spaces or Unicode (e.g. C:\Users\Isaac PC\...).
                UseShellExecute = true,   // required for the runas (UAC) verb
                Verb = "runas",
            };
            startInfo.ArgumentList.Add("--elevated-backup");
            startInfo.ArgumentList.Add(jobPath);
            try
            {
                helper = Process.Start(startInfo);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)   // ERROR_CANCELLED = UAC declined
            {
                return new ClientOutcome(null, "Admin (UAC) prompt was declined.", UacDeclined: true);
            }
            if (helper == null)
                return new ClientOutcome(null, "Elevated helper did not start.", UacDeclined: false);

            // Send the password over the one-time pipe (never in the job file).
            using (var pipeTimeout = new CancellationTokenSource(TimeSpan.FromMinutes(3)))
            {
                await pipe.WaitForConnectionAsync(pipeTimeout.Token);
                await using var writer = new StreamWriter(pipe) { AutoFlush = true };
                await writer.WriteLineAsync(password ?? "");
            }

            long progressOffset = 0;
            bool cancelSent = false;
            while (!helper.HasExited)
            {
                progressOffset = ReadProgress(job.ProgressFile, progressOffset, progress);
                if (ct.IsCancellationRequested && !cancelSent)
                {
                    cancelSent = true;
                    try { File.WriteAllText(job.CancelFile, "cancel"); } catch { }
                }
                await Task.Delay(400, CancellationToken.None);
            }
            ReadProgress(job.ProgressFile, progressOffset, progress);

            if (!File.Exists(job.ResultFile))
                return new ClientOutcome(null,
                    $"Elevated helper exited (code {helper.ExitCode}) without a result. " +
                    "The snapshot may have failed; see the log folder.", UacDeclined: false);
            var result = JsonSerializer.Deserialize<ElevatedBackupResult>(
                await File.ReadAllTextAsync(job.ResultFile, CancellationToken.None), Json);
            return result == null
                ? new ClientOutcome(null, "Elevated helper result could not be read.", UacDeclined: false)
                : new ClientOutcome(result.ToReport(), null, UacDeclined: false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ClientOutcome(null,
                "Timed out waiting for the elevated helper (UAC prompt not answered?).", UacDeclined: false);
        }
        finally
        {
            try { Directory.Delete(workDir, recursive: true); } catch { }
            helper?.Dispose();
        }
    }

    /// <summary>
    /// Path used to relaunch this exe as the elevated helper.
    /// Normal install: our own exe path. Microsoft Store (MSIX) install:
    /// Environment.ProcessPath points inside C:\Program Files\WindowsApps,
    /// which cannot be launched directly with the runas verb reliably, so use
    /// the app execution alias declared in store/AppxManifest.xml
    /// (%LOCALAPPDATA%\Microsoft\WindowsApps\ChromeProfileBackup.exe), which
    /// activates the packaged app. Job/progress/result/cancel files live in
    /// %TEMP% and the password pipe is a same-user named pipe, so both work
    /// unchanged in the packaged context (file/registry write virtualization
    /// is disabled in the Store manifest, so the helper writes the real
    /// Chrome folders and registry, never a package-private copy).
    /// </summary>
    private static string HelperExePath()
    {
        var processPath = Environment.ProcessPath
            ?? throw new InvalidOperationException("Could not locate this app's exe.");
        bool packaged = processPath.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase);
        if (packaged)
        {
            var alias = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "WindowsApps", "ChromeProfileBackup.exe");
            if (File.Exists(alias)) return alias;
        }
        return processPath;
    }

    private static long ReadProgress(string path, long offset, IProgress<OperationProgress>? progress)
    {
        try
        {
            if (!File.Exists(path)) return offset;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length <= offset) return offset;
            stream.Seek(offset, SeekOrigin.Begin);
            using var reader = new StreamReader(stream);
            string? line;
            long consumed = offset;
            while ((line = reader.ReadLine()) != null)
            {
                consumed += System.Text.Encoding.UTF8.GetByteCount(line) + 1;
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var p = JsonSerializer.Deserialize<OperationProgress>(line, Json);
                    if (p != null) progress?.Report(p);
                }
                catch { /* a half-written line is retried next poll via offset */ }
            }
            return consumed;
        }
        catch { return offset; }
    }

    /// <summary>Helper side (elevated, no UI): read job + password pipe, run the backup.</summary>
    public static int RunHelper(string jobPath)
    {
        ElevatedBackupJob? job = null;
        try
        {
            job = JsonSerializer.Deserialize<ElevatedBackupJob>(File.ReadAllText(jobPath), Json)
                  ?? throw new InvalidOperationException("Backup job file is empty.");

            string? password;
            using (var pipe = new NamedPipeClientStream(".", job.PipeName, PipeDirection.In))
            {
                pipe.Connect(60_000);
                using var reader = new StreamReader(pipe);
                password = reader.ReadLine();
                if (string.IsNullOrEmpty(password)) password = null;
            }

            using var cts = new CancellationTokenSource();
            var progressLock = new object();
            var progress = new Progress<OperationProgress>(p =>
            {
                if (File.Exists(job.CancelFile)) cts.Cancel();
                lock (progressLock)
                {
                    try { File.AppendAllText(job.ProgressFile, JsonSerializer.Serialize(p, Json) + "\n"); }
                    catch { }
                }
            });

            var metadata = job.ProfileMetadata.ToDictionary(
                m => m.DirectoryName,
                m => new ChromeProfileInfo
                {
                    DirectoryName = m.DirectoryName, FullPath = "",
                    DisplayName = m.DisplayName, UserName = m.UserName, AvatarIcon = m.AvatarIcon,
                },
                StringComparer.OrdinalIgnoreCase);

            var report = BackupEngine.CreateBackupAsync(new BackupOptions
            {
                UserDataPath = job.UserDataPath,
                SelectedDirectories = job.SelectedDirectories,
                DestinationFile = job.DestinationFile,
                Password = password,
                IncludeCache = job.IncludeCache,
                Compression = (CompressionChoice)job.Compression,
                VerifyAfter = (VerifyMode)job.VerifyAfter,
                TempFolder = job.TempFolder,
                LogFilePath = job.LogFilePath,
                Mode = BackupMode.Live,
                SnapshotProvider = new VssSnapshotProvider(),
                AllowSharedCopyFallback = false,   // fallback is a main-window decision
                RegistryFiles = job.RegistryFiles.Select(r => new RegistryFileToInclude
                {
                    KeyPath = r.KeyPath, FilePath = r.FilePath, IsPolicyKey = r.IsPolicyKey,
                }).ToList(),
                ProfileMetadata = metadata,
                SourceChromeVersion = job.SourceChromeVersion,
            }, progress, cts.Token).GetAwaiter().GetResult();

            WriteResult(job.ResultFile, new ElevatedBackupResult
            {
                Success = report.Success, Complete = report.Complete, Cancelled = report.Cancelled,
                PackagePath = report.PackagePath, PackageSizeBytes = report.PackageSizeBytes,
                ProfileCount = report.ProfileCount, FileCount = report.FileCount,
                BytesBackedUp = report.BytesBackedUp, Verified = report.Verified,
                VerifyDetail = report.VerifyDetail, BackupMode = report.BackupMode,
                BackupId = report.BackupId,
                DestinationRenamed = report.DestinationRenamed,
                Errors = report.Errors.ToList(), Warnings = report.Warnings.ToList(),
                LogText = report.LogText, DurationSeconds = report.Duration.TotalSeconds,
            });
            return report.Cancelled ? 3 : report.Success ? 0 : 2;
        }
        catch (Exception ex)
        {
            if (job != null)
            {
                try
                {
                    WriteResult(job.ResultFile, new ElevatedBackupResult
                    {
                        Success = false, FatalError = ex.Message, LogText = ex.ToString(),
                    });
                }
                catch { }
            }
            return 4;
        }
    }

    private static void WriteResult(string path, ElevatedBackupResult result)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(result, Json));
        File.Move(tmp, path, overwrite: true);
    }
}
