using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace GeckoFE;

/// <summary>
/// A manual override of the automatic display policy. DisplaySetup applies the choice; the
/// desktop then restarts at the new scale. Programs already open keep their previous scale.
/// </summary>
internal sealed class DisplaySettingsDialog : Form
{
	private const string Automatic = "Automatic (GeckoFE choice)";

	private readonly ComboBox resolution = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };

	private readonly ComboBox scale = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };

	private DisplaySettingsDialog()
	{
		SuspendLayout();
		Ui.Prepare(this, "Display settings");
		FormBorderStyle = FormBorderStyle.FixedDialog;
		MaximizeBox = false;
		MinimizeBox = false;
		AutoSize = true;
		AutoSizeMode = AutoSizeMode.GrowAndShrink;

		DisplayChoices choices = DisplayChoices.Read();
		// Each list opens on the setting in use; the policy's own choice is the last entry.
		string currentSize = choices.Current.Split(' ')[0];
		Fill(resolution, choices.Sizes.Select(size => new Choice(size, size == currentSize)));
		Fill(scale, choices.DpiSteps.Select(percent => new Choice(percent.ToString(CultureInfo.InvariantCulture), percent == choices.DpiPercent, "%")));

		TableLayoutPanel layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Padding = new Padding(16) };
		layout.Controls.Add(Ui.Wrap(this, new Label
		{
			Text = "Current: " + choices.Current + (choices.DpiPercent == 0 ? "" : ", " + choices.DpiPercent + "% scale" + (choices.DpiApplied ? "" : " (not applied)")) +
				"\n\nThe new scale applies to programs started afterwards; close and reopen open programs to rescale them.",
			Margin = new Padding(0, 0, 0, 12)
		}, 440), 0, 0);
		layout.SetColumnSpan(layout.GetControlFromPosition(0, 0), 2);
		layout.Controls.Add(new Label { Text = "Resolution:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
		layout.Controls.Add(resolution, 1, 1);
		layout.Controls.Add(new Label { Text = "Scale:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
		layout.Controls.Add(scale, 1, 2);
		Button apply = Ui.Button("Apply", (s, e) => Apply(), Ui.Accent);
		Button cancel = Ui.Button("Cancel");
		cancel.DialogResult = DialogResult.Cancel;
		FlowLayoutPanel buttons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(0, 12, 0, 0) };
		buttons.Controls.AddRange(new Control[] { apply, cancel });
		layout.Controls.Add(buttons, 1, 3);
		Controls.Add(layout);
		AcceptButton = apply;
		Ui.CenterWhenSized(this);
		CancelButton = cancel;
		ResumeLayout(performLayout: false);
	}

	public static void ShowFor(IWin32Window owner)
	{
		try
		{
			using DisplaySettingsDialog dialog = new DisplaySettingsDialog();
			dialog.ShowDialog(owner);
		}
		catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException)
		{
			Ui.ShowError(owner, "Desktop", ex);
		}
	}

	/// <summary>A list entry: a value for DisplaySetup (null for the automatic choice) and its text.</summary>
	private sealed class Choice
	{
		public Choice(string value, bool current, string unit = "")
		{
			Value = value;
			Current = current;
			Text = value == null ? Automatic : value + unit + (current ? " (current)" : "");
		}

		public string Value { get; }

		public bool Current { get; }

		public string Text { get; }

		public override string ToString() => Text;
	}

	private static void Fill(ComboBox list, IEnumerable<Choice> choices)
	{
		foreach (Choice choice in choices.Append(new Choice(null, false)))
		{
			list.Items.Add(choice);
		}
		Choice current = list.Items.Cast<Choice>().FirstOrDefault(c => c.Current);
		list.SelectedItem = current ?? list.Items[list.Items.Count - 1];
	}

	private void Apply()
	{
		string arguments = "";
		if (((Choice)resolution.SelectedItem).Value is string size)
		{
			arguments += " /mode " + size;
		}
		if (((Choice)scale.SelectedItem).Value is string percent)
		{
			arguments += " /dpi " + percent;
		}
		try
		{
			using Process setup = Process.Start(new ProcessStartInfo(Paths.DisplaySetup, arguments.Trim()) { UseShellExecute = false });
			Require.That(setup.WaitForExit(30000), "Display setup did not finish.");
			DisplayState state = DisplayState.Load();
			MessageBox.Show(this, (state?.Message ?? "Display setup finished (exit code " + setup.ExitCode.ToString(CultureInfo.InvariantCulture) + ").") +
				"\n\nThe desktop will now restart at the new scale.", Text, MessageBoxButtons.OK, setup.ExitCode == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
			Application.Exit();
		}
		catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException)
		{
			Ui.ShowError(this, "Desktop", ex);
		}
	}
}

/// <summary>What DisplaySetup /list reports: the display policy and mode list live in DisplaySetup alone.</summary>
internal sealed class DisplayChoices
{
	public string Current = "unknown";

	public string[] Sizes = new string[0];

	public int[] DpiSteps = new int[0];

	public int DpiPercent;

	public bool DpiApplied;

	public static DisplayChoices Read()
	{
		ProcessStartInfo start = new ProcessStartInfo(Paths.DisplaySetup, "/list") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
		using Process setup = Process.Start(start);
		string output = setup.StandardOutput.ReadToEnd();
		Require.That(setup.WaitForExit(10000) && setup.ExitCode == 0, "DisplaySetup could not list the display modes.");
		return Json.Deserialize<DisplayChoices>(output);
	}
}
