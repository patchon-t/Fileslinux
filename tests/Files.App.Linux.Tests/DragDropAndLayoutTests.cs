// Copyright (c) Files Community
// Licensed under the MIT License.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Files.App.Linux.Controls;
using Files.App.Linux.Helpers;
using Files.App.Linux.Models;
using Files.App.Linux.Services;
using Files.App.Linux.ViewModels;
using Files.App.Linux.Views;

namespace Files.App.Linux.Tests;

[TestClass]
public sealed class DragDropTests
{
	[TestMethod]
	public void ParseText_ReadsUriListsAndPaths()
	{
		var dir = TestEnvironment.NewTempDir();
		var file = Path.Combine(dir, "a b.txt");
		File.WriteAllText(file, "x");
		var uri = new Uri(file).AbsoluteUri;

		CollectionAssert.AreEqual(new[] { file }, DragDropHelper.ParseText($"# comment\r\n{uri}\r\n"));
		CollectionAssert.AreEqual(new[] { file }, DragDropHelper.ParseText($"{uri}\t10,20\n"));
		CollectionAssert.AreEqual(new[] { file }, DragDropHelper.ParseText(file + "\n"));
		CollectionAssert.AreEqual(new[] { dir }, DragDropHelper.ParseText(dir + "/"));
		Assert.AreEqual(0, DragDropHelper.ParseText("https://example.com/x\nnot a path").Count);
	}

	[TestMethod]
	public void ResolveDropMode_FollowsTheSetting()
	{
		var s = SettingsService.Current;
		var old = s.DragDropAction;
		try
		{
			string[] paths = ["/tmp/a"];
			s.DragDropAction = DragDropAction.Automatic;
			Assert.AreEqual(DropMode.Move, ShellTabViewModel.ResolveDropMode(DropMode.Auto, paths, "/tmp/b"));
			Assert.AreEqual(DropMode.Copy, ShellTabViewModel.ResolveDropMode(DropMode.Copy, paths, "/tmp/b"));
			s.DragDropAction = DragDropAction.Copy;
			Assert.AreEqual(DropMode.Copy, ShellTabViewModel.ResolveDropMode(DropMode.Auto, paths, "/tmp/b"));
			Assert.AreEqual(DropMode.Move, ShellTabViewModel.ResolveDropMode(DropMode.Move, paths, "/tmp/b"));
			s.DragDropAction = DragDropAction.Move;
			Assert.AreEqual(DropMode.Move, ShellTabViewModel.ResolveDropMode(DropMode.Auto, paths, "/tmp/b"));
		}
		finally
		{
			s.DragDropAction = old;
		}
	}
}

[TestClass]
public sealed class DragDropAndLayoutUiTests
{
	private static Task RunAsync(Func<Task> action) => TestEnvironment.GetSession().Dispatch(async () =>
	{
		await action();
		return true;
	}, CancellationToken.None);

	private static async Task WaitUntil(Func<bool> condition, int timeoutMs = 5000)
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

	private static (MainWindow Window, MainWindowViewModel Vm) Open(string? path, double width = 1280, double height = 800)
	{
		var vm = new MainWindowViewModel(watchMounts: false);
		var window = new MainWindow { DataContext = vm, Width = width, Height = height };
		vm.Initialize(path is null ? [] : [path]);
		window.Show();
		return (window, vm);
	}

	[TestMethod]
	public Task Drop_MovesAndCopiesMultipleFiles() => RunAsync(async () =>
	{
		var source = TestEnvironment.NewTempDir();
		var target = TestEnvironment.NewTempDir();
		var files = new[] { "a.txt", "b.txt", "c.txt" }.Select(n => Path.Combine(source, n)).ToList();
		foreach (var f in files)
			File.WriteAllText(f, f);
		var (window, vm) = Open(target);
		var tab = vm.SelectedTab!;
		await WaitUntil(() => !tab.IsLoading);

		await tab.DropAsync(files.Take(2).ToList(), target, DropMode.Copy);
		Assert.IsTrue(File.Exists(Path.Combine(target, "a.txt")) && File.Exists(Path.Combine(target, "b.txt")));
		Assert.IsTrue(File.Exists(files[0]), "Copy keeps the source.");

		await tab.DropAsync([files[2]], target, DropMode.Move);
		Assert.IsTrue(File.Exists(Path.Combine(target, "c.txt")));
		Assert.IsFalse(File.Exists(files[2]), "Move removes the source.");

		// A folder can't be dropped into itself or its subfolders.
		var sub = Directory.CreateDirectory(Path.Combine(source, "sub")).FullName;
		await tab.DropAsync([source], sub, DropMode.Move);
		Assert.IsTrue(Directory.Exists(source));
		window.Close();
	});

	[TestMethod]
	public Task GridLayout_IconsLineUpWhenNamesWrap() => RunAsync(async () =>
	{
		var dir = TestEnvironment.NewTempDir();
		File.WriteAllText(Path.Combine(dir, "a.txt"), "x");
		File.WriteAllText(Path.Combine(dir, "a very long file name that wraps onto two lines.txt"), "x");
		File.WriteAllText(Path.Combine(dir, "b.txt"), "x");
		var (window, vm) = Open(dir);
		var tab = vm.SelectedTab!;
		await WaitUntil(() => !tab.IsLoading && tab.Items.Count == 3);
		tab.SetLayoutCommand.Execute(LayoutMode.GridMedium);
		Dispatcher.UIThread.RunJobs();
		window.UpdateLayout();

		var grid = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "GridList");
		var icons = grid.GetVisualDescendants().OfType<ItemIcon>().ToList();
		Assert.AreEqual(3, icons.Count);
		var tops = icons.Select(i => i.TranslatePoint(default, grid)!.Value.Y).ToList();
		Assert.IsTrue(tops.Max() - tops.Min() < 0.5, $"Icon tops differ: {string.Join(", ", tops)}");
		window.Close();
	});

	[TestMethod]
	public Task NarrowWindow_HidesSidebarAndToolbarLabels() => RunAsync(async () =>
	{
		// Other tests may have closed the sidebar; this one starts with it open.
		SettingsService.Current.IsSidebarOpen = true;
		var (window, vm) = Open(TestEnvironment.NewTempDir(), width: 600, height: 500);
		try
		{
			var tab = vm.SelectedTab!;
			await WaitUntil(() => !tab.IsLoading);
			window.UpdateLayout();
			Dispatcher.UIThread.RunJobs();

			Assert.IsTrue(vm.IsSidebarAutoHidden);
			Assert.IsFalse(vm.IsSidebarVisible);
			Assert.IsTrue(SettingsService.Current.IsSidebarOpen, "Auto-hiding doesn't change the saved setting.");
			var shell = window.GetVisualDescendants().OfType<ShellView>().First();
			Assert.IsTrue(shell.Classes.Contains("compact"));

			// The toggle button still shows the sidebar on a narrow window.
			vm.ToggleSidebarCommand.Execute(null);
			Assert.IsTrue(vm.IsSidebarVisible);

			window.Width = 1200;
			window.UpdateLayout();
			Dispatcher.UIThread.RunJobs();
			Assert.IsFalse(shell.Classes.Contains("compact"));
			Assert.IsTrue(vm.IsSidebarVisible);
		}
		finally
		{
			window.Close();
		}
	});

	[TestMethod]
	public Task Animations_OnByDefault() => RunAsync(async () =>
	{
		// Animations are on by default, and settings saved by 1.1.7 (where they were off) get them back once.
		Assert.IsTrue(new AppSettings().EnableAnimations);
		var old = new AppSettings { EnableAnimations = false, SettingsVersion = 0 };
		SettingsService.Migrate(old);
		Assert.IsTrue(old.EnableAnimations);
		Assert.AreEqual(SettingsService.CurrentVersion, old.SettingsVersion);
		var current = new AppSettings { EnableAnimations = false, SettingsVersion = SettingsService.CurrentVersion };
		SettingsService.Migrate(current);
		Assert.IsFalse(current.EnableAnimations, "A choice made in this version is kept.");
		await Task.CompletedTask;
	});

	[TestMethod]
	public Task DriveSpace_UpdatesSidebarAndHomeInPlace() => RunAsync(async () =>
	{
		var (window, vm) = Open(null);
		await Task.Yield();
		var sidebar = vm.Sidebar;
		var drive = sidebar.Drives.FirstOrDefault();
		if (drive is null)
			Assert.Inconclusive("No drives in this environment.");

		var raised = 0;
		sidebar.DrivesChanged += (_, _) => raised++;
		var updated = drive with { FreeBytes = Math.Max(0, drive.FreeBytes - 1024 * 1024) };
		sidebar.UpdateSpace(sidebar.Drives.Select(d => d.MountPoint == drive.MountPoint ? updated : d).ToList());

		Assert.AreEqual(1, raised);
		var item = sidebar.Items.First(i => i.Kind == SidebarItemKind.Drive && i.Path == drive.MountPoint);
		Assert.AreEqual(updated.FreeBytes, item.Drive!.FreeBytes);
		var home = vm.SelectedTab!.Home;
		Assert.AreEqual(updated.SpaceText, home.Drives.First(d => d.Path == drive.MountPoint).SpaceText);

		// Nothing changed: no event.
		sidebar.UpdateSpace(sidebar.Drives);
		Assert.AreEqual(1, raised);
		Assert.AreEqual(TimeSpan.FromMinutes(1), SidebarViewModel.SpaceRefreshInterval);
		window.Close();
	});

	[TestMethod]
	public Task FileIcons_UseTheDefaultAppsIcon() => RunAsync(async () =>
	{
		// A fake system: a MIME glob, an app that opens it, its icon in hicolor, and the app set as default.
		var data = TestEnvironment.NewTempDir();
		Directory.CreateDirectory(Path.Combine(data, "mime"));
		File.WriteAllText(Path.Combine(data, "mime", "globs2"), "50:application/x-files-test:*.fxt\n50:application/x-files-other:*.fot\n");
		Directory.CreateDirectory(Path.Combine(data, "applications"));
		File.WriteAllText(Path.Combine(data, "applications", "mimeapps.list"), "[Default Applications]\napplication/x-files-test=files-test-app.desktop\n");
		var hicolor = Path.Combine(data, "icons", "hicolor");
		Directory.CreateDirectory(Path.Combine(hicolor, "48x48", "apps"));
		File.WriteAllText(Path.Combine(hicolor, "index.theme"), "[Icon Theme]\nName=Hicolor\nDirectories=48x48/apps\n\n[48x48/apps]\nSize=48\nType=Threshold\n");
		File.WriteAllBytes(Path.Combine(hicolor, "48x48", "apps", "files-test-app.png"), Convert.FromBase64String(
			"iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));
		var apps = Path.Combine(XdgPaths.DataHome, "applications");
		Directory.CreateDirectory(apps);
		File.WriteAllText(Path.Combine(apps, "files-test-app.desktop"), "[Desktop Entry]\nType=Application\nName=Test App\nExec=true %f\nIcon=files-test-app\nMimeType=application/x-files-test;\n");

		FileIconService.DataDirsOverride = [data];
		FileIconService.ThemeOverride = "hicolor";
		FileIconService.Reset();
		LauncherService.ResetInstalledApps();
		try
		{
			Assert.AreEqual("application/x-files-test", FileIconService.GetMimeType("Report.FXT"));
			Assert.AreEqual("Test App", FileIconService.GetDefaultApp("application/x-files-test")?.Name);

			var dir = TestEnvironment.NewTempDir();
			File.WriteAllText(Path.Combine(dir, "report.fxt"), "x");
			File.WriteAllText(Path.Combine(dir, "other.fot"), "x");
			var withApp = FileItem.FromPath(Path.Combine(dir, "report.fxt"));
			var withoutApp = FileItem.FromPath(Path.Combine(dir, "other.fot"));

			Assert.IsNotNull(await FileIconService.GetIconAsync(withApp, 48));
			Assert.IsNull(await FileIconService.GetIconAsync(withoutApp, 48), "No app and no theme icon: the control falls back to a glyph.");
			Assert.IsTrue(FileIconService.TryGetCached(withApp, 48, out var cached) && cached is not null);
		}
		finally
		{
			FileIconService.DataDirsOverride = null;
			FileIconService.ThemeOverride = null;
			FileIconService.Reset();
			LauncherService.ResetInstalledApps();
		}
	});
}
