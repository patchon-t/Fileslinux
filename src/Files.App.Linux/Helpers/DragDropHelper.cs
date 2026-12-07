// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;

namespace Files.App.Linux.Helpers;

/// <summary>
/// Builds and reads drag-and-drop payloads. Items dragged inside the app carry their paths in an in-process format;
/// items dragged to or from other apps use files (text/uri-list on X11), which Avalonia maps to XDND.
/// </summary>
public static class DragDropHelper
{
	public static readonly DataFormat<string[]> InternalPaths = DataFormat.CreateInProcessFormat<string[]>("files-app-paths");

	private static readonly DataFormat<byte[]> UriList = DataFormat.CreateBytesPlatformFormat("text/uri-list");

	private static readonly DataFormat<byte[]> GnomeIcons = DataFormat.CreateBytesPlatformFormat("x-special/gnome-icon-list");

	/// <summary>Marks a drag made with the right mouse button, so the Files window that receives it asks whether to copy or move.</summary>
	private static readonly DataFormat<byte[]> AskFormat = DataFormat.CreateBytesPlatformFormat("application/x-files-app-drag-ask");

	/// <summary>Creates the payload for a drag that starts in the app: one item per file, so other apps receive every file.</summary>
	public static async Task<DataTransfer> CreateAsync(TopLevel? topLevel, IReadOnlyList<string> paths, bool ask = false)
	{
		var data = new DataTransfer();
		var storage = topLevel?.StorageProvider;
		var first = true;
		foreach (var path in paths)
		{
			var item = new DataTransferItem();
			if (first)
			{
				item.Set(InternalPaths, paths.ToArray());
				if (ask)
					item.Set(AskFormat, [1]);
				first = false;
			}
			IStorageItem? storageItem = null;
			if (storage is not null)
			{
				try
				{
					storageItem = Directory.Exists(path)
						? await storage.TryGetFolderFromPathAsync(new Uri(path))
						: await storage.TryGetFileFromPathAsync(new Uri(path));
				}
				catch
				{
					storageItem = null;
				}
			}
			if (storageItem is not null)
				item.SetFile(storageItem);
			else
				item.SetText(path);
			data.Add(item);
		}
		return data;
	}

	/// <summary>Returns the local paths of the dropped files or folders (never their parent folders).</summary>
	public static IReadOnlyList<string> GetPaths(IDataTransfer data)
	{
		try
		{
			if (data.TryGetValue(InternalPaths) is { Length: > 0 } internalPaths)
				return internalPaths;
		}
		catch
		{
		}

		var result = new List<string>();
		try
		{
			if (data.TryGetFiles() is { Length: > 0 } files)
			{
				foreach (var f in files)
				{
					if (f.TryGetLocalPath() is { } p)
						result.Add(Normalize(p));
				}
			}
		}
		catch
		{
		}

		if (result.Count == 0)
			result.AddRange(FromBytes(data, UriList));
		if (result.Count == 0)
			result.AddRange(FromBytes(data, GnomeIcons));
		if (result.Count == 0)
		{
			try
			{
				if (data.TryGetText() is { Length: > 0 } text)
					result.AddRange(ParseText(text));
			}
			catch
			{
			}
		}
		return result.Distinct().ToList();
	}

	/// <summary>True when the drag was made with the right mouse button (in this or another Files window).</summary>
	public static bool IsAskDrag(IDataTransfer data)
	{
		try
		{
			return data.Contains(AskFormat);
		}
		catch
		{
			return false;
		}
	}

	public static bool HasPaths(IDataTransfer data)
		=> data.Contains(InternalPaths) || data.Contains(DataFormat.File) || data.Contains(UriList) || GetPaths(data).Count > 0;

	private static IEnumerable<string> FromBytes(IDataTransfer data, DataFormat<byte[]> format)
	{
		try
		{
			if (data.Contains(format) && data.TryGetValue(format) is { Length: > 0 } bytes)
				return ParseText(Encoding.UTF8.GetString(bytes));
		}
		catch
		{
		}
		return [];
	}

	/// <summary>Parses text/uri-list, gnome icon lists and plain path lists.</summary>
	internal static List<string> ParseText(string text)
	{
		var result = new List<string>();
		foreach (var raw in text.Replace("\r", string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries))
		{
			var line = raw.Trim().TrimEnd('\0');
			if (line.Length == 0 || line.StartsWith('#'))
				continue;
			// x-special/gnome-icon-list lines are "uri\r x,y\r ..." separated by tabs/CR; keep the first token.
			var token = line.Split('\t')[0];
			if (Uri.TryCreate(token, UriKind.Absolute, out var uri) && uri.IsFile)
				result.Add(Normalize(uri.LocalPath));
			else if (token.StartsWith('/') && (File.Exists(token) || Directory.Exists(token)))
				result.Add(Normalize(token));
		}
		return result;
	}

	private static string Normalize(string path) => path.Length > 1 ? path.TrimEnd('/') : path;
}
