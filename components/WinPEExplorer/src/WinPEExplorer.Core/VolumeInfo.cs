using System.ComponentModel;
using System.Runtime.InteropServices;

namespace WinPEExplorer.Core;

/// <summary>Which volume a path lives on, and whether that volume accepts writes.</summary>
public interface IVolumeAccess
{
    /// <summary>True when the volume holding <paramref name="path"/> is mounted read-only.</summary>
    bool IsReadOnly(string path);

    /// <summary>A stable identifier of the volume holding <paramref name="path"/>.</summary>
    string VolumeId(string path);
}

/// <summary>
/// Windows volume queries. Disk Tool mounts evidence disks read-only, so their
/// volumes report FILE_READ_ONLY_VOLUME; destination disks and the X: RAM disk do not.
/// </summary>
public sealed partial class WindowsVolumeAccess : IVolumeAccess
{
    private const uint FileReadOnlyVolume = 0x00080000;

    public bool IsReadOnly(string path)
    {
        var root = VolumeRoot(path);
        if (!GetVolumeInformation(root, IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero, out var flags, IntPtr.Zero, 0))
        {
            // A volume whose state cannot be read is treated as protected.
            return true;
        }

        return (flags & FileReadOnlyVolume) != 0;
    }

    public string VolumeId(string path)
    {
        var root = VolumeRoot(path);
        var name = new char[64];
        return GetVolumeNameForVolumeMountPoint(root, name, name.Length) ? new string(name).TrimEnd('\0') : root;
    }

    /// <summary>The mount point (for example "D:\" or a folder mount) that contains <paramref name="path"/>.</summary>
    public static string VolumeRoot(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var root = new char[fullPath.Length + 2];
        if (!GetVolumePathName(fullPath, root, root.Length))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Cannot find the volume of '{path}'.");
        }

        return new string(root).TrimEnd('\0');
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumePathNameW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumePathName(string fileName, [Out] char[] volumePath, int length);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumeNameForVolumeMountPoint(string mountPoint, [Out] char[] volumeName, int length);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeInformationW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumeInformation(
        string rootPath,
        IntPtr volumeName,
        int volumeNameLength,
        IntPtr serialNumber,
        IntPtr maximumComponentLength,
        out uint fileSystemFlags,
        IntPtr fileSystemName,
        int fileSystemNameLength);
}
