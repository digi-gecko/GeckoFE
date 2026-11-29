using System.IO;
using System.Text.RegularExpressions;

namespace GeckoFE;

public static class ImageName
{
	private static readonly Regex Reserved = new Regex("^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])$");

	/// <summary>Validates an acquisition image name; the same rules apply in geckoimager.</summary>
	public static string Validate(string name)
	{
		Require.That(!string.IsNullOrWhiteSpace(name) && name != "." && name != ".." && name.Length <= 80 &&
			name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !name.EndsWith(".") && !name.EndsWith(" "),
			"Enter a valid case or image name (up to 80 characters).");
		Require.That(!Reserved.IsMatch(name.Split('.')[0].ToUpperInvariant()), "Reserved Windows filename.");
		return name;
	}
}
