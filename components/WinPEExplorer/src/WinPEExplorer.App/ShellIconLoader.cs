using System.Runtime.InteropServices;
using WinPEExplorer.FileSystem;

namespace WinPEExplorer.App;

internal static class ShellIconLoader
{
    private const uint ShgfiIcon = 0x000000100;
    private const uint ShgfiUseFileAttributes = 0x000000010;

    public static Bitmap LoadFileType(string extension) =>
        LoadShellBitmap("new" + extension, useFileAttributes: true) ?? SystemIcons.Application.ToBitmap();

    /// <summary>The image key for a drive of this type, with "locked" for a locked BitLocker volume.</summary>
    public static string GetDriveKey(DriveType type, bool locked) =>
        "drive:" + type + (locked ? ":locked" : string.Empty);

    /// <summary>
    /// A Windows drive icon (fixed, removable, CD, RAM disk or network) from the shell's stock icons, which
    /// never touch the drive itself. A locked BitLocker volume gets a padlock in the corner, as in Windows.
    /// Returns null if the shell cannot supply the icon.
    /// </summary>
    public static Bitmap? LoadDriveIcon(DriveType type, bool locked)
    {
        const int size = 48;
        var id = type switch
        {
            DriveType.Removable => StockIconId.DriveRemovable,
            DriveType.CDRom => StockIconId.DriveCD,
            DriveType.Ram => StockIconId.DriveRam,
            DriveType.Network => StockIconId.DriveNet,
            DriveType.Fixed => StockIconId.DriveFixed,
            _ => StockIconId.DriveUnknown
        };
        var drive = LoadStockBitmap(id, size);
        if (drive is null || !locked)
        {
            return drive;
        }

        using var padlock = LoadStockBitmap(StockIconId.Lock, size / 2);
        if (padlock is not null)
        {
            using var graphics = Graphics.FromImage(drive);
            graphics.DrawImage(padlock, new Rectangle(size - size / 2, size - size / 2, size / 2, size / 2));
        }

        return drive;
    }

    /// <summary>The computer icon for "This PC", or null if the shell cannot supply it.</summary>
    public static Bitmap? LoadComputerIcon() => LoadStockBitmap(StockIconId.DesktopPC, 48);

    private static Bitmap? LoadStockBitmap(StockIconId id, int size)
    {
        try
        {
            using var icon = SystemIcons.GetStockIcon(id, size);
            var bitmap = new Bitmap(size, size);
            using var graphics = Graphics.FromImage(bitmap);
            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            graphics.DrawIcon(icon, new Rectangle(0, 0, size, size));
            return bitmap;
        }
        catch (Exception exception) when (exception is ExternalException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    public static string GetKey(FileSystemEntry entry)
    {
        if (entry.IsDirectory)
        {
            return "folder";
        }

        var extension = Path.GetExtension(entry.Name).ToUpperInvariant();
        return extension is ".EXE" or ".DLL" or ".LNK" or ".ICO" or ".CUR" or ".CPL" or ".SCR" or ".ICL"
            ? "path:" + entry.FullPath
            : "file:" + extension;
    }

    public static Task<Bitmap> LoadAsync(FileSystemEntry entry, CancellationToken cancellationToken) =>
        LoadPathAsync(entry.FullPath, entry.IsDirectory, cancellationToken);

    public static Task<Bitmap> LoadPathAsync(string path, bool isDirectory, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bitmap = LoadShellBitmap(path);
            if (bitmap is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return bitmap;
            }

            using var icon = isDirectory
                ? (Icon)SystemIcons.GetStockIcon(StockIconId.Folder).Clone()
                : Icon.ExtractAssociatedIcon(path) ?? (Icon)SystemIcons.Application.Clone();
            cancellationToken.ThrowIfCancellationRequested();
            return icon.ToBitmap();
        }, cancellationToken);

    public static Bitmap LoadPath(string path, bool isDirectory)
    {
        var shellBitmap = LoadShellBitmap(path);
        if (shellBitmap is not null)
        {
            return shellBitmap;
        }

        using var fallback = isDirectory
            ? (Icon)SystemIcons.GetStockIcon(StockIconId.Folder).Clone()
            : Icon.ExtractAssociatedIcon(path) ?? (Icon)SystemIcons.Application.Clone();
        return fallback.ToBitmap();
    }

    private static Bitmap? LoadShellBitmap(string path, bool useFileAttributes = false)
    {
        var info = new ShellFileInfo();
        var result = SHGetFileInfo(
            path,
            useFileAttributes ? (uint)FileAttributes.Normal : 0,
            ref info,
            (uint)Marshal.SizeOf<ShellFileInfo>(),
            ShgfiIcon | (useFileAttributes ? ShgfiUseFileAttributes : 0));
        if (result == IntPtr.Zero || info.IconHandle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            using var borrowed = Icon.FromHandle(info.IconHandle);
            using var clone = (Icon)borrowed.Clone();
            return clone.ToBitmap();
        }
        finally
        {
            _ = DestroyIcon(info.IconHandle);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInfo
    {
        public IntPtr IconHandle;
        public int IconIndex;
        public uint Attributes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string DisplayName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string TypeName;
    }

#pragma warning disable SYSLIB1054 // SHFILEINFO is a variable-size native structure.
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHGetFileInfoW")]
    private static extern IntPtr SHGetFileInfo(
        string path,
        uint fileAttributes,
        ref ShellFileInfo fileInfo,
        uint fileInfoSize,
        uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr iconHandle);
#pragma warning restore SYSLIB1054
}
