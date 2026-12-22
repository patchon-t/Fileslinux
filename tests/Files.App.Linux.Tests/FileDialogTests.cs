// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Diagnostics;
using Avalonia.Threading;
using Files.App.Linux.Services;
using Files.App.Linux.ViewModels;
using Files.App.Linux.Views;
using Tmds.DBus.Protocol;

namespace Files.App.Linux.Tests;

/// <summary>Files as the file dialog for other apps (browser downloads) and as their "Show in folder".</summary>
[TestClass]
public sealed class FileDialogTests
{
	private static Task RunAsync(Func<Task> action) => TestEnvironment.GetSession().Dispatch(async () =>
	{
		await action();
		return true;
	}, CancellationToken.None);

	private static async Task WaitUntil(Func<bool> condition, int timeoutMs = 8000)
	{
		var start = Environment.TickCount64;
		while (!condition())
		{
			if (Environment.TickCount64 - start > timeoutMs)
				Assert.Fail("Timed out waiting for condition.");
			await Task.Delay(20);
			Dispatcher.UIThread.RunJobs();
		}
	}

	private static string CreateFolder()
	{
		var root = TestEnvironment.NewTempDir();
		Directory.CreateDirectory(Path.Combine(root, "Sub"));
		foreach (var name in new[] { "a.txt", "b.md", "c.png", "d.PDF" })
			File.WriteAllText(Path.Combine(root, name), name);
		return root;
	}

	private static MainWindow? PickerWindow() => MainWindow.OpenWindows.LastOrDefault(w => w.DataContext is MainWindowViewModel { IsPicker: true });

	[TestMethod]
	public void MimeGlobs_ParseAndMatch()
	{
		var map = new Dictionary<string, List<string>>();
		MimeGlobs.Parse(["# comment", "50:image/png:*.png", "50:image/jpeg:*.jpg", "50:image/jpeg:*.jpeg", "50:application/pdf:*.pdf", "bad line"], map);
		CollectionAssert.AreEquivalent(new[] { "*.jpg", "*.jpeg" }, map["image/jpeg"]);

		Assert.IsTrue(MimeGlobs.Match("*.png", "Photo.PNG"), "Globs match regardless of case.");
		Assert.IsTrue(MimeGlobs.Match("report-??.txt", "report-01.txt"));
		Assert.IsTrue(MimeGlobs.Match("[ab]*.md", "b.md"));
		Assert.IsFalse(MimeGlobs.Match("*.png", "png"));
		Assert.IsFalse(MimeGlobs.Match("*.txt", "a.txt.bak"));
	}

	[TestMethod]
	public void Portal_ParsesOptions()
	{
		var options = new Dictionary<string, VariantValue>
		{
			["accept_label"] = VariantValue.String("_Save"),
			["current_name"] = VariantValue.String("photo.png"),
			["current_folder"] = VariantValue.Array("/tmp/x\0"u8.ToArray()),
			["modal"] = VariantValue.Bool(true),
		};
		var request = DBusIntegration.ParseRequest("SaveFile", "Save image", options);
		Assert.AreEqual(FilePickerMode.Save, request.Mode);
		Assert.AreEqual("Save image", request.Title);
		Assert.AreEqual("photo.png", request.CurrentName);
		Assert.AreEqual("/tmp/x", request.CurrentFolder, "Paths come null-terminated.");

		var open = DBusIntegration.ParseRequest("OpenFile", "", new() { ["directory"] = VariantValue.Bool(true) });
		Assert.AreEqual(FilePickerMode.Folder, open.Mode);
		Assert.IsNull(open.Title);
		Assert.AreEqual(FilePickerMode.Open, DBusIntegration.ParseRequest("OpenFile", "", new() { ["multiple"] = VariantValue.Bool(true) }).Mode);

		Assert.AreEqual("/home/a b/c.txt", DBusIntegration.UriToPath("file:///home/a%20b/c.txt"));
		Assert.AreEqual("file:///home/a%20b/c.txt", DBusIntegration.PathToUri("/home/a b/c.txt"));
		Assert.IsNull(DBusIntegration.UriToPath("https://example.com/x"));
	}

	[TestMethod]
	public void Filter_MatchesGlobsAndMimeTypes()
	{
		var images = new FilePickerFilter("Images", ["*.png"], []);
		Assert.IsTrue(images.Matches("x.png"));
		Assert.IsFalse(images.Matches("x.txt"));
		Assert.IsTrue(new FilePickerFilter("All", ["*"], []).Matches("anything"));
		Assert.IsTrue(new FilePickerFilter("None", [], []).Matches("anything"), "An empty filter shows everything.");
	}

	[TestMethod]
	public void Integration_PortalsConfKeepsTheDesktopsPortals()
	{
		var kde = new[] { "[preferred]", "default=kde", "org.freedesktop.impl.portal.Settings=kde;gtk", "", "[other]", "x=1" };
		var on = DesktopIntegration.UpdatePortalsConf(kde, enabled: true, fallbackDefault: "gtk");
		var preferred = DesktopIntegration.ReadPreferred(on.Split('\n'));
		Assert.AreEqual("kde", preferred["default"], "The desktop's default stays.");
		Assert.AreEqual("files", preferred["org.freedesktop.impl.portal.FileChooser"]);
		Assert.AreEqual("kde;gtk", preferred["org.freedesktop.impl.portal.Settings"]);
		StringAssert.Contains(on, "[other]\nx=1");

		var again = DesktopIntegration.UpdatePortalsConf(on.Split('\n'), enabled: true, fallbackDefault: "gtk");
		Assert.AreEqual(on, again, "Turning it on twice changes nothing.");

		var off = DesktopIntegration.ReadPreferred(DesktopIntegration.UpdatePortalsConf(on.Split('\n'), enabled: false, fallbackDefault: "gtk").Split('\n'));
		Assert.IsFalse(off.ContainsKey("org.freedesktop.impl.portal.FileChooser"));
		Assert.AreEqual("kde", off["default"]);

		var fresh = DesktopIntegration.ReadPreferred(DesktopIntegration.UpdatePortalsConf([], enabled: true, fallbackDefault: "gnome;gtk").Split('\n'));
		Assert.AreEqual("gnome;gtk", fresh["default"], "A new file keeps the desktop's portals for everything else.");
		Assert.AreEqual("files", fresh["org.freedesktop.impl.portal.FileChooser"]);
	}

	[TestMethod]
	public void Integration_FirefoxUserJs()
	{
		var on = DesktopIntegration.UpdateUserJs(["user_pref(\"a\", 1);"], enabled: true);
		StringAssert.Contains(on, "widget.use-xdg-desktop-portal.file-picker\", 1");
		StringAssert.Contains(on, "browser.download.useDownloadDir\", false");
		Assert.AreEqual(on, DesktopIntegration.UpdateUserJs([.. on.TrimEnd('\n').Split('\n')], enabled: true));
		Assert.AreEqual("user_pref(\"a\", 1);\n", DesktopIntegration.UpdateUserJs([.. on.TrimEnd('\n').Split('\n')], enabled: false), "Turning it off leaves the user's own prefs.");
	}

	[TestMethod]
	public void Integration_WritesServiceFiles()
	{
		try
		{
			DesktopIntegration.SetShowInFolder(true);
			Assert.IsTrue(DesktopIntegration.IsShowInFolderEnabled);
			StringAssert.Contains(File.ReadAllText(DesktopIntegration.FileManagerServicePath), "Name=org.freedesktop.FileManager1");
			StringAssert.Contains(File.ReadAllText(DesktopIntegration.FileManagerServicePath), "--service");
			StringAssert.Contains(File.ReadAllText(DesktopIntegration.AutostartPath), "--service --stay", "Starts at login, before another file manager answers.");
		}
		finally
		{
			DesktopIntegration.SetShowInFolder(false);
		}
		Assert.IsFalse(DesktopIntegration.IsShowInFolderEnabled);
		Assert.IsFalse(File.Exists(DesktopIntegration.FileManagerServicePath));
		Assert.IsFalse(File.Exists(DesktopIntegration.AutostartPath));
	}

	[TestMethod]
	public Task Picker_SaveFiltersAndConfirmsOverwrite() => RunAsync(async () =>
	{
		var root = CreateFolder();
		var request = new FilePickerRequest(FilePickerMode.Save)
		{
			CurrentFolder = root,
			CurrentName = "new.txt",
			Filters = [new("Text", ["*.txt", "*.md"], []), new("Images", ["*.png"], [])],
		};
		var completion = MainWindow.OpenPicker(request);
		await WaitUntil(() => PickerWindow() is { DataContext: MainWindowViewModel { SelectedTab: { IsLoading: false, Items.Count: > 0 } } });
		var window = PickerWindow()!;
		var vm = (MainWindowViewModel)window.DataContext!;
		var picker = vm.Picker!;
		var tab = vm.SelectedTab!;

		Assert.IsTrue(window.PickerBar.IsVisible, "The Save bar shows at the bottom.");
		CollectionAssert.AreEqual(new[] { "Sub", "a.txt", "b.md" }, tab.Items.Select(i => i.Name).ToArray(), "Only folders and files of the chosen type.");
		Assert.AreEqual("Save", picker.AcceptLabel);

		picker.SelectedFilter = picker.Filters[1];
		await WaitUntil(() => tab.Items.Any(i => i.Name == "c.png"));
		Assert.AreEqual("new.png", picker.FileName, "Changing the type changes the extension.");

		// Picking an existing file asks before replacing it.
		tab.SetSelection([tab.Items.First(i => i.Name == "c.png")]);
		Assert.AreEqual("c.png", picker.FileName);
		picker.AcceptCommand.Execute(null);
		await WaitUntil(() => window.DialogLayer.IsVisible);
		Assert.IsFalse(completion.IsCompleted);
		((OverlayDialogService)vm.Dialogs).HandleKey(new Avalonia.Input.KeyEventArgs { Key = Avalonia.Input.Key.Escape });
		await WaitUntil(() => !window.DialogLayer.IsVisible);
		Assert.IsFalse(completion.IsCompleted, "Not replacing keeps the dialog open.");

		picker.FileName = "Sub";
		picker.AcceptCommand.Execute(null);
		await WaitUntil(() => tab.CurrentPath == Path.Combine(root, "Sub"));
		Assert.IsFalse(completion.IsCompleted, "Typing a folder name opens the folder.");

		picker.FileName = "final.png";
		picker.AcceptCommand.Execute(null);
		var result = await completion;
		Assert.IsNotNull(result);
		CollectionAssert.AreEqual(new[] { Path.Combine(root, "Sub", "final.png") }, result.Paths.ToArray());
		await WaitUntil(() => PickerWindow() is null);
	});

	[TestMethod]
	public Task Picker_OpenByDoubleClickAndCancelByClosing() => RunAsync(async () =>
	{
		var root = CreateFolder();
		var completion = MainWindow.OpenPicker(new FilePickerRequest(FilePickerMode.Open) { CurrentFolder = root });
		await WaitUntil(() => PickerWindow() is { DataContext: MainWindowViewModel { SelectedTab: { IsLoading: false, Items.Count: > 0 } } });
		var vm = (MainWindowViewModel)PickerWindow()!.DataContext!;
		Assert.AreEqual(5, vm.SelectedTab!.Items.Count, "No filter: every file.");
		vm.SelectedTab.OpenItem(vm.SelectedTab.Items.First(i => i.Name == "b.md"));
		var result = await completion;
		CollectionAssert.AreEqual(new[] { Path.Combine(root, "b.md") }, result!.Paths.ToArray(), "Opening a file picks it instead of launching it.");

		var cancelled = MainWindow.OpenPicker(new FilePickerRequest(FilePickerMode.Folder) { CurrentFolder = root });
		await WaitUntil(() => PickerWindow() is not null);
		PickerWindow()!.Close();
		Assert.IsNull(await cancelled, "Closing the window cancels.");
	});

	/// <summary>The real thing: a private D-Bus, calls made with gdbus like xdg-desktop-portal and browsers make them.</summary>
	[TestMethod]
	public Task DBus_ShowInFolderAndSaveDialog() => RunAsync(async () =>
	{
		if (LauncherService.FindInPath("dbus-daemon") is null || LauncherService.FindInPath("gdbus") is null)
			Assert.Inconclusive("dbus-daemon and gdbus are needed.");

		var root = CreateFolder();
		using var bus = Process.Start(new ProcessStartInfo("dbus-daemon", "--session --nofork --print-address=1") { RedirectStandardOutput = true })!;
		try
		{
			var address = (await bus.StandardOutput.ReadLineAsync())!.Trim();
			var (fileManager, portal) = await DBusIntegration.StartAsync(address, fileManager: true);
			Assert.IsTrue(fileManager && portal);

			var shown = new List<string?>();
			var showLocation = DBusIntegration.ShowLocation;
			DBusIntegration.ShowLocation = shown.Add;
			try
			{
				var (code, output) = await GdbusAsync(address, DBusIntegration.FileManagerName, DBusIntegration.FileManagerPath, "org.freedesktop.FileManager1.ShowItems", $"['{DBusIntegration.PathToUri(Path.Combine(root, "c.png"))}']", "''");
				Assert.AreEqual(0, code, output);
				await WaitUntil(() => shown.Count == 1);
				Assert.AreEqual(Path.Combine(root, "c.png"), shown[0], "Show in folder opens the folder with the file selected.");
			}
			finally
			{
				DBusIntegration.ShowLocation = showLocation;
			}

			var call = GdbusAsync(address, DBusIntegration.PortalName, DBusIntegration.PortalPath, "org.freedesktop.impl.portal.FileChooser.SaveFile",
				"/org/freedesktop/portal/desktop/request/1_1/test", "'org.mozilla.firefox'", "''", "'Save As'",
				$"{{'current_name': <'download.png'>, 'current_folder': <b'{root}'>, 'filters': <[('PNG image', [(uint32 0, '*.png')]), ('All files', [(uint32 0, '*')])]>}}");
			await WaitUntil(() => PickerWindow() is { DataContext: MainWindowViewModel { SelectedTab.IsLoading: false } }, 15000);
			var picker = ((MainWindowViewModel)PickerWindow()!.DataContext!).Picker!;
			Assert.AreEqual("Save As", picker.Title);
			Assert.AreEqual("download.png", picker.FileName);
			Assert.AreEqual("PNG image", picker.SelectedFilter?.Name);
			picker.FileName = "renamed.png";
			picker.AcceptCommand.Execute(null);
			while (!call.IsCompleted)
			{
				await Task.Delay(20);
				Dispatcher.UIThread.RunJobs();
			}
			var (saveCode, saveOutput) = await call;
			Assert.AreEqual(0, saveCode, saveOutput);
			StringAssert.Contains(saveOutput, "uint32 0");
			StringAssert.Contains(saveOutput, DBusIntegration.PathToUri(Path.Combine(root, "renamed.png")));
		}
		finally
		{
			DBusIntegration.Stop();
			bus.Kill();
		}
	});

	/// <summary>Dolphin keeps the FileManager1 name while it runs in the background; Files takes over when it quits.</summary>
	[TestMethod]
	public Task DBus_TakesOverShowInFolderWhenTheOtherFileManagerQuits() => RunAsync(async () =>
	{
		if (LauncherService.FindInPath("dbus-daemon") is null)
			Assert.Inconclusive("dbus-daemon is needed.");
		using var bus = Process.Start(new ProcessStartInfo("dbus-daemon", "--session --nofork --print-address=1") { RedirectStandardOutput = true })!;
		try
		{
			var address = (await bus.StandardOutput.ReadLineAsync())!.Trim();
			var dolphin = new DBusConnection(address);
			await dolphin.ConnectAsync();
			Assert.IsTrue(await dolphin.TryRequestNameAsync(DBusIntegration.FileManagerName, RequestNameOptions.None));

			var (fileManager, portal) = await DBusIntegration.StartAsync(address);
			Assert.IsFalse(fileManager);
			Assert.IsTrue(portal, "File dialogs work even when another file manager is running.");
			await DBusIntegration.QueueFileManagerAsync(); // The service's timer asks again; it must not fail.
			Assert.IsFalse(DBusIntegration.OwnsFileManager);

			dolphin.Dispose();
			await WaitUntil(() => DBusIntegration.OwnsFileManager);
		}
		finally
		{
			DBusIntegration.Stop();
			bus.Kill();
		}
	});

	private static async Task<(int Code, string Output)> GdbusAsync(string address, string dest, string path, string method, params string[] args)
	{
		var info = new ProcessStartInfo("gdbus") { RedirectStandardOutput = true, RedirectStandardError = true };
		foreach (var a in new[] { "call", "--timeout", "60", "--address", address, "--dest", dest, "--object-path", path, "--method", method }.Concat(args))
			info.ArgumentList.Add(a);
		using var process = Process.Start(info)!;
		var stdout = process.StandardOutput.ReadToEndAsync();
		var stderr = process.StandardError.ReadToEndAsync();
		await process.WaitForExitAsync();
		return (process.ExitCode, await stdout + await stderr);
	}
}
