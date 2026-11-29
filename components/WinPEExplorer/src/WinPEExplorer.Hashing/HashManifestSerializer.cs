using System.Globalization;
using System.Text;
using System.Text.Json;

namespace WinPEExplorer.Hashing;

public static class HashManifestSerializer
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public static HashManifestDocument Create(IEnumerable<FileHashResult> results, string basePath)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentException.ThrowIfNullOrWhiteSpace(basePath);
        var root = Path.GetFullPath(basePath);
        var entries = results.Select(result => new HashManifestEntry(
            RelativeEntryPath(root, result.FilePath),
            result.Length,
            result.LastWriteTimeUtc,
            ValueOrNull(result, HashAlgorithmKind.Md5),
            ValueOrNull(result, HashAlgorithmKind.Sha1),
            ValueOrNull(result, HashAlgorithmKind.Sha256),
            ValueOrNull(result, HashAlgorithmKind.Sha512))).ToArray();
        return new HashManifestDocument(1, DateTimeOffset.UtcNow, entries);
    }

    /// <summary>Manifest paths are relative to the base folder; files outside it could never be verified.</summary>
    private static string RelativeEntryPath(string root, string filePath)
    {
        var relative = Path.GetRelativePath(root, filePath);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new ArgumentException($"'{filePath}' is not inside '{root}'. Export manifests for files under one folder.");
        }

        return relative;
    }

    public static async Task SaveAsync(
        HashManifestDocument manifest,
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        await using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true);
        if (Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase))
        {
            await WriteCsvAsync(manifest, stream, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await JsonSerializer.SerializeAsync(stream, manifest, JsonOptions, cancellationToken).ConfigureAwait(false);
        }
    }

    public static async Task<HashManifestDocument> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
        if (Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase))
        {
            return await ReadCsvAsync(stream, cancellationToken).ConfigureAwait(false);
        }

        var manifest = await JsonSerializer.DeserializeAsync<HashManifestDocument>(stream, JsonOptions, cancellationToken).ConfigureAwait(false);
        return manifest ?? throw new InvalidDataException("The JSON hash manifest is empty or invalid.");
    }

    private static async Task WriteCsvAsync(HashManifestDocument manifest, Stream stream, CancellationToken cancellationToken)
    {
        await using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), leaveOpen: true);
        await writer.WriteLineAsync("Path,Length,LastWriteTimeUtc,MD5,SHA1,SHA256,SHA512").ConfigureAwait(false);
        foreach (var entry in manifest.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fields = new[]
            {
                entry.Path,
                entry.Length.ToString(CultureInfo.InvariantCulture),
                entry.LastWriteTimeUtc.ToString("O", CultureInfo.InvariantCulture),
                entry.Md5 ?? string.Empty,
                entry.Sha1 ?? string.Empty,
                entry.Sha256 ?? string.Empty,
                entry.Sha512 ?? string.Empty
            };
            await writer.WriteLineAsync(string.Join(',', fields.Select(EscapeCsv))).ConfigureAwait(false);
        }

        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<HashManifestDocument> ReadCsvAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var header = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
        if (!string.Equals(header, "Path,Length,LastWriteTimeUtc,MD5,SHA1,SHA256,SHA512", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The CSV hash manifest header is not supported.");
        }

        var entries = new List<HashManifestEntry>();
        string? line;
        while ((line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false)) is not null)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var fields = ParseCsvLine(line);
            if (fields.Count != 7 ||
                !long.TryParse(fields[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var length) ||
                !DateTimeOffset.TryParse(fields[2], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var modified))
            {
                throw new InvalidDataException("The CSV hash manifest contains an invalid row.");
            }

            entries.Add(new HashManifestEntry(
                fields[0],
                length,
                modified,
                NullIfEmpty(fields[3]),
                NullIfEmpty(fields[4]),
                NullIfEmpty(fields[5]),
                NullIfEmpty(fields[6])));
        }

        return new HashManifestDocument(1, DateTimeOffset.MinValue, entries);
    }

    private static string? ValueOrNull(FileHashResult result, HashAlgorithmKind algorithm) =>
        result.Hashes.TryGetValue(algorithm, out var value) ? value : null;

    private static string EscapeCsv(string value) =>
        value.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : value;

    private static List<string> ParseCsvLine(string line)
    {
        var fields = new List<string>();
        var value = new StringBuilder();
        var quoted = false;
        for (var index = 0; index < line.Length; index++)
        {
            var character = line[index];
            if (character == '"')
            {
                if (quoted && index + 1 < line.Length && line[index + 1] == '"')
                {
                    value.Append('"');
                    index++;
                }
                else
                {
                    quoted = !quoted;
                }
            }
            else if (character == ',' && !quoted)
            {
                fields.Add(value.ToString());
                value.Clear();
            }
            else
            {
                value.Append(character);
            }
        }

        if (quoted)
        {
            throw new InvalidDataException("The CSV hash manifest contains an unterminated quoted field.");
        }

        fields.Add(value.ToString());
        return fields;
    }

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
