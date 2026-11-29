namespace WinPEExplorer.FileSystem;

public sealed record FileSystemEntry(
    string Name,
    string FullPath,
    bool IsDirectory,
    long? Size,
    DateTimeOffset? LastWriteTime,
    FileAttributes Attributes,
    string? MetadataError)
{
    public static FileSystemEntry Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        try
        {
            var attributes = File.GetAttributes(path);
            var isDirectory = attributes.HasFlag(FileAttributes.Directory);
            var info = isDirectory ? (FileSystemInfo)new DirectoryInfo(path) : new FileInfo(path);
            var size = info is FileInfo file ? (long?)file.Length : null;

            return new FileSystemEntry(
                info.Name,
                info.FullName,
                isDirectory,
                size,
                info.LastWriteTimeUtc,
                attributes,
                null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new FileSystemEntry(
                Path.GetFileName(path),
                Path.GetFullPath(path),
                false,
                null,
                null,
                0,
                exception.Message);
        }
    }
}
