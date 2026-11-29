using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace GeckoFE;

/// <summary>Appends diagnostics to the single GeckoFE session log on the RAM disk.</summary>
public static class Log
{
	private static readonly object Gate = new object();

	/// <summary>The session log in WinPE; GeckoFE Builder sets its own, in GeckoFE Builder.</summary>
	public static string FilePath { get; set; } = Path.Combine(Paths.WindowsDirectory, "Temp", "GeckoFE.log");

	public static void Info(string source, string message)
	{
		Write(source, message, null);
	}

	public static void Error(string source, string message, Exception exception)
	{
		Write(source, message, exception);
	}

	private static void Write(string source, string message, Exception exception)
	{
		StringBuilder line = new StringBuilder()
			.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append(" [").Append(source).Append("] ").Append(message);
		if (exception != null)
		{
			line.AppendLine().Append("    ").Append(exception.ToString().Replace(Environment.NewLine, Environment.NewLine + "    "));
		}
		line.AppendLine();
		try
		{
			lock (Gate)
			{
				File.AppendAllText(FilePath, line.ToString(), Encoding.UTF8);
			}
		}
		catch (Exception logFailure) when (logFailure is IOException || logFailure is UnauthorizedAccessException)
		{
			// The log is diagnostic only; never let it stop an operation.
			Trace.WriteLine("GeckoFE log write failed: " + logFailure.Message + Environment.NewLine + line);
		}
	}
}
