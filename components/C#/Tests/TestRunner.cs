using System;
using System.IO;

namespace GeckoFE.Tests;

/// <summary>A minimal console test harness: each check throws on failure and the run stops at the first one.</summary>
internal static class TestRunner
{
	private static int passed;

	public static void Test(string name, Action body)
	{
		body();
		passed++;
		Console.WriteLine("PASS " + name);
	}

	public static void Check(bool ok, string message)
	{
		if (!ok)
		{
			throw new InvalidOperationException(message);
		}
	}

	public static void MustFail(Action body, string expected = null)
	{
		try
		{
			body();
		}
		catch (Exception ex)
		{
			if (expected != null)
			{
				Check(ex.ToString().Contains(expected), "Expected '" + expected + "' in: " + ex);
			}
			return;
		}
		throw new InvalidOperationException("Expected failure was accepted.");
	}

	public static int Passed => passed;

	public static string NewDirectory(string root, string prefix)
	{
		string path = Path.Combine(root, prefix + "-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(path);
		return path;
	}
}
