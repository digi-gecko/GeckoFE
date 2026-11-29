using System;
using System.Runtime.InteropServices;
using System.Text;

namespace GeckoFE;

/// <summary>user32 window-management declarations used by the desktop shell.</summary>
internal static class ShellNative
{
	internal const int WmWindowPosChanging = 0x0046;
	internal const int WmDisplayChange = 0x007E;
	internal const int WmHotKey = 0x0312;
	internal const int WmGetIcon = 0x007F;
	internal const int WmInputLangChangeRequest = 0x0050;

	internal const int WsExToolWindow = 0x00000080;
	internal const int WsExAppWindow = 0x00040000;
	internal const int WsExNoActivate = 0x08000000;
	internal const int GwlExStyle = -20;
	internal const int GwOwner = 4;
	internal const int GclpHIcon = -14;
	internal const int GclpHIconSm = -34;
	internal const int IconSmall = 0;
	internal const int IconBig = 1;
	internal const int IconSmall2 = 2;

	internal const int SwMinimize = 6;
	internal const int SwRestore = 9;

	internal const uint SwpNoSize = 0x0001;
	internal const uint SwpNoMove = 0x0002;
	internal const uint SwpNoZOrder = 0x0004;
	internal const uint SwpNoActivate = 0x0010;
	internal static readonly IntPtr HwndBottom = new IntPtr(1);

	internal const int SpiSetWorkArea = 0x002F;
	internal const int SpiSetMinimizedMetrics = 0x002C;
	internal const int SpifSendChange = 0x0002;
	internal const int ArwHide = 0x0008;

	internal const int ModWin = 0x0008;
	internal const int ModNoRepeat = 0x4000;

	[StructLayout(LayoutKind.Sequential)]
	internal struct Rect
	{
		public int Left;
		public int Top;
		public int Right;
		public int Bottom;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct WindowPos
	{
		public IntPtr Window;
		public IntPtr InsertAfter;
		public int X;
		public int Y;
		public int Width;
		public int Height;
		public uint Flags;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct MinimizedMetrics
	{
		public int Size;
		public int Width;
		public int HorizontalGap;
		public int VerticalGap;
		public int Arrange;
	}

	internal delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

	[DllImport("user32.dll")]
	internal static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

	[DllImport("user32.dll")]
	internal static extern bool IsWindowVisible(IntPtr window);

	[DllImport("user32.dll")]
	internal static extern bool IsIconic(IntPtr window);

	[DllImport("user32.dll")]
	internal static extern bool IsWindow(IntPtr window);

	[DllImport("user32.dll")]
	internal static extern IntPtr GetWindow(IntPtr window, int command);

	[DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
	internal static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

	[DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")]
	internal static extern IntPtr GetClassLongPtr(IntPtr window, int index);

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	internal static extern int GetWindowText(IntPtr window, StringBuilder text, int count);

	[DllImport("user32.dll")]
	internal static extern int GetWindowTextLength(IntPtr window);

	[DllImport("user32.dll")]
	internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

	[DllImport("user32.dll")]
	internal static extern IntPtr GetForegroundWindow();

	[DllImport("user32.dll")]
	internal static extern bool SetForegroundWindow(IntPtr window);

	[DllImport("user32.dll")]
	internal static extern bool AllowSetForegroundWindow(int processId);

	[DllImport("user32.dll")]
	internal static extern bool ShowWindow(IntPtr window, int command);

	[DllImport("user32.dll")]
	internal static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

	[DllImport("user32.dll")]
	internal static extern IntPtr SendMessageTimeout(IntPtr window, int message, IntPtr wParam, IntPtr lParam, int flags, int timeout, out IntPtr result);

	[DllImport("user32.dll")]
	internal static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

	[DllImport("user32.dll")]
	internal static extern bool SystemParametersInfo(int action, int parameter, ref Rect value, int flags);

	[DllImport("user32.dll")]
	internal static extern bool SystemParametersInfo(int action, int parameter, ref MinimizedMetrics value, int flags);

	[DllImport("user32.dll")]
	internal static extern bool RegisterHotKey(IntPtr window, int id, int modifiers, int key);

	[DllImport("user32.dll")]
	internal static extern bool UnregisterHotKey(IntPtr window, int id);

	[DllImport("user32.dll")]
	internal static extern IntPtr GetKeyboardLayout(uint threadId);

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	internal static extern IntPtr LoadKeyboardLayout(string layoutId, uint flags);
}
