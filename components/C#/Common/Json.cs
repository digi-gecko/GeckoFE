using System.Text.Json;

namespace GeckoFE;

/// <summary>
/// Single-line JSON used by Disk Tool's pipe, geckodisk, DisplaySetup and the acquisition backend.
/// Wire types use public fields; names match case-insensitively, as Go's encoding/json does.
/// </summary>
public static class Json
{
	public const int MaxLength = 1024 * 1024;

	private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
	{
		IncludeFields = true,
		PropertyNameCaseInsensitive = true
	};

	public static string Serialize(object value)
	{
		string text = JsonSerializer.Serialize(value, value?.GetType() ?? typeof(object), Options);
		Require.That(text.Length <= MaxLength, "JSON message exceeds " + MaxLength + " characters.");
		return text;
	}

	public static T Deserialize<T>(string text)
	{
		Require.That(text != null && text.Length <= MaxLength, "JSON message is missing or exceeds " + MaxLength + " characters.");
		try
		{
			return JsonSerializer.Deserialize<T>(text, Options);
		}
		catch (JsonException ex)
		{
			// Reported like every other failed operation, with the message that could not be read.
			throw new System.InvalidOperationException("Unreadable " + typeof(T).Name + " message: " + ex.Message +
				" Message: " + (text.Length > 300 ? text.Substring(0, 300) + "..." : text), ex);
		}
	}

	/// <summary>Deep copy through the wire format, so the copy matches what a peer would receive.</summary>
	public static T Clone<T>(T value)
	{
		return Deserialize<T>(Serialize(value));
	}
}
