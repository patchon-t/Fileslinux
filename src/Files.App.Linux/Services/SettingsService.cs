// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Files.App.Linux.Services;

public enum AppTheme
{
	System,
	Light,
	Dark,
}

/// <summary>What shows behind the window chrome (tabs, address bar, sidebar).</summary>
public enum BackdropKind
{
	/// <summary>A plain color.</summary>
	Solid,

	/// <summary>Windows 11 Mica: a heavily blurred, tinted copy of the desktop wallpaper.</summary>
	Mica,

	/// <summary>Windows 11 Acrylic: the compositor blurs whatever is behind the window (KDE Plasma). Falls back to Mica.</summary>
	Acrylic,
}

public enum LayoutMode
{
	Details,
	List,
	GridSmall,
	GridMedium,
	GridLarge,
}

public enum SortColumn
{
	Name,
	DateModified,
	DateCreated,
	Type,
	Size,
}

public enum StartupBehavior
{
	OpenHome,
	ContinueWhereLeftOff,
}

public enum DragDropAction
{
	/// <summary>Move within the same drive, copy to other drives.</summary>
	Automatic,
	Move,
	Copy,
	Ask,
}

public enum DropMode
{
	Auto,
	Copy,
	Move,
}

public sealed class AppSettings
{
	public AppTheme Theme { get; set; } = AppTheme.System;
	public string? Language { get; set; }
	public bool ShowHiddenItems { get; set; }
	public bool ShowFileExtensions { get; set; } = true;
	public bool ShowThumbnails { get; set; } = true;
	public bool ShowDeleteConfirmation { get; set; } = true;
	public bool ShowInfoPane { get; set; }
	/// <summary>Windows-style motion (page transitions, files arriving and leaving, menus, dialogs). On by default.</summary>
	public bool EnableAnimations { get; set; } = true;

	/// <summary>Version of the settings file; used to update settings saved by older versions (see SettingsService.Migrate).</summary>
	public int SettingsVersion { get; set; }
	/// <summary>False (default): tabs sit in the title bar with our own caption buttons, like Windows. True: use the desktop's title bar.</summary>
	public bool UseSystemTitleBar { get; set; }

	public BackdropKind Backdrop { get; set; } = BackdropKind.Mica;

	/// <summary>Accent color as #RRGGBB, or null to follow the desktop (KDE/GNOME) accent.</summary>
	public string? AccentColor { get; set; }
	/// <summary>Icon style: "builtin", "system", "theme:NAME" or "pack:ID" (see IconService).</summary>
	public string IconStyle { get; set; } = "builtin";
	public bool IsSidebarOpen { get; set; } = true;
	public double SidebarWidth { get; set; } = 240;
	public double InfoPaneWidth { get; set; } = 300;
	public double[]? DetailsColumnWidths { get; set; }
	public LayoutMode DefaultLayout { get; set; } = LayoutMode.Details;
	public SortColumn SortBy { get; set; } = SortColumn.Name;
	public bool SortDescending { get; set; }
	public bool FoldersFirst { get; set; } = true;
	public StartupBehavior Startup { get; set; } = StartupBehavior.OpenHome;
	public List<string> LastSessionTabs { get; set; } = [];
	public List<string>? PinnedFolders { get; set; }
	/// <summary>Per-folder layout and sort (see FolderViewService).</summary>
	public Dictionary<string, FolderViewSettings> FolderViews { get; set; } = new(StringComparer.Ordinal);
	public string? TerminalCommand { get; set; }

	/// <summary>Whether Files already offered to be the web browser's file dialog (asked once).</summary>
	public bool AskedBrowserIntegration { get; set; }

	/// <summary>The default file manager before Files took over, put back when the switch is turned off.</summary>
	public string? PreviousFileManager { get; set; }
	public double WindowWidth { get; set; } = 1200;
	public double WindowHeight { get; set; } = 760;
	public bool WindowMaximized { get; set; }
	public DragDropAction DragDropAction { get; set; } = DragDropAction.Automatic;
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(Dictionary<string, FolderViewSettings>))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

/// <summary>Loads and saves settings to $XDG_CONFIG_HOME/files/settings.json.</summary>
public static class SettingsService
{
	public static AppSettings Current { get; private set; } = new();

	public static event EventHandler? Changed;

	/// <summary>Overrides the config directory (used by tests).</summary>
	public static string? ConfigDirectoryOverride { get; set; }

	public static string ConfigDirectory => ConfigDirectoryOverride ?? Path.Combine(XdgPaths.ConfigHome, "files");

	public static string SettingsPath => Path.Combine(ConfigDirectory, "settings.json");

	public static void Load()
	{
		try
		{
			if (File.Exists(SettingsPath))
			{
				var json = File.ReadAllText(SettingsPath);
				Current = JsonSerializer.Deserialize(json, SettingsJsonContext.Default.AppSettings) ?? new AppSettings();
				Migrate(Current);
				return;
			}
		}
		catch
		{
			// Corrupt settings: start fresh.
		}
		Current = new AppSettings { SettingsVersion = CurrentVersion };
	}

	/// <summary>Version written by this build.</summary>
	public const int CurrentVersion = 2;

	/// <summary>
	/// Updates settings saved by an older version. Version 2: animations are on by default again (1.1.7 turned them
	/// off because files popped in when a folder opened; that effect is gone), so older settings get them back.
	/// </summary>
	internal static void Migrate(AppSettings settings)
	{
		if (settings.SettingsVersion < 2)
			settings.EnableAnimations = true;
		settings.SettingsVersion = CurrentVersion;
	}

	public static void Save()
	{
		try
		{
			Directory.CreateDirectory(ConfigDirectory);
			var tmp = SettingsPath + ".tmp";
			File.WriteAllText(tmp, JsonSerializer.Serialize(Current, SettingsJsonContext.Default.AppSettings));
			File.Move(tmp, SettingsPath, true);
		}
		catch
		{
			// Settings are best-effort.
		}
	}

	public static void NotifyChanged()
	{
		Save();
		Changed?.Invoke(null, EventArgs.Empty);
	}
}
