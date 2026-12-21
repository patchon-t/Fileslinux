// Copyright (c) Files Community
// Licensed under the MIT License.

using SkiaSharp;

namespace Files.App.Linux.Services;

/// <summary>Archive formats offered by "Compress".</summary>
public enum ArchiveFormat
{
	Zip,
	TarGz,
	TarXz,
	SevenZip,
}

/// <summary>A place offered in "Send to".</summary>
public sealed record SendTarget(string Name, string Kind, string? Path = null, string? DeviceId = null);

/// <summary>
/// Extra file actions from the right-click menu: duplicate, links, archives, wallpaper, image rotation,
/// "Send to" (mail, Bluetooth, KDE Connect) and "Always open with".
/// </summary>
public static class FileActionsService
{
	// ---------------- Duplicate / links ----------------

	/// <summary>Where a duplicate of <paramref name="path"/> goes: "name (copy).ext", then "name (copy 2).ext"…</summary>
	public static string DuplicateName(string path)
	{
		var dir = Path.GetDirectoryName(path.TrimEnd('/')) ?? "/";
		var name = Path.GetFileName(path.TrimEnd('/'));
		string stem = name, ext = string.Empty;
		if (!Directory.Exists(path) && Path.GetExtension(name) is { Length: > 0 } e && e.Length < name.Length)
		{
			stem = Path.GetFileNameWithoutExtension(name);
			ext = e;
		}
		var candidate = Path.Combine(dir, $"{stem} (copy){ext}");
		for (int i = 2; FileOperationsService.Exists(candidate); i++)
			candidate = Path.Combine(dir, $"{stem} (copy {i}){ext}");
		return candidate;
	}

	/// <summary>Creates a symbolic link to <paramref name="target"/> in <paramref name="folder"/> ("Link to name").</summary>
	public static string CreateLink(string target, string folder)
	{
		var name = Path.GetFileName(target.TrimEnd('/'));
		var link = FileOperationsService.GetUniqueName(Path.Combine(folder, $"Link to {name}"));
		if (Directory.Exists(target))
			Directory.CreateSymbolicLink(link, target);
		else
			File.CreateSymbolicLink(link, target);
		return link;
	}

	// ---------------- Archives ----------------

	public static string Extension(ArchiveFormat format) => format switch
	{
		ArchiveFormat.TarGz => ".tar.gz",
		ArchiveFormat.TarXz => ".tar.xz",
		ArchiveFormat.SevenZip => ".7z",
		_ => ".zip",
	};

	/// <summary>True when the tool for this format is installed (ZIP is built in).</summary>
	public static bool IsAvailable(ArchiveFormat format) => format switch
	{
		ArchiveFormat.Zip => true,
		ArchiveFormat.SevenZip => SevenZip is not null,
		_ => LauncherService.FindInPath("tar") is not null,
	};

	private static string? SevenZip => LauncherService.FindInPath("7z") ?? LauncherService.FindInPath("7za") ?? LauncherService.FindInPath("7zz");

	/// <summary>Creates an archive of the given items (all in the same folder) next to them.</summary>
	public static async Task<string> CompressAsync(IReadOnlyList<string> sources, string archivePathWithoutExtension, ArchiveFormat format, CancellationToken ct = default)
	{
		var archive = FileOperationsService.GetUniqueName(archivePathWithoutExtension + Extension(format));
		if (format == ArchiveFormat.Zip)
			return await FileOperationsService.CompressToZipAsync(sources, archive, ct);

		var parent = Path.GetDirectoryName(sources[0].TrimEnd('/')) ?? "/";
		var names = sources.Select(s => Path.GetFileName(s.TrimEnd('/'))).ToList();
		var (exe, args) = format switch
		{
			ArchiveFormat.SevenZip => (SevenZip!, new List<string> { "a", "-bd", "-y", archive, "--" }),
			ArchiveFormat.TarXz => ("tar", new List<string> { "-C", parent, "-cJf", archive, "--" }),
			_ => ("tar", new List<string> { "-C", parent, "-czf", archive, "--" }),
		};
		args.AddRange(format == ArchiveFormat.SevenZip ? sources : names);
		try
		{
			var (code, _, error) = await PrintService.RunAsync(exe, args, ct);
			if (code != 0)
				throw new IOException(string.IsNullOrWhiteSpace(error) ? $"{Path.GetFileName(exe)} exited with code {code}." : error.Trim());
		}
		catch
		{
			try
			{
				File.Delete(archive);
			}
			catch
			{
			}
			throw;
		}
		return archive;
	}

	// ---------------- Images ----------------

	private static readonly HashSet<string> RotatableExtensions = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".webp", ".bmp" };

	private static readonly HashSet<string> WallpaperExtensions = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif", ".svg", ".tif", ".tiff", ".jxl", ".avif" };

	public static bool IsImage(string path) => WallpaperExtensions.Contains(Path.GetExtension(path));

	public static bool CanRotate(string path) => RotatableExtensions.Contains(Path.GetExtension(path));

	/// <summary>Rotates an image by 90° (clockwise when <paramref name="clockwise"/>) and saves it in place.</summary>
	public static Task RotateAsync(string path, bool clockwise) => Task.Run(() =>
	{
		using var source = SKBitmap.Decode(path) ?? throw new IOException($"\"{Path.GetFileName(path)}\" isn't an image Files can rotate.");
		using var rotated = new SKBitmap(source.Height, source.Width, source.ColorType, source.AlphaType);
		using (var canvas = new SKCanvas(rotated))
		{
			canvas.Translate(clockwise ? rotated.Width : 0, clockwise ? 0 : rotated.Height);
			canvas.RotateDegrees(clockwise ? 90 : -90);
			canvas.DrawBitmap(source, 0, 0);
		}
		var format = Path.GetExtension(path).ToLowerInvariant() switch
		{
			".jpg" or ".jpeg" => SKEncodedImageFormat.Jpeg,
			".webp" => SKEncodedImageFormat.Webp,
			".bmp" => SKEncodedImageFormat.Bmp,
			_ => SKEncodedImageFormat.Png,
		};
		using var image = SKImage.FromBitmap(rotated);
		using var data = image.Encode(format, 95) ?? image.Encode(SKEncodedImageFormat.Png, 100);
		// Write to a temporary file first so a failure never leaves a half-written image.
		var temp = path + ".rotating";
		using (var stream = File.Create(temp))
			data.SaveTo(stream);
		File.Move(temp, path, overwrite: true);
	});

	/// <summary>
	/// Sets the desktop background on GNOME, KDE Plasma, Cinnamon, MATE, XFCE or (as a fallback) with feh.
	/// Returns false when no supported desktop was found.
	/// </summary>
	public static bool SetWallpaper(string path)
	{
		var uri = new Uri(path).AbsoluteUri;
		var desktop = (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? string.Empty).ToUpperInvariant();

		if (desktop.Contains("KDE") && LauncherService.FindInPath("plasma-apply-wallpaperimage") is not null)
			return LauncherService.RunAndRead("plasma-apply-wallpaperimage", path) is not null;
		if (desktop.Contains("CINNAMON"))
			return LauncherService.RunAndRead("gsettings", "set", "org.cinnamon.desktop.background", "picture-uri", uri) is not null;
		if (desktop.Contains("MATE"))
			return LauncherService.RunAndRead("gsettings", "set", "org.mate.background", "picture-filename", path) is not null;
		if (desktop.Contains("XFCE") && LauncherService.FindInPath("xfconf-query") is not null)
		{
			var props = (LauncherService.RunAndRead("xfconf-query", "-c", "xfce4-desktop", "-l") ?? string.Empty)
				.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
				.Where(p => p.EndsWith("/last-image", StringComparison.Ordinal))
				.ToList();
			foreach (var p in props)
				LauncherService.RunAndRead("xfconf-query", "-c", "xfce4-desktop", "-p", p, "-s", path);
			return props.Count > 0;
		}
		if (LauncherService.FindInPath("gsettings") is not null
			&& LauncherService.RunAndRead("gsettings", "set", "org.gnome.desktop.background", "picture-uri", uri) is not null)
		{
			// GNOME 42+ keeps a separate picture for dark style.
			LauncherService.RunAndRead("gsettings", "set", "org.gnome.desktop.background", "picture-uri-dark", uri);
			return true;
		}
		if (LauncherService.FindInPath("feh") is not null)
			return LauncherService.RunAndRead("feh", "--bg-fill", path) is not null;
		return false;
	}

	// ---------------- Send to ----------------

	/// <summary>"Send to" targets that are available on this system.</summary>
	public static IReadOnlyList<SendTarget> GetSendTargets()
	{
		var targets = new List<SendTarget>
		{
			new(Loc.Get("Desktop", "Desktop") + " (" + Loc.Get("CreateShortcut", "Create shortcut").ToLowerInvariant() + ")", "desktop", XdgPaths.GetUserDir("DESKTOP")),
			new(Loc.Get("Documents", "Documents"), "folder", XdgPaths.GetUserDir("DOCUMENTS")),
		};
		if (LauncherService.FindInPath("xdg-email") is not null)
			targets.Add(new("Mail recipient", "mail"));
		if (LauncherService.FindInPath("bluetooth-sendto") is not null)
			targets.Add(new("Bluetooth device", "bluetooth"));
		foreach (var (id, name) in GetKdeConnectDevices())
			targets.Add(new($"{name} (KDE Connect)", "kdeconnect", DeviceId: id));
		foreach (var drive in MountService.GetDrives().Where(d => d.IsRemovable))
			targets.Add(new(drive.Name, "drive", drive.MountPoint));
		return targets;
	}

	/// <summary>Reachable KDE Connect devices from "kdeconnect-cli -a --id-name-only" (lines "ID NAME").</summary>
	internal static IReadOnlyList<(string Id, string Name)> GetKdeConnectDevices()
	{
		if (LauncherService.FindInPath("kdeconnect-cli") is null)
			return [];
		return ParseKdeConnectDevices(LauncherService.RunAndRead("kdeconnect-cli", "-a", "--id-name-only"));
	}

	internal static IReadOnlyList<(string Id, string Name)> ParseKdeConnectDevices(string? output)
	{
		var result = new List<(string, string)>();
		foreach (var line in (output ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			var space = line.IndexOf(' ');
			if (space > 0 && !line.Contains("devices found", StringComparison.OrdinalIgnoreCase))
				result.Add((line[..space], line[(space + 1)..].Trim()));
		}
		return result;
	}

	/// <summary>Sends files to a mail, Bluetooth or KDE Connect target (folders and drives are copies, done by the caller).</summary>
	public static void Send(SendTarget target, IReadOnlyList<string> files)
	{
		switch (target.Kind)
		{
			case "mail":
				LauncherService.Run(["xdg-email", .. files.SelectMany(f => new[] { "--attach", f })], XdgPaths.Home);
				break;
			case "bluetooth":
				LauncherService.Run(["bluetooth-sendto", .. files], XdgPaths.Home);
				break;
			case "kdeconnect":
				foreach (var f in files)
					LauncherService.Run(["kdeconnect-cli", "-d", target.DeviceId!, "--share", f], XdgPaths.Home);
				break;
		}
	}

	// ---------------- Default apps ----------------

	/// <summary>Makes <paramref name="app"/> the default for the MIME type (xdg-mime default).</summary>
	public static bool SetDefaultApp(DesktopApp app, string mime)
	{
		if (LauncherService.RunAndRead("xdg-mime", "default", app.Id, mime) is null)
			return false;
		FileIconService.Reset();
		return true;
	}

	/// <summary>Apps that can open every one of the files (the default app for the first file comes first).</summary>
	public static IReadOnlyList<DesktopApp> AppsForAll(IReadOnlyList<string> files)
	{
		if (files.Count == 0)
			return [];
		IEnumerable<DesktopApp> apps = LauncherService.GetAppsFor(files[0]);
		foreach (var f in files.Skip(1))
		{
			var ids = LauncherService.GetAppsFor(f).Select(a => a.Id).ToHashSet();
			apps = apps.Where(a => ids.Contains(a.Id));
		}
		var list = apps.ToList();
		if (FileIconService.GetMimeType(Path.GetFileName(files[0])) is { } mime && FileIconService.GetDefaultApp(mime) is { } def)
		{
			var index = list.FindIndex(a => a.Id == def.Id);
			if (index > 0)
			{
				list.RemoveAt(index);
				list.Insert(0, def);
			}
		}
		return list;
	}
}
