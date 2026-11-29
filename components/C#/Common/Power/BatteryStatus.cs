using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace GeckoFE;

/// <summary>A reading of the system power state.</summary>
public readonly struct BatteryStatus
{
	[StructLayout(LayoutKind.Sequential)]
	private struct SystemPowerStatus
	{
		public byte ACLineStatus;
		public byte BatteryFlag;
		public byte BatteryLifePercent;
		public byte SystemStatusFlag;
		public uint BatteryLifeTime;
		public uint BatteryFullLifeTime;
	}

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

	private const byte BatteryFlagCharging = 8;
	private const byte BatteryFlagNoBattery = 128;
	private const byte BatteryFlagUnknown = 255;

	/// <summary>Charge at or below which the user is warned.</summary>
	public const int LowPercent = 20;

	public BatteryStatus(bool hasBattery, bool onBattery, bool pluggedIn, bool charging, int percent)
	{
		HasBattery = hasBattery;
		OnBattery = onBattery;
		PluggedIn = pluggedIn;
		Charging = charging;
		Percent = percent;
	}

	public bool HasBattery { get; }

	public bool OnBattery { get; }

	public bool PluggedIn { get; }

	public bool Charging { get; }

	/// <summary>Remaining charge, or -1 when unknown.</summary>
	public int Percent { get; }

	public bool IsLow => HasBattery && OnBattery && Percent >= 0 && Percent <= LowPercent;

	public string Description => !HasBattery ? "No battery detected" :
		(Percent < 0 ? "Battery level unknown" : "Battery " + Percent + "%") +
		(OnBattery ? " - on battery" :
		 Charging ? " - plugged in, charging" :
		 PluggedIn ? (Percent >= 95 ? " - plugged in, fully charged" : " - plugged in, not charging") :
		 " - power source unknown");

	public static BatteryStatus Read()
	{
		if (!GetSystemPowerStatus(out SystemPowerStatus native))
		{
			throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot read system battery status.");
		}
		return Interpret(native.ACLineStatus, native.BatteryFlag, native.BatteryLifePercent);
	}

	public static BatteryStatus Interpret(byte acLineStatus, byte batteryFlag, byte percent)
	{
		return new BatteryStatus(
			hasBattery: batteryFlag != BatteryFlagUnknown && (batteryFlag & BatteryFlagNoBattery) == 0,
			onBattery: acLineStatus == 0,
			pluggedIn: acLineStatus == 1,
			charging: acLineStatus == 1 && (batteryFlag & BatteryFlagCharging) != 0,
			percent: percent <= 100 ? percent : -1);
	}

	/// <summary>Draws a battery glyph; light strokes suit a dark taskbar.</summary>
	public Bitmap CreateImage(int size, bool lightStroke)
	{
		Bitmap image = new Bitmap(size, size);
		using Graphics graphics = Graphics.FromImage(image);
		graphics.SmoothingMode = SmoothingMode.AntiAlias;
		Color stroke = lightStroke ? Color.White : Color.FromArgb(64, 64, 64);
		using Pen outline = new Pen(stroke, Math.Max(1, size / 16f));
		using Brush charge = new SolidBrush(IsLow ? Color.OrangeRed : Color.LimeGreen);
		using Brush strokeBrush = new SolidBrush(stroke);
		graphics.DrawRectangle(outline, size * .08f, size * .28f, size * .75f, size * .44f);
		graphics.FillRectangle(strokeBrush, size * .85f, size * .4f, size * .08f, size * .2f);
		if (Percent >= 0)
		{
			graphics.FillRectangle(charge, size * .14f, size * .34f, size * .63f * Percent / 100f, size * .32f);
		}
		else
		{
			graphics.DrawString("?", SystemFonts.DefaultFont, strokeBrush, size * .3f, size * .25f);
		}
		if (Charging || PluggedIn)
		{
			PointF[] bolt =
			{
				new PointF(size * .57f, size * .08f), new PointF(size * .32f, size * .53f), new PointF(size * .47f, size * .53f),
				new PointF(size * .40f, size * .92f), new PointF(size * .70f, size * .42f), new PointF(size * .54f, size * .42f)
			};
			using Brush boltFill = new SolidBrush(Color.Gold);
			using Pen boltOutline = new Pen(Color.FromArgb(48, 48, 48), Math.Max(1, size / 16f));
			graphics.DrawPolygon(boltOutline, bolt);
			graphics.FillPolygon(boltFill, bolt);
		}
		return image;
	}
}
