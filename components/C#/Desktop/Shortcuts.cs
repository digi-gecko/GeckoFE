using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;

namespace GeckoFE;

/// <summary>One desktop icon.</summary>
internal sealed class Shortcut
{
	public Shortcut(string name, string target, string arguments, string icon, string workingDirectory = null)
	{
		Name = name;
		Target = target;
		Arguments = arguments;
		Icon = icon;
		WorkingDirectory = workingDirectory ?? Path.GetDirectoryName(target);
	}

	public string Name { get; }

	public string Target { get; }

	public string Arguments { get; }

	/// <summary>An .ico file, or an executable whose own icon is shown.</summary>
	public string Icon { get; }

	public string WorkingDirectory { get; }

	public bool Available => File.Exists(Target);

	public void Launch()
	{
		Require.That(Available, "This program is not in the image: " + Target);
		Launcher.Start(Target, Arguments, WorkingDirectory);
	}

	public Icon LoadIcon()
	{
		try
		{
			if (string.Equals(Path.GetExtension(Icon), ".ico", StringComparison.OrdinalIgnoreCase) && File.Exists(Icon))
			{
				return new Icon(Icon, 48, 48);
			}
			if (File.Exists(Icon))
			{
				return System.Drawing.Icon.ExtractAssociatedIcon(Icon);
			}
		}
		catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is System.Runtime.InteropServices.ExternalException)
		{
			Log.Error("Desktop", "Icon could not be loaded: " + Icon, ex);
		}
		return SystemIcons.Application;
	}

	/// <summary>
	/// The GeckoFE icon for a program's windows on the taskbar, or null. FTK Imager gives its
	/// windows a generic icon, so known programs are shown with the icon of their desktop shortcut.
	/// Disk Imager windows keep its icon even when another program hosts them (BitLocker
	/// Unlock opens the imager in its own process to image a decrypted partition).
	/// </summary>
	public static string TaskbarIcon(string programPath, string title)
	{
		string imager = Path.Combine(Paths.AppIcons, "DiskImager.ico");
		if (title != null && title.StartsWith("Disk Imager", StringComparison.Ordinal) && File.Exists(imager))
		{
			return imager;
		}
		if (string.IsNullOrEmpty(programPath))
		{
			return null;
		}
		string icons = Paths.AppIcons;
		foreach ((string program, string icon) in new[]
		{
			(Paths.FtkImager, "FTKImager.ico"), (Paths.WinPEExplorer, "FileExplorer.ico"),
			(Paths.DiskTool, "DiskTool.ico"), (Paths.DiskImager, "DiskImager.ico"),
			(Paths.BitLockerUnlock, "BitLockerUnlock.ico"), (Paths.Help, "Help.ico")
		})
		{
			string path = Path.Combine(icons, icon);
			if (string.Equals(Path.GetFullPath(program), Path.GetFullPath(programPath), StringComparison.OrdinalIgnoreCase) && File.Exists(path))
			{
				return path;
			}
		}
		return null;
	}

	/// <summary>The GeckoFE desktop. FTK Imager starts through Disk Tool so it runs under protection monitoring.</summary>
	public static IReadOnlyList<Shortcut> All()
	{
		string icons = Paths.AppIcons;
		return new[]
		{
			new Shortcut("Disk Tool", Paths.DiskTool, "", Path.Combine(icons, "DiskTool.ico")),
			new Shortcut("BitQuery", Paths.Cmd, "/k \"" + Paths.BitQuery + "\"", Path.Combine(icons, "BitQuery.ico"), Paths.ToolsDirectory),
			new Shortcut("Disk Imager", Paths.DiskImager, "", Path.Combine(icons, "DiskImager.ico")),
			new Shortcut("BitLocker Unlock", Paths.BitLockerUnlock, "", Path.Combine(icons, "BitLockerUnlock.ico")),
			new Shortcut("File Explorer", Paths.WinPEExplorer, "", Path.Combine(icons, "FileExplorer.ico")),
			new Shortcut("FTK Imager", Paths.DiskTool, "--launch " + IpcProtocol.LaunchFtk, Path.Combine(icons, "FTKImager.ico")),
			new Shortcut("Command Prompt", Paths.Cmd, "/k cd /d X:\\", Paths.Cmd, Paths.ToolsDirectory),
			new Shortcut("Notepad", Paths.Notepad, "", Paths.Notepad),
			new Shortcut("Registry Editor", Paths.Regedit, "", Paths.Regedit),
			new Shortcut("Help", Paths.Help, "", Path.Combine(icons, "Help.ico"))
		};
	}

	/// <summary>The taskbar's Shut down button: Disk Tool asks for confirmation, then ends the session safely.</summary>
	public static Shortcut ShutDown => new Shortcut("Shut down", Paths.DiskTool, "--shutdown", Path.Combine(Paths.AppIcons, "Shutdown.ico"));
}
