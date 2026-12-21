// Copyright (c) Files Community
// Licensed under the MIT License.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;

namespace Files.App.Linux.Services;

/// <summary>A named accent color offered in Settings.</summary>
public sealed record AccentPreset(string Name, Color Color);

/// <summary>The shades derived from one accent color, like Windows' SystemAccentColorLight1-3 / Dark1-3.</summary>
public sealed record AccentShades(Color Accent, Color Light1, Color Light2, Color Light3, Color Dark1, Color Dark2, Color Dark3)
{
	/// <summary>Accent for text and icons on a light background (dark enough to read).</summary>
	public Color OnLight => AccentService.Luminance(Dark1) > 0.3 ? Dark2 : Dark1;

	/// <summary>Accent for text and icons on a dark background (light enough to read).</summary>
	public Color OnDark => AccentService.Luminance(Light2) < 0.35 ? Light3 : Light2;
}

/// <summary>
/// The app's accent color: the desktop's (KDE <c>kdeglobals</c>, GNOME <c>accent-color</c>) or one chosen in Settings.
/// It colors selection, the sidebar pill, filled icons, buttons, check boxes and progress bars.
/// </summary>
public static class AccentService
{
	/// <summary>The Windows 11 accent palette.</summary>
	public static readonly IReadOnlyList<AccentPreset> Presets =
	[
		new("Blue", Color.Parse("#0078D4")),
		new("Teal", Color.Parse("#038387")),
		new("Green", Color.Parse("#107C10")),
		new("Lime", Color.Parse("#6B9E1F")),
		new("Yellow", Color.Parse("#FFB900")),
		new("Orange", Color.Parse("#F7630C")),
		new("Red", Color.Parse("#E81123")),
		new("Pink", Color.Parse("#E3008C")),
		new("Purple", Color.Parse("#8764B8")),
		new("Graphite", Color.Parse("#68768A")),
	];

	// libadwaita accent colors (GNOME 47+ "accent-color").
	private static readonly Dictionary<string, string> GnomeAccents = new(StringComparer.OrdinalIgnoreCase)
	{
		["blue"] = "#3584E4",
		["teal"] = "#2190A4",
		["green"] = "#3A944A",
		["yellow"] = "#C88800",
		["orange"] = "#ED5B00",
		["red"] = "#E62D42",
		["pink"] = "#D56199",
		["purple"] = "#9141AC",
		["slate"] = "#6F8396",
	};

	private static readonly string[] ThemedKeys =
	[
		"App.Theme.AccentBrush", "App.Theme.SelectedItemBrush", "App.Theme.SelectedItemHoverBrush",
		"App.Theme.MarqueeFillBrush", "App.Theme.DriveFillBrush",
	];

	private static readonly string[] FluentKeys =
	[
		"SystemAccentColor", "SystemAccentColorLight1", "SystemAccentColorLight2", "SystemAccentColorLight3",
		"SystemAccentColorDark1", "SystemAccentColorDark2", "SystemAccentColorDark3",
	];

	private static Dictionary<(ThemeVariant, string), object?>? _defaults;

	/// <summary>The accent in use now (null: the built-in Windows blue).</summary>
	public static Color? Current { get; private set; }

	/// <summary>Parses "#RRGGBB" / "RRGGBB" / "#AARRGGBB" (alpha is dropped).</summary>
	public static bool TryParse(string? text, out Color color)
	{
		color = default;
		if (string.IsNullOrWhiteSpace(text))
			return false;
		var t = text.Trim();
		if (!t.StartsWith('#'))
			t = "#" + t;
		if (t.Length is not (7 or 9) || !Color.TryParse(t, out var parsed))
			return false;
		color = Color.FromRgb(parsed.R, parsed.G, parsed.B);
		return true;
	}

	public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

	/// <summary>The color for a setting: a hex value, or the desktop's accent when null.</summary>
	public static Color? Resolve(string? setting) => setting is null ? SystemAccent() : TryParse(setting, out var c) ? c : null;

	/// <summary>The desktop's accent color, if it has one.</summary>
	public static Color? SystemAccent()
	{
		var desktop = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? string.Empty;
		if (desktop.Contains("KDE", StringComparison.OrdinalIgnoreCase))
		{
			var path = Path.Combine(XdgConfigHome(), "kdeglobals");
			try
			{
				if (File.Exists(path) && ParseKdeAccent(File.ReadAllText(path)) is { } kde)
					return kde;
			}
			catch (IOException)
			{
			}
		}
		if ((desktop.Contains("GNOME", StringComparison.OrdinalIgnoreCase) || desktop.Contains("Unity", StringComparison.OrdinalIgnoreCase))
			&& LauncherService.FindInPath("gsettings") is not null)
			return ParseGnomeAccent(LauncherService.RunAndRead("gsettings", "get", "org.gnome.desktop.interface", "accent-color"));
		return null;
	}

	private static string XdgConfigHome() =>
		Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } c ? c : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");

	/// <summary>Reads [General] AccentColor, else [Colors:Selection] BackgroundNormal ("r,g,b") from kdeglobals.</summary>
	internal static Color? ParseKdeAccent(string kdeglobals)
	{
		string? section = null;
		string? accent = null, selection = null;
		foreach (var raw in kdeglobals.Split('\n'))
		{
			var line = raw.Trim();
			if (line.StartsWith('['))
			{
				section = line;
				continue;
			}
			var eq = line.IndexOf('=');
			if (eq < 0)
				continue;
			var key = line[..eq].Trim();
			var value = line[(eq + 1)..].Trim();
			if (section == "[General]" && key == "AccentColor")
				accent = value;
			else if (section == "[Colors:Selection]" && key == "BackgroundNormal")
				selection = value;
		}
		return ParseRgb(accent) ?? ParseRgb(selection);
	}

	private static Color? ParseRgb(string? value)
	{
		if (string.IsNullOrWhiteSpace(value))
			return null;
		if (value.StartsWith('#'))
			return TryParse(value, out var hex) ? hex : null;
		var parts = value.Split(',');
		if (parts.Length < 3)
			return null;
		var bytes = new byte[3];
		for (int i = 0; i < 3; i++)
		{
			if (!byte.TryParse(parts[i].Trim(), out bytes[i]))
				return null;
		}
		return Color.FromRgb(bytes[0], bytes[1], bytes[2]);
	}

	internal static Color? ParseGnomeAccent(string? gsettingsOutput)
	{
		var name = gsettingsOutput?.Trim().Trim('\'', '"');
		return name is not null && GnomeAccents.TryGetValue(name, out var hex) ? Color.Parse(hex) : null;
	}

	/// <summary>Relative luminance (0 = black, 1 = white).</summary>
	public static double Luminance(Color c)
	{
		static double Channel(byte v)
		{
			var s = v / 255.0;
			return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
		}
		return (0.2126 * Channel(c.R)) + (0.7152 * Channel(c.G)) + (0.0722 * Channel(c.B));
	}

	private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
		(byte)Math.Round(a.R + ((b.R - a.R) * t)),
		(byte)Math.Round(a.G + ((b.G - a.G) * t)),
		(byte)Math.Round(a.B + ((b.B - a.B) * t)));

	/// <summary>Lighter and darker shades of an accent, the way Windows derives them.</summary>
	public static AccentShades Shades(Color accent) => new(
		accent,
		Mix(accent, Colors.White, 0.2), Mix(accent, Colors.White, 0.4), Mix(accent, Colors.White, 0.6),
		Mix(accent, Colors.Black, 0.15), Mix(accent, Colors.Black, 0.3), Mix(accent, Colors.Black, 0.45));

	private static IBrush Brush(Color c, byte alpha = 255) => new ImmutableSolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));

	/// <summary>Applies the accent for a setting value (null = the desktop's). Without one the built-in blue stays.</summary>
	public static void Apply(string? setting) => Apply(Resolve(setting));

	public static void Apply(Color? accent)
	{
		if (Application.Current is not { } app)
			return;
		var resources = app.Resources;
		var light = resources.ThemeDictionaries.TryGetValue(ThemeVariant.Light, out var l) ? l as IResourceDictionary : null;
		var dark = resources.ThemeDictionaries.TryGetValue(ThemeVariant.Dark, out var d) ? d as IResourceDictionary : null;
		if (light is null || dark is null)
			return;

		if (_defaults is null)
		{
			_defaults = [];
			foreach (var key in ThemedKeys)
			{
				_defaults[(ThemeVariant.Light, key)] = light.TryGetValue(key, out var lv) ? lv : null;
				_defaults[(ThemeVariant.Dark, key)] = dark.TryGetValue(key, out var dv) ? dv : null;
			}
		}

		Current = accent;
		if (accent is not { } color)
		{
			foreach (var key in ThemedKeys)
			{
				light[key] = _defaults[(ThemeVariant.Light, key)];
				dark[key] = _defaults[(ThemeVariant.Dark, key)];
			}
			foreach (var key in FluentKeys)
				resources.Remove(key);
			return;
		}

		var s = Shades(color);
		light["App.Theme.AccentBrush"] = Brush(s.OnLight);
		light["App.Theme.SelectedItemBrush"] = Brush(s.Accent, 0x1F);
		light["App.Theme.SelectedItemHoverBrush"] = Brush(s.Accent, 0x2B);
		light["App.Theme.MarqueeFillBrush"] = Brush(s.Accent, 0x26);
		light["App.Theme.DriveFillBrush"] = Brush(s.Accent);
		dark["App.Theme.AccentBrush"] = Brush(s.OnDark);
		dark["App.Theme.SelectedItemBrush"] = Brush(s.OnDark, 0x33);
		dark["App.Theme.SelectedItemHoverBrush"] = Brush(s.OnDark, 0x40);
		dark["App.Theme.MarqueeFillBrush"] = Brush(s.OnDark, 0x26);
		dark["App.Theme.DriveFillBrush"] = Brush(s.Dark1);

		// Fluent controls (accent buttons, check boxes, toggle switches, progress bars) read these.
		resources["SystemAccentColor"] = s.Accent;
		resources["SystemAccentColorLight1"] = s.Light1;
		resources["SystemAccentColorLight2"] = s.OnDark;
		resources["SystemAccentColorLight3"] = s.Light3;
		resources["SystemAccentColorDark1"] = s.OnLight;
		resources["SystemAccentColorDark2"] = s.Dark2;
		resources["SystemAccentColorDark3"] = s.Dark3;
	}
}
