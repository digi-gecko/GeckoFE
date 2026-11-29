using System;
using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;

namespace GeckoFE;

/// <summary>
/// Warns when the machine runs on battery at startup and when the charge becomes low. The
/// warning re-arms only after a reading above <see cref="BatteryStatus.LowPercent"/>, not merely
/// on reconnecting AC power. The desktop shell shows the charge level itself.
/// </summary>
internal sealed class BatteryMonitor : IDisposable
{
	private const int WmPowerBroadcast = 0x0218;
	private const int PbtApmPowerStatusChange = 0x000A;
	private const int PbtApmResumeSuspend = 0x0007;
	private const int PbtApmResumeAutomatic = 0x0012;

	/// <summary>A hidden window that receives power broadcasts so changes are seen immediately.</summary>
	private sealed class PowerNotificationWindow : NativeWindow, IDisposable
	{
		private readonly Action refresh;

		public PowerNotificationWindow(Action refresh)
		{
			this.refresh = refresh;
			CreateHandle(new CreateParams());
		}

		protected override void WndProc(ref Message message)
		{
			int eventType = message.WParam.ToInt32();
			if (message.Msg == WmPowerBroadcast &&
				(eventType == PbtApmPowerStatusChange || eventType == PbtApmResumeSuspend || eventType == PbtApmResumeAutomatic))
			{
				refresh();
			}
			base.WndProc(ref message);
		}

		public void Dispose() => DestroyHandle();
	}

	private readonly Timer timer = new Timer { Interval = 2000 };

	private readonly PowerNotificationWindow notifications;

	private bool lowWarningShown;

	private bool readErrorLogged;

	/// <summary>The warning on screen, refreshed with each reading so its figure never goes stale.</summary>
	private Form openDialog;

	private Label openText;

	private PictureBox openPicture;

	private Func<BatteryStatus, string> openMessage;

	public BatteryMonitor()
	{
		timer.Tick += (sender, e) => Update();
		notifications = new PowerNotificationWindow(Update);
	}

	internal static bool ShouldWarn(BatteryStatus status, ref bool shown)
	{
		if (status.HasBattery && status.Percent > BatteryStatus.LowPercent)
		{
			shown = false;
		}
		if (!status.IsLow || shown)
		{
			return false;
		}
		shown = true;
		return true;
	}

	/// <summary>The startup warning. If a charger is connected while it is open, it says so.</summary>
	internal static string DisconnectedMessage(BatteryStatus status) => status.OnBattery
		? "This laptop is running on battery with no AC power connected.\n\n" + status.Description +
			"\n\nConnect a charger before starting an acquisition. Loss of power can interrupt acquisition or verification."
		: "AC power is now connected.\n\n" + status.Description;

	/// <summary>The low-battery warning, with the current figure.</summary>
	internal static string LowMessage(BatteryStatus status) => "Battery remaining: " + status.Percent + "%.\n\n" + (status.OnBattery
		? "Connect AC power now to avoid interrupting acquisition or verification."
		: "AC power is now connected.");

	public void Start()
	{
		// Running before the startup warning opens, so that warning updates too.
		timer.Start();
		try
		{
			BatteryStatus status = BatteryStatus.Read();
			if (status.HasBattery && status.OnBattery)
			{
				ShowWarning(DisconnectedMessage, "GeckoFE - charger disconnected", status);
			}
		}
		catch (Win32Exception ex)
		{
			LogReadError(ex);
		}
		Update();
	}

	private void Update()
	{
		try
		{
			BatteryStatus status = BatteryStatus.Read();
			if (openDialog != null)
			{
				// One warning at a time. The low warning is not marked shown, so it still opens after this one closes.
				Refresh(status);
			}
			else if (ShouldWarn(status, ref lowWarningShown))
			{
				ShowWarning(LowMessage, "GeckoFE - low battery", status);
			}
		}
		catch (Win32Exception ex)
		{
			LogReadError(ex);
		}
	}

	private void LogReadError(Exception ex)
	{
		if (!readErrorLogged)
		{
			readErrorLogged = true;
			Log.Error("Battery", "Battery status could not be read.", ex);
		}
	}

	private void Refresh(BatteryStatus status)
	{
		if (openText == null || openPicture == null || openMessage == null)
		{
			return;
		}
		string message = openMessage(status);
		if (openText.Text != message)
		{
			openText.Text = message;
		}
		Image old = openPicture.Image;
		openPicture.Image = status.CreateImage(openPicture.Width, lightStroke: false);
		old?.Dispose();
	}

	private void ShowWarning(Func<BatteryStatus, string> message, string title, BatteryStatus status)
	{
		using Form dialog = new Form();
		dialog.SuspendLayout();
		Ui.Prepare(dialog, title);
		dialog.FormBorderStyle = FormBorderStyle.FixedDialog;
		dialog.MaximizeBox = false;
		dialog.MinimizeBox = false;
		dialog.AutoSize = true;
		dialog.AutoSizeMode = AutoSizeMode.GrowAndShrink;
		dialog.TopMost = true;
		TableLayoutPanel layout = new TableLayoutPanel { AutoSize = true, Padding = new Padding(20), ColumnCount = 2, RowCount = 2 };
		PictureBox picture = new PictureBox
		{
			Image = status.CreateImage(Ui.Px(dialog, 32), lightStroke: false),
			SizeMode = PictureBoxSizeMode.AutoSize,
			Margin = new Padding(0, 4, 12, 0)
		};
		Label text = Ui.Wrap(dialog, new Label { Text = message(status), Margin = new Padding(0, 4, 0, 12) }, 420);
		Button ok = Ui.Button("OK");
		ok.DialogResult = DialogResult.OK;
		ok.Anchor = AnchorStyles.Right;
		layout.Controls.Add(picture, 0, 0);
		layout.Controls.Add(text, 1, 0);
		layout.Controls.Add(ok, 1, 1);
		dialog.Controls.Add(layout);
		dialog.ResumeLayout(performLayout: false);
		dialog.AcceptButton = ok;
		Ui.CenterWhenSized(dialog);
		openDialog = dialog;
		openText = text;
		openPicture = picture;
		openMessage = message;
		try
		{
			dialog.ShowDialog(Form.ActiveForm);
		}
		finally
		{
			openDialog = null;
			openText = null;
			openPicture = null;
			openMessage = null;
			picture.Image?.Dispose();
		}
	}

	public void Dispose()
	{
		timer.Dispose();
		notifications.Dispose();
	}
}
