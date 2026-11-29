namespace WinPEExplorer.FileSystem;

public static class NewItemNaming
{
    public static string GetAvailableName(FileSystemLocation location, bool isDirectory)
    {
        ArgumentNullException.ThrowIfNull(location);
        var stem = isDirectory ? "New folder" : "New Text Document";
        var extension = isDirectory ? string.Empty : ".txt";
        for (var suffix = 1; suffix <= 10000; suffix++)
        {
            var name = suffix == 1 ? stem + extension : $"{stem} ({suffix}){extension}";
            var path = location.CombineChild(name).FullPath;
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                return name;
            }
        }

        throw new IOException("A new item name could not be chosen. Enter a different name.");
    }

    public static string EnsureTextExtension(string name)
    {
        FileSystemLocation.ValidateChildName(name);
        return name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ? name : name + ".txt";
    }
}
