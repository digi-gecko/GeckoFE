using Microsoft.Win32;

namespace GeckoFE;

public static class WindowsPE
{
	/// <summary>True in Windows PE (the MiniNT key exists); the tools refuse to manage disks anywhere else.</summary>
	public static bool IsRunning()
	{
		using RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\MiniNT");
		return key != null;
	}
}
