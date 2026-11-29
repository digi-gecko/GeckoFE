using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace GeckoFE;

/// <summary>
/// Runs geckodisk's disk checks (encryption, hidden areas, health) once per physical device, in the
/// background and one disk at a time, through its own <see cref="DiskService"/> so a slow disk
/// never delays Disk Tool's own checks. Results are cached by disk identity, so a disk is checked
/// when it is first seen (at startup, after Refresh or after loading a driver) and again only
/// when the examiner asks.
/// </summary>
internal sealed class DiskChecker
{
	private readonly object gate = new object();

	private readonly Dictionary<string, DiskChecks> results = new Dictionary<string, DiskChecks>(StringComparer.Ordinal);

	private readonly Queue<Disk> pending = new Queue<Disk>();

	private readonly DiskService storage = new DiskService();

	private bool running;

	/// <summary>Raised on a worker thread after each disk is checked.</summary>
	public event EventHandler Changed;

	public DiskChecks Get(Disk disk)
	{
		lock (gate)
		{
			return results.TryGetValue(disk.Identity, out DiskChecks result) ? result : null;
		}
	}

	/// <summary>Queues every checkable disk that has not been checked yet.</summary>
	public void CheckNew(IEnumerable<Disk> disks, int bootNumber)
	{
		lock (gate)
		{
			foreach (Disk disk in disks)
			{
				if (disk.Known && !disk.NoMedia && disk.Number != bootNumber && !results.ContainsKey(disk.Identity))
				{
					results[disk.Identity] = DiskChecks.Scanning;
					pending.Enqueue(disk);
				}
			}
			if (running || pending.Count == 0)
			{
				return;
			}
			running = true;
		}
		Task.Run(Work);
	}

	/// <summary>Discards the cached result for a disk and checks it again.</summary>
	public void Recheck(Disk disk, int bootNumber)
	{
		lock (gate)
		{
			if (results.TryGetValue(disk.Identity, out DiskChecks current) && current == DiskChecks.Scanning)
			{
				return;
			}
			results.Remove(disk.Identity);
		}
		CheckNew(new[] { disk }, bootNumber);
	}

	private void Work()
	{
		while (true)
		{
			Disk disk;
			lock (gate)
			{
				if (pending.Count == 0)
				{
					running = false;
					return;
				}
				disk = pending.Dequeue();
			}
			DiskChecks result = storage.Check(disk);
			Log.Info("DiskChecks", "Disk " + disk.Number + " (" + disk.Identity + "): " + result.DetailText.Replace("\n", "; "));
			lock (gate)
			{
				results[disk.Identity] = result;
			}
			Changed?.Invoke(this, EventArgs.Empty);
		}
	}
}
