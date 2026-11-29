using System.IO;

namespace GeckoFE;

/// <summary>What DisplaySetup applied at startup; written to <see cref="Paths.DisplayState"/>.</summary>
public sealed class DisplayState
{
	public string Mode = "";

	public bool ModeChanged;

	public int DpiPercent = 100;

	public bool DpiApplied;

	public string DpiMethod = "";

	public string Message = "";

	public void Save()
	{
		File.WriteAllText(Paths.DisplayState, Json.Serialize(this));
	}

	public static DisplayState Load()
	{
		try
		{
			return File.Exists(Paths.DisplayState) ? Json.Deserialize<DisplayState>(File.ReadAllText(Paths.DisplayState)) : null;
		}
		catch (IOException)
		{
			return null;
		}
	}
}
