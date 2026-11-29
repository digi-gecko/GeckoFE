using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace GeckoFE;

internal sealed class BitLockerVolumeInfo
{
	public long size;
	public int sectorSize;
	public ushort method;
	public bool usedSpaceOnly;
	public string fingerprint;
	public ushort[] protectors;
}

internal sealed class BitLockerPartition
{
	public int number;
	public long offset;
	public long size;
	public BitLockerVolumeInfo info;
	public string error;
	public override string ToString() => "Partition " + number + " | " + (size / (1024d * 1024 * 1024)).ToString("F2") + " GiB | " +
		(info == null ? "cannot be unlocked (see the status line)" :
			(info.usedSpaceOnly ? "Used-space-only | " : "Fully encrypted | ") + "Cipher 0x" + info.method.ToString("X4"));
}

internal sealed class UnlockCredential
{
	public string type;
	public string text;
	public byte[] bek;
}

internal sealed class UnlockRequest
{
	public int protocol = 1;
	public string op;
	public Disk source;
	public List<DiskExpectation> inventory;
	public int bootDisk;
	public int partition;
	public string fingerprint;
	public UnlockCredential credential;
}

internal sealed class UnlockReply
{
	public int protocol;
	public bool ok;
	public string error;
	public BitLockerPartition[] partitions;
	public string vmk;
	public string fvek;
	public string[] recovery;

	public void Clear()
	{
		vmk = null;
		fvek = null;
		if (recovery != null) { Array.Clear(recovery); }
		recovery = null;
	}
}

internal static class BitLockerBackend
{
	public static UnlockReply Call(UnlockRequest request, IManagerLease lease)
	{
		Require.That(File.Exists(Paths.Geckobitlocker), "geckobitlocker.exe is missing. Rebuild and deploy the BitLocker backend.");
		lease.Check();
		using Process child = new Process
		{
			StartInfo = new ProcessStartInfo(Paths.Geckobitlocker)
			{
				UseShellExecute = false, CreateNoWindow = true,
				RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
				StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
			}
		};
		Require.That(child.Start(), "Could not start the BitLocker backend.");
		try
		{
			Task<string> output = child.StandardOutput.ReadToEndAsync();
			Task<string> errors = child.StandardError.ReadToEndAsync();
			using (StreamWriter input = new StreamWriter(child.StandardInput.BaseStream, new UTF8Encoding(false)))
			{
				input.WriteLine(Json.Serialize(request));
			}
			DateTime deadline = DateTime.UtcNow.AddMinutes(2);
			while (!child.WaitForExit(1000))
			{
				lease.Check();
				if (DateTime.UtcNow > deadline) { throw new TimeoutException("The BitLocker operation exceeded two minutes; it has been stopped."); }
			}
			lease.Check();
			string text = output.GetAwaiter().GetResult();
			Require.That(text.Length <= 2 * 1024 * 1024 && string.IsNullOrWhiteSpace(errors.GetAwaiter().GetResult()), "Invalid BitLocker backend output; no key material has been accepted.");
			UnlockReply reply = Json.Deserialize<UnlockReply>(text);
			Require.That(reply != null && reply.protocol == 1, "Invalid BitLocker backend protocol.");
			if (!reply.ok || child.ExitCode != 0)
			{
				string error = reply.error ?? "BitLocker operation failed.";
				reply.Clear();
				throw new InvalidOperationException(error);
			}
			try { ValidateReply(request, reply); }
			catch { reply.Clear(); throw; }
			return reply;
		}
		finally
		{
			if (!child.HasExited)
			{
				child.Kill();
				Require.That(child.WaitForExit(10000), "BitLocker backend did not stop.");
			}
		}
	}

	internal static void ValidateReply(UnlockRequest request, UnlockReply reply)
		{
			bool Hex(string text, int length) => text != null && text.Length == length && text.All(Uri.IsHexDigit);
			Require.That(reply.partitions == null || reply.partitions.All(p => p != null), "Backend returned a null partition.");
			int[] numbers = (reply.partitions ?? Array.Empty<BitLockerPartition>()).Select(p => p.number).ToArray();
			Require.That(numbers.Distinct().Count() == numbers.Length, "Backend returned duplicate partitions.");
			foreach (BitLockerPartition p in reply.partitions ?? Array.Empty<BitLockerPartition>())
			{
				Require.That(p.number > 0 && p.offset >= 0 && p.size > 0 && p.size <= request.source.Size &&
					p.offset <= request.source.Size - p.size && p.offset % request.source.SectorSize == 0 &&
					p.size % request.source.SectorSize == 0, "Backend returned invalid partition geometry.");
				if (p.info == null)
				{
					Require.That(!string.IsNullOrWhiteSpace(p.error), "Backend returned a partition without metadata or an error.");
					continue;
				}
				Require.That(p.info.size == p.size && p.info.sectorSize == request.source.SectorSize &&
					Hex(p.info.fingerprint,64) && p.info.method is >= 0x8002 and <= 0x8005,
					"Backend returned invalid BitLocker metadata.");
			}
			if (request.op == "scan")
			{
				Require.That(string.IsNullOrEmpty(reply.vmk) && string.IsNullOrEmpty(reply.fvek) && (reply.recovery?.Length ?? 0) == 0,
					"Metadata scan unexpectedly returned key material.");
				return;
			}
			Require.That(request.op == "unlock" && numbers.Length == 1, "Backend returned an unexpected unlock result.");
			BitLockerPartition unlocked = reply.partitions[0];
			Require.That(unlocked.number == request.partition && unlocked.info != null &&
				unlocked.info.fingerprint == request.fingerprint, "Unlocked volume does not match the selected metadata.");
			int length = unlocked.info.method switch { 0x8002 => 32, 0x8003 or 0x8004 => 64, 0x8005 => 128, _ => 0 };
			Require.That(Hex(reply.fvek,length) && (request.credential.type == "fvek" ? string.IsNullOrEmpty(reply.vmk) : Hex(reply.vmk,64)),
				"Backend returned an invalid encryption-key structure.");
			foreach (string recovery in reply.recovery ?? Array.Empty<string>())
			{
				string[] groups = recovery?.Split('-');
				Require.That(groups?.Length == 8 && groups.All(g => g.Length == 6 &&
					uint.TryParse(g, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out uint n) &&
					n <= 720885 && n % 11 == 0), "Backend returned an invalid recovery-password structure.");
		}
	}
}
