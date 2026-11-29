namespace WinPEExplorer.Core;

/// <summary>How a file may be opened from the file list.</summary>
public enum OpenAction
{
    /// <summary>Open in Notepad; it cannot write to a read-only volume.</summary>
    Notepad,

    /// <summary>Open with the file's associated program.</summary>
    Associated,

    /// <summary>Run the program or script itself.</summary>
    Run,

    Blocked
}

/// <summary>
/// The drive-aware safety policy. Writes are allowed only where the volume is writable, so
/// evidence volumes (mounted read-only by Disk Tool) are never changed, while X:
/// and destination volumes work normally. Programs and scripts run only from the system drive.
/// This is an application control, not a hardware write blocker.
/// </summary>
public sealed class ForensicAccessPolicy(IVolumeAccess volumes, string systemDrive)
{
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".log", ".json", ".xml", ".ini", ".csv", ".md"
    };

    /// <summary>Files Windows would execute rather than open as data.</summary>
    private static readonly HashSet<string> ProgramExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".bat", ".cmd", ".lnk", ".pif", ".scr", ".cpl", ".msc", ".msi", ".msp",
        ".hta", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".ps1", ".psm1", ".reg", ".inf"
    };

    public ForensicAccessPolicy()
        : this(new WindowsVolumeAccess(), Environment.GetEnvironmentVariable("SystemDrive") ?? "X:")
    {
    }

    public IVolumeAccess Volumes => volumes;

    public bool CanWrite(string path) => !volumes.IsReadOnly(path);

    /// <summary>Throws <see cref="WriteOperationBlockedException"/> unless <paramref name="path"/> is on a writable volume.</summary>
    public void DemandWrite(OperationIntent intent, string path)
    {
        if (!CanWrite(path))
        {
            throw new WriteOperationBlockedException(intent, path);
        }
    }

    public bool IsOnSystemDrive(string path) =>
        Path.GetPathRoot(Path.GetFullPath(path))?.TrimEnd('\\').Equals(systemDrive.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) == true;

    public static bool IsProgram(string path) => ProgramExtensions.Contains(Path.GetExtension(path));

    public OpenAction Open(string path, out string reason)
    {
        reason = string.Empty;
        if (TextExtensions.Contains(Path.GetExtension(path)))
        {
            return OpenAction.Notepad;
        }

        if (IsProgram(path))
        {
            if (IsOnSystemDrive(path))
            {
                return OpenAction.Run;
            }

            reason = "Programs and scripts run only from the GeckoFE system drive (X:). Running them from another drive could change evidence or this system.";
            return OpenAction.Blocked;
        }

        if (CanWrite(path))
        {
            return OpenAction.Associated;
        }

        reason = "This file is on a read-only evidence volume. Opening it in another program is blocked because WinPEExplorer cannot control what that program writes. Copy it to a writable volume first.";
        return OpenAction.Blocked;
    }
}

public sealed class WriteOperationBlockedException(OperationIntent intent, string path)
    : InvalidOperationException($"{intent} is blocked: '{path}' is on a read-only evidence volume.")
{
    public OperationIntent Intent { get; } = intent;

    public string Path { get; } = path;
}
