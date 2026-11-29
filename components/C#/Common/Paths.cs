using System;
using System.IO;

namespace GeckoFE;

/// <summary>Locations of GeckoFE components inside the booted image.</summary>
public static class Paths
{
	/// <summary>The GeckoFE application directory (X:\Tools\GeckoFE in the image).</summary>
	public static string ToolsDirectory => AppDomain.CurrentDomain.BaseDirectory;

	public static string WindowsDirectory => Environment.GetEnvironmentVariable("SystemRoot") ?? @"X:\Windows";

	public static string System32 => Path.Combine(WindowsDirectory, "System32");

	public static string DiskTool => Path.Combine(ToolsDirectory, "DiskTool.exe");

	public static string DiskImager => Path.Combine(ToolsDirectory, "DiskImager.exe");
	public static string BitLockerUnlock => Path.Combine(ToolsDirectory, "GeckoFE.BitLocker.exe");

	public static string Help => Path.Combine(ToolsDirectory, "GeckoFE.Help.exe");

	public static string Desktop => Path.Combine(ToolsDirectory, "GeckoFE.Desktop.exe");

	public static string DisplaySetup => Path.Combine(ToolsDirectory, "DisplaySetup.exe");

	/// <summary>The disk access service (Go); see <see cref="DiskService"/>.</summary>
	public static string Geckodisk => Path.Combine(ToolsDirectory, "geckodisk.exe");

	/// <summary>The BitLocker Unlock backend (Go).</summary>
	public static string Geckobitlocker => Path.Combine(ToolsDirectory, "geckobitlocker.exe");

	public static string BitQuery => Path.Combine(ToolsDirectory, "BitQuery.bat");

	public static string ManageBde => Path.Combine(System32, "manage-bde.exe");

	public static string AppIcons => Path.Combine(ToolsDirectory, "App Icons");

	/// <summary>Per-build boot-media tag staged in the image; the same GUID is written to the boot media root.</summary>
	public static string BootMediaImageTag => Path.Combine(ToolsDirectory, "BootMedia.id");

	public const string BootMediaTagFile = "GeckoFE-BootMedia.id";

	public const string FtkImager = @"X:\Tools\FTKImager\FTK Imager\FTK Imager.exe";

	/// <summary>WinPEExplorer is published beside the GeckoFE programs and shares their .NET runtime.</summary>
	public static string WinPEExplorer => Path.Combine(ToolsDirectory, "WinPEExplorer.exe");

	public static string Wpeutil => Path.Combine(System32, "wpeutil.exe");

	public static string Drvload => Path.Combine(System32, "drvload.exe");

	public static string Cmd => Path.Combine(System32, "cmd.exe");

	public static string Notepad => Path.Combine(System32, "notepad.exe");

	public static string Regedit => Path.Combine(WindowsDirectory, "regedit.exe");

	/// <summary>The display policy outcome written by DisplaySetup at startup.</summary>
	public static string DisplayState => Path.Combine(WindowsDirectory, "Temp", "GeckoFE-Display.json");

	/// <summary>Where acquisition reports go when the destination cannot be reached (lost at shutdown).</summary>
	public static string FallbackReports => Path.Combine(WindowsDirectory, "Temp", "GeckoFE Reports");
}
