using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static GeckoFE.ShellNative;

namespace GeckoFE;

/// <summary>
/// The taskbar: Shut down and Screenshot at the left, a button per application window, then battery and clock. It
/// reserves its strip of the screen as the work-area boundary, so maximised windows stop above it.
/// </summary>
internal sealed class TaskbarForm : Form
{
	private const int HotKeyExplorer = 1;

	private const int HotKeyScreenshot = 2;

	private static readonly Color Background = Color.FromArgb(32, 32, 32);

	private static readonly Color ActiveButton = Color.FromArgb(70, 70, 70);

	private readonly FlowLayoutPanel windowButtons = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty, Padding = new Padding(4, 3, 4, 3) };

	private readonly PictureBox battery = new PictureBox { SizeMode = PictureBoxSizeMode.CenterImage, Anchor = AnchorStyles.None, Margin = new Padding(6, 0, 6, 0) };

	private readonly Button shutDown = new Button { FlatStyle = FlatStyle.Flat, Dock = DockStyle.Fill, Margin = Padding.Empty, AccessibleName = "Shut down" };

	private readonly Button screenshot = new Button { FlatStyle = FlatStyle.Flat, Dock = DockStyle.Fill, Margin = Padding.Empty, AccessibleName = "Screenshot" };

	/// <summary>Separates Shut down from the window buttons; sized in OnLoad.</summary>
	private readonly Panel divider = new Panel { BackColor = Color.FromArgb(110, 110, 110), Dock = DockStyle.Fill };

	private readonly Label clock = new Label { ForeColor = Color.White, AutoSize = true, TextAlign = ContentAlignment.MiddleCenter, Anchor = AnchorStyles.None, Margin = new Padding(6, 0, 10, 0) };

	private readonly ToolTip tips = new ToolTip();

	private readonly Timer windowsTimer = new Timer { Interval = 500 };

	private readonly Timer clockTimer = new Timer { Interval = 1000 };

	/// <summary>The taskbar's height at 96 DPI.</summary>
	public const int BarHeight = 44;

	private readonly Dictionary<IntPtr, TaskButton> buttons = new Dictionary<IntPtr, TaskButton>();

	/// <summary>Buttons showing the window's own icon rather than the program file's.</summary>
	private readonly HashSet<IntPtr> windowIcons = new HashSet<IntPtr>();

	private Size startupScreen;

	private bool displayChanging;

	public TaskbarForm()
	{
		SuspendLayout();
		Ui.Prepare(this, "GeckoFE taskbar");
		FormBorderStyle = FormBorderStyle.None;
		ShowInTaskbar = false;
		TopMost = true;
		StartPosition = FormStartPosition.Manual;
		BackColor = Background;
		shutDown.FlatAppearance.BorderSize = 0;
		shutDown.FlatAppearance.MouseOverBackColor = ActiveButton;
		shutDown.Click += (s, e) => Launch(Shortcut.ShutDown);
		tips.SetToolTip(shutDown, "Shut down (asks for confirmation first)");
		screenshot.FlatAppearance.BorderSize = 0;
		screenshot.FlatAppearance.MouseOverBackColor = ActiveButton;
		screenshot.Click += (s, e) => Screenshot.Take(this);
		tips.SetToolTip(screenshot, "Screenshot to the destination (Print Screen)");
		TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 6, RowCount = 1, Margin = Padding.Empty, Padding = Padding.Empty };
		layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 44f)); // sized to the taskbar height in OnLoad
		layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 44f));
		layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
		layout.Controls.Add(shutDown, 0, 0);
		layout.Controls.Add(screenshot, 1, 0);
		layout.Controls.Add(divider, 2, 0);
		layout.Controls.Add(windowButtons, 3, 0);
		layout.Controls.Add(battery, 4, 0);
		layout.Controls.Add(clock, 5, 0);
		Controls.Add(layout);
		ResumeLayout(performLayout: false);
		windowsTimer.Tick += (s, e) => RefreshWindows();
		clockTimer.Tick += (s, e) => RefreshTray();
	}

	protected override CreateParams CreateParams
	{
		get
		{
			CreateParams parameters = base.CreateParams;
			parameters.ExStyle |= WsExToolWindow;
			return parameters;
		}
	}

	protected override void OnLoad(EventArgs e)
	{
		base.OnLoad(e);
		Rectangle screen = Screen.PrimaryScreen.Bounds;
		startupScreen = screen.Size;
		int height = Ui.Px(this, BarHeight);
		Bounds = new Rectangle(screen.Left, screen.Bottom - height, screen.Width, height);
		((TableLayoutPanel)shutDown.Parent).ColumnStyles[0].Width = height;
		((TableLayoutPanel)shutDown.Parent).ColumnStyles[1].Width = height;
		screenshot.Image = Screenshot.Glyph(Ui.Px(this, 22), Color.White);
		divider.Width = Math.Max(1, Ui.Px(this, 2));
		divider.Margin = new Padding(Ui.Px(this, 6), height / 5, Ui.Px(this, 6), height / 5);
		using (Icon icon = Shortcut.ShutDown.LoadIcon())
		using (Icon sized = new Icon(icon, Ui.Px(this, 24), Ui.Px(this, 24)))
		{
			shutDown.Image = sized.ToBitmap();
		}
		SetWorkArea(new Rectangle(screen.Left, screen.Top, screen.Width, screen.Height - height));
		// With no Explorer, minimised windows would otherwise collect as title-bar stubs in a corner.
		MinimizedMetrics metrics = new MinimizedMetrics { Size = System.Runtime.InteropServices.Marshal.SizeOf(typeof(MinimizedMetrics)), Arrange = ArwHide };
		SystemParametersInfo(SpiSetMinimizedMetrics, metrics.Size, ref metrics, SpifSendChange);
		if (!RegisterHotKey(Handle, HotKeyExplorer, ModWin | ModNoRepeat, (int)Keys.E))
		{
			Log.Info("Desktop", "Win+E could not be registered.");
		}
		if (!RegisterHotKey(Handle, HotKeyScreenshot, ModNoRepeat, (int)Keys.PrintScreen))
		{
			Log.Info("Desktop", "Print Screen could not be registered.");
		}
		RefreshWindows();
		RefreshTray();
		windowsTimer.Start();
		clockTimer.Start();
	}

	protected override void OnFormClosed(FormClosedEventArgs e)
	{
		UnregisterHotKey(Handle, HotKeyExplorer);
		UnregisterHotKey(Handle, HotKeyScreenshot);
		SetWorkArea(Screen.PrimaryScreen.Bounds);
		base.OnFormClosed(e);
	}

	protected override void WndProc(ref Message message)
	{
		if (message.Msg == WmHotKey && message.WParam.ToInt32() == HotKeyExplorer)
		{
			Launch(Paths.WinPEExplorer);
		}
		else if (message.Msg == WmHotKey && message.WParam.ToInt32() == HotKeyScreenshot)
		{
			Screenshot.Take(this);
		}
		else if (message.Msg == WmDisplayChange)
		{
			OnDisplayChanged();
		}
		base.WndProc(ref message);
	}

	private static void SetWorkArea(Rectangle area)
	{
		Rect rect = new Rect { Left = area.Left, Top = area.Top, Right = area.Right, Bottom = area.Bottom };
		SystemParametersInfo(SpiSetWorkArea, 0, ref rect, SpifSendChange);
	}

	/// <summary>A monitor change: re-apply the DPI policy, then exit so Disk Tool restarts the shell at the new scale.</summary>
	private void OnDisplayChanged()
	{
		if (displayChanging || Screen.PrimaryScreen.Bounds.Size == startupScreen)
		{
			return;
		}
		displayChanging = true;
		Log.Info("Desktop", "Display changed to " + Screen.PrimaryScreen.Bounds.Size + "; re-applying the DPI policy.");
		try
		{
			using Process setup = Process.Start(new ProcessStartInfo(Paths.DisplaySetup, "/dpi-only") { UseShellExecute = false });
			setup?.WaitForExit(20000);
		}
		catch (Win32Exception ex)
		{
			Log.Error("Desktop", "DisplaySetup could not be run.", ex);
		}
		Application.Exit();
	}

	private void RefreshWindows()
	{
		List<TaskWindow> windows = WindowList.Current();
		IntPtr foreground = GetForegroundWindow();
		foreach (IntPtr gone in buttons.Keys.Where(handle => windows.All(w => w.Handle != handle)).ToList())
		{
			buttons[gone].Dispose();
			buttons.Remove(gone);
			windowIcons.Remove(gone);
		}
		// Share the strip between the buttons (at most 200 px each) so none falls off the end; when
		// they get too narrow for a useful title they show only the icon, with the title as a tooltip.
		int margin = Ui.Px(this, 4);
		int available = windowButtons.ClientSize.Width - windowButtons.Padding.Horizontal;
		int iconOnly = IconSize.Width + Ui.Px(this, 16);
		int width = Math.Max(iconOnly, Math.Min(Ui.Px(this, 200), windows.Count == 0 ? 0 : available / windows.Count - margin));
		bool showTitles = width >= Ui.Px(this, 90);
		foreach (TaskWindow window in windows)
		{
			if (!buttons.TryGetValue(window.Handle, out TaskButton button))
			{
				IntPtr handle = window.Handle;
				button = new TaskButton(IconSize.Width) { Margin = new Padding(2, 0, 2, 0) };
				button.Click += (s, e) => WindowList.Toggle(handle);
				buttons[window.Handle] = button;
				windowButtons.Controls.Add(button);
			}
			// A window often sets its icon after it appears, so keep asking until it has one.
			if (!windowIcons.Contains(window.Handle))
			{
				UpdateIcon(button, window);
			}
			button.Size = new Size(width, windowButtons.ClientSize.Height - windowButtons.Padding.Vertical);
			string text = showTitles ? window.Title : "";
			if (button.Title != text)
			{
				button.Title = text;
			}
			if (tips.GetToolTip(button) != window.Title)
			{
				tips.SetToolTip(button, window.Title);
			}
			button.BackColor = window.Handle == foreground ? ActiveButton : Background;
		}
	}

	/// <summary>Window icons match the Shut down button (24 px at 100%), so they stay legible at high DPI.</summary>
	private Size IconSize => new Size(Ui.Px(this, 24), Ui.Px(this, 24));

	/// <summary>Shows the window's icon, or until it has one, the icon of the program file.</summary>
	private void UpdateIcon(TaskButton button, TaskWindow window)
	{
		string known = Shortcut.TaskbarIcon(window.ProgramPath(), window.Title);
		if (known != null)
		{
			try
			{
				using Icon file = new Icon(known, IconSize);
				button.Picture = file.ToBitmap();
				windowIcons.Add(window.Handle);
				return;
			}
			catch (Exception ex) when (ex is ArgumentException || ex is System.IO.IOException || ex is System.Runtime.InteropServices.ExternalException)
			{
				Log.Error("Desktop", "Taskbar icon could not be loaded: " + known, ex);
			}
		}
		Icon icon = window.LargestIcon();
		bool fromWindow = icon != null;
		if (!fromWindow && button.Picture != null)
		{
			return;
		}
		Icon owned = null;
		try
		{
			if (!fromWindow)
			{
				string program = window.ProgramPath();
				owned = icon = program == null ? null : Icon.ExtractAssociatedIcon(program);
			}
			if (icon == null)
			{
				return;
			}
			using Icon sized = new Icon(icon, IconSize);
			button.Picture = sized.ToBitmap();
			if (fromWindow)
			{
				windowIcons.Add(window.Handle);
			}
		}
		catch (Exception ex) when (ex is ArgumentException || ex is System.IO.IOException || ex is System.Runtime.InteropServices.ExternalException)
		{
			// The window closed or the file is unreadable; the next refresh tries again.
		}
		finally
		{
			owned?.Dispose();
		}
	}

	private void RefreshTray()
	{
		clock.Text = Clock.Text(DateTime.Now, TimeZoneInfo.Local);
		try
		{
			BatteryStatus status = BatteryStatus.Read();
			battery.Visible = status.HasBattery;
			if (status.HasBattery)
			{
				Image previous = battery.Image;
				battery.Image = status.CreateImage(Ui.Px(this, 24), lightStroke: true);
				battery.Size = battery.Image.Size;
				previous?.Dispose();
				tips.SetToolTip(battery, status.Description);
			}
		}
		catch (Win32Exception)
		{
			battery.Visible = false;
		}
	}

	private void Launch(string path)
	{
		try
		{
			Launcher.Start(path, "", System.IO.Path.GetDirectoryName(path));
		}
		catch (Win32Exception ex)
		{
			Ui.ShowError(this, "Desktop", ex);
		}
	}

	private void Launch(Shortcut shortcut)
	{
		try
		{
			shortcut.Launch();
		}
		catch (Exception ex) when (ex is InvalidOperationException || ex is Win32Exception)
		{
			Ui.ShowError(this, "Desktop", ex);
		}
	}
}
