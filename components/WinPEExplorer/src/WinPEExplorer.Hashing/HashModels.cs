namespace WinPEExplorer.Hashing;

public sealed record FileHashResult(
    string FilePath,
    long Length,
    DateTimeOffset LastWriteTimeUtc,
    IReadOnlyDictionary<HashAlgorithmKind, string> Hashes)
{
    public string GetHash(HashAlgorithmKind algorithm) => Hashes.TryGetValue(algorithm, out var value)
        ? value
        : string.Empty;
}

public sealed record HashProgress(
    string CurrentFile,
    long CompletedBytes,
    long TotalBytes,
    int CompletedFiles,
    int TotalFiles);

public sealed record HashManifestEntry(
    string Path,
    long Length,
    DateTimeOffset LastWriteTimeUtc,
    string? Md5,
    string? Sha1,
    string? Sha256,
    string? Sha512)
{
    public IEnumerable<KeyValuePair<HashAlgorithmKind, string>> GetAvailableHashes()
    {
        if (!string.IsNullOrWhiteSpace(Md5))
        {
            yield return KeyValuePair.Create(HashAlgorithmKind.Md5, Md5);
        }

        if (!string.IsNullOrWhiteSpace(Sha1))
        {
            yield return KeyValuePair.Create(HashAlgorithmKind.Sha1, Sha1);
        }

        if (!string.IsNullOrWhiteSpace(Sha256))
        {
            yield return KeyValuePair.Create(HashAlgorithmKind.Sha256, Sha256);
        }

        if (!string.IsNullOrWhiteSpace(Sha512))
        {
            yield return KeyValuePair.Create(HashAlgorithmKind.Sha512, Sha512);
        }
    }
}

public sealed record HashManifestDocument(
    int FormatVersion,
    DateTimeOffset GeneratedUtc,
    IReadOnlyList<HashManifestEntry> Entries);

public enum ManifestVerificationStatus
{
    Matched,
    Mismatch,
    Missing,
    InvalidEntry,
    Error
}

public sealed record ManifestVerificationResult(
    string Path,
    ManifestVerificationStatus Status,
    string Message);
