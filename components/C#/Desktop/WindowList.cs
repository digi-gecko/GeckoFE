using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Text;
using static GeckoFE.ShellNative;

namespace GeckoFE;

/// <summary>A top-level application window shown on the taskbar.</summary>
internal sealed class TaskWindow
{
	public TaskWindow(IntPtr handle, string title)
	{
		Handle = handle;
		Title = title;
	}

	public IntPtr Handle { get; }

	public string Title { get; }

	/// <summary>
	/// The window's icon, large first (the taskbar draws at 24 px or more, and a 16 px icon scaled
	/// up is blurred), or null; the caller must not destroy it. Some programs (FTK Imager among
	/// them) set only a large icon, or only a class icon.
	/// </summary>
	public Icon LargestIcon()
	{
		foreach (int kind in new[] { IconBig, IconSmall2, IconSmall })
		{
			SendMessageTimeout(Handle, WmGetIcon, new IntPtr(kind), IntPtr.Zero, 0x2 /* SMTO_ABORTIFHUNG */, 100, out IntPtr icon);
			if (icon != IntPtr.Zero)
			{
				return Icon.FromHandle(icon);
			}
		}
		foreach (int index in new[] { GclpHIcon, GclpHIconSm })
		{
			IntPtr icon = GetClassLongPtr(Handle, index);
			if (icon != IntPtr.Zero)
			{
				return Icon.FromHandle(icon);
			}
		}
		return null;
	}

	/// <summary>The path of the program that owns the window, or null.</summary>
	public string ProgramPath()
	{
		try
		{
			GetWindowThreadProcessId(Handle, out uint id);
			using Process process = Process.GetProcessById((int)id);
			return process.MainModule?.FileName;
		}
		catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
		{
			return null;
		}
	}
}

/// <summary>
/// Lists the windows a taskbar shows. Windows PE has no Explorer to send shell-hook notifications
/// reliably, so the list is rebuilt by enumeration on a short timer.
/// </summary>
internal static class WindowList
{
	private static readonly uint OwnProcess = (uint)Process.GetCurrentProcess().Id;

	public static List<TaskWindow> Current()
	{
		List<TaskWindow> windows = new List<TaskWindow>();
		EnumWindows((window, parameter) =>
		{
			if (Shows(window))
			{
				StringBuilder title = new StringBuilder(GetWindowTextLength(window) + 1);
				GetWindowText(window, title, title.Capacity);
				windows.Add(new TaskWindow(window, title.ToString()));
			}
			return true;
		}, IntPtr.Zero);
		return windows;
	}

	/// <summary>Visible, titled, unowned (or explicitly app) windows of other processes.</summary>
	private static bool Shows(IntPtr window)
	{
		if (!IsWindowVisible(window) || GetWindowTextLength(window) == 0)
		{
			return false;
		}
		GetWindowThreadProcessId(window, out uint process);
		if (process == OwnProcess)
		{
			return false;
		}
		long style = GetWindowLongPtr(window, GwlExStyle).ToInt64();
		if ((style & WsExAppWindow) != 0)
		{
			return true;
		}
		return (style & WsExToolWindow) == 0 && (style & WsExNoActivate) == 0 && GetWindow(window, GwOwner) == IntPtr.Zero;
	}

	/// <summary>Click behaviour of a taskbar button: restore, activate, or minimise the active window.</summary>
	public static void Toggle(IntPtr window)
	{
		if (IsIconic(window))
		{
			ShowWindow(window, SwRestore);
			SetForegroundWindow(window);
		}
		else if (GetForegroundWindow() == window)
		{
			ShowWindow(window, SwMinimize);
		}
		else
		{
			SetForegroundWindow(window);
		}
	}
}
