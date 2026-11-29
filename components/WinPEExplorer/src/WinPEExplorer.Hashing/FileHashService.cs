using System.Buffers;
using System.Security.Cryptography;

namespace WinPEExplorer.Hashing;

/// <summary>
/// Calculates forensic identification hashes with bounded memory use. MD5 and SHA-1 are
/// retained for interoperability only; SHA-256 or stronger should be used for verification.
/// </summary>
public sealed class FileHashService
{
    private const int DefaultBufferSize = 1024 * 1024;
    private readonly int _bufferSize;

    public FileHashService(int bufferSize = DefaultBufferSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bufferSize, 4096);
        _bufferSize = bufferSize;
    }

    /// <param name="skippedDirectories">Receives folders that could not be listed; their contents are not hashed.</param>
    public async Task<IReadOnlyList<FileHashResult>> ComputeAsync(
        IEnumerable<string> paths,
        IReadOnlyCollection<HashAlgorithmKind> algorithms,
        IProgress<HashProgress>? progress = null,
        ICollection<string>? skippedDirectories = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(algorithms);
        if (algorithms.Count == 0)
        {
            throw new ArgumentException("At least one hash algorithm must be selected.", nameof(algorithms));
        }

        var files = ExpandPaths(paths, skippedDirectories ?? [], cancellationToken);
        var totalBytes = files.Sum(static path => new FileInfo(path).Length);
        var completedBytes = 0L;
        var results = new List<FileHashResult>(files.Count);

        for (var index = 0; index < files.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = files[index];
            var result = await ComputeFileAsync(
                path,
                algorithms,
                bytesForFile => progress?.Report(new HashProgress(
                    path,
                    completedBytes + bytesForFile,
                    totalBytes,
                    index,
                    files.Count)),
                cancellationToken).ConfigureAwait(false);
            results.Add(result);
            completedBytes += result.Length;
            progress?.Report(new HashProgress(path, completedBytes, totalBytes, index + 1, files.Count));
        }

        return results;
    }

    public static HashAlgorithmKind InferAlgorithm(string hash)
    {
        var normalized = NormalizeHash(hash);
        return normalized.Length switch
        {
            32 => HashAlgorithmKind.Md5,
            40 => HashAlgorithmKind.Sha1,
            64 => HashAlgorithmKind.Sha256,
            128 => HashAlgorithmKind.Sha512,
            _ => throw new FormatException("The supplied value is not a supported MD5, SHA-1, SHA-256, or SHA-512 hexadecimal hash.")
        };
    }

    public static string NormalizeHash(string hash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hash);
        var normalized = new string(hash.Where(static character => !char.IsWhiteSpace(character) && character is not '-' and not ':').ToArray());
        if (normalized.Length == 0 || normalized.Any(static character => !Uri.IsHexDigit(character)))
        {
            throw new FormatException("The supplied hash must contain hexadecimal characters only.");
        }

        return normalized.ToUpperInvariant();
    }

    private async Task<FileHashResult> ComputeFileAsync(
        string path,
        IReadOnlyCollection<HashAlgorithmKind> algorithms,
        Action<long> reportBytes,
        CancellationToken cancellationToken)
    {
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("The file to hash does not exist.", fullPath);
        }

        var info = new FileInfo(fullPath);
        var hashers = algorithms.Distinct().ToDictionary(static algorithm => algorithm, CreateHasher);
        var buffer = ArrayPool<byte>.Shared.Rent(_bufferSize);
        try
        {
            await using var stream = new FileStream(
                fullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                _bufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            var processed = 0L;
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, _bufferSize), cancellationToken).ConfigureAwait(false)) > 0)
            {
                foreach (var hasher in hashers.Values)
                {
                    hasher.AppendData(buffer, 0, read);
                }

                processed += read;
                reportBytes(processed);
            }

            var values = hashers.ToDictionary(
                static pair => pair.Key,
                static pair => Convert.ToHexString(pair.Value.GetHashAndReset()));
            info.Refresh();
            return new FileHashResult(fullPath, processed, info.LastWriteTimeUtc, values);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            foreach (var hasher in hashers.Values)
            {
                hasher.Dispose();
            }
        }
    }

    private static List<string> ExpandPaths(IEnumerable<string> paths, ICollection<string> skippedDirectories, CancellationToken cancellationToken)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            var fullPath = Path.GetFullPath(path);
            if (File.Exists(fullPath))
            {
                files.Add(fullPath);
                continue;
            }

            if (!Directory.Exists(fullPath))
            {
                throw new FileNotFoundException("A selected path no longer exists.", fullPath);
            }

            var pending = new Stack<string>();
            pending.Push(fullPath);
            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var directory = pending.Pop();
                string[] childFiles;
                string[] childDirectories;
                try
                {
                    childFiles = Directory.GetFiles(directory);
                    childDirectories = Directory.GetDirectories(directory);
                }
                catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
                {
                    // One unreadable folder must not abort the rest of the selection.
                    skippedDirectories.Add(directory);
                    continue;
                }

                foreach (var file in childFiles.Order(StringComparer.OrdinalIgnoreCase))
                {
                    files.Add(Path.GetFullPath(file));
                }

                foreach (var child in childDirectories.OrderDescending(StringComparer.OrdinalIgnoreCase))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!File.GetAttributes(child).HasFlag(FileAttributes.ReparsePoint))
                    {
                        pending.Push(child);
                    }
                }
            }
        }

        return files.Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static IncrementalHash CreateHasher(HashAlgorithmKind algorithm) => algorithm switch
    {
        HashAlgorithmKind.Md5 => IncrementalHash.CreateHash(HashAlgorithmName.MD5),
        HashAlgorithmKind.Sha1 => IncrementalHash.CreateHash(HashAlgorithmName.SHA1),
        HashAlgorithmKind.Sha256 => IncrementalHash.CreateHash(HashAlgorithmName.SHA256),
        HashAlgorithmKind.Sha512 => IncrementalHash.CreateHash(HashAlgorithmName.SHA512),
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, "Unknown hash algorithm.")
    };
}
