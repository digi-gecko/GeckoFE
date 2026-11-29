using System.Collections;
using WinPEExplorer.FileSystem;

namespace WinPEExplorer.App;

internal sealed class FileListComparer(int column, SortOrder order) : IComparer
{
    public int Compare(object? left, object? right)
    {
        if (left is not ListViewItem leftItem || right is not ListViewItem rightItem ||
            leftItem.Tag is not FileSystemEntry leftEntry || rightItem.Tag is not FileSystemEntry rightEntry)
        {
            return 0;
        }

        var directoryOrder = rightEntry.IsDirectory.CompareTo(leftEntry.IsDirectory);
        if (directoryOrder != 0)
        {
            return directoryOrder;
        }

        var comparison = column switch
        {
            1 => Nullable.Compare(leftEntry.LastWriteTime, rightEntry.LastWriteTime),
            2 => StringComparer.OrdinalIgnoreCase.Compare(GetTypeText(leftEntry), GetTypeText(rightEntry)),
            3 => Nullable.Compare(leftEntry.Size, rightEntry.Size),
            _ => StringComparer.OrdinalIgnoreCase.Compare(leftEntry.Name, rightEntry.Name)
        };

        if (comparison == 0)
        {
            comparison = StringComparer.OrdinalIgnoreCase.Compare(leftEntry.Name, rightEntry.Name);
        }

        return order == SortOrder.Descending ? -comparison : comparison;
    }

    private static string GetTypeText(FileSystemEntry entry) => entry.IsDirectory
        ? "Folder"
        : string.IsNullOrEmpty(Path.GetExtension(entry.Name)) ? "File" : $"{Path.GetExtension(entry.Name).TrimStart('.').ToUpperInvariant()} file";
}
