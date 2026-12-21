// Copyright (c) Files Community
// Licensed under the MIT License.

namespace Files.App.Linux.Services;

/// <summary>
/// The shared-mime-info file name patterns (<c>/usr/share/mime/globs2</c>), so a file dialog filter given as a MIME type
/// ("image/png", "image/*") can be matched against names.
/// </summary>
public static class MimeGlobs
{
	private static Dictionary<string, List<string>>? _byMime;

	/// <summary>The glob patterns of a MIME type; a trailing "/*" means every type of that group.</summary>
	public static IReadOnlyList<string> GlobsFor(string mime)
	{
		var map = _byMime ??= Load();
		if (mime.EndsWith("/*", StringComparison.Ordinal))
		{
			var group = mime[..^1];
			return map.Where(kv => kv.Key.StartsWith(group, StringComparison.OrdinalIgnoreCase)).SelectMany(kv => kv.Value).Distinct().ToList();
		}
		return map.TryGetValue(mime, out var globs) ? globs : [];
	}

	private static Dictionary<string, List<string>> Load()
	{
		var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
		var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		var dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } d ? d : Path.Combine(home, ".local", "share");
		var dataDirs = (Environment.GetEnvironmentVariable("XDG_DATA_DIRS") is { Length: > 0 } dd ? dd : "/usr/local/share:/usr/share").Split(':');
		foreach (var dir in dataDirs.Prepend(dataHome))
		{
			var file = Path.Combine(dir, "mime", "globs2");
			if (!File.Exists(file))
				continue;
			try
			{
				Parse(File.ReadLines(file), map);
			}
			catch (IOException)
			{
			}
		}
		return map;
	}

	/// <summary>Reads "weight:mime/type:glob" lines.</summary>
	internal static void Parse(IEnumerable<string> lines, Dictionary<string, List<string>> map)
	{
		foreach (var line in lines)
		{
			if (line.StartsWith('#'))
				continue;
			var parts = line.Split(':');
			if (parts.Length < 3)
				continue;
			if (!map.TryGetValue(parts[1], out var list))
				map[parts[1]] = list = [];
			if (!list.Contains(parts[2]))
				list.Add(parts[2]);
		}
	}

	/// <summary>Shell-style match (*, ?, [abc]); case-insensitive, as file dialogs usually mean it.</summary>
	public static bool Match(string glob, string name)
	{
		var pattern = "^" + System.Text.RegularExpressions.Regex.Escape(glob)
			.Replace("\\*", ".*", StringComparison.Ordinal)
			.Replace("\\?", ".", StringComparison.Ordinal)
			.Replace("\\[", "[", StringComparison.Ordinal)
			.Replace("\\]", "]", StringComparison.Ordinal) + "$";
		try
		{
			return System.Text.RegularExpressions.Regex.IsMatch(name, pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
		}
		catch (ArgumentException)
		{
			return false;
		}
	}
}
