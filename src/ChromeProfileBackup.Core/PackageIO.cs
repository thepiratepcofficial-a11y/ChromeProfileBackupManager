using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace ChromeProfileBackup.Core;

/// <summary>
/// A .cpb package is a Zip64 archive (streamed, so 50 GB+ works) containing:
///   manifest.json          - profiles, per-file SHA-256 + sizes, registry entries, errors
///   Local State            - mandatory, full original file
///   profiles/&lt;dir&gt;/...    - each selected profile, original directory name &amp; structure
///   userdata/&lt;file&gt;       - optional top-level files (Last Version, First Run) when present
///   registry/&lt;name&gt;.reg   - only when the user ticked the optional registry backup
/// When encryption is on, the whole archive is wrapped in the AES-256 chunked
/// format from <see cref="PackageEncryption"/>.
/// </summary>
public static class PackageIO
{
    public const string ManifestEntry = "manifest.json";
    public const string LocalStateEntry = "Local State";

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static CompressionLevel ToZipLevel(CompressionChoice choice) => choice switch
    {
        CompressionChoice.None => CompressionLevel.NoCompression,
        CompressionChoice.Fastest => CompressionLevel.Fastest,
        CompressionChoice.SmallestSize => CompressionLevel.SmallestSize,
        _ => CompressionLevel.Optimal,
    };

    /// <summary>An opened package. For encrypted packages the decrypted zip lives in a temp
    /// file that is deleted on Dispose — profile data never lingers in temp folders.</summary>
    public sealed class PackageHandle : IDisposable
    {
        public required string PackagePath { get; init; }
        public required string ZipPath { get; init; }
        public required bool IsEncrypted { get; init; }
        public required BackupManifest Manifest { get; init; }
        private readonly string? _tempZipToDelete;
        internal PackageHandle(string? tempZipToDelete) => _tempZipToDelete = tempZipToDelete;

        public ZipArchive OpenZip() =>
            new(new FileStream(ZipPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                1024 * 1024, FileOptions.Asynchronous), ZipArchiveMode.Read);

        public void Dispose()
        {
            if (_tempZipToDelete != null)
            {
                try { File.Delete(_tempZipToDelete); } catch { /* best-effort temp cleanup */ }
            }
        }
    }

    public static async Task<PackageHandle> OpenAsync(string packagePath, string? password,
        string? tempFolder = null, IProgress<OperationProgress>? progress = null, CancellationToken ct = default)
    {
        if (!File.Exists(packagePath))
            throw new FileNotFoundException($"Backup package not found: {packagePath}", packagePath);

        bool encrypted = PackageEncryption.IsEncryptedFile(packagePath);
        string zipPath = packagePath;
        string? tempZip = null;

        if (encrypted)
        {
            if (string.IsNullOrEmpty(password))
                throw new InvalidPackagePasswordException(
                    "This backup package is encrypted. Enter its password to open it.");
            var dir = string.IsNullOrWhiteSpace(tempFolder) ? Path.GetTempPath() : tempFolder;
            Directory.CreateDirectory(dir);
            tempZip = Path.Combine(dir, "cpb-decrypted-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                await PackageEncryption.DecryptFileAsync(packagePath, tempZip, password, progress, ct)
                    .ConfigureAwait(false);
            }
            catch
            {
                try { File.Delete(tempZip); } catch { }
                throw;
            }
            zipPath = tempZip;
        }

        try
        {
            var manifest = ReadManifest(zipPath);
            return new PackageHandle(tempZip)
            {
                PackagePath = packagePath,
                ZipPath = zipPath,
                IsEncrypted = encrypted,
                Manifest = manifest,
            };
        }
        catch
        {
            if (tempZip != null) { try { File.Delete(tempZip); } catch { } }
            throw;
        }
    }

    public static BackupManifest ReadManifest(string zipPath)
    {
        ZipArchive zip;
        try
        {
            zip = new ZipArchive(new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read),
                ZipArchiveMode.Read);
        }
        catch (InvalidDataException ex)
        {
            throw new CorruptPackageException(
                "This file is not a valid .cpb backup package (it may be corrupted or not a backup at all).", ex);
        }

        using (zip)
        {
            var entry = zip.GetEntry(ManifestEntry)
                ?? throw new CorruptPackageException("Backup package has no manifest.json — it is not a valid .cpb package.");
            BackupManifest? manifest;
            using (var stream = entry.Open())
                manifest = JsonSerializer.Deserialize<BackupManifest>(stream, JsonOptions);
            if (manifest == null)
                throw new CorruptPackageException("Backup manifest is empty or unreadable.");
            if (manifest.FormatVersion > AppInfo.PackageFormatVersion)
                throw new CorruptPackageException(
                    $"This package uses format version {manifest.FormatVersion}, newer than this app supports " +
                    $"({AppInfo.PackageFormatVersion}). Update the app to restore it.");
            if (zip.GetEntry(LocalStateEntry) == null)
                throw new CorruptPackageException(
                    "Backup package is missing the mandatory Local State file — profiles cannot be registered without it.");
            return manifest;
        }
    }

    /// <summary>Verify a package: manifest sanity, every listed entry present with the right size,
    /// and (Full mode) every SHA-256. Quick mode hashes a deterministic sample plus Local State.</summary>
    public static async Task<VerifyReport> VerifyAsync(string packagePath, string? password, VerifyMode mode,
        string? tempFolder = null, IProgress<OperationProgress>? progress = null, CancellationToken ct = default)
    {
        var report = new VerifyReport();
        if (mode == VerifyMode.None)
        {
            report.Success = true;
            report.Warnings.Add("Verification was turned off in settings.");
            return report;
        }

        using var handle = await OpenAsync(packagePath, password, tempFolder, progress, ct).ConfigureAwait(false);
        var manifest = handle.Manifest;
        report.Manifest = manifest;
        if (!manifest.Complete)
            report.Warnings.Add("This backup was marked INCOMPLETE when created (some files could not be read). See its log.");

        using var zip = handle.OpenZip();
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var e in zip.Entries) entries[e.FullName] = e;

        // Which files get a full hash check?
        var toHash = new HashSet<string>(StringComparer.Ordinal);
        if (mode == VerifyMode.Full)
        {
            foreach (var f in manifest.Files) toHash.Add(f.EntryPath);
        }
        else
        {
            // Quick: Local State + first file of each profile + every 50th file (deterministic sample).
            toHash.Add(LocalStateEntry);
            var seenProfiles = new HashSet<string>();
            for (int i = 0; i < manifest.Files.Count; i++)
            {
                var f = manifest.Files[i];
                if (f.ProfileDirectory != null && seenProfiles.Add(f.ProfileDirectory)) toHash.Add(f.EntryPath);
                if (i % 50 == 0) toHash.Add(f.EntryPath);
            }
        }

        long bytesTotal = manifest.Files.Where(f => toHash.Contains(f.EntryPath)).Sum(f => f.Size);
        long bytesDone = 0;
        foreach (var file in manifest.Files)
        {
            ct.ThrowIfCancellationRequested();
            if (!entries.TryGetValue(file.EntryPath, out var entry))
            {
                report.Errors.Add($"Missing from package: {file.EntryPath}");
                continue;
            }
            if (entry.Length != file.Size)
            {
                report.Errors.Add($"Size mismatch: {file.EntryPath} (manifest {file.Size}, package {entry.Length})");
                continue;
            }
            if (!toHash.Contains(file.EntryPath)) continue;

            string hash;
            await using (var s = entry.Open())
                hash = await HashStreamAsync(s, ct).ConfigureAwait(false);
            report.FilesChecked++;
            bytesDone += file.Size;
            progress?.Report(new OperationProgress
            {
                Phase = "Verifying", FilesDone = report.FilesChecked, FilesTotal = toHash.Count,
                BytesDone = bytesDone, BytesTotal = bytesTotal,
                Message = $"Verifying {file.EntryPath}",
            });
            if (!hash.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                report.Errors.Add($"Checksum mismatch (corrupted): {file.EntryPath}");
        }

        report.Success = report.Errors.Count == 0;
        return report;
    }

    public static async Task<string> HashStreamAsync(Stream stream, CancellationToken ct = default)
    {
        using var sha = SHA256.Create();
        var buffer = new byte[1024 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            sha.TransformBlock(buffer, 0, read, null, 0);
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(sha.Hash!).ToLowerInvariant();
    }

    /// <summary>Free space on the volume holding <paramref name="path"/> (path need not exist yet).</summary>
    public static long FreeSpaceBytes(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root)) return long.MaxValue;
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch { return long.MaxValue; }   // unknown: do not block the user on a guess
    }

    /// <summary>Guard against zip entries escaping the destination folder (path traversal).</summary>
    public static string SafeCombine(string destinationFolder, string entryRelativePath)
    {
        var destFull = Path.GetFullPath(destinationFolder);
        var combined = Path.GetFullPath(Path.Combine(destFull,
            entryRelativePath.Replace('/', Path.DirectorySeparatorChar)));
        if (!combined.StartsWith(destFull.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase) &&
            !combined.Equals(destFull, StringComparison.OrdinalIgnoreCase))
            throw new CorruptPackageException($"Unsafe path inside backup package: {entryRelativePath}");
        return combined;
    }
}
