// Copyright (c) Files Community
// Licensed under the MIT License.

using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using Files.App.Linux.Services;
using Files.App.Linux.ViewModels;
using Files.App.Linux.Views;

namespace Files.App.Linux;

public partial class App : Application
{
	public override void Initialize() => AvaloniaXamlLoader.Load(this);

	public override void OnFrameworkInitializationCompleted()
	{
		SettingsService.Load();
		Loc.Load(SettingsService.Current.Language);
		ApplyTheme(SettingsService.Current.Theme);
		ApplyMotion(SettingsService.Current.EnableAnimations);
		AccentService.Apply(SettingsService.Current.AccentColor);
		Services.Icons.IconService.Apply(SettingsService.Current.IconStyle);

		if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { Args: { } args } service && args.Contains("--service"))
		{
			// D-Bus activated (Show in folder, and file dialogs through xdg-desktop-portal): windows open on request.
			service.ShutdownMode = Avalonia.Controls.ShutdownMode.OnExplicitShutdown;
			var address = args.FirstOrDefault(a => a.StartsWith("--dbus-address=", StringComparison.Ordinal))?["--dbus-address=".Length..];
			// "Show in folder" only when the user chose Files for it (or asked for it on the command line).
			var fileManager = args.Contains("--file-manager") || DesktopIntegration.IsShowInFolderEnabled;
			_ = StartServiceAsync(service, address, args.Contains("--replace"), fileManager);
		}
		else if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
		{
			var paths = (desktop.Args ?? []).Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
			var vm = new MainWindowViewModel();
			var window = new MainWindow { DataContext = vm };
			vm.Initialize(paths);
			desktop.MainWindow = window;
		}

		base.OnFrameworkInitializationCompleted();
	}

	private static async Task StartServiceAsync(IClassicDesktopStyleApplicationLifetime desktop, string? address, bool replace, bool fileManager)
	{
		try
		{
			var (fileManagerOwned, portal) = await DBusIntegration.StartAsync(address, replace, fileManager);
			Console.WriteLine($"files: {DBusIntegration.FileManagerName} {(fileManagerOwned ? "owned" : fileManager ? "taken by another app" : "not requested")}, {DBusIntegration.PortalName} {(portal ? "owned" : "taken")}");
			if (!fileManagerOwned && !portal)
			{
				desktop.Shutdown(1);
				return;
			}
		}
		catch (Exception ex)
		{
			Console.Error.WriteLine("files: cannot start the D-Bus service: " + ex.Message);
			desktop.Shutdown(1);
			return;
		}

		// Quit once nothing has been open for a while; D-Bus starts the service again when it's needed.
		var idleSince = DateTime.UtcNow;
		var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
		timer.Tick += (_, _) =>
		{
			if (MainWindow.OpenWindows.Count > 0 || DBusIntegration.PendingCount > 0 || desktop.Windows.Count > 0)
				idleSince = DateTime.UtcNow;
			else if (DateTime.UtcNow - idleSince > TimeSpan.FromMinutes(10))
			{
				DBusIntegration.Stop();
				desktop.Shutdown();
			}
		};
		timer.Start();
	}

	private StyleInclude? _motionStyles;

	/// <summary>Adds or removes the Windows-style animations (Styles/Motion.axaml).</summary>
	public static void ApplyMotion(bool enabled)
	{
		if (Current is not App app)
			return;
		app._motionStyles ??= new StyleInclude(new Uri("avares://files/")) { Source = new Uri("avares://files/Styles/Motion.axaml") };
		var styles = app.Styles;
		if (enabled && !styles.Contains(app._motionStyles))
			styles.Add(app._motionStyles);
		else if (!enabled)
			styles.Remove(app._motionStyles);
	}

	public static void ApplyTheme(AppTheme theme)
	{
		if (Current is null)
			return;
		Current.RequestedThemeVariant = theme switch
		{
			AppTheme.Light => ThemeVariant.Light,
			AppTheme.Dark => ThemeVariant.Dark,
			_ => ThemeVariant.Default,
		};
	}
}
