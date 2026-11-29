using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace WinPEExplorer.FileSystem;

public sealed class DirectoryBrowser
{
    private readonly EnumerationOptions _enumerationOptions = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false
    };

    public async IAsyncEnumerable<FileSystemEntry> EnumerateAsync(
        FileSystemLocation location,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(location);

        var channel = Channel.CreateBounded<FileSystemEntry>(new BoundedChannelOptions(128)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = true
        });

        _ = Task.Run(async () =>
        {
            try
            {
                foreach (var path in Directory.EnumerateFileSystemEntries(location.FullPath, "*", _enumerationOptions))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await channel.Writer.WriteAsync(FileSystemEntry.Read(path), cancellationToken).ConfigureAwait(false);
                }

                channel.Writer.TryComplete();
            }
            catch (Exception exception)
            {
                channel.Writer.TryComplete(exception);
            }
        }, CancellationToken.None);

        await foreach (var entry in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return entry;
        }
    }

    public static IReadOnlyList<DriveInfo> GetDrives() =>
        DriveInfo.GetDrives()
            .OrderBy(static drive => drive.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
}
