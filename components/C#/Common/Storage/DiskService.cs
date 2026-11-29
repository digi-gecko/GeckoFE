using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace GeckoFE;

/// <summary>
/// Disk access for the GeckoFE tools, served by geckodisk.exe (components\Go\disk), the one
/// implementation of disk inspection, access changes, the encryption, hidden-area and health
/// checks, and the guard.
/// One geckodisk process is started on first use and kept until disposal; requests are
/// serialised, and a geckodisk that stops answering is replaced on the next request.
/// </summary>
public sealed class DiskService : IStorage, IDisposable
{
	/// <summary>Long enough for an access change or drive-letter assignment on a slow USB disk.</summary>
	private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(60);

	private readonly object gate = new object();

	private Process geckodisk;

	public List<Disk> List() => Call(new DiskRequest { Op = "list" }).Disks ?? new List<Disk>();

	public Disk Get(int number) => Call(new DiskRequest { Op = "get", Number = number }).Disk;

	public Disk Change(Disk expected, bool? offline, bool? readOnly) =>
		Call(new DiskRequest { Op = "change", Disk = expected, Offline = offline, ReadOnly = readOnly }).Disk;

	public int[] Extents(string root) => Call(new DiskRequest { Op = "extents", Root = root }).Extents ?? new int[0];

	public int BootDisk() => Call(new DiskRequest { Op = "boot-disk" }).Number;

	public List<string> AssignLetters(Disk expected) => Call(new DiskRequest { Op = "assign-letters", Disk = expected }).Notes ?? new List<string>();

	public void Verify(List<DiskExpectation> expected, bool allowArrivals = false) => Call(new DiskRequest { Op = "verify", Expected = expected, AllowArrivals = allowArrivals });

	/// <summary>BitLocker and other encryption, from each partition's first sector read through a read-only handle; never mounts anything.</summary>
	public BitLockerReply Encryption(Disk disk) => Call(new DiskRequest { Op = "bitlocker", Disk = disk }).BitLocker;

	/// <summary>Host Protected Area and Device Configuration Overlay, by ATA commands that only read.</summary>
	public HiddenAreasReply HiddenAreas(Disk disk) => Call(new DiskRequest { Op = "hidden-areas", Disk = disk }).HiddenAreas;

	/// <summary>The disk's own health report: SMART, or the NVMe health log.</summary>
	public HealthReply Health(Disk disk) => Call(new DiskRequest { Op = "health", Disk = disk }).Health;

	/// <summary>All three checks of one disk; a check that fails is reported in its own result.</summary>
	public DiskChecks Check(Disk disk)
	{
		BitLockerReply encryption = Attempt(() => Encryption(disk), error => new BitLockerReply { Status = "Unknown", Details = "Scan failed: " + error, Encryption = "Unknown" });
		HiddenAreasReply hidden = Attempt(() => HiddenAreas(disk), error => new HiddenAreasReply { Text = "Not checked: " + error });
		HealthReply health = Attempt(() => Health(disk), error => new HealthReply { Status = "Unavailable", Details = error });
		return new DiskChecks
		{
			Encryption = encryption.Encryption ?? encryption.Status,
			BitLocker = encryption.Status,
			EncryptionDetails = encryption.Details ?? "",
			Hidden = !hidden.Checked ? "n/a" : hidden.HPA && hidden.DCO ? "HPA+DCO" : hidden.HPA ? "HPA" : hidden.DCO ? "DCO" : string.IsNullOrEmpty(hidden.Unread) ? "None" : "Unknown",
			HiddenFound = hidden.Checked && (hidden.HPA || hidden.DCO),
			HiddenDetails = (hidden.Text ?? "") + (hidden.Checked && !string.IsNullOrEmpty(hidden.Detail) ? " (" + hidden.Detail + ")" : ""),
			Health = health.Status,
			HealthDetails = health.Details ?? ""
		};
	}

	private static T Attempt<T>(Func<T> query, Func<string, T> failed)
	{
		try
		{
			return query() ?? failed("no reply");
		}
		catch (InvalidOperationException ex)
		{
			return failed(ex.Message);
		}
	}

	private DiskReply Call(DiskRequest request)
	{
		lock (gate)
		{
			Process process = Running();
			string line;
			try
			{
				process.StandardInput.WriteLine(Json.Serialize(request));
				process.StandardInput.Flush();
				Task<string> read = process.StandardOutput.ReadLineAsync();
				if (!read.Wait(ReplyTimeout))
				{
					Stop();
					throw new InvalidOperationException("Disk access (geckodisk) did not answer '" + request.Op + "' within " + ReplyTimeout.TotalSeconds + " seconds.");
				}
				line = read.Result;
			}
			catch (IOException ex)
			{
				Stop();
				throw new InvalidOperationException("Disk access (geckodisk) stopped: " + ex.Message, ex);
			}
			if (line == null)
			{
				Stop();
				throw new InvalidOperationException("Disk access (geckodisk) exited unexpectedly.");
			}
			DiskReply reply = Json.Deserialize<DiskReply>(line);
			Require.That(reply.Ok, Sentence(reply.Error));
			return reply;
		}
	}

	private Process Running()
	{
		if (geckodisk != null && !geckodisk.HasExited)
		{
			return geckodisk;
		}
		Stop();
		ProcessStartInfo start = new ProcessStartInfo(Paths.Geckodisk)
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			StandardInputEncoding = new UTF8Encoding(false),
			StandardOutputEncoding = new UTF8Encoding(false)
		};
		try
		{
			geckodisk = Process.Start(start);
		}
		catch (Win32Exception ex)
		{
			throw new InvalidOperationException("Disk access (" + Paths.Geckodisk + ") could not be started: " + ex.Message, ex);
		}
		return geckodisk;
	}

	private void Stop()
	{
		if (geckodisk == null)
		{
			return;
		}
		try
		{
			if (!geckodisk.HasExited)
			{
				geckodisk.Kill();
			}
		}
		catch (Exception ex) when (ex is InvalidOperationException || ex is Win32Exception)
		{
			// It exited between the check and the kill.
		}
		geckodisk.Dispose();
		geckodisk = null;
	}

	public void Dispose()
	{
		lock (gate)
		{
			if (geckodisk != null && !geckodisk.HasExited)
			{
				// Closing stdin ends geckodisk's request loop.
				geckodisk.StandardInput.Close();
				geckodisk.WaitForExit(2000);
			}
			Stop();
		}
	}

	/// <summary>Go error text starts in lower case; messages shown to the examiner start with a capital.</summary>
	private static string Sentence(string text)
	{
		text = string.IsNullOrEmpty(text) ? "Disk access failed." : text;
		return char.ToUpperInvariant(text[0]) + text.Substring(1) + (text.EndsWith(".") ? "" : ".");
	}

}

/// <summary>A geckodisk request; field names are its JSON.</summary>
public sealed class DiskRequest
{
	public string Op;
	public int Number;
	public string Root;
	public Disk Disk;
	public bool? Offline;
	public bool? ReadOnly;
	public List<DiskExpectation> Expected;
	public bool AllowArrivals;
}

/// <summary>A geckodisk reply; field names are its JSON.</summary>
public sealed class DiskReply
{
	public bool Ok;
	public string Error;
	public List<Disk> Disks;
	public Disk Disk;
	public int[] Extents;
	public int Number;
	public BitLockerReply BitLocker;
	public HiddenAreasReply HiddenAreas;
	public HealthReply Health;
	public List<string> Notes;
}

public sealed class BitLockerReply
{
	public string Status;
	public string Details;
	public string Encryption;
}

public sealed class HiddenAreasReply
{
	public bool Checked;
	public ulong UserSectors;
	public ulong NativeSectors;
	public ulong DcoSectors;
	public bool HPA;
	public bool DCO;
	/// <summary>A supported check that could not be read; hidden sectors cannot then be ruled out.</summary>
	public string Unread;
	public string Detail;
	public string Text;
}

public sealed class HealthReply
{
	public string Status;
	public string Details;
}

/// <summary>The access an approved disk must keep; the values are geckodisk's.</summary>
public static class DiskAccess
{
	/// <summary>The boot disk, an empty reader, or a disk whose role allows either state.</summary>
	public const string Any = "any";

	/// <summary>Evidence: read-only, online or offline.</summary>
	public const string ReadOnly = "read-only";

	/// <summary>Unassigned: offline and read-only.</summary>
	public const string Protected = "protected";

	public const string MountedReadOnly = "mounted-read-only";

	/// <summary>Destination: online and writable.</summary>
	public const string Writable = "writable";

	/// <summary>The boot disk: any state, and it may be removed (WinPE runs from RAM). Nothing else may disappear.</summary>
	public const string Boot = "boot";
}

/// <summary>One approved disk and the access it must keep; checked by <see cref="IStorage.Verify"/>.</summary>
public sealed class DiskExpectation
{
	public Disk Disk;

	public string Access;
}
