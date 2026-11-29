using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace GeckoFE;

/// <summary>
/// Unlocks and locks a mounted BitLocker volume through Windows' manage-bde, so File Explorer and FTK
/// Imager can read it. manage-bde has no read-only option: protection comes only from the disk's
/// read-only attribute, so Unlock refuses any disk that is not mounted read-only. A recovery password
/// is never logged, and is removed from anything manage-bde prints.
/// </summary>
public static class ManageBde
{
	private const int TimeoutMilliseconds = 60000;

	private static readonly Regex RecoveryPassword = new Regex(@"^\d{6}(-\d{6}){7}$", RegexOptions.CultureInvariant);

	/// <summary>Whether the drive is unlocked and present (a locked or removed volume cannot be opened); tests replace it.</summary>
	internal static Func<string, bool> VolumePresent = letter => Directory.Exists(letter + "\\");

	/// <summary>Runs a tool and returns its exit code and output; tests replace it.</summary>
	internal static Func<string[], (int ExitCode, string Output)> Tool = arguments => Run(Paths.ManageBde, arguments, TimeoutMilliseconds);

	/// <summary>Unlocks <paramref name="volume"/> ("E:" or "E:\") on <paramref name="disk"/>, and confirms Windows reports it unlocked.</summary>
	public static void Unlock(Disk disk, string volume, string recoveryPassword)
	{
		string letter = Letter(volume);
		Require.That(disk != null && disk.ReadOnly == true && disk.Offline == false, "In Disk Tool, right-click the disk and choose Mount read only first, so Windows can give the unlocked drive a letter.");
		Require.That(disk.Volumes != null && disk.Volumes.Any(v => Letter(v) == letter), "Volume " + letter + " is not on the selected disk.");
		Require.That(recoveryPassword != null && RecoveryPassword.IsMatch(recoveryPassword), "The recovery password is not 8 groups of 6 digits.");
		Log.Info("BitLocker", "Windows unlock requested for " + letter + " on disk " + disk.Number + ".");
		Execute("unlock " + letter, recoveryPassword, "-unlock", letter, "-recoverypassword", recoveryPassword);
		Require.That(IsUnlocked(letter), "Windows did not report " + letter + " as unlocked.");
		Log.Info("BitLocker", "Windows unlocked " + letter + ".");
	}

	/// <summary>
	/// Unlocks the locked volume on a disk with the first recovery password that works, and returns its
	/// letter. A disk can have several volumes and Windows does not say which partition each is, so each
	/// locked one is tried; a password for another volume fails harmlessly.
	/// </summary>
	public static string UnlockAny(Disk disk, IReadOnlyList<string> recoveryPasswords)
	{
		Require.That(disk != null && disk.ReadOnly == true && disk.Offline == false, "In Disk Tool, right-click the disk and choose Mount read only first, so Windows can give the unlocked drive a letter.");
		Require.That(recoveryPasswords != null && recoveryPasswords.Count > 0, "No recovery password is available for this volume.");
		List<string> locked = (disk.Volumes ?? Array.Empty<string>()).Where(IsLocked).ToList();
		Require.That(locked.Count > 0, "No locked BitLocker volume has a drive letter on this disk. It may already be unlocked.");
		InvalidOperationException last = null;
		foreach (string volume in locked)
		{
			foreach (string password in recoveryPasswords)
			{
				try
				{
					Unlock(disk, volume, password);
					return Letter(volume);
				}
				catch (InvalidOperationException ex)
				{
					last = ex;
				}
			}
		}
		throw new InvalidOperationException(last.Message, last);
	}

	/// <summary>Locks the volume again. Forget keys does not do this: Windows holds the volume open until it is locked or dismounted.</summary>
	public static void Lock(string volume)
	{
		string letter = Letter(volume);
		// A drive Windows has already locked, or that has gone (its disk dismounted or unplugged), has no
		// open files to protect: there is nothing to lock, and saying "still in use" would mislead.
		if (!VolumePresent(letter))
		{
			Log.Info("BitLocker", letter + " is already locked or no longer present; nothing to lock.");
			return;
		}
		(int exitCode, string output) = Tool(new[] { "-lock", letter });
		if (exitCode == unchecked((int)0x80310000) || output.Contains("already locked", StringComparison.OrdinalIgnoreCase))
		{
			Log.Info("BitLocker", letter + " was already locked.");
			return;
		}
		if (exitCode != 0)
		{
			Log.Info("BitLocker", "manage-bde -lock " + letter + " exit code " + exitCode + ": " + string.Join(" ", output.Split('\n').Select(l => l.Trim()).Where(l => l != "").TakeLast(3)));
			// 0x80070005 (access denied) is how manage-bde reports a volume a program still has open.
			throw new InvalidOperationException(exitCode == unchecked((int)0x80070005) || output.Contains("0x80070005", StringComparison.OrdinalIgnoreCase)
				? letter + " is still in use, so it was not locked. Close anything using it, then choose Lock drive again."
				: letter + " could not be locked. Close anything using it and choose Lock drive again, or dismount the disk in Disk Tool.");
		}
		Log.Info("BitLocker", "Windows locked " + letter + ".");
	}

	/// <summary>True when Windows reports the volume unlocked.</summary>
	public static bool IsUnlocked(string volume)
	{
		string letter = Letter(volume);
		string output = Execute("read the status of " + letter, null, "-status", letter);
		return StatusLine(output, "Unlocked");
	}

	/// <summary>True when Windows reports the volume locked; false for any volume it cannot report on.</summary>
	private static bool IsLocked(string volume)
	{
		try
		{
			return StatusLine(Execute("read the status of " + Letter(volume), null, "-status", Letter(volume)), "Locked");
		}
		catch (InvalidOperationException)
		{
			return false;
		}
	}

	private static bool StatusLine(string output, string state) =>
		output.Split('\n').Any(line => line.Contains("Lock Status", StringComparison.OrdinalIgnoreCase) && line.TrimEnd().EndsWith(" " + state, StringComparison.OrdinalIgnoreCase));

	private static string Letter(string volume)
	{
		Require.That(volume != null && Regex.IsMatch(volume, @"^[A-Za-z]:\\?$"), "That is not a drive letter.");
		return char.ToUpperInvariant(volume[0]) + ":";
	}

	private static string Execute(string action, string secret, params string[] arguments)
	{
		(int exitCode, string output) = Tool(arguments);
		string safe = secret == null ? output : output.Replace(secret, "[recovery password]");
		Require.That(exitCode == 0, "Windows could not " + action + " (manage-bde exit code " + exitCode + "). " +
			string.Join(" ", safe.Split('\n').Select(l => l.Trim()).Where(l => l != "").TakeLast(3)));
		return safe;
	}

	/// <summary>Runs a program with no window; arguments are passed as a list, so none can be split or injected.</summary>
	internal static (int ExitCode, string Output) Run(string program, string[] arguments, int timeoutMilliseconds)
	{
		ProcessStartInfo start = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
		foreach (string argument in arguments)
		{
			start.ArgumentList.Add(argument);
		}
		try
		{
			using Process process = Process.Start(start);
			// Read both streams while it runs: a full pipe would otherwise stall the tool.
			Task<string> output = process.StandardOutput.ReadToEndAsync();
			Task<string> error = process.StandardError.ReadToEndAsync();
			if (!process.WaitForExit(timeoutMilliseconds))
			{
				process.Kill();
				process.WaitForExit();
				throw new InvalidOperationException(Path.GetFileName(program) + " did not finish in " + timeoutMilliseconds / 1000 + " seconds.");
			}
			process.WaitForExit(); // lets the redirected streams finish
			return (process.ExitCode, output.Result + error.Result);
		}
		catch (Win32Exception ex)
		{
			throw new InvalidOperationException(Path.GetFileName(program) + " could not be started: " + ex.Message, ex);
		}
	}
}
