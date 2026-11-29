using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;

/// <summary>
/// A .NET startup hook (DOTNET_STARTUP_HOOKS, set only in a -TraceLoads image): records every
/// assembly the program loads, and every native library it has loaded from its own folder, in
/// %SystemRoot%\Temp\GeckoFE-LoadTrace\&lt;program&gt;-&lt;process id&gt;.log. Each line is written at
/// once, so a program that is killed (as at shut-down) loses nothing.
/// </summary>
internal static class StartupHook
{
	private static readonly object Gate = new object();
	private static readonly HashSet<string> Seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
	private static string log;
	private static Timer natives;

	public static void Initialize()
	{
		try
		{
			string folder = Path.Combine(Environment.GetEnvironmentVariable("SystemRoot") ?? @"X:\Windows", "Temp", "GeckoFE-LoadTrace");
			Directory.CreateDirectory(folder);
			log = Path.Combine(folder, Path.GetFileNameWithoutExtension(Environment.ProcessPath) + "-" + Environment.ProcessId + ".log");
			AppDomain.CurrentDomain.AssemblyLoad += (s, e) => Assembly(e.LoadedAssembly);
			foreach (Assembly loaded in AppDomain.CurrentDomain.GetAssemblies())
			{
				Assembly(loaded);
			}
			// Native libraries load without an event: look every few seconds, and once more at exit.
			natives = new Timer(_ => Natives(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5));
			AppDomain.CurrentDomain.ProcessExit += (s, e) => { natives.Dispose(); Natives(); };
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			log = null; // tracing must never stop the program
		}
	}

	private static void Assembly(Assembly assembly)
	{
		if (!assembly.IsDynamic)
		{
			Record("assembly " + Path.GetFileName(assembly.Location));
		}
	}

	private static void Natives()
	{
		try
		{
			string folder = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
			using Process self = Process.GetCurrentProcess();
			foreach (ProcessModule module in self.Modules)
			{
				if (string.Equals(Path.GetDirectoryName(module.FileName), folder, StringComparison.OrdinalIgnoreCase))
				{
					Record("native " + Path.GetFileName(module.FileName));
				}
			}
		}
		catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception || ex is NotSupportedException)
		{
			// a module list that cannot be read is retried on the next tick
		}
	}

	private static void Record(string line)
	{
		lock (Gate)
		{
			if (log == null || line.EndsWith(' ') || !Seen.Add(line))
			{
				return;
			}
			try
			{
				File.AppendAllText(log, line + Environment.NewLine);
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
			{
				Seen.Remove(line);
			}
		}
	}
}
