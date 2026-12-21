// Copyright (c) Files Community
// Licensed under the MIT License.

using Avalonia.Media.Imaging;
using SkiaSharp;

namespace Files.App.Linux.Services;

/// <summary>
/// The window backdrop. Mica, as on Windows 11, is the desktop wallpaper blurred so much that only its colors remain,
/// laid behind the window chrome where the wallpaper really is on screen. Acrylic is the compositor's own blur of
/// whatever is behind the window (KDE Plasma's blur effect, through Avalonia's X11 backend).
/// </summary>
public static class BackdropService
{
	/// <summary>The blurred wallpaper is built at this fraction of the screen size; it is all low frequencies anyway.</summary>
	internal const double Scale = 0.1;

	/// <summary>Blur radius (sigma) at that scale: about 80 px on the real screen.</summary>
	internal const float BlurSigma = 8f;

	private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif", ".avif", ".heic"];

	private static readonly object Gate = new();
	private static (string Key, Bitmap? Bitmap)? _cache;

	/// <summary>The wallpaper of the current desktop, or null when it can't be found or isn't a picture.</summary>
	public static string? FindWallpaper(bool dark)
	{
		var desktop = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? string.Empty;
		var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } c ? c : Path.Combine(home, ".config");
		string? found = null;

		if (desktop.Contains("KDE", StringComparison.OrdinalIgnoreCase))
		{
			var applets = Path.Combine(config, "plasma-org.kde.plasma.desktop-appletsrc");
			try
			{
				found = File.Exists(applets) ? ParseKdeWallpaper(File.ReadAllText(applets)) : null;
			}
			catch (IOException)
			{
			}
			found ??= "/usr/share/wallpapers/Next";
		}
		else if (desktop.Contains("XFCE", StringComparison.OrdinalIgnoreCase) && LauncherService.FindInPath("xfconf-query") is not null)
		{
			var keys = LauncherService.RunAndRead("xfconf-query", "-c", "xfce4-desktop", "-l");
			var key = keys?.Split('\n').FirstOrDefault(k => k.TrimEnd().EndsWith("last-image", StringComparison.Ordinal));
			if (key is not null)
				found = LauncherService.RunAndRead("xfconf-query", "-c", "xfce4-desktop", "-p", key.Trim());
		}
		else if (LauncherService.FindInPath("gsettings") is not null)
		{
			var (schema, keyName) = desktop.Contains("Cinnamon", StringComparison.OrdinalIgnoreCase) ? ("org.cinnamon.desktop.background", "picture-uri")
				: desktop.Contains("MATE", StringComparison.OrdinalIgnoreCase) ? ("org.mate.background", "picture-filename")
				: ("org.gnome.desktop.background", "picture-uri");
			if (dark && schema == "org.gnome.desktop.background")
				found = CleanUri(LauncherService.RunAndRead("gsettings", "get", schema, "picture-uri-dark"));
			found ??= CleanUri(LauncherService.RunAndRead("gsettings", "get", schema, keyName));
		}

		return ResolveImage(found, dark);
	}

	/// <summary>Reads the Image= of the first desktop's org.kde.image wallpaper.</summary>
	internal static string? ParseKdeWallpaper(string appletsrc)
	{
		var inImageSection = false;
		foreach (var raw in appletsrc.Split('\n'))
		{
			var line = raw.Trim();
			if (line.StartsWith('['))
			{
				inImageSection = line.EndsWith("[Wallpaper][org.kde.image][General]", StringComparison.Ordinal);
				continue;
			}
			if (inImageSection && line.StartsWith("Image=", StringComparison.Ordinal))
				return CleanUri(line["Image=".Length..]);
		}
		return null;
	}

	/// <summary>Turns 'file:///a%20b.jpg' (as gsettings prints it) into /a b.jpg.</summary>
	internal static string? CleanUri(string? value)
	{
		var v = value?.Trim().Trim('\'', '"');
		if (string.IsNullOrEmpty(v))
			return null;
		if (v.StartsWith("file://", StringComparison.Ordinal))
			v = Uri.UnescapeDataString(v["file://".Length..]);
		return v.StartsWith('/') ? v : null;
	}

	/// <summary>
	/// A wallpaper setting can be a picture, a KDE wallpaper package (a folder with contents/images) or a GNOME
	/// slideshow (.xml). Returns a picture file.
	/// </summary>
	internal static string? ResolveImage(string? path, bool dark)
	{
		if (string.IsNullOrEmpty(path))
			return null;
		if (Directory.Exists(path))
		{
			var images = Path.Combine(path, "contents", dark ? "images_dark" : "images");
			if (!Directory.Exists(images))
				images = Path.Combine(path, "contents", "images");
			if (!Directory.Exists(images))
				images = path;
			// Package pictures are named by resolution ("1920x1080.png"); the largest looks best.
			return Directory.EnumerateFiles(images)
				.Where(f => ImageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
				.OrderByDescending(PixelCount)
				.FirstOrDefault();
		}
		if (path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
		{
			try
			{
				var match = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(path), "<file>\\s*([^<]+?)\\s*</file>");
				return match.Success ? ResolveImage(match.Groups[1].Value, dark) : null;
			}
			catch (IOException)
			{
				return null;
			}
		}
		return File.Exists(path) && ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant()) ? path : null;
	}

	private static long PixelCount(string file)
	{
		var name = Path.GetFileNameWithoutExtension(file);
		var x = name.IndexOf('x');
		return x > 0 && long.TryParse(name[..x], out var w) && long.TryParse(name[(x + 1)..], out var h) ? w * h : 0;
	}

	/// <summary>
	/// The blurred wallpaper for a screen of the given size, built once and shared by all windows. Runs off the UI
	/// thread (finding the wallpaper can mean asking gsettings).
	/// </summary>
	public static Task<Bitmap?> GetMicaAsync(bool dark, int screenWidth, int screenHeight) => Task.Run(() =>
	{
		var wallpaper = FindWallpaper(dark);
		if (wallpaper is null)
			return null;
		var key = $"{wallpaper}|{File.GetLastWriteTimeUtc(wallpaper).Ticks}|{screenWidth}x{screenHeight}";
		lock (Gate)
		{
			if (_cache is { } cached && cached.Key == key)
				return cached.Bitmap;
		}
		var bitmap = BuildMica(wallpaper, screenWidth, screenHeight);
		lock (Gate)
			_cache = (key, bitmap);
		return bitmap;
	});

	/// <summary>Scales the picture to cover the screen (at <see cref="Scale"/>), blurs it and saturates it a little.</summary>
	internal static Bitmap? BuildMica(string path, int screenWidth, int screenHeight)
	{
		try
		{
			using var source = SKBitmap.Decode(path);
			if (source is null || source.Width == 0 || source.Height == 0)
				return null;
			var width = Math.Max(16, (int)(screenWidth * Scale));
			var height = Math.Max(16, (int)(screenHeight * Scale));
			var cover = Math.Max((double)width / source.Width, (double)height / source.Height);
			var drawW = (float)(source.Width * cover);
			var drawH = (float)(source.Height * cover);

			using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
			var canvas = surface.Canvas;
			using (var blur = SKImageFilter.CreateBlur(BlurSigma, BlurSigma, SKShaderTileMode.Clamp))
			using (var saturate = SKColorFilter.CreateColorMatrix(SaturationMatrix(1.25f)))
			using (var paint = new SKPaint { ImageFilter = blur, ColorFilter = saturate })
			using (var image = SKImage.FromBitmap(source))
			{
				var dest = SKRect.Create((width - drawW) / 2, (height - drawH) / 2, drawW, drawH);
				canvas.DrawImage(image, dest, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
			}
			using var snapshot = surface.Snapshot();
			using var data = snapshot.Encode(SKEncodedImageFormat.Png, 100);
			using var stream = new MemoryStream(data.ToArray());
			return new Bitmap(stream);
		}
		catch (Exception)
		{
			return null;
		}
	}

	private static float[] SaturationMatrix(float s)
	{
		const float r = 0.2126f, g = 0.7152f, b = 0.0722f;
		return
		[
			r * (1 - s) + s, g * (1 - s), b * (1 - s), 0, 0,
			r * (1 - s), g * (1 - s) + s, b * (1 - s), 0, 0,
			r * (1 - s), g * (1 - s), b * (1 - s) + s, 0, 0,
			0, 0, 0, 1, 0,
		];
	}
}
