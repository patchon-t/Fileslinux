// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Collections.Concurrent;
using Avalonia.Media.Imaging;
using Files.App.Linux.Models;
using SkiaSharp;
using Svg.Skia;

namespace Files.App.Linux.Services;

/// <summary>
/// File icons as on Windows: a file shows the icon of the app that opens it (Excel, WPS, LibreOffice...). Uses the freedesktop.org
/// specs: shared-mime-info for the MIME type, mimeapps.list for the default app, and the icon theme for its icon. Falls back to the
/// theme's MIME type icon.
/// </summary>
public static class FileIconService
{
	private static readonly object Sync = new();
	private static readonly ConcurrentDictionary<string, Task<Bitmap?>> Cache = new();
	private static readonly SemaphoreSlim Gate = new(2);

	private static Dictionary<string, string>? _extensionToMime;
	private static Dictionary<string, string>? _aliases;
	private static Dictionary<string, string>? _genericIcons;
	private static Dictionary<string, string>? _mimeIcons;
	private static Dictionary<string, List<string>>? _defaults;
	private static AppIconTheme? _theme;

	/// <summary>Overrides the data directories (tests).</summary>
	public static IReadOnlyList<string>? DataDirsOverride { get; set; }

	/// <summary>Overrides the icon theme name (tests).</summary>
	public static string? ThemeOverride { get; set; }

	/// <summary>Forgets cached lookups, e.g. after apps were installed or defaults changed.</summary>
	public static void Reset()
	{
		lock (Sync)
		{
			_extensionToMime = null;
			_aliases = null;
			_genericIcons = null;
			_mimeIcons = null;
			_defaults = null;
			_theme = null;
		}
		Cache.Clear();
		DefaultAppCache.Clear();
		AppIconCache.Clear();
	}

	/// <summary>Pixel size used for an icon drawn at <paramref name="logicalSize"/> (rendered at 2x for HiDPI screens).</summary>
	public static int BucketFor(double logicalSize) => logicalSize switch
	{
		<= 24 => 48,
		<= 48 => 96,
		_ => 256,
	};

	/// <summary>Returns the icon if it was already loaded, otherwise null.</summary>
	public static bool TryGetCached(FileItem item, int pixelSize, out Bitmap? icon)
	{
		icon = null;
		if (KeyFor(item) is not { } key)
			return true;
		if (Cache.TryGetValue($"{key}@{pixelSize}", out var task) && task.IsCompleted)
		{
			icon = task.IsCompletedSuccessfully ? task.Result : null;
			return true;
		}
		return false;
	}

	/// <summary>Loads the icon for a file in the background. Returns null when the system has no icon for it.</summary>
	public static Task<Bitmap?> GetIconAsync(FileItem item, int pixelSize)
	{
		if (item.IsDirectory || KeyFor(item) is not { } key)
			return Task.FromResult<Bitmap?>(null);
		var path = item.FullPath;
		var isDesktopFile = item.Extension.Equals(".desktop", StringComparison.OrdinalIgnoreCase);
		return Cache.GetOrAdd($"{key}@{pixelSize}", _ => Task.Run(async () =>
		{
			await Gate.WaitAsync().ConfigureAwait(false);
			try
			{
				var file = isDesktopFile ? ResolveDesktopFileIcon(path, pixelSize) : ResolveIconFile(key, pixelSize);
				return file is null ? null : Render(file, pixelSize);
			}
			catch
			{
				return null;
			}
			finally
			{
				Gate.Release();
			}
		}));
	}

	/// <summary>Cache key: the MIME type, or the path for .desktop files (each has its own icon).</summary>
	private static string? KeyFor(FileItem item)
	{
		if (item.IsDirectory)
			return null;
		if (item.Extension.Equals(".desktop", StringComparison.OrdinalIgnoreCase))
			return "desktop:" + item.FullPath;
		return GetMimeType(item.Name);
	}

	// ---------------- MIME types ----------------

	/// <summary>MIME type for a file name from its extension (shared-mime-info globs).</summary>
	public static string? GetMimeType(string fileName)
	{
		var map = EnsureGlobs();
		var name = fileName.ToLowerInvariant();
		// Longest matching extension wins, so "archive.tar.gz" is a compressed tar rather than a gzip file.
		var dot = name.IndexOf('.');
		while (dot >= 0)
		{
			if (map.TryGetValue(name[dot..], out var mime))
				return Unalias(mime);
			dot = name.IndexOf('.', dot + 1);
		}
		return null;
	}

	private static string Unalias(string mime) => EnsureAliases().TryGetValue(mime, out var real) ? real : mime;

	private static IEnumerable<string> DataDirs()
	{
		if (DataDirsOverride is { } dirs)
			return dirs;
		var list = new List<string> { XdgPaths.DataHome };
		var env = Environment.GetEnvironmentVariable("XDG_DATA_DIRS") is { Length: > 0 } d ? d : "/usr/local/share:/usr/share";
		list.AddRange(env.Split(':', StringSplitOptions.RemoveEmptyEntries));
		list.Add(Path.Combine(XdgPaths.DataHome, "flatpak", "exports", "share"));
		list.Add("/var/lib/flatpak/exports/share");
		return list.Distinct();
	}

	private static Dictionary<string, string> EnsureGlobs()
	{
		lock (Sync)
		{
			if (_extensionToMime is not null)
				return _extensionToMime;
			var map = new Dictionary<string, string>(StringComparer.Ordinal);
			var weights = new Dictionary<string, int>(StringComparer.Ordinal);
			// Earlier directories (the user's) take precedence: read them last so they overwrite.
			foreach (var dir in DataDirs().Reverse())
			{
				var file = Path.Combine(dir, "mime", "globs2");
				if (!File.Exists(file))
					continue;
				try
				{
					foreach (var line in File.ReadLines(file))
					{
						if (line.StartsWith('#'))
							continue;
						var parts = line.Split(':');
						if (parts.Length < 3 || !int.TryParse(parts[0], out var weight))
							continue;
						var glob = parts[2];
						if (!glob.StartsWith("*.", StringComparison.Ordinal) || glob.IndexOfAny(['*', '?', '['], 1) >= 0)
							continue;
						var ext = glob[1..].ToLowerInvariant();
						if (weights.TryGetValue(ext, out var existing) && existing > weight)
							continue;
						weights[ext] = weight;
						map[ext] = parts[1];
					}
				}
				catch
				{
					// Skip unreadable files.
				}
			}
			return _extensionToMime = map;
		}
	}

	private static Dictionary<string, string> EnsureAliases()
	{
		lock (Sync)
			return _aliases ??= ReadPairs("aliases");
	}

	private static Dictionary<string, string> ReadPairs(string mimeFile, char separator = ' ')
	{
		var map = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (var dir in DataDirs().Reverse())
		{
			var file = Path.Combine(dir, "mime", mimeFile);
			if (!File.Exists(file))
				continue;
			try
			{
				foreach (var line in File.ReadLines(file))
				{
					var i = line.IndexOf(separator);
					if (i > 0)
						map[line[..i]] = line[(i + 1)..].Trim();
				}
			}
			catch
			{
			}
		}
		return map;
	}

	// ---------------- Default applications ----------------

	/// <summary>The .desktop ids registered as default for a MIME type, in mimeapps.list order of precedence.</summary>
	public static IReadOnlyList<string> GetDefaultApps(string mime)
	{
		Dictionary<string, List<string>> defaults;
		lock (Sync)
			defaults = _defaults ??= ReadMimeApps();
		return defaults.TryGetValue(mime, out var ids) ? ids : [];
	}

	private static Dictionary<string, List<string>> ReadMimeApps()
	{
		var files = new List<string> { Path.Combine(XdgPaths.ConfigHome, "mimeapps.list") };
		var desktops = (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? string.Empty).Split(':', StringSplitOptions.RemoveEmptyEntries);
		foreach (var de in desktops)
			files.Insert(0, Path.Combine(XdgPaths.ConfigHome, de.ToLowerInvariant() + "-mimeapps.list"));
		var configDirs = Environment.GetEnvironmentVariable("XDG_CONFIG_DIRS") is { Length: > 0 } c ? c : "/etc/xdg";
		files.AddRange(configDirs.Split(':', StringSplitOptions.RemoveEmptyEntries).Select(d => Path.Combine(d, "mimeapps.list")));
		files.AddRange(DataDirs().Select(d => Path.Combine(d, "applications", "mimeapps.list")));
		files.AddRange(DataDirs().Select(d => Path.Combine(d, "applications", "defaults.list")));

		var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
		foreach (var file in files.Distinct())
		{
			if (!File.Exists(file))
				continue;
			try
			{
				var inDefaults = false;
				foreach (var raw in File.ReadLines(file))
				{
					var line = raw.Trim();
					if (line.StartsWith('['))
					{
						inDefaults = line == "[Default Applications]";
						continue;
					}
					if (!inDefaults)
						continue;
					var eq = line.IndexOf('=');
					if (eq <= 0)
						continue;
					var mime = line[..eq].Trim();
					if (!result.TryGetValue(mime, out var list))
						result[mime] = list = [];
					foreach (var id in line[(eq + 1)..].Split(';', StringSplitOptions.RemoveEmptyEntries))
					{
						if (!list.Contains(id))
							list.Add(id);
					}
				}
			}
			catch
			{
			}
		}
		return result;
	}

	/// <summary>The app that opens files of this MIME type: the default app, otherwise the first installed app that supports it.</summary>
	public static DesktopApp? GetDefaultApp(string mime) => DefaultAppCache.GetOrAdd(mime, FindDefaultApp);

	private static readonly ConcurrentDictionary<string, DesktopApp?> DefaultAppCache = new();

	private static DesktopApp? FindDefaultApp(string mime)
	{
		var apps = LauncherService.GetInstalledApps();
		foreach (var id in GetDefaultApps(mime))
		{
			if (apps.FirstOrDefault(a => a.Id == id) is { } app)
				return app;
		}

		// Ask xdg-mime, which knows the desktop's own rules; that's the app xdg-open (and double-click) launches.
		if (DataDirsOverride is null && LauncherService.FindInPath("xdg-mime") is not null
			&& LauncherService.RunAndRead("xdg-mime", "query", "default", mime) is { Length: > 0 } queried
			&& apps.FirstOrDefault(a => a.Id == queried.Trim()) is { } fromXdg)
			return fromXdg;

		return apps.FirstOrDefault(a => a.MimeTypes.Contains(mime));
	}

	// ---------------- Icon lookup ----------------

	private static string? ResolveIconFile(string mime, int size)
	{
		var theme = EnsureTheme();
		if (GetDefaultApp(mime) is { Icon: { Length: > 0 } appIcon } && theme.Find(appIcon, size) is { } appFile)
			return appFile;

		// No app: use the theme's icon for the MIME type, e.g. x-office-spreadsheet.
		Dictionary<string, string> mimeIcons, generic;
		lock (Sync)
		{
			mimeIcons = _mimeIcons ??= ReadPairs("icons", ':');
			generic = _genericIcons ??= ReadPairs("generic-icons", ':');
		}
		var candidates = new List<string>();
		if (mimeIcons.TryGetValue(mime, out var named))
			candidates.Add(named);
		candidates.Add(mime.Replace('/', '-'));
		if (generic.TryGetValue(mime, out var gen))
			candidates.Add(gen);
		foreach (var name in candidates)
		{
			if (theme.Find(name, size) is { } f)
				return f;
		}
		return null;
	}

	private static readonly ConcurrentDictionary<string, Bitmap?> AppIconCache = new();

	/// <summary>The icon of an installed app (for "Open with" menus), or null when the theme has none.</summary>
	public static Bitmap? GetAppIcon(DesktopApp app, int pixelSize)
	{
		if (string.IsNullOrEmpty(app.Icon))
			return null;
		return AppIconCache.GetOrAdd(app.Icon + "|" + pixelSize, _ =>
		{
			try
			{
				var file = Path.IsPathRooted(app.Icon) ? (File.Exists(app.Icon) ? app.Icon : null) : EnsureTheme().Find(app.Icon, pixelSize);
				return file is null ? null : Render(file, pixelSize);
			}
			catch
			{
				return null;
			}
		});
	}

	private static string? ResolveDesktopFileIcon(string path, int size)
	{
		var app = LauncherService.ParseDesktopFile(path, Path.GetFileName(path));
		return app?.Icon is { Length: > 0 } icon ? EnsureTheme().Find(icon, size) : null;
	}

	private static AppIconTheme EnsureTheme()
	{
		lock (Sync)
			return _theme ??= new AppIconTheme(ThemeOverride ?? CurrentThemeName(), DataDirs().ToList());
	}

	private static string CurrentThemeName()
	{
		if (Environment.GetEnvironmentVariable("FILES_ICON_THEME") is { Length: > 0 } env)
			return env;
		foreach (var file in new[] { Path.Combine(XdgPaths.ConfigHome, "gtk-4.0", "settings.ini"), Path.Combine(XdgPaths.ConfigHome, "gtk-3.0", "settings.ini") })
		{
			try
			{
				if (File.Exists(file) && File.ReadLines(file).FirstOrDefault(l => l.TrimStart().StartsWith("gtk-icon-theme-name", StringComparison.Ordinal)) is { } line)
					return line[(line.IndexOf('=') + 1)..].Trim().Trim('"');
			}
			catch
			{
			}
		}
		try
		{
			if (LauncherService.FindInPath("gsettings") is not null
				&& LauncherService.RunAndRead("gsettings", "get", "org.gnome.desktop.interface", "icon-theme") is { Length: > 0 } g)
				return g.Trim().Trim('\'');
		}
		catch
		{
		}
		try
		{
			var kde = Path.Combine(XdgPaths.ConfigHome, "kdeglobals");
			if (File.Exists(kde) && File.ReadLines(kde).FirstOrDefault(l => l.StartsWith("Theme=", StringComparison.Ordinal)) is { } line)
				return line[6..].Trim();
		}
		catch
		{
		}
		return "hicolor";
	}

	// ---------------- Rendering ----------------

	private static Bitmap? Render(string file, int size)
	{
		if (file.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".svgz", StringComparison.OrdinalIgnoreCase))
			return RenderSvg(file, size);
		using var stream = File.OpenRead(file);
		return Bitmap.DecodeToWidth(stream, size, BitmapInterpolationMode.HighQuality);
	}

	private static Bitmap? RenderSvg(string file, int size)
	{
		using var svg = new SKSvg();
		if (svg.Load(file) is not { } picture)
			return null;
		var bounds = picture.CullRect;
		if (bounds.Width <= 0 || bounds.Height <= 0)
			return null;
		using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
		var canvas = surface.Canvas;
		canvas.Clear(SKColors.Transparent);
		var scale = Math.Min(size / bounds.Width, size / bounds.Height);
		canvas.Translate((size - bounds.Width * scale) / 2, (size - bounds.Height * scale) / 2);
		canvas.Scale(scale);
		canvas.Translate(-bounds.Left, -bounds.Top);
		canvas.DrawPicture(picture);
		canvas.Flush();
		using var image = surface.Snapshot();
		using var data = image.Encode(SKEncodedImageFormat.Png, 100);
		using var ms = new MemoryStream();
		data.SaveTo(ms);
		ms.Position = 0;
		return new Bitmap(ms);
	}
}

/// <summary>A freedesktop.org icon theme with its parents (Icon Theme Specification).</summary>
internal sealed class AppIconTheme
{
	private sealed record ThemeDir(string Path, int Size, int MinSize, int MaxSize, string Type, int Threshold, int Scale);

	private readonly List<(string Name, List<ThemeDir> Dirs)> _chain = [];
	private readonly List<string> _pixmapDirs = [];
	private readonly ConcurrentDictionary<string, string?> _found = new();

	public AppIconTheme(string name, IReadOnlyList<string> dataDirs)
	{
		var baseDirs = new List<string> { System.IO.Path.Combine(XdgPaths.Home, ".icons") };
		baseDirs.AddRange(dataDirs.Select(d => System.IO.Path.Combine(d, "icons")));
		_pixmapDirs.AddRange(dataDirs.Select(d => System.IO.Path.Combine(d, "pixmaps")));
		_pixmapDirs.Add("/usr/share/pixmaps");

		var visited = new HashSet<string>(StringComparer.Ordinal);
		var queue = new Queue<string>();
		queue.Enqueue(name);
		while (queue.Count > 0)
		{
			var theme = queue.Dequeue();
			if (!visited.Add(theme))
				continue;
			var (dirs, inherits) = Load(theme, baseDirs);
			if (dirs.Count > 0)
				_chain.Add((theme, dirs));
			foreach (var parent in inherits)
				queue.Enqueue(parent);
		}
		// hicolor is the spec's fallback; Adwaita (or Breeze) adds MIME type icons that hicolor lacks.
		foreach (var fallback in new[] { "hicolor", "Adwaita", "breeze" })
		{
			if (!visited.Add(fallback))
				continue;
			var (dirs, _) = Load(fallback, baseDirs);
			if (dirs.Count > 0)
				_chain.Add((fallback, dirs));
		}
	}

	private static (List<ThemeDir> Dirs, List<string> Inherits) Load(string theme, List<string> baseDirs)
	{
		var dirs = new List<ThemeDir>();
		var inherits = new List<string>();

		// The index.theme only needs to exist in one base directory; its directories apply to all of them
		// (e.g. ~/.local/share/icons/hicolor holds icons of apps installed for the user, without an index).
		var index = baseDirs.Select(b => System.IO.Path.Combine(b, theme, "index.theme")).FirstOrDefault(File.Exists);
		if (index is null)
			return (dirs, inherits);
		try
		{
			var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
			Dictionary<string, string>? current = null;
			foreach (var raw in File.ReadLines(index))
			{
				var line = raw.Trim();
				if (line.StartsWith('[') && line.EndsWith(']'))
				{
					current = sections[line[1..^1]] = new Dictionary<string, string>(StringComparer.Ordinal);
					continue;
				}
				var eq = line.IndexOf('=');
				if (current is not null && eq > 0)
					current[line[..eq].Trim()] = line[(eq + 1)..].Trim();
			}
			if (!sections.TryGetValue("Icon Theme", out var head))
				return (dirs, inherits);
			if (head.TryGetValue("Inherits", out var inh))
				inherits.AddRange(inh.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
			var names = (head.GetValueOrDefault("Directories") ?? string.Empty) + "," + (head.GetValueOrDefault("ScaledDirectories") ?? string.Empty);
			foreach (var dirName in names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct())
			{
				if (!sections.TryGetValue(dirName, out var props))
					continue;
				int Int(string key, int fallback) => props.TryGetValue(key, out var v) && int.TryParse(v, out var n) ? n : fallback;
				var size = Int("Size", 48);
				foreach (var baseDir in baseDirs)
				{
					var path = System.IO.Path.Combine(baseDir, theme, dirName);
					if (Directory.Exists(path))
						dirs.Add(new ThemeDir(path, size, Int("MinSize", size), Int("MaxSize", size), props.GetValueOrDefault("Type") ?? "Threshold", Int("Threshold", 2), Int("Scale", 1)));
				}
			}
		}
		catch
		{
		}
		return (dirs, inherits);
	}

	/// <summary>Finds the file for an icon name (or absolute path) that best fits <paramref name="size"/> pixels.</summary>
	public string? Find(string icon, int size)
	{
		if (System.IO.Path.IsPathRooted(icon))
			return File.Exists(icon) ? icon : null;
		return _found.GetOrAdd($"{icon}@{size}", _ => Lookup(icon, size));
	}

	private string? Lookup(string icon, int size)
	{
		// Some .desktop files give the icon with an extension.
		var name = icon.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || icon.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ? icon[..^4] : icon;
		foreach (var (_, dirs) in _chain)
		{
			string? best = null;
			var bestDistance = int.MaxValue;
			foreach (var dir in dirs)
			{
				foreach (var ext in new[] { ".svg", ".png" })
				{
					var file = System.IO.Path.Combine(dir.Path, name + ext);
					if (!File.Exists(file))
						continue;
					var distance = Distance(dir, size, ext == ".svg");
					if (distance < bestDistance)
					{
						best = file;
						bestDistance = distance;
					}
				}
			}
			if (best is not null)
				return best;
		}
		foreach (var dir in _pixmapDirs)
		{
			foreach (var ext in new[] { ".svg", ".png" })
			{
				var file = System.IO.Path.Combine(dir, name + ext);
				if (File.Exists(file))
					return file;
			}
		}
		return null;
	}

	/// <summary>How far a directory's icons are from the wanted size; smaller icons are penalized (they'd be upscaled).</summary>
	private static int Distance(ThemeDir dir, int size, bool scalable)
	{
		if (scalable || dir.Type == "Scalable")
		{
			if (size >= dir.MinSize * dir.Scale && size <= dir.MaxSize * dir.Scale)
				return 0;
		}
		var actual = dir.Size * dir.Scale;
		if (scalable)
			return 1; // Vector icons look right at any size.
		return actual >= size ? actual - size : (size - actual) * 4;
	}
}
