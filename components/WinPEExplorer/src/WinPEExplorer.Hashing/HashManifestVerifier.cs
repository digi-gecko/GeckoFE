namespace WinPEExplorer.Hashing;

public sealed class HashManifestVerifier(FileHashService hashService)
{
    public async Task<IReadOnlyList<ManifestVerificationResult>> VerifyAsync(
        HashManifestDocument manifest,
        string basePath,
        IProgress<HashProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentException.ThrowIfNullOrWhiteSpace(basePath);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(basePath));
        var results = new List<ManifestVerificationResult>(manifest.Entries.Count);

        foreach (var entry in manifest.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string candidate;
            try
            {
                candidate = Path.GetFullPath(Path.Combine(root, entry.Path));
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                results.Add(new ManifestVerificationResult(entry.Path, ManifestVerificationStatus.InvalidEntry, exception.Message));
                continue;
            }

            if (Path.IsPathRooted(entry.Path) || !IsWithin(root, candidate))
            {
                results.Add(new ManifestVerificationResult(entry.Path, ManifestVerificationStatus.InvalidEntry, "The entry resolves outside the manifest directory."));
                continue;
            }

            if (!File.Exists(candidate))
            {
                results.Add(new ManifestVerificationResult(entry.Path, ManifestVerificationStatus.Missing, "The file is missing."));
                continue;
            }

            var expected = entry.GetAvailableHashes().ToArray();
            if (expected.Length == 0)
            {
                results.Add(new ManifestVerificationResult(entry.Path, ManifestVerificationStatus.InvalidEntry, "The entry has no supported hash values."));
                continue;
            }

            try
            {
                var actual = (await hashService.ComputeAsync(
                    [candidate],
                    expected.Select(static pair => pair.Key).ToArray(),
                    progress,
                    cancellationToken: cancellationToken).ConfigureAwait(false))[0];
                var mismatch = expected.FirstOrDefault(pair =>
                    !string.Equals(FileHashService.NormalizeHash(pair.Value), actual.GetHash(pair.Key), StringComparison.OrdinalIgnoreCase));
                results.Add(mismatch.Equals(default(KeyValuePair<HashAlgorithmKind, string>))
                    ? new ManifestVerificationResult(entry.Path, ManifestVerificationStatus.Matched, "All recorded hashes match.")
                    : new ManifestVerificationResult(entry.Path, ManifestVerificationStatus.Mismatch, $"{mismatch.Key.GetDisplayName()} does not match."));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FormatException)
            {
                results.Add(new ManifestVerificationResult(entry.Path, ManifestVerificationStatus.Error, exception.Message));
            }
        }

        return results;
    }

    /// <summary>
    /// Whether <paramref name="candidate"/> is <paramref name="root"/> or inside it. A drive root (C:\) already
    /// ends with its separator; adding another made every file in a manifest saved there look outside it.
    /// </summary>
    public static bool IsWithin(string root, string candidate)
    {
        var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        return candidate.Equals(Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase) ||
            candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
