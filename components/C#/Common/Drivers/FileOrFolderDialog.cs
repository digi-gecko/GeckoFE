using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace GeckoFE;

/// <summary>
/// The Windows Open dialog, used directly so that a name that is not a file (such as "Use this
/// folder") can be paired with the folder the dialog was actually showing. WinForms'
/// OpenFileDialog adds the filter's extension to such a name and, after the user moves through
/// the navigation pane, can report it under a different folder.
/// </summary>
internal static class FileOrFolderDialog
{
	/// <summary>Shows the dialog; returns null if cancelled, else the typed name and the folder shown.</summary>
	internal static (string Name, string Folder, string Result)? Show(IWin32Window owner, string title, string filterName, string filterSpec, string fileName, string initialFolder)
	{
		IFileDialog dialog = (IFileDialog)new FileOpenDialogCoClass();
		try
		{
			dialog.GetOptions(out uint options);
			options &= ~(FosFileMustExist | FosPathMustExist);
			dialog.SetOptions(options | FosNoValidate | FosForceFileSystem | FosNoChangeDir);
			dialog.SetTitle(title);
			dialog.SetFileTypes(2, new[] { new FilterSpec { Name = filterName, Spec = filterSpec }, new FilterSpec { Name = "All files (*.*)", Spec = "*.*" } });
			dialog.SetFileName(fileName);
			if (!string.IsNullOrEmpty(initialFolder) && Directory.Exists(initialFolder))
			{
				Guid shellItem = typeof(IShellItem).GUID;
				if (SHCreateItemFromParsingName(initialFolder, IntPtr.Zero, ref shellItem, out IShellItem start) == 0)
				{
					dialog.SetFolder(start);
				}
			}
			// The name and folder are read while the dialog is open (when Open is pressed): once it
			// closes, GetFolder returns the folder it started in and GetFileName the name first set.
			Events events = new Events();
			IntPtr sink = Marshal.GetComInterfaceForObject(events, typeof(IFileDialogEvents));
			dialog.Advise(sink, out uint cookie);
			int shownResult;
			try
			{
				shownResult = dialog.Show(owner?.Handle ?? IntPtr.Zero);
			}
			finally
			{
				dialog.Unadvise(cookie);
				Marshal.Release(sink);
			}
			if (shownResult != 0)
			{
				return null;
			}
			string name = events.NameAtOk;
			if (name == null)
			{
				dialog.GetFileName(out name);
			}
			string folder = events.FolderAtOk ?? events.LastFolder;
			string result = null;
			if (dialog.GetResult(out IShellItem chosen) == 0)
			{
				result = FileSystemPath(chosen);
			}
			return (name ?? "", folder, result);
		}
		finally
		{
			Marshal.ReleaseComObject(dialog);
		}
	}

	private static string FileSystemPath(IShellItem item)
	{
		if (item == null || item.GetDisplayName(SigdnFileSysPath, out IntPtr text) != 0)
		{
			return null;
		}
		try
		{
			return Marshal.PtrToStringUni(text);
		}
		finally
		{
			Marshal.FreeCoTaskMem(text);
		}
	}

	/// <summary>Records the folder the dialog shows: on every folder change and when Open is pressed.</summary>
	private sealed class Events : IFileDialogEvents
	{
		internal string FolderAtOk;
		internal string NameAtOk;
		internal string LastFolder;

		private static string Current(IFileDialog dialog) => dialog.GetFolder(out IShellItem item) == 0 ? FileSystemPath(item) : null;

		public int OnFileOk(IFileDialog dialog)
		{
			FolderAtOk = Current(dialog);
			dialog.GetFileName(out NameAtOk);
			return 0;
		}

		public int OnFolderChanging(IFileDialog dialog, IShellItem folder) => 0;

		public int OnFolderChange(IFileDialog dialog)
		{
			LastFolder = Current(dialog) ?? LastFolder;
			return 0;
		}

		public int OnSelectionChange(IFileDialog dialog) => 0;

		public int OnShareViolation(IFileDialog dialog, IShellItem item, out int response)
		{
			response = 0;
			return 0;
		}

		public int OnTypeChange(IFileDialog dialog) => 0;

		public int OnOverwrite(IFileDialog dialog, IShellItem item, out int response)
		{
			response = 0;
			return 0;
		}
	}

	[ComImport, Guid("973510db-7d7f-452b-8975-74a85828d354"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IFileDialogEvents
	{
		[PreserveSig] int OnFileOk(IFileDialog dialog);
		[PreserveSig] int OnFolderChanging(IFileDialog dialog, IShellItem folder);
		[PreserveSig] int OnFolderChange(IFileDialog dialog);
		[PreserveSig] int OnSelectionChange(IFileDialog dialog);
		[PreserveSig] int OnShareViolation(IFileDialog dialog, IShellItem item, out int response);
		[PreserveSig] int OnTypeChange(IFileDialog dialog);
		[PreserveSig] int OnOverwrite(IFileDialog dialog, IShellItem item, out int response);
	}

	private const uint FosNoChangeDir = 0x8, FosForceFileSystem = 0x40, FosNoValidate = 0x100, FosPathMustExist = 0x800, FosFileMustExist = 0x1000;
	private const uint SigdnFileSysPath = 0x80058000;

	[DllImport("shell32.dll", CharSet = CharSet.Unicode)]
	private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid riid, out IShellItem item);

	[ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
	private class FileOpenDialogCoClass
	{
	}

	[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
	private struct FilterSpec
	{
		public string Name;
		public string Spec;
	}

	[ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IFileDialog
	{
		[PreserveSig] int Show(IntPtr parent);
		void SetFileTypes(uint count, [MarshalAs(UnmanagedType.LPArray)] FilterSpec[] types);
		void SetFileTypeIndex(uint index);
		void GetFileTypeIndex(out uint index);
		void Advise(IntPtr events, out uint cookie);
		void Unadvise(uint cookie);
		void SetOptions(uint options);
		void GetOptions(out uint options);
		void SetDefaultFolder(IShellItem item);
		void SetFolder(IShellItem item);
		[PreserveSig] int GetFolder(out IShellItem item);
		[PreserveSig] int GetCurrentSelection(out IShellItem item);
		void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
		void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
		void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
		void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
		void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
		[PreserveSig] int GetResult(out IShellItem item);
		void AddPlace(IShellItem item, int place);
		void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string extension);
		void Close(int result);
		void SetClientGuid(ref Guid guid);
		void ClearClientData();
		void SetFilter(IntPtr filter);
	}

	[ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IShellItem
	{
		void BindToHandler(IntPtr bindContext, ref Guid handler, ref Guid riid, out IntPtr result);
		void GetParent(out IShellItem parent);
		[PreserveSig] int GetDisplayName(uint form, out IntPtr name);
		void GetAttributes(uint mask, out uint attributes);
		void Compare(IShellItem other, uint hint, out int order);
	}
}
