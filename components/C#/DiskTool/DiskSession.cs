using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace GeckoFE;

/// <summary>
/// Disk Tool's authoritative record of disk access. Every disk is kept offline and
/// read-only unless the examiner mounts it; the boot disk is never changed. All members
/// are safe to call from the UI thread and the pipe server concurrently.
/// </summary>
public sealed class DiskSession
{
	private readonly object gate = new object();

	private readonly HashSet<string> writable = new HashSet<string>(StringComparer.Ordinal);

	private readonly HashSet<string> mountedReadOnly = new HashSet<string>(StringComparer.Ordinal);

	private readonly IStorage storage;

	private List<Disk> disks = new List<Disk>();

	/// <summary>The boot disk's identity, read at the first refresh; a disk later at its number must match it.</summary>
	private string bootIdentity;

	private bool bootRemoved;

	/// <summary>An inventory held a disk that could not be identified, so the boot media must be proved again.</summary>
	private bool bootUncertain;

	public DiskSession(IStorage storage)
	{
		this.storage = storage ?? throw new ArgumentNullException(nameof(storage));
		BootNumber = storage.BootDisk();
	}

	/// <summary>
	/// Used once the boot media has gone and a new disk has taken its number. It is a number no disk
	/// has, rather than a negative one, as every component requires a valid boot number.
	/// </summary>
	public const int NoBootDisk = 1000000;

	public int BootNumber { get; private set; }

	public List<Disk> Disks
	{
		get
		{
			lock (gate)
			{
				return disks.ToList();
			}
		}
	}

	/// <summary>Re-reads the inventory and, when <paramref name="protectNew"/>, returns every unmounted disk to offline/read-only.</summary>
	public void Refresh(bool protectNew)
	{
		lock (gate)
		{
			List<Disk> current = storage.List();
			Require.That(current != null, "Disk inventory cannot be verified.");
			if (bootIdentity == null)
			{
				Disk boot = current.Find(d => d.Number == BootNumber);
				Require.That(boot != null, "Boot disk or disk inventory cannot be verified.");
				// The boot media cannot be identified (such as a second stick with its serial): say why at once,
				// as a Refresh would, rather than only that the boot disk cannot be verified.
				if (!boot.Known)
				{
					throw new InvalidOperationException(Unidentified(current.Where(d => !d.Known).ToList()));
				}
				bootIdentity = boot.Identity;
			}
			else
			{
				TrackBootMedia(current);
			}
			HashSet<string> present = new HashSet<string>(current.Where(d => d.Known).Select(d => d.Identity), StringComparer.Ordinal);
			writable.RemoveWhere(identity => !present.Contains(identity));
			mountedReadOnly.RemoveWhere(identity => !present.Contains(identity));
			foreach (Disk disk in current)
			{
				if (!disk.Known || disk.NoMedia || disk.Number == BootNumber)
				{
					continue;
				}
				if (writable.Contains(disk.Identity) && disk.ReadOnly == false && disk.Offline == false)
				{
					continue;
				}
				writable.Remove(disk.Identity);
				if (mountedReadOnly.Contains(disk.Identity) && disk.ReadOnly == true && disk.Offline == false)
				{
					continue;
				}
				mountedReadOnly.Remove(disk.Identity);
				if (protectNew && (disk.ReadOnly != true || disk.Offline != true))
				{
					Disk protectedDisk = storage.Change(disk, offline: true, readOnly: true);
					Require.SameDisk(disk, protectedDisk);
					disk.ReadOnly = protectedDisk.ReadOnly;
					disk.Offline = protectedDisk.Offline;
				}
			}
			disks = current;
			List<Disk> unknown = current.Where(d => !d.Known).ToList();
			if (unknown.Count > 0)
			{
				throw new InvalidOperationException(Unidentified(unknown));
			}
		}
	}

	/// <summary>Logs each disk that cannot be identified and says why, for the examiner.</summary>
	private static string Unidentified(List<Disk> unknown)
	{
		foreach (Disk disk in unknown)
		{
			Log.Info("DiskSession", "Disk " + disk.Number + " (" + disk.Model + ", " + disk.Bus + ") cannot be managed: " + (disk.Error == "" ? "incomplete inspection" : disk.Error));
		}
		// A headline, then the disks as a list and each reason once below them (two identical sticks share one).
		return "Tools remain locked until every disk can be identified." + string.Concat(unknown
			.GroupBy(d => d.Error == "" ? "Its state could not be read." : d.Error)
			.Select(reason => "\n\n" + string.Join("\n", reason.Select(d => "•  Disk " + d.Number + (d.Model == "" ? "" : " (" + d.Model + ")"))) +
				"\n\n" + Explain(reason.Key, reason.Count())));
	}

	/// <summary>The reason for a group of disks; the duplicate-identity one is reworded for the disks listed together.</summary>
	private static string Explain(string reason, int disks)
	{
		const string duplicate = "Another connected disk reports the same hardware identity";
		if (disks > 1 && reason.StartsWith(duplicate, StringComparison.Ordinal))
		{
			return "These disks report the same hardware identity (often two identical USB sticks), so GeckoFE cannot tell them apart.\n\nDisconnect one of them and press Refresh.";
		}
		return reason;
	}

	/// <summary>
	/// WinPE runs from RAM, so the boot media may be removed, and on a one-port computer another disk
	/// then takes its place and often its number. That disk is an ordinary disk, protected like any other;
	/// only the boot media itself is ever exempt.
	/// </summary>
	private void TrackBootMedia(List<Disk> current)
	{
		if (current.Exists(d => !d.Known))
		{
			// A disk that cannot be identified (such as a second stick with the boot media's serial) may be
			// the boot media or a copy of it. Nothing is decided: Refresh keeps the tools locked, and the next
			// complete inventory must prove which disk is the boot media.
			// No disk keeps the boot media's exemption unless it is still identified as the boot media.
			bootUncertain = true;
			if (!current.Exists(d => d.Known && d.Number == BootNumber && d.Identity == bootIdentity))
			{
				BootNumber = NoBootDisk;
			}
			return;
		}
		Disk boot = current.Find(d => d.Identity == bootIdentity);
		if (boot != null && (bootRemoved || bootUncertain) && !ProvesBootMedia(boot))
		{
			boot = null;
		}
		bootUncertain = false;
		if (boot != null)
		{
			BootNumber = boot.Number;
			bootRemoved = false;
			return;
		}
		if (!bootRemoved)
		{
			// NoBootDisk is a placeholder (the stick was never identified, e.g. a duplicate stick), not a disk number.
			Log.Info("DiskSession", BootNumber == NoBootDisk ? "Boot media was removed." : "Boot media (disk " + BootNumber + ") was removed.");
			bootRemoved = true;
		}
		if (current.Exists(d => d.Number == BootNumber))
		{
			BootNumber = NoBootDisk;
		}
	}

	/// <summary>Two disks can share an identity (some USB sticks report the same serial), so a returning disk must carry the boot tag.</summary>
	private bool ProvesBootMedia(Disk disk)
	{
		try
		{
			return storage.BootDisk() == disk.Number;
		}
		catch (InvalidOperationException)
		{
			return false;
		}
	}

	/// <summary>
	/// Fails unless the inventory and every disk's access state are exactly as approved. With
	/// <paramref name="allowArrivals"/> (while FTK Imager is open), a newly connected disk is accepted
	/// while it stays offline and read-only; it is listed after the next Refresh.
	/// </summary>
	public void CheckAll(bool allowArrivals = false)
	{
		lock (gate)
		{
			storage.Verify(disks.Select(d => new DiskExpectation { Disk = d, Access = ApprovedAccess(d) }).ToList(), allowArrivals);
		}
	}

	private string ApprovedAccess(Disk disk)
	{
		if (disk.Number == BootNumber)
		{
			return DiskAccess.Boot;
		}
		if (disk.NoMedia)
		{
			return DiskAccess.Any;
		}
		if (writable.Contains(disk.Identity))
		{
			return DiskAccess.Writable;
		}
		return mountedReadOnly.Contains(disk.Identity) ? DiskAccess.MountedReadOnly : DiskAccess.Protected;
	}

	/// <summary>Verifies the current state and returns a copy for another process.</summary>
	public AccessSnapshot Snapshot()
	{
		lock (gate)
		{
			CheckAll();
			return Json.Clone(new AccessSnapshot { BootNumber = BootNumber, Disks = disks });
		}
	}

	public Disk MountAccess(Disk disk, bool writableAccess)
	{
		Require.That(disk != null && disk.Known && !disk.NoMedia && disk.Number != BootNumber, "Select an available non-boot disk.");
		lock (gate)
		{
			bool readOnly = !writableAccess;
			Disk actual = Current(disk);
			try
			{
				if (actual.ReadOnly != readOnly || actual.Offline != false)
				{
					// Set the read-only state while still offline, then bring the disk online.
					actual = storage.Change(actual, offline: true, readOnly: readOnly);
					actual = storage.Change(actual, offline: false, readOnly: readOnly);
				}
				Require.That(actual.Offline == false && actual.ReadOnly == readOnly, "Requested disk access could not be confirmed.");
			}
			catch (Exception mountFailure)
			{
				writable.Remove(disk.Identity);
				mountedReadOnly.Remove(disk.Identity);
				RestoreProtection(disk, mountFailure);
				throw;
			}
			if (writableAccess)
			{
				writable.Add(actual.Identity);
			}
			else
			{
				writable.Remove(actual.Identity);
				mountedReadOnly.Add(actual.Identity);
			}
			Remember(actual);
			AssignLettersWithRetry(actual, writableAccess);
			return actual;
		}
	}

	public void DismountAccess(Disk disk)
	{
		Require.That(disk != null && disk.Known && !disk.NoMedia && disk.Number != BootNumber, "Select an available non-boot disk.");
		lock (gate)
		{
			Disk actual = storage.Change(Current(disk), offline: true, readOnly: true);
			writable.Remove(actual.Identity);
			mountedReadOnly.Remove(actual.Identity);
			Remember(actual);
		}
	}

	/// <summary>After a failed mount, returns the disk to offline/read-only or reports that it is unprotected.</summary>
	private void RestoreProtection(Disk disk, Exception mountFailure)
	{
		try
		{
			storage.Change(Current(disk), offline: true, readOnly: true);
		}
		catch (Exception protectFailure)
		{
			Log.Error("DiskSession", "Disk " + disk.Number + " could not be re-protected after a failed mount.", protectFailure);
			throw new InvalidOperationException("Disk " + disk.Number + " could not be mounted, and it could not be returned to offline/read-only. " +
				"Treat it as unprotected: acquisition stays blocked until Dismount succeeds or the system is restarted.\n\nMount error: " +
				mountFailure.Message + "\nProtection error: " + protectFailure.Message, new AggregateException(mountFailure, protectFailure));
		}
	}

	private void AssignLettersWithRetry(Disk disk, bool writableAccess)
	{
		// Windows can take a moment to surface the volumes of a disk that has just come online.
		Exception last = null;
		for (int attempt = 0; attempt < 3; attempt++)
		{
			try
			{
				foreach (string note in storage.AssignLetters(disk))
				{
					Log.Info("DiskSession", "Disk " + disk.Number + ": " + note);
				}
				return;
			}
			catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
			{
				last = ex;
				Thread.Sleep(300);
			}
		}
		throw new InvalidOperationException("Disk " + disk.Number + " is mounted " + (writableAccess ? "read/write" : "read-only") +
			", but its data volumes could not be prepared. Use the same mount button to retry. Details: " + last.Message, last);
	}

	private Disk Current(Disk expected)
	{
		Disk actual = storage.Get(expected.Number);
		Require.SameDisk(expected, actual);
		return actual;
	}

	private void Remember(Disk actual)
	{
		int index = disks.FindIndex(d => d.Identity == actual.Identity);
		if (index >= 0)
		{
			actual.Volumes = disks[index].Volumes;
			disks[index] = actual;
		}
	}
}
