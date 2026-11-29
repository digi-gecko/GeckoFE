namespace WinPEExplorer.FileSystem;

/// <summary>A normalized absolute filesystem path.</summary>
public sealed record FileSystemLocation
{
    private FileSystemLocation(string fullPath)
    {
        FullPath = fullPath;
    }

    public string FullPath { get; }

    public string DisplayName => Path.GetFileName(Path.TrimEndingDirectorySeparator(FullPath)) is { Length: > 0 } name
        ? name
        : FullPath;

    public FileSystemLocation? Parent
    {
        get
        {
            var parent = Directory.GetParent(FullPath);
            return parent is null ? null : Create(parent.FullName);
        }
    }

    public static FileSystemLocation Create(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var expanded = Environment.ExpandEnvironmentVariables(path.Trim());
        var fullPath = Path.GetFullPath(expanded);
        if (!Path.IsPathFullyQualified(fullPath))
        {
            throw new ArgumentException("The location must resolve to an absolute path.", nameof(path));
        }

        return new FileSystemLocation(Path.TrimEndingDirectorySeparator(fullPath));
    }

    public FileSystemLocation CombineChild(string childName)
    {
        ValidateChildName(childName);
        return Create(Path.Combine(FullPath, childName));
    }

    public static void ValidateChildName(string childName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(childName);

        if (childName is "." or ".." ||
            childName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            childName.Contains(Path.DirectorySeparatorChar) ||
            childName.Contains(Path.AltDirectorySeparatorChar))
        {
            throw new ArgumentException("Enter one valid file or folder name, not a path.", nameof(childName));
        }
    }
}
