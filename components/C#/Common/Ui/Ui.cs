using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace GeckoFE;

/// <summary>
/// Shared WinForms conventions. Every GeckoFE form is laid out at 96 DPI and scaled by
/// WinForms (AutoScaleMode.Dpi) to the system DPI that DisplaySetup applied at startup.
/// If Windows did not take that DPI, GeckoFE windows make up the difference themselves
/// (<see cref="FallbackScale"/>); other programs cannot be scaled this way.
/// </summary>
public static class Ui
{
	/// <summary>
	/// Extra scale for GeckoFE windows when the system DPI is below the DPI DisplaySetup chose
	/// and recorded. 1 when the system DPI already matches, or DisplaySetup has not run.
	/// </summary>
	public static readonly float FallbackScale = ComputeFallbackScale();

	/// <summary>The interface font family: Open Sans, bundled in components\fonts (SIL Open Font License).</summary>
	public const string FontName = "Open Sans";

	private static System.Drawing.Text.PrivateFontCollection privateFonts;

	/// <summary>
	/// Open Sans: installed in the GeckoFE image; elsewhere (GeckoFE Builder on the user's PC, the
	/// previews) loaded for this process only from the nearest components\fonts folder, without
	/// installing it. Segoe UI if neither is found.
	/// </summary>
	public static readonly Font Font = CreateFont(10f * FallbackScale);

	[System.Runtime.InteropServices.DllImport("gdi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
	private static extern int AddFontResourceEx(string name, uint flags, IntPtr reserved);

	private const uint FontPrivate = 0x10;

	private static Font CreateFont(float size)
	{
		Font installed = new Font(FontName, size);
		if (installed.Name == FontName)
		{
			return installed;
		}
		installed.Dispose();
		for (DirectoryInfo folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
		{
			string fonts = Path.Combine(folder.FullName, "components", "fonts");
			if (!File.Exists(Path.Combine(fonts, "OpenSans-Regular.ttf")))
			{
				continue;
			}
			try
			{
				privateFonts = new System.Drawing.Text.PrivateFontCollection();
				foreach (string file in Directory.GetFiles(fonts, "OpenSans-*.ttf"))
				{
					// GDI+ draws with the collection; WinForms text is drawn by GDI, which needs the
					// same files added privately for this process.
					privateFonts.AddFontFile(file);
					AddFontResourceEx(file, FontPrivate, IntPtr.Zero);
				}
				return new Font(privateFonts.Families[0], size);
			}
			catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is UnauthorizedAccessException)
			{
				break;
			}
		}
		return new Font("Segoe UI", size);
	}

	public static readonly Color Accent = Color.FromArgb(0, 120, 215);

	public static readonly Color Danger = Color.Firebrick;

	private static float ComputeFallbackScale()
	{
		try
		{
			int target = DisplayState.Load()?.DpiPercent ?? 0;
			using Graphics graphics = Graphics.FromHwnd(IntPtr.Zero);
			float actual = graphics.DpiX * 100f / 96f;
			return target > actual + 1 ? target / actual : 1f;
		}
		catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException || ex is System.ComponentModel.Win32Exception)
		{
			return 1f;
		}
	}

	/// <summary>Prepares a form built in code for DPI scaling. Call before adding controls.</summary>
	public static void Prepare(Form form, string title)
	{
		form.AutoScaleDimensions = new SizeF(96f, 96f);
		form.AutoScaleMode = AutoScaleMode.Dpi;
		form.Font = Font;
		form.Text = title;
		form.Icon = AppIcon(Assembly.GetEntryAssembly());
		if (FallbackScale > 1f)
		{
			// Fonts already carry the fallback scale; sizes, margins and paddings get it here.
			form.Load += (sender, e) => form.Scale(new SizeF(FallbackScale, FallbackScale));
		}
	}

	/// <summary>
	/// Wraps an auto-sized label at a 96-DPI width. WinForms does not scale MaximumSize with the
	/// form, so the width is applied once the form has been scaled to the system DPI.
	/// </summary>
	public static Label Wrap(Form form, Label label, int width)
	{
		label.AutoSize = true;
		form.Load += (sender, e) => label.MaximumSize = new Size(Px(label, width), 0);
		return label;
	}

	/// <summary>
	/// Centres an auto-sized dialog on the screen once it has its final size. CenterScreen
	/// positions the form before DPI scaling and wrapping (<see cref="Wrap"/>) change its size.
	/// Call after the form's controls are added.
	/// </summary>
	public static void CenterWhenSized(Form form)
	{
		form.StartPosition = FormStartPosition.Manual;
		form.Load += (sender, e) =>
		{
			form.PerformLayout();
			Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
			form.Location = new Point(area.Left + Math.Max(0, (area.Width - form.Width) / 2), area.Top + Math.Max(0, (area.Height - form.Height) / 2));
		};
	}

	/// <summary>
	/// Gives a resizable dialog its size in 96-DPI units, applied once it has a window, so it is
	/// right at any scale (a size set in the constructor is not reliably DPI-scaled), kept within
	/// the screen and centred on it.
	/// </summary>
	public static void SizeDialog(Form form, int width, int height, int minimumWidth, int minimumHeight)
	{
		form.StartPosition = FormStartPosition.Manual;
		form.Load += (sender, e) =>
		{
			Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
			form.MinimumSize = new Size(Math.Min(Px(form, minimumWidth), area.Width), Math.Min(Px(form, minimumHeight), area.Height));
			form.ClientSize = new Size(Px(form, width), Px(form, height));
			form.Size = new Size(Math.Min(form.Width, area.Width), Math.Min(form.Height, area.Height));
			form.Location = new Point(area.Left + (area.Width - form.Width) / 2, area.Top + (area.Height - form.Height) / 2);
		};
	}

	/// <summary>Scales a 96-DPI pixel value for owner-drawn content.</summary>
	public static int Px(Control control, int value)
	{
		return (int)Math.Round(value * control.DeviceDpi / 96.0 * FallbackScale);
	}

	/// <summary>The icon embedded in an assembly as "app.ico", or the default application icon.</summary>
	public static Icon AppIcon(Assembly assembly)
	{
		using Stream stream = assembly?.GetManifestResourceStream("app.ico");
		if (stream == null)
		{
			return SystemIcons.Application;
		}
		try
		{
			using Icon icon = new Icon(stream);
			return (Icon)icon.Clone();
		}
		catch (Exception ex) when (ex is ArgumentException || ex is System.Runtime.InteropServices.ExternalException)
		{
			// WinPE may not decode every icon format; a window must still open.
			Log.Error("Ui", "The application icon could not be loaded.", ex);
			return SystemIcons.Application;
		}
	}

	/// <summary>Keeps a form within the working area of the screen it is on.</summary>
	public static void FitToScreen(Form form)
	{
		Rectangle area = Screen.FromControl(form).WorkingArea;
		form.MinimumSize = new Size(Math.Min(form.MinimumSize.Width, area.Width), Math.Min(form.MinimumSize.Height, area.Height));
		form.Size = new Size(Math.Min(form.Width, area.Width), Math.Min(form.Height, area.Height));
	}

	/// <summary>A thin horizontal line that separates two parts of a window.</summary>
	public static Label Divider()
	{
		return new Label { BorderStyle = BorderStyle.Fixed3D, AutoSize = false, Height = 2, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 10) };
	}

	public static Button Button(string text, EventHandler click = null, Color? background = null)
	{
		Button button = new Button { Text = text, AutoSize = true, MinimumSize = new Size(120, 32), Margin = new Padding(0, 0, 8, 0) };
		if (background.HasValue)
		{
			button.BackColor = background.Value;
			button.ForeColor = Color.White;
			button.FlatStyle = FlatStyle.Flat;
			button.UseVisualStyleBackColor = false;
			// A flat button keeps its colour when disabled; grey it so it does not look clickable.
			button.EnabledChanged += (sender, e) => button.BackColor = button.Enabled ? background.Value : SystemColors.ControlDark;
		}
		if (click != null)
		{
			button.Click += click;
		}
		return button;
	}

	/// <summary>Shows a status message; problems are red, as nothing else draws attention to them.</summary>
	public static void ShowStatus(Label label, string text, bool problem = false)
	{
		label.Text = text;
		label.ForeColor = problem ? Danger : SystemColors.ControlText;
	}

	/// <summary>Shows an error dialog and records it in the session log.</summary>
	public static void ShowError(IWin32Window owner, string source, Exception ex)
	{
		Log.Error(source, ex.Message, ex);
		MessageBox.Show(owner, ex.Message, "GeckoFE - operation stopped", MessageBoxButtons.OK, MessageBoxIcon.Error);
	}
}
