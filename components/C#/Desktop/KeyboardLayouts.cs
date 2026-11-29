using System;
using System.Diagnostics;
using static GeckoFE.ShellNative;

namespace GeckoFE;

/// <summary>Keyboard layouts the examiner can switch to for a non-UK keyboard.</summary>
internal static class KeyboardLayouts
{
	/// <summary>Name, language/layout pair in wpeutil's "LCID:KLID" form.</summary>
	public static readonly (string Name, string Code)[] Choices =
	{
		("English (United Kingdom)", "0809:00000809"),
		("English (United States)", "0409:00000409"),
		("Irish", "1809:00001809"),
		("French (France)", "040c:0000040c"),
		("German (Germany)", "0407:00000407"),
		("Spanish (Spain)", "0c0a:0000040a"),
		("Italian (Italy)", "0410:00000410"),
		("Dutch (Netherlands)", "0413:00000413"),
		("Polish (Programmers)", "0415:00000415")
	};

	private const uint KlfActivate = 0x1;

	/// <summary>The layout last chosen; Startup.cmd selects the UK layout at boot.</summary>
	public static string Selected { get; private set; } = "0809:00000809";

	/// <summary>Switches the session's default layout (for new windows) and the open windows.</summary>
	public static void Select(string code)
	{
		Selected = code;
		using (Process wpeutil = Process.Start(new ProcessStartInfo(Paths.Wpeutil, "SetKeyboardLayout " + code) { UseShellExecute = false, CreateNoWindow = true }))
		{
			wpeutil?.WaitForExit(10000);
		}
		IntPtr layout = LoadKeyboardLayout(code.Substring(code.IndexOf(':') + 1), KlfActivate);
		foreach (TaskWindow window in WindowList.Current())
		{
			PostMessage(window.Handle, WmInputLangChangeRequest, IntPtr.Zero, layout);
		}
	}
}
