using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WinPEExplorer.Core;

/// <summary>
/// Recognises a BitLocker volume from its first sector, so a locked volume (which Windows lists
/// as not ready) can be shown as encrypted. Reading the sector does not unlock or change anything.
/// </summary>
public static partial class BitLockerVolume
{
    /// <summary>The OEM name in a BitLocker volume's boot sector.</summary>
    private static readonly byte[] Signature = Encoding.ASCII.GetBytes("-FVE-FS-");

    /// <summary>The BitLocker metadata identifier, present in BitLocker To Go boot sectors.</summary>
    private static readonly byte[] Identifier = new Guid("4967d63b-2e29-4ad8-8399-f6a339e3d001").ToByteArray();

    /// <summary>Large enough for 512- and 4096-byte sectors; raw reads must be whole sectors.</summary>
    private const int ReadSize = 4096;

    private const uint IoctlVolumeGetVolumeDiskExtents = 0x00560000;

    public static bool IsBitLockerSector(ReadOnlySpan<byte> sector) =>
        sector.Length >= 512 && (sector.Slice(3, Signature.Length).SequenceEqual(Signature) || sector[..512].IndexOf(Identifier) >= 0);

    /// <summary>True when the volume at <paramref name="root"/> (for example "D:\") is BitLocker encrypted; false if unknown.</summary>
    public static bool Detect(string root)
    {
        var volume = $@"\\.\{root.TrimEnd('\\')}";
        // A locked volume usually refuses reads; its first sector is then read from the disk,
        // at the offset Windows reports for the volume.
        return ReadsAsBitLocker(volume, 0) || (FirstExtent(volume) is { } extent && ReadsAsBitLocker($@"\\.\PhysicalDrive{extent.Disk}", extent.Offset));
    }

    private static bool ReadsAsBitLocker(string path, long offset)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var sector = new byte[ReadSize];
            var read = RandomAccess.Read(handle, sector, offset);
            return IsBitLockerSector(sector.AsSpan(0, read));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>The disk and byte offset where a single-extent volume starts, or null.</summary>
    private static (int Disk, long Offset)? FirstExtent(string volume)
    {
        using var handle = CreateFile(volume, 0, FileShare.ReadWrite, IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            return null;
        }

        var output = new byte[8 + 24];
        if (!DeviceIoControl(handle, IoctlVolumeGetVolumeDiskExtents, IntPtr.Zero, 0, output, output.Length, out _, IntPtr.Zero) ||
            BitConverter.ToInt32(output, 0) != 1)
        {
            return null;
        }

        // VOLUME_DISK_EXTENTS: count, padding, then DISK_EXTENT { DiskNumber, padding, StartingOffset, ExtentLength }.
        return (BitConverter.ToInt32(output, 8), BitConverter.ToInt64(output, 16));
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string path, uint access, FileShare share, IntPtr security, FileMode mode, uint flags, IntPtr template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(SafeFileHandle handle, uint code, IntPtr input, int inputSize, [Out] byte[] output, int outputSize, out int returned, IntPtr overlapped);
}
