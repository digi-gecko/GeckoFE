using System;

namespace GeckoFE;

/// <summary>The taskbar clock text: time with seconds and zone, and the UK date.</summary>
internal static class Clock
{
	private const string UkZone = "GMT Standard Time";

	/// <summary>For example "14:05:32 BST" over "24/10/2026".</summary>
	public static string Text(DateTime local, TimeZoneInfo zone)
	{
		return local.ToString("HH:mm:ss") + " " + ZoneName(local, zone) + Environment.NewLine + local.ToString("dd/MM/yyyy");
	}

	/// <summary>GMT or BST for the UK zone the image is built with; otherwise the zone's own name.</summary>
	public static string ZoneName(DateTime local, TimeZoneInfo zone)
	{
		bool summer = zone.IsDaylightSavingTime(local);
		if (zone.Id == UkZone)
		{
			return summer ? "BST" : "GMT";
		}
		return summer ? zone.DaylightName : zone.StandardName;
	}
}
