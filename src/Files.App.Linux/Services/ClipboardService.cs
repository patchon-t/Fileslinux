// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Text;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;

namespace Files.App.Linux.Services;

/// <summary>
/// File clipboard. Keeps an in-app copy and mirrors it to the system clipboard using the
/// x-special/gnome-copied-files and text/uri-list formats, so copy/paste works with other file managers.
/// </summary>
public static class ClipboardService
{
	private static readonly DataFormat<byte[]> GnomeFormat = DataFormat.CreateBytesPlatformFormat("x-special/gnome-copied-files");
	private static readonly DataFormat<byte[]> UriListFormat = DataFormat.CreateBytesPlatformFormat("text/uri-list");

	public static IReadOnlyList<string> Paths { get; private set; } = [];

	public static bool IsCut { get; private set; }

	public static event EventHandler? Changed;

	public static IClipboard? SystemClipboard { get; set; }

	public static bool HasItems => Paths.Count > 0;

	public static async Task SetAsync(IReadOnlyList<string> paths, bool cut)
	{
		Paths = paths.ToList();
		IsCut = cut;
		Changed?.Invoke(null, EventArgs.Empty);

		if (SystemClipboard is null)
			return;
		try
		{
			var uris = paths.Select(p => new Uri(p).AbsoluteUri).ToList();
			var item = new DataTransferItem();
			item.Set(GnomeFormat, Encoding.UTF8.GetBytes((cut ? "cut" : "copy") + "\n" + string.Join("\n", uris)));
			item.Set(UriListFormat, Encoding.UTF8.GetBytes(string.Join("\r\n", uris) + "\r\n"));
			item.SetText(string.Join("\n", paths));
			var data = new DataTransfer();
			data.Add(item);
			await SystemClipboard.SetDataAsync(data);
		}
		catch
		{
			// The in-app clipboard still works.
		}
	}

	/// <summary>Reads files from the system clipboard if another app put them there; falls back to the in-app clipboard.</summary>
	public static async Task<(IReadOnlyList<string> Paths, bool Cut)> GetAsync()
	{
		if (SystemClipboard is not null)
		{
			try
			{
				var formats = await SystemClipboard.GetDataFormatsAsync();
				if (formats.Contains(GnomeFormat) && await SystemClipboard.TryGetValueAsync(GnomeFormat) is { } gnome)
				{
					if (ParseGnome(Encoding.UTF8.GetString(gnome)) is { Paths.Count: > 0 } parsed)
						return SyncFromSystem(parsed.Paths, parsed.Cut);
				}
				if (formats.Contains(UriListFormat) && await SystemClipboard.TryGetValueAsync(UriListFormat) is { } uriList)
				{
					var paths = ParseUriList(Encoding.UTF8.GetString(uriList));
					if (paths.Count > 0)
						return SyncFromSystem(paths, false);
				}
				if (formats.Contains(DataFormat.File) && await SystemClipboard.TryGetFilesAsync() is { Length: > 0 } files)
				{
					var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
					if (paths.Count > 0)
						return SyncFromSystem(paths, false);
				}
			}
			catch
			{
				// Use the in-app clipboard.
			}
		}
		return (Paths, IsCut);
	}

	private static (IReadOnlyList<string>, bool) SyncFromSystem(IReadOnlyList<string> paths, bool cut)
	{
		if (!paths.SequenceEqual(Paths) || cut != IsCut)
		{
			Paths = paths.ToList();
			IsCut = cut;
			Changed?.Invoke(null, EventArgs.Empty);
		}
		return (Paths, IsCut);
	}

	internal static (List<string> Paths, bool Cut) ParseGnome(string text)
	{
		var lines = text.Replace("\r", string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries);
		if (lines.Length == 0)
			return ([], false);
		bool cut = lines[0].Trim() == "cut";
		return (ParseUriList(string.Join("\n", lines.Skip(1))), cut);
	}

	internal static List<string> ParseUriList(string text)
	{
		var result = new List<string>();
		foreach (var line in text.Replace("\r", string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries))
		{
			var l = line.Trim();
			if (l.StartsWith('#'))
				continue;
			if (Uri.TryCreate(l, UriKind.Absolute, out var uri) && uri.IsFile)
				result.Add(uri.LocalPath);
		}
		return result;
	}

	public static void Clear()
	{
		Paths = [];
		IsCut = false;
		Changed?.Invoke(null, EventArgs.Empty);
	}

	public static async Task SetTextAsync(string text)
	{
		if (SystemClipboard is not null)
			await SystemClipboard.SetTextAsync(text);
	}
}
