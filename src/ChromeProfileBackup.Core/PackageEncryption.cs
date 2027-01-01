using System.Buffers.Binary;
using System.Security.Cryptography;

namespace ChromeProfileBackup.Core;

/// <summary>
/// Optional AES-256 encryption for .cpb packages, streamed in chunks so a 50 GB+
/// package never has to fit in RAM.
///
/// Encrypted file layout (all integers little-endian):
///   magic        8 bytes  "CPBENC01"
///   salt        16 bytes  random, per package
///   iterations   int32    PBKDF2-HMAC-SHA256 iterations (>= 600,000)
///   chunkSize    int32    plaintext bytes per chunk (1 MiB)
///   then repeated chunks until EOF:
///     nonce      12 bytes random per chunk (AES-GCM)
///     cipherLen  int32    length of ciphertext that follows the tag
///     tag        16 bytes AES-GCM authentication tag
///     ciphertext cipherLen bytes
/// The plaintext is the ordinary zip-based .cpb. The password is never stored anywhere;
/// a wrong password fails AES-GCM authentication on the first chunk and is reported
/// as a clean "wrong password" error. Nothing is transmitted anywhere — local only.
/// </summary>
public static class PackageEncryption
{
    private static readonly byte[] Magic = "CPBENC01"u8.ToArray();
    public const int Pbkdf2Iterations = 600_000;
    private const int SaltBytes = 16;
    private const int KeyBytes = 32;          // AES-256
    private const int NonceBytes = 12;        // AES-GCM standard nonce
    private const int TagBytes = 16;
    private const int ChunkSize = 1024 * 1024;

    public static bool IsEncryptedFile(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Span<byte> head = stackalloc byte[8];
            return fs.Read(head) == 8 && head.SequenceEqual(Magic);
        }
        catch { return false; }
    }

    private static byte[] DeriveKey(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, KeyBytes);

    public static async Task EncryptFileAsync(string plainPath, string encryptedPath, string password,
        IProgress<OperationProgress>? progress = null, CancellationToken ct = default)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var key = DeriveKey(password, salt, Pbkdf2Iterations);
        try
        {
            await using var input = new FileStream(plainPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var output = new FileStream(encryptedPath, FileMode.Create, FileAccess.Write, FileShare.None,
                1024 * 1024, FileOptions.Asynchronous);

            await output.WriteAsync(Magic, ct).ConfigureAwait(false);
            await output.WriteAsync(salt, ct).ConfigureAwait(false);
            var header = new byte[8];
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(0), Pbkdf2Iterations);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), ChunkSize);
            await output.WriteAsync(header, ct).ConfigureAwait(false);

            using var aes = new AesGcm(key, TagBytes);
            var plain = new byte[ChunkSize];
            var cipher = new byte[ChunkSize];
            long done = 0;
            int read;
            while ((read = await ReadFullAsync(input, plain, ct).ConfigureAwait(false)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
                var tag = new byte[TagBytes];
                aes.Encrypt(nonce, plain.AsSpan(0, read), cipher.AsSpan(0, read), tag);
                var lenBuf = new byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(lenBuf, read);
                await output.WriteAsync(nonce, ct).ConfigureAwait(false);
                await output.WriteAsync(lenBuf, ct).ConfigureAwait(false);
                await output.WriteAsync(tag, ct).ConfigureAwait(false);
                await output.WriteAsync(cipher.AsMemory(0, read), ct).ConfigureAwait(false);
                done += read;
                progress?.Report(new OperationProgress
                {
                    Phase = "Encrypting", BytesDone = done, BytesTotal = input.Length,
                    Message = "Encrypting backup package (AES-256)…",
                });
            }
            await output.FlushAsync(ct).ConfigureAwait(false);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public static async Task DecryptFileAsync(string encryptedPath, string plainPath, string password,
        IProgress<OperationProgress>? progress = null, CancellationToken ct = default)
    {
        await using var input = new FileStream(encryptedPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);

        var magic = new byte[8];
        if (await ReadFullAsync(input, magic, ct).ConfigureAwait(false) != 8 || !magic.SequenceEqual(Magic))
            throw new CorruptPackageException("This file is not an encrypted .cpb package (bad header).");

        var salt = new byte[SaltBytes];
        var header = new byte[8];
        if (await ReadFullAsync(input, salt, ct).ConfigureAwait(false) != SaltBytes ||
            await ReadFullAsync(input, header, ct).ConfigureAwait(false) != 8)
            throw new CorruptPackageException("Encrypted package header is truncated.");

        int iterations = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(0));
        int chunkSize = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
        if (iterations < 100_000 || iterations > 10_000_000 || chunkSize <= 0 || chunkSize > 64 * 1024 * 1024)
            throw new CorruptPackageException("Encrypted package header values are not valid.");

        var key = DeriveKey(password, salt, iterations);
        try
        {
            await using var output = new FileStream(plainPath, FileMode.Create, FileAccess.Write, FileShare.None,
                1024 * 1024, FileOptions.Asynchronous);
            using var aes = new AesGcm(key, TagBytes);
            var nonce = new byte[NonceBytes];
            var lenBuf = new byte[4];
            var tag = new byte[TagBytes];
            long done = 0;
            bool firstChunk = true;

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int nonceRead = await ReadFullAsync(input, nonce, ct).ConfigureAwait(false);
                if (nonceRead == 0) break;                       // clean EOF
                if (nonceRead != NonceBytes ||
                    await ReadFullAsync(input, lenBuf, ct).ConfigureAwait(false) != 4 ||
                    await ReadFullAsync(input, tag, ct).ConfigureAwait(false) != TagBytes)
                    throw new CorruptPackageException("Encrypted package is truncated or corrupted.");

                int len = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
                if (len <= 0 || len > chunkSize)
                    throw new CorruptPackageException("Encrypted package chunk size is not valid.");

                var cipher = new byte[len];
                if (await ReadFullAsync(input, cipher, ct).ConfigureAwait(false) != len)
                    throw new CorruptPackageException("Encrypted package is truncated or corrupted.");

                var plain = new byte[len];
                try { aes.Decrypt(nonce, cipher, tag, plain); }
                catch (CryptographicException)
                {
                    if (firstChunk)
                        throw new InvalidPackagePasswordException(
                            "Wrong password for this backup package (or the package is corrupted). Nothing was restored.");
                    throw new CorruptPackageException(
                        "Encrypted package failed its integrity check part-way through. The file is corrupted.");
                }
                firstChunk = false;
                await output.WriteAsync(plain, ct).ConfigureAwait(false);
                done += len;
                progress?.Report(new OperationProgress
                {
                    Phase = "Decrypting", BytesDone = input.Position, BytesTotal = input.Length,
                    Message = "Decrypting backup package…",
                });
            }
            if (firstChunk)
                throw new CorruptPackageException("Encrypted package contains no data.");
            await output.FlushAsync(ct).ConfigureAwait(false);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static async Task<int> ReadFullAsync(Stream stream, Memory<byte> buffer, CancellationToken ct)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer[total..], ct).ConfigureAwait(false);
            if (n == 0) break;
            total += n;
        }
        return total;
    }
}
