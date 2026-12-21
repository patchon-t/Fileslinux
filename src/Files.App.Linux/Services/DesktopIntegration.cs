// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Diagnostics;
using System.Text;

namespace Files.App.Linux.Services;

/// <summary>
/// Makes Files the desktop's file dialog and "Show in folder" handler (Settings > Files &amp; folders), for the
/// current user only:
/// <list type="bullet">
/// <item>File dialogs: xdg-desktop-portal is told to use the Files backend for FileChooser
/// (~/.config/xdg-desktop-portal/&lt;desktop&gt;-portals.conf), keeping the desktop's own portals for everything else.
/// Firefox is told to use the portal for its file dialogs and to ask where to save downloads (user.js).</item>
/// <item>Show in folder: a D-Bus service file for org.freedesktop.FileManager1 in ~/.local/share/dbus-1/services,
/// which takes precedence over the ones that come with other file managers.</item>
/// </list>
/// </summary>
public static class DesktopIntegration
{
	public const string PortalId = "files";

	private const string FileChooserKey = "org.freedesktop.impl.portal.FileChooser";
	private const string FirefoxMarker = "// Added by Files (Settings > Files & folders > Use Files for file dialogs)";

	private static readonly string[] FirefoxPrefs =
	[
		"user_pref(\"widget.use-xdg-desktop-portal.file-picker\", 1);",
		"user_pref(\"browser.download.useDownloadDir\", false);",
	];

	internal static string DataHome => XdgPaths.DataHome;

	internal static string ConfigHome => XdgPaths.ConfigHome;

	/// <summary>The desktop's name for portals.conf (first entry of XDG_CURRENT_DESKTOP, lower case).</summary>
	internal static string? DesktopName => Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP")?.Split(':', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToLowerInvariant();

	internal static string PortalsConfPath => Path.Combine(ConfigHome, "xdg-desktop-portal", (DesktopName is { } d ? d + "-" : string.Empty) + "portals.conf");

	internal static string FileManagerServicePath => Path.Combine(DataHome, "dbus-1", "services", "org.freedesktop.FileManager1.service");

	internal static string PortalServicePath => Path.Combine(DataHome, "dbus-1", "services", DBusIntegration.PortalName + ".service");

	internal static string UserPortalFilePath => Path.Combine(DataHome, "xdg-desktop-portal", "portals", PortalId + ".portal");

	/// <summary>Whether a system-wide files.portal is installed (the .deb installs it; older portals only read that one).</summary>
	public static bool IsPortalInstalled => DataDirs().Any(d => File.Exists(Path.Combine(d, "xdg-desktop-portal", "portals", PortalId + ".portal")));

	public static bool IsFileDialogEnabled => File.Exists(PortalsConfPath) && ReadPreferred(File.ReadAllLines(PortalsConfPath)).TryGetValue(FileChooserKey, out var v) && v.Split(';').Contains(PortalId);

	public static bool IsShowInFolderEnabled => File.Exists(FileManagerServicePath) && File.ReadAllText(FileManagerServicePath).Contains("--service", StringComparison.Ordinal);

	/// <summary>The command that starts Files (the installed launcher, or this build).</summary>
	internal static string FilesCommand()
	{
		if (File.Exists("/usr/bin/files") && Environment.ProcessPath is { } exe && (exe.StartsWith("/usr/lib/files-app", StringComparison.Ordinal) || Path.GetFileName(exe) == "dotnet" && AppContext.BaseDirectory.StartsWith("/usr/lib/files-app", StringComparison.Ordinal)))
			return "/usr/bin/files";
		var process = Environment.ProcessPath ?? "files";
		if (Path.GetFileNameWithoutExtension(process) == "dotnet" && System.Reflection.Assembly.GetEntryAssembly()?.Location is { Length: > 0 } dll)
			return Quote(process) + " " + Quote(dll);
		return Quote(process);
	}

	private static string Quote(string s) => s.Contains(' ') ? "\"" + s + "\"" : s;

	// ---------------- File dialogs ----------------

	public static void SetFileDialog(bool enabled)
	{
		WriteService(PortalServicePath, DBusIntegration.PortalName, enabled);
		if (enabled)
		{
			Directory.CreateDirectory(Path.GetDirectoryName(UserPortalFilePath)!);
			File.WriteAllText(UserPortalFilePath, PortalFile());
		}

		var existing = File.Exists(PortalsConfPath) ? File.ReadAllLines(PortalsConfPath) : SystemPortalsConf();
		var updated = UpdatePortalsConf(existing, enabled, DefaultPortal());
		Directory.CreateDirectory(Path.GetDirectoryName(PortalsConfPath)!);
		File.WriteAllText(PortalsConfPath, updated);

		SetFirefox(enabled);
		RestartPortal();
	}

	internal static string PortalFile() => $"[portal]\nDBusName={DBusIntegration.PortalName}\nInterfaces={FileChooserKey};\n";

	/// <summary>
	/// Sets (or removes) the FileChooser line in a portals.conf, keeping everything else. A new file gets the
	/// desktop's default so its other portals keep working.
	/// </summary>
	internal static string UpdatePortalsConf(IReadOnlyList<string> lines, bool enabled, string? fallbackDefault)
	{
		var output = new List<string>();
		var inPreferred = false;
		var sawPreferred = false;
		var hasDefault = false;
		foreach (var line in lines)
		{
			var trimmed = line.Trim();
			if (trimmed.StartsWith('['))
			{
				if (inPreferred)
					FinishPreferred(output, enabled, hasDefault, fallbackDefault);
				inPreferred = trimmed == "[preferred]";
				sawPreferred |= inPreferred;
				output.Add(line);
				continue;
			}
			if (inPreferred && KeyOf(trimmed) is { } key)
			{
				if (key == FileChooserKey)
					continue;
				if (key == "default")
					hasDefault = true;
			}
			output.Add(line);
		}
		if (inPreferred)
			FinishPreferred(output, enabled, hasDefault, fallbackDefault);
		else if (!sawPreferred && enabled)
		{
			if (output.Count > 0 && output[^1].Length > 0)
				output.Add(string.Empty);
			output.Add("[preferred]");
			FinishPreferred(output, enabled, false, fallbackDefault);
		}
		return string.Join('\n', output).TrimEnd() + "\n";
	}

	private static void FinishPreferred(List<string> output, bool enabled, bool hasDefault, string? fallbackDefault)
	{
		// Insert before trailing blank lines of the section.
		var at = output.Count;
		while (at > 0 && output[at - 1].Trim().Length == 0)
			at--;
		if (!hasDefault && fallbackDefault is not null)
			output.Insert(at++, "default=" + fallbackDefault);
		if (enabled)
			output.Insert(at, FileChooserKey + "=" + PortalId);
	}

	private static string? KeyOf(string line)
	{
		if (line.StartsWith('#') || line.StartsWith(';'))
			return null;
		var eq = line.IndexOf('=');
		return eq > 0 ? line[..eq].Trim() : null;
	}

	internal static Dictionary<string, string> ReadPreferred(IEnumerable<string> lines)
	{
		var map = new Dictionary<string, string>();
		var inPreferred = false;
		foreach (var raw in lines)
		{
			var line = raw.Trim();
			if (line.StartsWith('['))
				inPreferred = line == "[preferred]";
			else if (inPreferred && KeyOf(line) is { } key)
				map[key] = line[(line.IndexOf('=') + 1)..].Trim();
		}
		return map;
	}

	/// <summary>The desktop's own portals.conf, to start from (so its other portals stay as they are).</summary>
	private static string[] SystemPortalsConf()
	{
		var names = DesktopName is { } d ? new[] { d + "-portals.conf", "portals.conf" } : ["portals.conf"];
		var dirs = (Environment.GetEnvironmentVariable("XDG_CONFIG_DIRS") is { Length: > 0 } c ? c.Split(':') : ["/etc/xdg"])
			.Append("/etc").Concat(DataDirs()).Select(x => Path.Combine(x, "xdg-desktop-portal"));
		foreach (var name in names)
			foreach (var dir in dirs)
				if (Path.Combine(dir, name) is var path && File.Exists(path))
					return File.ReadAllLines(path);
		return [];
	}

	private static string DefaultPortal() => DesktopName switch
	{
		"kde" => "kde",
		"gnome" or "ubuntu" or "pop" => "gnome;gtk",
		"hyprland" => "hyprland;gtk",
		"sway" or "river" or "wlroots" => "wlr;gtk",
		_ => "gtk",
	};

	private static IEnumerable<string> DataDirs()
		=> (Environment.GetEnvironmentVariable("XDG_DATA_DIRS") is { Length: > 0 } d ? d.Split(':') : ["/usr/local/share", "/usr/share"]).Where(Path.IsPathRooted);

	private static void RestartPortal()
	{
		try
		{
			Process.Start(new ProcessStartInfo("systemctl", "--user try-restart xdg-desktop-portal.service") { UseShellExecute = false })?.Dispose();
		}
		catch
		{
			// Not systemd: the change applies at the next login.
		}
	}

	// ---------------- Firefox ----------------

	/// <summary>Firefox profiles (regular, snap and flatpak installs).</summary>
	internal static IEnumerable<string> FirefoxProfiles()
	{
		var roots = new[]
		{
			Path.Combine(XdgPaths.Home, ".mozilla", "firefox"),
			Path.Combine(XdgPaths.Home, "snap", "firefox", "common", ".mozilla", "firefox"),
			Path.Combine(XdgPaths.Home, ".var", "app", "org.mozilla.firefox", ".mozilla", "firefox"),
			Path.Combine(ConfigHome, "mozilla", "firefox"),
		};
		foreach (var root in roots.Where(Directory.Exists))
			foreach (var dir in Directory.EnumerateDirectories(root))
				if (File.Exists(Path.Combine(dir, "prefs.js")))
					yield return dir;
	}

	private static void SetFirefox(bool enabled)
	{
		foreach (var profile in FirefoxProfiles())
		{
			try
			{
				var path = Path.Combine(profile, "user.js");
				var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : [];
				File.WriteAllText(path, UpdateUserJs(lines, enabled));
			}
			catch
			{
				// A profile we can't write to keeps its settings.
			}
		}
	}

	internal static string UpdateUserJs(List<string> lines, bool enabled)
	{
		lines.RemoveAll(l => l == FirefoxMarker || FirefoxPrefs.Contains(l));
		if (enabled)
		{
			lines.Add(FirefoxMarker);
			lines.AddRange(FirefoxPrefs);
		}
		return lines.Count == 0 ? string.Empty : string.Join('\n', lines) + "\n";
	}

	// ---------------- Show in folder ----------------

	public static void SetShowInFolder(bool enabled) => WriteService(FileManagerServicePath, DBusIntegration.FileManagerName, enabled);

	private static void WriteService(string path, string name, bool enabled)
	{
		if (enabled)
		{
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			var text = new StringBuilder()
				.Append("[D-BUS Service]\n")
				.Append("Name=").Append(name).Append('\n')
				.Append("Exec=").Append(FilesCommand()).Append(" --service\n")
				.ToString();
			File.WriteAllText(path, text);
		}
		else if (File.Exists(path) && File.ReadAllText(path).Contains("--service", StringComparison.Ordinal))
		{
			File.Delete(path);
		}
	}
}
