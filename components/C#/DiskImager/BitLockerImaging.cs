using System.Windows.Forms;

namespace GeckoFE;

public static class BitLockerImaging
{
	/// <summary>Uses the real imager UI/workflow without a key file or command-line secret.</summary>
	public static void Show(IWin32Window owner, Disk disk, BitLockerSource source)
	{
		Require.That(disk != null && source != null, "An unlocked source is required.");
		using ImagerForm form = new ImagerForm(bitLockerDisk: disk, bitLocker: source);
		form.ShowDialog(owner);
	}
}
