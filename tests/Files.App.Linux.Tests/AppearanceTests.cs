// Copyright (c) Files Community
// Licensed under the MIT License.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Files.App.Linux.Services;
using Files.App.Linux.ViewModels;
using SkiaSharp;

namespace Files.App.Linux.Tests;

/// <summary>Accent color, the Mica/Acrylic backdrop and the wallpaper lookup.</summary>
[TestClass]
public sealed class AppearanceTests
{
	private static Task RunAsync(Action action) => TestEnvironment.GetSession().Dispatch(() =>
	{
		action();
		return true;
	}, CancellationToken.None);

	[TestMethod]
	public void Accent_ParsesDesktopSettings()
	{
		Assert.AreEqual(Color.FromRgb(61, 174, 233), AccentService.ParseKdeAccent("[Colors:Selection]\nBackgroundNormal=61,174,233\n"));
		Assert.AreEqual(Color.FromRgb(233, 30, 99), AccentService.ParseKdeAccent("[Colors:Selection]\nBackgroundNormal=61,174,233\n[General]\nAccentColor=233,30,99\n"), "AccentColor wins.");
		Assert.IsNull(AccentService.ParseKdeAccent("[General]\nfont=Noto\n"));
		Assert.AreEqual(Color.Parse("#E62D42"), AccentService.ParseGnomeAccent("'red'\n"));
		Assert.IsNull(AccentService.ParseGnomeAccent("'rainbow'"));

		Assert.IsTrue(AccentService.TryParse("e3008c", out var pink));
		Assert.AreEqual("#E3008C", AccentService.ToHex(pink));
		Assert.IsFalse(AccentService.TryParse("#12", out _));
		Assert.IsFalse(AccentService.TryParse("blue", out _));
	}

	[TestMethod]
	public void Accent_ShadesStayReadable()
	{
		foreach (var preset in AccentService.Presets)
		{
			var shades = AccentService.Shades(preset.Color);
			Assert.IsLessThan(0.3, AccentService.Luminance(shades.OnLight), $"{preset.Name} on a light background must be dark enough.");
			Assert.IsGreaterThan(0.2, AccentService.Luminance(shades.OnDark), $"{preset.Name} on a dark background must be light enough.");
		}
	}

	[TestMethod]
	public Task Accent_AppliesAndRestores() => RunAsync(() =>
	{
		var app = Application.Current!;
		var light = (IResourceDictionary)app.Resources.ThemeDictionaries[ThemeVariant.Light];
		var original = light["App.Theme.AccentBrush"];
		try
		{
			var vm = new SettingsViewModel();
			var pink = vm.AccentOptions.First(o => o.Name == "Pink");
			vm.SelectAccentCommand.Execute(pink);
			Assert.AreEqual("#E3008C", SettingsService.Current.AccentColor);
			Assert.IsTrue(pink.IsSelected);
			Assert.IsFalse(vm.AccentOptions[0].IsSelected);
			Assert.AreEqual(Color.Parse("#E3008C"), app.Resources["SystemAccentColor"]);
			Assert.AreNotSame(original, light["App.Theme.AccentBrush"]);

			vm.CustomAccent = "not a color";
			vm.ApplyCustomAccentCommand.Execute(null);
			Assert.IsTrue(vm.CustomAccentInvalid);
			Assert.AreEqual("#E3008C", SettingsService.Current.AccentColor, "A bad color changes nothing.");

			vm.CustomAccent = "#336699";
			vm.ApplyCustomAccentCommand.Execute(null);
			Assert.AreEqual("#336699", SettingsService.Current.AccentColor);
			Assert.IsFalse(vm.AccentOptions.Any(o => o.IsSelected), "A custom color selects no swatch.");

			vm.SelectAccentCommand.Execute(vm.AccentOptions[0]);
			Assert.IsNull(SettingsService.Current.AccentColor, "The first swatch follows the desktop.");
			Assert.AreSame(original, light["App.Theme.AccentBrush"], "Without a desktop accent the built-in blue comes back.");
			Assert.IsFalse(app.Resources.ContainsKey("SystemAccentColor"));
		}
		finally
		{
			SettingsService.Current.AccentColor = null;
			AccentService.Apply((Color?)null);
		}
	});

	[TestMethod]
	public void Wallpaper_FoundFromKdeSettingsAndPackages()
	{
		var dir = TestEnvironment.NewTempDir();
		var picture = Path.Combine(dir, "my wall.jpg");
		File.WriteAllText(picture, "x");
		var applets = "[Containments][1][General]\nImage=nope\n[Containments][1][Wallpaper][org.kde.image][General]\nImage=file://" + dir + "/my%20wall.jpg\n";
		Assert.AreEqual(picture, BackdropService.ParseKdeWallpaper(applets));
		Assert.AreEqual("/a b.png", BackdropService.CleanUri("'file:///a%20b.png'"));
		Assert.IsNull(BackdropService.CleanUri("''"));

		// A KDE wallpaper package: the largest picture, and the dark one in dark mode.
		var package = Path.Combine(dir, "Next");
		Directory.CreateDirectory(Path.Combine(package, "contents", "images"));
		Directory.CreateDirectory(Path.Combine(package, "contents", "images_dark"));
		foreach (var name in new[] { "1280x800.png", "3840x2160.png", "1920x1080.png" })
			File.WriteAllText(Path.Combine(package, "contents", "images", name), "x");
		File.WriteAllText(Path.Combine(package, "contents", "images_dark", "1920x1080.png"), "x");
		Assert.AreEqual(Path.Combine(package, "contents", "images", "3840x2160.png"), BackdropService.ResolveImage(package, dark: false));
		Assert.AreEqual(Path.Combine(package, "contents", "images_dark", "1920x1080.png"), BackdropService.ResolveImage(package, dark: true));

		// A GNOME slideshow: its first picture.
		var xml = Path.Combine(dir, "slideshow.xml");
		File.WriteAllText(xml, $"<background><static><file>{picture}</file></static></background>");
		Assert.AreEqual(picture, BackdropService.ResolveImage(xml, dark: false));
		Assert.IsNull(BackdropService.ResolveImage(Path.Combine(dir, "missing.jpg"), dark: false));
	}

	[TestMethod]
	public Task Mica_IsABlurredCoverOfTheScreen() => RunAsync(() =>
	{
		var path = Path.Combine(TestEnvironment.NewTempDir(), "wall.png");
		using (var bitmap = new SKBitmap(400, 100))
		{
			using (var canvas = new SKCanvas(bitmap))
			{
				canvas.Clear(SKColors.Red);
				canvas.DrawRect(200, 0, 200, 100, new SKPaint { Color = SKColors.Blue });
			}
			using var stream = File.Create(path);
			bitmap.Encode(stream, SKEncodedImageFormat.Png, 100);
		}

		using var mica = BackdropService.BuildMica(path, 1920, 1080);
		Assert.IsNotNull(mica);
		Assert.AreEqual((int)(1920 * BackdropService.Scale), mica.PixelSize.Width);
		Assert.AreEqual((int)(1080 * BackdropService.Scale), mica.PixelSize.Height);
		Assert.IsNull(BackdropService.BuildMica(Path.Combine(Path.GetDirectoryName(path)!, "nothing.png"), 1920, 1080));
	});

	[TestMethod]
	public Task Backdrop_FallsBackToSolidWithoutWallpaper() => RunAsync(() =>
	{
		// The sandboxed test home has no desktop wallpaper, so Mica can't show and the window stays solid.
		var vm = new MainWindowViewModel(watchMounts: false);
		var window = new Views.MainWindow { DataContext = vm, Width = 900, Height = 600 };
		vm.Initialize([TestEnvironment.NewTempDir()]);
		window.Show();
		try
		{
			Avalonia.Threading.Dispatcher.UIThread.RunJobs();
			Assert.AreEqual(BackdropKind.Mica, SettingsService.Current.Backdrop, "Mica is the default.");
			Assert.AreEqual(BackdropKind.Solid, window.ActualBackdrop);
		}
		finally
		{
			window.Close();
		}
	});
}
