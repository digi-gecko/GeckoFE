using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GeckoFE.LoadTrace;

/// <summary>
/// Works out which .NET runtime files a published bundle needs, so the build can leave the rest
/// out. A runtime file is kept when any of these holds:
///   - a GeckoFE or WinPEExplorer assembly needs it, directly or through other assemblies
///     (assembly references and the native libraries they call, read from metadata);
///   - a -TraceLoads boot test saw a program load it (this finds files loaded by name at run time);
///   - it is one of the files the .NET host and runtime always need.
/// Usage: GeckoFE.LoadTrace.exe keep-list &lt;bundle&gt; &lt;output.json&gt; [trace folder ...]
///        GeckoFE.LoadTrace.exe report &lt;bundle&gt; [trace folder ...]
/// </summary>
internal static class KeepList
{
	/// <summary>Files the host and runtime load by name, without any reference to them.</summary>
	private static readonly string[] AlwaysNeeded =
	{
		"coreclr.dll", "clrjit.dll", "hostfxr.dll", "hostpolicy.dll", "clretwrc.dll", "mscorrc.dll", "System.Private.CoreLib.dll",
		"netstandard.dll", "mscorlib.dll", "System.Runtime.dll", "System.Private.Windows.Core.dll"
	};

	/// <summary>
	/// Runtime files this small are kept whatever the analysis says. Most of them forward old
	/// .NET Framework names (System.dll, System.Drawing.dll, ...) that a type name in serialized
	/// data can load, and together they weigh about 2 MB.
	/// </summary>
	private const long SmallFile = 64 * 1024;

	private static int Main(string[] args)
	{
		if (args.Length < 2 || (args[0] != "keep-list" && args[0] != "report") || (args[0] == "keep-list" && args.Length < 3))
		{
			Console.Error.WriteLine("Usage: GeckoFE.LoadTrace.exe keep-list <bundle> <output.json> [trace folder ...]\n" +
				"       GeckoFE.LoadTrace.exe report <bundle> [trace folder ...]");
			return 2;
		}
		string bundle = Path.GetFullPath(args[1]);
		string[] traces = args.Skip(args[0] == "keep-list" ? 3 : 2).ToArray();
		Result result = Compute(bundle, traces);
		Console.WriteLine($"Runtime files: {result.Runtime.Count}, {Mb(bundle, result.Runtime)} MB");
		Console.WriteLine($"Kept: {result.Keep.Count}, {Mb(bundle, result.Keep)} MB ({result.ByReference} by reference, {result.ByTrace} more by trace)");
		Console.WriteLine($"Left out: {result.Runtime.Count - result.Keep.Count}, {Mb(bundle, result.Runtime.Except(result.Keep, StringComparer.OrdinalIgnoreCase))} MB");
		if (args[0] == "keep-list")
		{
			JsonObject json = new JsonObject
			{
				["Schema"] = 1,
				["Note"] = "Written by GeckoFE.LoadTrace.exe keep-list: the .NET runtime files the programs need (Keep) and the rest (Remove).",
				["Traces"] = traces.Length,
				["Keep"] = new JsonArray(result.Keep.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).Select(n => (JsonNode)n).ToArray()),
				["Remove"] = new JsonArray(result.Runtime.Except(result.Keep, StringComparer.OrdinalIgnoreCase)
					.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).Select(n => (JsonNode)n).ToArray())
			};
			File.WriteAllText(args[2], json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
		}
		return 0;
	}

	internal sealed class Result
	{
		public HashSet<string> Runtime = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		public HashSet<string> Keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		public int ByReference;
		public int ByTrace;
	}

	internal static Result Compute(string bundle, IEnumerable<string> traceFolders)
	{
		Result result = new Result();
		HashSet<string> applications = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (string deps in Directory.GetFiles(bundle, "*.deps.json"))
		{
			JsonObject targets = JsonNode.Parse(File.ReadAllText(deps))["targets"].AsObject();
			foreach (KeyValuePair<string, JsonNode> target in targets)
			{
				foreach (KeyValuePair<string, JsonNode> package in target.Value.AsObject())
				{
					bool runtimePack = package.Key.StartsWith("runtimepack.", StringComparison.OrdinalIgnoreCase);
					foreach (string kind in new[] { "runtime", "native" })
					{
						if (package.Value[kind] is JsonObject assets)
						{
							foreach (string asset in assets.Select(a => Path.GetFileName(a.Key)))
							{
								(runtimePack ? result.Runtime : applications).Add(asset);
							}
						}
					}
				}
			}
		}
		// Assemblies and native libraries reachable from the programs' own assemblies.
		Queue<string> pending = new Queue<string>(applications.Where(a => a.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)));
		HashSet<string> reached = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (string name in AlwaysNeeded.Where(result.Runtime.Contains))
		{
			pending.Enqueue(name);
		}
		while (pending.Count > 0)
		{
			string name = pending.Dequeue();
			if (!reached.Add(name))
			{
				continue;
			}
			foreach (string referenced in References(Path.Combine(bundle, name)))
			{
				if (result.Runtime.Contains(referenced) || applications.Contains(referenced))
				{
					pending.Enqueue(referenced);
				}
			}
		}
		result.Keep.UnionWith(reached.Where(result.Runtime.Contains));
		// Small files nothing references are kept as they are; what they forward to is not added,
		// since only code that names them could load them.
		result.Keep.UnionWith(result.Runtime.Where(n => IsSmall(bundle, n)));
		result.ByReference = result.Keep.Count;
		foreach (string trace in traceFolders)
		{
			// A trace folder from a -TraceLoads boot test, or a saved list (one "kind name" per line).
			string[] logs = Directory.Exists(trace) ? Directory.GetFiles(trace, "*.log") : new[] { trace };
			foreach (string log in logs)
			{
				foreach (string line in File.ReadAllLines(log))
				{
					string name = line.Contains(' ') ? line.Substring(line.IndexOf(' ') + 1).Trim() : "";
					if (result.Runtime.Contains(name) && result.Keep.Add(name))
					{
						result.ByTrace++;
						// What a traced assembly references is needed too.
						foreach (string referenced in Closure(bundle, name, result.Runtime))
						{
							if (result.Keep.Add(referenced))
							{
								result.ByTrace++;
							}
						}
					}
				}
			}
		}
		return result;
	}

	private static IEnumerable<string> Closure(string bundle, string start, HashSet<string> runtime)
	{
		HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		Queue<string> pending = new Queue<string>(new[] { start });
		while (pending.Count > 0)
		{
			string name = pending.Dequeue();
			if (!seen.Add(name))
			{
				continue;
			}
			foreach (string referenced in References(Path.Combine(bundle, name)).Where(runtime.Contains))
			{
				pending.Enqueue(referenced);
			}
		}
		return seen;
	}

	/// <summary>The assemblies a managed file references and the native libraries it calls; nothing for a native file.</summary>
	internal static IEnumerable<string> References(string path)
	{
		if (!File.Exists(path))
		{
			return Array.Empty<string>();
		}
		using FileStream stream = File.OpenRead(path);
		using PEReader pe = new PEReader(stream);
		if (!pe.HasMetadata)
		{
			return Array.Empty<string>();
		}
		MetadataReader metadata = pe.GetMetadataReader();
		List<string> names = metadata.AssemblyReferences
			.Select(h => metadata.GetString(metadata.GetAssemblyReference(h).Name) + ".dll").ToList();
		for (int row = 1; row <= metadata.GetTableRowCount(TableIndex.ModuleRef); row++)
		{
			string module = metadata.GetString(metadata.GetModuleReference(MetadataTokens.ModuleReferenceHandle(row)).Name);
			names.Add(module.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? module : module + ".dll");
		}
		return names;
	}

	private static bool IsSmall(string bundle, string name)
	{
		FileInfo file = new FileInfo(Path.Combine(bundle, name));
		return !file.Exists || file.Length < SmallFile;
	}

	private static string Mb(string bundle, IEnumerable<string> names) =>
		(names.Select(n => Path.Combine(bundle, n)).Where(File.Exists).Sum(f => new FileInfo(f).Length) / 1048576.0).ToString("N1");
}
