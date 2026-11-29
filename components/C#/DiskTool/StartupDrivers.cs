using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Text.RegularExpressions;

namespace GeckoFE;

/// <summary>
/// Loads the image's own storage drivers onto controllers Windows PE left without a driver at start-up.
/// The driver can be in the image and list the controller, yet not be installed on it at boot: the
/// Intel VMD controller 8086:9A0B on the ASUS TUF F17 FX706HM and on the HP 15s had no driver (problem
/// code 1), so the internal disk was missing until the same driver was loaded with Load driver. This
/// does that load before the first disk refresh. Disks it reveals arrive offline (SanPolicy 3) and are
/// protected by that refresh, as after Load driver. Only drivers already in the image are used.
/// </summary>
internal static class StartupDrivers
{
	/// <summary>Setup classes of storage controller drivers: SCSI and RAID adapters (NVMe, Intel VMD/RST), and IDE/ATA/AHCI.</summary>
	private static readonly string[] StorageClasses = { "SCSIAdapter", "HDC" };

	/// <summary>Problem codes of a device that has no driver installed: 1 (not configured) and 28 (no driver).</summary>
	private static readonly string[] NoDriver = { "1", "28" };

	/// <summary>One device without a driver: its name and every hardware and compatible ID.</summary>
	internal sealed record Device(string Name, string DeviceId, IReadOnlyList<string> Ids);

	/// <summary>One storage driver in the image and the PCI IDs its INF lists.</summary>
	internal sealed record Package(string Inf, IReadOnlyList<string> Ids);

	/// <summary>
	/// Loads, for each PCI device without a driver, the image's storage driver that lists it, and returns
	/// the load results (empty when every controller has its driver, as on most computers).
	/// </summary>
	public static List<DriverLoadResult> LoadForControllersWithoutDriver()
	{
		List<DriverLoadResult> results = new List<DriverLoadResult>();
		if (!WindowsPE.IsRunning())
		{
			return results;
		}
		List<Device> devices;
		try
		{
			devices = DevicesWithoutDriver();
		}
		catch (Exception ex) when (ex is ManagementException || ex is UnauthorizedAccessException || ex is System.Runtime.InteropServices.COMException)
		{
			Log.Info("Driver", "Start-up check for controllers without a driver could not read the devices: " + ex.Message);
			return results;
		}
		if (devices.Count == 0)
		{
			return results;
		}
		foreach ((Device device, string inf) in Match(devices, ImagePackages()))
		{
			Log.Info("Driver", "At start-up " + device.Name + " (" + device.DeviceId + ") had no driver; loading the image's " + inf + ".");
			results.Add(DriverLoader.Load(inf));
			if (DriverLoader.Incomplete)
			{
				break;
			}
		}
		return results;
	}

	/// <summary>Each device paired with the first package that lists one of its IDs; each package once.</summary>
	internal static List<(Device Device, string Inf)> Match(IEnumerable<Device> devices, IEnumerable<Package> packages)
	{
		List<Package> list = packages.ToList();
		List<(Device, string)> matches = new List<(Device, string)>();
		foreach (Device device in devices)
		{
			Package package = list.FirstOrDefault(p => p.Ids.Any(id => device.Ids.Contains(id, StringComparer.OrdinalIgnoreCase)));
			if (package != null && !matches.Any(m => m.Item2 == package.Inf))
			{
				matches.Add((device, package.Inf));
			}
		}
		return matches;
	}

	/// <summary>The PCI hardware IDs on the model lines of an INF (desc = install-section, ID[, ID...]).</summary>
	internal static List<string> PciIds(string infText)
	{
		List<string> ids = new List<string>();
		foreach (string raw in infText.Split('\n'))
		{
			string line = raw.Split(';')[0];
			int equals = line.IndexOf('=');
			if (equals < 0)
			{
				continue;
			}
			foreach (string token in line.Substring(equals + 1).Split(',').Skip(1).Select(t => t.Trim()))
			{
				if (Regex.IsMatch(token, @"^PCI\\VEN_[0-9A-F]{4}&DEV_[0-9A-F]{4}[A-Z0-9_&]*$", RegexOptions.IgnoreCase) &&
					!ids.Contains(token, StringComparer.OrdinalIgnoreCase))
				{
					ids.Add(token);
				}
			}
		}
		return ids;
	}

	/// <summary>PCI devices whose problem code means no driver is installed.</summary>
	private static List<Device> DevicesWithoutDriver()
	{
		using ManagementObjectSearcher searcher = new ManagementObjectSearcher(@"root\cimv2",
			"SELECT Name, DeviceID, HardwareID, CompatibleID, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0");
		using ManagementObjectCollection found = searcher.Get();
		List<Device> devices = new List<Device>();
		foreach (ManagementBaseObject item in found)
		{
			string id = item["DeviceID"]?.ToString() ?? "";
			if (!id.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase) || !NoDriver.Contains(item["ConfigManagerErrorCode"]?.ToString()))
			{
				continue;
			}
			IEnumerable<string> ids = ((item["HardwareID"] as string[]) ?? Array.Empty<string>()).Concat((item["CompatibleID"] as string[]) ?? Array.Empty<string>());
			devices.Add(new Device(item["Name"]?.ToString() ?? "(no name)", id, ids.ToList()));
		}
		return devices;
	}

	/// <summary>The image's third-party storage drivers, from the driver store the build added them to.</summary>
	private static List<Package> ImagePackages()
	{
		List<Package> packages = new List<Package>();
		string repository = Path.Combine(Environment.SystemDirectory, "DriverStore", "FileRepository");
		if (!Directory.Exists(repository))
		{
			return packages;
		}
		foreach (string inf in Directory.EnumerateFiles(repository, "*.inf", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
		{
			try
			{
				InfInfo info = InfSearch.Read(inf, inf);
				if (StorageClasses.Contains(info.Class, StringComparer.OrdinalIgnoreCase) && !info.Provider.Contains("Microsoft", StringComparison.OrdinalIgnoreCase))
				{
					List<string> ids = PciIds(File.ReadAllText(inf));
					if (ids.Count > 0)
					{
						packages.Add(new Package(inf, ids));
					}
				}
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
			{
				Log.Info("Driver", "Start-up check skipped " + inf + ": " + ex.Message);
			}
		}
		return packages;
	}
}
