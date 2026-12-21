// Copyright (c) Files Community
// Licensed under the MIT License.

using Avalonia.Controls;
using Avalonia.Threading;
using Files.App.Linux.Helpers;
using Files.App.Linux.Services;
using Files.App.Linux.ViewModels;
using Files.App.Linux.Views;

namespace Files.App.Linux.Tests;

/// <summary>Print options, file actions (duplicate, link, archives, rotate) and the richer right-click menus.</summary>
[TestClass]
public sealed class ContextMenuAndActionsTests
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
			Dispatcher.UIThread.RunJobs();
			await Task.Delay(20);
		}
	}

	[TestMethod]
	public void Print_BuildsLpArguments()
	{
		var args = PrintService.BuildArguments(["/tmp/a.pdf"], new PrintOptions(
			Printer: "Office", Copies: 2, PageRanges: "1-3, 5", Landscape: true, Sides: PrintSides.LongEdge,
			Grayscale: true, PaperSize: "A4", FitToPage: true, Collate: false, PagesPerSheet: 4));
		CollectionAssert.AreEqual(new[]
		{
			"-d", "Office", "-n", "2", "-o", "page-ranges=1-3,5", "-o", "landscape", "-o", "sides=two-sided-long-edge",
			"-o", "print-color-mode=monochrome", "-o", "media=A4", "-o", "fit-to-page", "-o", "collate=false",
			"-o", "number-up=4", "--", "/tmp/a.pdf",
		}, args);

		var plain = PrintService.BuildArguments(["-odd name.pdf"], new PrintOptions(FitToPage: false));
		CollectionAssert.AreEqual(new[] { "-o", "sides=one-sided", "--", "-odd name.pdf" }, plain, "Files go after -- so a leading dash is not an option.");
	}

	[TestMethod]
	public void Print_ParsesDefaultsAndRanges()
	{
		Assert.AreEqual("Office_Laser", PrintService.ParseDefault("system default destination: Office_Laser\n"));
		Assert.IsNull(PrintService.ParseDefault("no system default destination"));
		Assert.IsNull(PrintService.ParseDefault(null));

		Assert.IsTrue(PrintService.IsValidPageRange(null));
		Assert.IsTrue(PrintService.IsValidPageRange("1-3,5, 7-7"));
		Assert.IsFalse(PrintService.IsValidPageRange("3-1"));
		Assert.IsFalse(PrintService.IsValidPageRange("0"));
		Assert.IsFalse(PrintService.IsValidPageRange("1--2"));
		Assert.IsFalse(PrintService.IsValidPageRange("a"));
	}

	[TestMethod]
	public void SendTo_ParsesKdeConnectDevices()
	{
		var devices = FileActionsService.ParseKdeConnectDevices("abc123 Pixel 8\n  def456 My Tablet  \n2 devices found\n");
		CollectionAssert.AreEqual(new[] { ("abc123", "Pixel 8"), ("def456", "My Tablet") }, devices.ToArray());
		Assert.IsEmpty(FileActionsService.ParseKdeConnectDevices(null));
	}

	[TestMethod]
	public void Duplicate_And_Link_Names()
	{
		var dir = TestEnvironment.NewTempDir();
		var file = Path.Combine(dir, "report.txt");
		File.WriteAllText(file, "x");
		Assert.AreEqual(Path.Combine(dir, "report (copy).txt"), FileActionsService.DuplicateName(file));
		File.WriteAllText(Path.Combine(dir, "report (copy).txt"), "x");
		Assert.AreEqual(Path.Combine(dir, "report (copy 2).txt"), FileActionsService.DuplicateName(file));

		var link = FileActionsService.CreateLink(file, dir);
		Assert.AreEqual(file, new FileInfo(link).LinkTarget);
		Assert.AreNotEqual(link, FileActionsService.CreateLink(file, dir), "A second link gets a new name.");
	}

	[TestMethod]
	public async Task Archive_TarGz_RoundTrip()
	{
		if (!FileActionsService.IsAvailable(ArchiveFormat.TarGz))
			Assert.Inconclusive("tar is not installed.");
		var dir = TestEnvironment.NewTempDir();
		var folder = Path.Combine(dir, "photos");
		Directory.CreateDirectory(folder);
		File.WriteAllText(Path.Combine(folder, "a.txt"), "hello");
		File.WriteAllText(Path.Combine(dir, "b.txt"), "world");

		var archive = await FileActionsService.CompressAsync([folder, Path.Combine(dir, "b.txt")], Path.Combine(dir, "bundle"), ArchiveFormat.TarGz);
		Assert.AreEqual(Path.Combine(dir, "bundle.tar.gz"), archive);
		Assert.IsTrue(FileTypes.IsArchive(archive));
		Assert.AreEqual("bundle", FileTypes.ArchiveStem("bundle.tar.gz"));

		var dest = Path.Combine(dir, "out");
		await FileOperationsService.ExtractAsync(archive, dest);
		Assert.AreEqual("hello", File.ReadAllText(Path.Combine(dest, "photos", "a.txt")));
		Assert.AreEqual("world", File.ReadAllText(Path.Combine(dest, "b.txt")));
	}

	[TestMethod]
	public async Task Rotate_SwapsImageSize()
	{
		var path = Path.Combine(TestEnvironment.NewTempDir(), "wide.png");
		using (var bitmap = new SkiaSharp.SKBitmap(40, 20))
		using (var stream = File.Create(path))
			bitmap.Encode(stream, SkiaSharp.SKEncodedImageFormat.Png, 100);
		Assert.IsTrue(FileActionsService.CanRotate(path));
		await FileActionsService.RotateAsync(path, clockwise: true);
		using var rotated = SkiaSharp.SKBitmap.Decode(path);
		Assert.AreEqual(20, rotated.Width);
		Assert.AreEqual(40, rotated.Height);
		Assert.IsFalse(File.Exists(path + ".rotating"), "The temp file is moved into place.");
	}

	[TestMethod]
	public void Transition_FollowsNavigationDirection()
	{
		Assert.AreEqual(PageTransition.DrillIn, Motion.TransitionFor("/home/a", "/home/a/b", back: false));
		Assert.AreEqual(PageTransition.DrillOut, Motion.TransitionFor("/home/a/b", "/home/a", back: true));
		Assert.AreEqual(PageTransition.DrillIn, Motion.TransitionFor(null, "/home/a", back: false), "Home is above every folder.");
		Assert.AreEqual(PageTransition.DrillOut, Motion.TransitionFor("/home/a", null, back: false));
		Assert.AreEqual(PageTransition.SlideFromRight, Motion.TransitionFor("/home/a", "/srv/b", back: false));
		Assert.AreEqual(PageTransition.SlideFromLeft, Motion.TransitionFor("/home/a", "/srv/b", back: true));
		Assert.AreEqual(PageTransition.SlideFromRight, Motion.TransitionFor("/home/ab", "/home/a/c", back: false), "A shared name prefix is not a parent.");
	}

	private static List<string> Headers(ItemCollection items) => items.OfType<MenuItem>().Select(m => m.Header?.ToString() ?? string.Empty).ToList();

	private static MenuItem Find(ItemCollection items, string startsWith) =>
		items.OfType<MenuItem>().FirstOrDefault(m => (m.Header?.ToString() ?? string.Empty).StartsWith(startsWith, StringComparison.Ordinal))
		?? throw new AssertFailedException($"No '{startsWith}' in: " + string.Join(", ", Headers(items)));

	[TestMethod]
	public Task ItemMenu_HasRichOptions() => RunAsync(async () =>
	{
		var root = TestEnvironment.NewTempDir();
		File.WriteAllText(Path.Combine(root, "notes.txt"), "hi");
		Directory.CreateDirectory(Path.Combine(root, "Folder"));
		var vm = new MainWindowViewModel(watchMounts: false);
		var window = new MainWindow { DataContext = vm, Width = 1100, Height = 700 };
		vm.Initialize([root]);
		window.Show();
		try
		{
			var tab = vm.SelectedTab!;
			await WaitUntil(() => !tab.IsLoading && tab.Items.Count == 2);

			tab.SetSelection([tab.Items.First(i => i.Name == "notes.txt")]);
			var menu = new ContextMenu();
			window.Shell.BuildItemMenu(menu.Items);
			foreach (var header in new[] { "Open with", "Cut", "Copy", "Copy path", "Copy name", "Duplicate", "Create shortcut", "Rename", "Move to new folder", "Send to", "Compress", "Properties" })
				Find(menu.Items, header);
			var compress = Find(menu.Items, "Compress");
			Assert.IsTrue(compress.Items.Count >= 1, "Compress lists at least ZIP.");
			var openWith = menu.Items.OfType<MenuItem>().First(m => m.Items.Count > 0 && (m.Header?.ToString() ?? string.Empty).StartsWith("Open with", StringComparison.Ordinal));
			Assert.IsTrue(Headers(openWith.Items).Any(h => h.StartsWith("Choose another app", StringComparison.Ordinal)));

			tab.SetSelection([tab.Items.First(i => i.Name == "Folder")]);
			menu = new ContextMenu();
			window.Shell.BuildItemMenu(menu.Items);
			Find(menu.Items, "Open in new tab");
			Find(menu.Items, "Open in new window");
			Find(menu.Items, "Open in Terminal");

			tab.SetSelection([]);
			menu = new ContextMenu();
			window.Shell.BuildBackgroundMenu(menu.Items);
			Find(menu.Items, "New");
			Find(menu.Items, "Invert selection");
		}
		finally
		{
			window.Close();
		}
	});

	[TestMethod]
	public Task Duplicate_CopiesNextToTheOriginal() => RunAsync(async () =>
	{
		var root = TestEnvironment.NewTempDir();
		File.WriteAllText(Path.Combine(root, "notes.txt"), "hi");
		var vm = new MainWindowViewModel(watchMounts: false);
		var window = new MainWindow { DataContext = vm, Width = 1100, Height = 700 };
		vm.Initialize([root]);
		window.Show();
		try
		{
			var tab = vm.SelectedTab!;
			await WaitUntil(() => !tab.IsLoading && tab.Items.Count == 1);
			tab.SetSelection([tab.Items[0]]);
			await tab.DuplicateCommand.ExecuteAsync(null);
			await WaitUntil(() => File.Exists(Path.Combine(root, "notes (copy).txt")));
			Assert.AreEqual("hi", File.ReadAllText(Path.Combine(root, "notes (copy).txt")));
			Assert.IsFalse(Directory.EnumerateDirectories(root).Any(), "The hidden temp folder is removed.");
			await WaitUntil(() => tab.Items.Any(i => i.Name == "notes (copy).txt"));
		}
		finally
		{
			window.Close();
		}
	});
}
