// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Collections.Concurrent;
using System.Text;
using Avalonia.Threading;
using Files.App.Linux.ViewModels;
using Tmds.DBus.Protocol;

namespace Files.App.Linux.Services;

/// <summary>
/// Files as the desktop's file manager and file dialog, over D-Bus (run with <c>files --service</c>):
/// <list type="bullet">
/// <item><c>org.freedesktop.FileManager1</c>: "Show in folder" in web browsers (and other apps) opens Files with the
/// downloaded file selected.</item>
/// <item><c>org.freedesktop.impl.portal.FileChooser</c>: an xdg-desktop-portal backend, so "Save as" when you
/// download and "Open" dialogs in browsers and Flatpak apps are Files windows, like the file picker in Files on Windows.</item>
/// </list>
/// </summary>
public static class DBusIntegration
{
	public const string FileManagerName = "org.freedesktop.FileManager1";
	public const string FileManagerPath = "/org/freedesktop/FileManager1";
	public const string PortalName = "org.freedesktop.impl.portal.desktop.files";
	public const string PortalPath = "/org/freedesktop/portal/desktop";
	public const string FileChooserInterface = "org.freedesktop.impl.portal.FileChooser";
	public const string RequestInterface = "org.freedesktop.impl.portal.Request";

	/// <summary>Opens a window (Show in folder) or a file dialog. Replaced in tests.</summary>
	internal static Func<FilePickerRequest, Task<FilePickerResult?>> ShowPicker { get; set; } = request => Views.MainWindow.OpenPicker(request);

	internal static Action<string?> ShowLocation { get; set; } = path => Views.MainWindow.OpenWindowAt(path).Activate();

	internal static Action<string> ShowProperties { get; set; } = path => new Views.PropertiesWindow([path]).Show();

	/// <summary>Dialogs waiting for an answer, by their portal request handle (so the portal can close them).</summary>
	private static readonly ConcurrentDictionary<string, bool> Pending = new();

	public static int PendingCount => Pending.Count;

	private static DBusConnection? _connection;
	private static bool _wantsFileManager;

	/// <summary>Whether Files answers "Show in folder" right now (it may still wait for another file manager to quit).</summary>
	public static bool OwnsFileManager { get; private set; }

	/// <summary>
	/// Waits in line for the FileManager1 name when another file manager (Dolphin keeps running in the background)
	/// has it, so Files takes over as soon as that one quits.
	/// </summary>
	public static async Task QueueFileManagerAsync()
	{
		if (_wantsFileManager || _connection is not { } connection)
			return;
		_wantsFileManager = true;
		var acquired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		await connection.QueueNameRequestAsync(FileManagerName, RequestNameOptions.None,
			(_, _) =>
			{
				OwnsFileManager = true;
				acquired.TrySetResult();
			},
			null, null, emitOnCapturedContext: false);
		// The bus says at once when the name was free; otherwise another file manager has it and we are in line.
		await Task.WhenAny(acquired.Task, Task.Delay(500));
	}

	/// <summary>Connects to the session bus (or <paramref name="address"/>) and takes the bus names. Returns what it got.</summary>
	public static async Task<(bool FileManager, bool Portal)> StartAsync(string? address = null, bool replace = false, bool fileManager = true)
	{
		var connection = new DBusConnection(address ?? DBusAddress.Session ?? throw new InvalidOperationException("No D-Bus session bus."));
		await connection.ConnectAsync();
		connection.AddMethodHandler(new FileManagerHandler());
		connection.AddMethodHandler(new FileChooserHandler());
		connection.AddMethodHandler(new RequestHandler());
		var options = replace ? RequestNameOptions.ReplaceExisting : RequestNameOptions.None;
		var portal = await connection.TryRequestNameAsync(PortalName, options);
		_connection = connection;
		if (fileManager)
			await QueueFileManagerAsync();
		return (OwnsFileManager, portal);
	}

	public static void Stop()
	{
		_connection?.Dispose();
		_connection = null;
		_wantsFileManager = false;
		OwnsFileManager = false;
	}

	// ---------------- org.freedesktop.FileManager1 ----------------

	private sealed class FileManagerHandler : IPathMethodHandler
	{
		public string Path => FileManagerPath;

		public bool HandlesChildPaths => false;

		public ValueTask HandleMethodAsync(MethodContext context) => Guard(context, HandleCore);

		private static ValueTask HandleCore(MethodContext context)
		{
			if (context.IsDBusIntrospectRequest)
			{
				context.ReplyIntrospectXml([FileManagerXml], []);
				return ValueTask.CompletedTask;
			}
			var request = context.Request;
			if (request.InterfaceAsString != FileManagerName || request.SignatureAsString != "ass")
			{
				context.ReplyUnknownMethodError();
				return ValueTask.CompletedTask;
			}

			var reader = request.GetBodyReader();
			var uris = reader.ReadArrayOfString();
			var paths = uris.Select(UriToPath).OfType<string>().ToList();
			switch (request.MemberAsString)
			{
				case "ShowFolders":
					Post(() => paths.ForEach(p => ShowLocation(p)));
					break;
				case "ShowItems":
					// One window per folder, with the items selected (the window selects a file it is opened at).
					Post(() =>
					{
						foreach (var group in paths.GroupBy(System.IO.Path.GetDirectoryName))
							ShowLocation(group.First());
					});
					break;
				case "ShowItemProperties":
					Post(() => paths.ForEach(ShowProperties));
					break;
				default:
					context.ReplyUnknownMethodError();
					return ValueTask.CompletedTask;
			}
			ReplyEmpty(context);
			return ValueTask.CompletedTask;
		}
	}

	// ---------------- org.freedesktop.impl.portal.FileChooser ----------------

	private sealed class FileChooserHandler : IPathMethodHandler
	{
		public string Path => PortalPath;

		public bool HandlesChildPaths => false;

		public ValueTask HandleMethodAsync(MethodContext context) => Guard(context, HandleCore);

		private static ValueTask HandleCore(MethodContext context)
		{
			if (context.IsDBusIntrospectRequest)
			{
				context.ReplyIntrospectXml([FileChooserXml], []);
				return ValueTask.CompletedTask;
			}
			var request = context.Request;
			if (request.InterfaceAsString == "org.freedesktop.DBus.Properties" && request.MemberAsString == "GetAll")
			{
				using var all = context.CreateReplyWriter("a{sv}");
				all.WriteDictionary(new Dictionary<string, VariantValue> { ["version"] = VariantValue.UInt32(4) });
				context.Reply(all.CreateMessage());
				return ValueTask.CompletedTask;
			}
			if (request.InterfaceAsString == "org.freedesktop.DBus.Properties" && request.MemberAsString == "Get")
			{
				// The portal asks for the backend's interface version.
				using var w = context.CreateReplyWriter("v");
				w.WriteVariant(VariantValue.UInt32(4));
				context.Reply(w.CreateMessage());
				return ValueTask.CompletedTask;
			}
			if (request.InterfaceAsString != FileChooserInterface || request.SignatureAsString != "osssa{sv}")
			{
				context.ReplyUnknownMethodError();
				return ValueTask.CompletedTask;
			}

			var reader = request.GetBodyReader();
			var handle = reader.ReadObjectPathAsString();
			_ = reader.ReadString(); // app id
			var parent = reader.ReadString();
			var title = reader.ReadString();
			var options = reader.ReadDictionaryOfStringToVariantValue();

			FilePickerRequest pickerRequest;
			try
			{
				pickerRequest = ParseRequest(request.MemberAsString ?? string.Empty, title, options) with { Handle = handle, ParentWindow = parent };
			}
			catch (Exception ex)
			{
				context.ReplyError("org.freedesktop.portal.Error.InvalidArgument", ex.Message);
				return ValueTask.CompletedTask;
			}

			// Answer when the user has chosen; keep reading other calls meanwhile (several dialogs can be open).
			context.DisposesAsynchronously = true;
			Pending[handle] = true;
			_ = AnswerAsync(context, handle, pickerRequest);
			return ValueTask.CompletedTask;
		}

		private static async Task AnswerAsync(MethodContext context, string handle, FilePickerRequest request)
		{
			try
			{
				FilePickerResult? result = null;
				try
				{
					result = await Dispatcher.UIThread.InvokeAsync(() => ShowPicker(request));
				}
				catch
				{
					// Reported as "other" below.
					ReplyResponse(context, 2, null);
					return;
				}
				ReplyResponse(context, result is null ? 1u : 0u, result);
			}
			finally
			{
				Pending.TryRemove(handle, out _);
				context.Dispose();
			}
		}
	}

	/// <summary>The portal closes a dialog (for example when the app that asked went away).</summary>
	private sealed class RequestHandler : IPathMethodHandler
	{
		public string Path => PortalPath + "/request";

		public bool HandlesChildPaths => true;

		public ValueTask HandleMethodAsync(MethodContext context) => Guard(context, HandleCore);

		private static ValueTask HandleCore(MethodContext context)
		{
			var request = context.Request;
			if (request.InterfaceAsString == RequestInterface && request.MemberAsString == "Close")
			{
				var handle = request.PathAsString ?? string.Empty;
				Post(() =>
				{
					foreach (var window in Views.MainWindow.OpenWindows.ToList())
						if (window.DataContext is MainWindowViewModel { Picker: { } picker } && picker.Handle == handle)
							picker.Cancel();
				});
				ReplyEmpty(context);
				return ValueTask.CompletedTask;
			}
			context.ReplyUnknownMethodError();
			return ValueTask.CompletedTask;
		}
	}

	/// <summary>Reads a FileChooser call's options (see the xdg-desktop-portal FileChooser documentation).</summary>
	internal static FilePickerRequest ParseRequest(string method, string title, Dictionary<string, VariantValue> options)
	{
		var directory = GetBool(options, "directory");
		var mode = method switch
		{
			"OpenFile" => directory ? FilePickerMode.Folder : FilePickerMode.Open,
			"SaveFile" => FilePickerMode.Save,
			"SaveFiles" => FilePickerMode.Folder,
			_ => throw new ArgumentException("Unknown method " + method),
		};

		var filters = options.TryGetValue("filters", out var f) ? ParseFilters(f) : [];
		var current = 0;
		if (options.TryGetValue("current_filter", out var cf) && ParseFilter(cf) is { } currentFilter)
		{
			current = filters.FindIndex(x => x.Name == currentFilter.Name);
			if (current < 0)
			{
				filters.Insert(0, currentFilter);
				current = 0;
			}
		}

		return new FilePickerRequest(mode)
		{
			Title = string.IsNullOrWhiteSpace(title) ? null : title,
			AcceptLabel = GetString(options, "accept_label"),
			Multiple = GetBool(options, "multiple"),
			Filters = filters,
			CurrentFilter = current,
			CurrentName = GetString(options, "current_name"),
			CurrentFolder = GetBytePath(options, "current_folder"),
			CurrentFile = GetBytePath(options, "current_file"),
			SaveFileNames = options.TryGetValue("files", out var files) ? ParseByteStrings(files) : [],
		};
	}

	internal static List<FilePickerFilter> ParseFilters(VariantValue value)
	{
		var list = new List<FilePickerFilter>();
		if (value.Type != VariantValueType.Array)
			return list;
		for (var i = 0; i < value.Count; i++)
			if (ParseFilter(value.GetItem(i)) is { } filter)
				list.Add(filter);
		return list;
	}

	/// <summary>One filter, (sa(us)): a name and its patterns, 0 = glob ("*.png") and 1 = MIME type ("image/png").</summary>
	private static FilePickerFilter? ParseFilter(VariantValue value)
	{
		if (value.Type != VariantValueType.Struct || value.Count < 2)
			return null;
		var name = value.GetItem(0).GetString();
		var patterns = value.GetItem(1);
		var globs = new List<string>();
		var mimes = new List<string>();
		for (var i = 0; i < patterns.Count; i++)
		{
			var pattern = patterns.GetItem(i);
			var kind = pattern.GetItem(0).GetUInt32();
			var text = pattern.GetItem(1).GetString();
			(kind == 1 ? mimes : globs).Add(text);
		}
		return new FilePickerFilter(name, globs, mimes);
	}

	private static string? GetString(Dictionary<string, VariantValue> options, string key)
		=> options.TryGetValue(key, out var v) && v.Type == VariantValueType.String ? v.GetString() : null;

	private static bool GetBool(Dictionary<string, VariantValue> options, string key)
		=> options.TryGetValue(key, out var v) && v.Type == VariantValueType.Bool && v.GetBool();

	/// <summary>Paths come as null-terminated byte arrays (ay).</summary>
	private static string? GetBytePath(Dictionary<string, VariantValue> options, string key)
		=> options.TryGetValue(key, out var v) ? ByteString(v) : null;

	private static string? ByteString(VariantValue v)
	{
		if (v.Type != VariantValueType.Array || v.ItemType != VariantValueType.Byte)
			return null;
		var bytes = v.GetArray<byte>();
		var length = Array.IndexOf(bytes, (byte)0);
		var text = Encoding.UTF8.GetString(bytes, 0, length < 0 ? bytes.Length : length);
		return text.Length == 0 ? null : text;
	}

	/// <summary>SaveFiles' file names (aay).</summary>
	private static List<string> ParseByteStrings(VariantValue v)
	{
		var list = new List<string>();
		if (v.Type != VariantValueType.Array)
			return list;
		for (var i = 0; i < v.Count; i++)
			if (ByteString(v.GetItem(i)) is { } name)
				list.Add(System.IO.Path.GetFileName(name));
		return list;
	}

	internal static string? UriToPath(string uri)
	{
		if (uri.StartsWith('/'))
			return uri;
		return Uri.TryCreate(uri, UriKind.Absolute, out var u) && u.IsFile ? u.LocalPath : null;
	}

	internal static string PathToUri(string path) => new Uri(path).AbsoluteUri;

	private static void ReplyResponse(MethodContext context, uint response, FilePickerResult? result)
	{
		using var writer = context.CreateReplyWriter("ua{sv}");
		writer.WriteUInt32(response);
		var results = new Dictionary<string, VariantValue>();
		if (result is not null)
			results["uris"] = VariantValue.Array(result.Paths.Select(PathToUri).ToArray());
		writer.WriteDictionary(results);
		context.Reply(writer.CreateMessage());
	}

	private static void ReplyEmpty(MethodContext context)
	{
		if (context.NoReplyExpected)
			return;
		using var writer = context.CreateReplyWriter(null!);
		context.Reply(writer.CreateMessage());
	}

	/// <summary>A bad call gets an error reply; it must not drop the connection (and with it the bus names).</summary>
	private static ValueTask Guard(MethodContext context, Func<MethodContext, ValueTask> handle)
	{
		try
		{
			return handle(context);
		}
		catch (Exception ex)
		{
			Console.Error.WriteLine($"files: D-Bus {context.Request.InterfaceAsString}.{context.Request.MemberAsString} failed: {ex}");
			if (!context.ReplySent && !context.NoReplyExpected)
				context.ReplyError("org.freedesktop.DBus.Error.Failed", ex.Message);
			return ValueTask.CompletedTask;
		}
	}

	private static void Post(Action action) => Dispatcher.UIThread.Post(action);

	private static readonly ReadOnlyMemory<byte> FileManagerXml = """
		<interface name="org.freedesktop.FileManager1">
		  <method name="ShowFolders"><arg type="as" name="URIs" direction="in"/><arg type="s" name="StartupId" direction="in"/></method>
		  <method name="ShowItems"><arg type="as" name="URIs" direction="in"/><arg type="s" name="StartupId" direction="in"/></method>
		  <method name="ShowItemProperties"><arg type="as" name="URIs" direction="in"/><arg type="s" name="StartupId" direction="in"/></method>
		</interface>
		"""u8.ToArray();

	private static readonly ReadOnlyMemory<byte> FileChooserXml = """
		<interface name="org.freedesktop.impl.portal.FileChooser">
		  <method name="OpenFile"><arg type="o" name="handle" direction="in"/><arg type="s" name="app_id" direction="in"/><arg type="s" name="parent_window" direction="in"/><arg type="s" name="title" direction="in"/><arg type="a{sv}" name="options" direction="in"/><arg type="u" name="response" direction="out"/><arg type="a{sv}" name="results" direction="out"/></method>
		  <method name="SaveFile"><arg type="o" name="handle" direction="in"/><arg type="s" name="app_id" direction="in"/><arg type="s" name="parent_window" direction="in"/><arg type="s" name="title" direction="in"/><arg type="a{sv}" name="options" direction="in"/><arg type="u" name="response" direction="out"/><arg type="a{sv}" name="results" direction="out"/></method>
		  <method name="SaveFiles"><arg type="o" name="handle" direction="in"/><arg type="s" name="app_id" direction="in"/><arg type="s" name="parent_window" direction="in"/><arg type="s" name="title" direction="in"/><arg type="a{sv}" name="options" direction="in"/><arg type="u" name="response" direction="out"/><arg type="a{sv}" name="results" direction="out"/></method>
		</interface>
		"""u8.ToArray();
}
