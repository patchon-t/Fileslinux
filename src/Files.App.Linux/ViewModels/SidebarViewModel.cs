// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Files.App.Linux.Models;
using Files.App.Linux.Services;
using FluentIcons.Common;

namespace Files.App.Linux.ViewModels;

public sealed partial class SidebarViewModel : ObservableObject
{
	private static readonly IBrush AccentFolder = new ImmutableSolidColorBrush(Color.Parse("#FFC83D"));
	private static readonly IBrush DesktopBrush = new ImmutableSolidColorBrush(Color.Parse("#3A96DD"));
	private static readonly IBrush DownloadsBrush = new ImmutableSolidColorBrush(Color.Parse("#2EA043"));
	private static readonly IBrush DocumentsBrush = new ImmutableSolidColorBrush(Color.Parse("#5B8DEF"));
	private static readonly IBrush PicturesBrush = new ImmutableSolidColorBrush(Color.Parse("#2E9BD6"));
	private static readonly IBrush MusicBrush = new ImmutableSolidColorBrush(Color.Parse("#E3008C"));
	private static readonly IBrush VideosBrush = new ImmutableSolidColorBrush(Color.Parse("#8764B8"));
	private static readonly IBrush DriveBrush = new ImmutableSolidColorBrush(Color.Parse("#7A7A7A"));
	private static readonly IBrush HomeBrush = new ImmutableSolidColorBrush(Color.Parse("#E8A33D"));

	/// <summary>The color of the Home icon.</summary>
	public static IBrush HomeIconBrush => HomeBrush;

	/// <summary>How often free space on the drives is refreshed.</summary>
	public static readonly TimeSpan SpaceRefreshInterval = TimeSpan.FromMinutes(1);

	private string _mountSignature = string.Empty;
	private readonly DispatcherTimer? _timer;
	private readonly DispatcherTimer? _spaceTimer;
	private bool _checking;

	public ObservableCollection<SidebarItem> Items { get; } = [];

	public IReadOnlyList<DriveEntry> Drives { get; private set; } = [];

	public event EventHandler? DrivesChanged;

	[ObservableProperty]
	public partial SidebarItem? SelectedItem { get; set; }

	public SidebarViewModel(bool watchMounts = true)
	{
		Rebuild();
		Services.Icons.IconService.Changed += (_, _) => Rebuild();
		if (watchMounts)
		{
			_timer = new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, (_, _) => _ = CheckMountsAsync(refreshSpace: false));
			_timer.Start();
			_spaceTimer = new DispatcherTimer(SpaceRefreshInterval, DispatcherPriority.Background, (_, _) => _ = CheckMountsAsync(refreshSpace: true));
			_spaceTimer.Start();
		}
	}

	public static List<string> DefaultPinned() =>
	[
		XdgPaths.GetUserDir("DESKTOP"),
		XdgPaths.GetUserDir("DOWNLOAD"),
		XdgPaths.GetUserDir("DOCUMENTS"),
		XdgPaths.GetUserDir("PICTURES"),
		XdgPaths.GetUserDir("MUSIC"),
		XdgPaths.GetUserDir("VIDEOS"),
		TrashService.TrashUri,
	];

	public static List<string> PinnedPaths => SettingsService.Current.PinnedFolders ?? DefaultPinned();

	/// <summary>Place key used to look up icons in icon themes and packs.</summary>
	public static string PlaceKey(string? path)
	{
		if (path is null || path == XdgPaths.Home)
			return "home";
		if (path == TrashService.TrashUri)
			return TrashService.Default.IsEmpty() ? "trash" : "trash-full";
		if (path == XdgPaths.GetUserDir("DESKTOP"))
			return "desktop";
		if (path == XdgPaths.GetUserDir("DOWNLOAD"))
			return "downloads";
		if (path == XdgPaths.GetUserDir("DOCUMENTS"))
			return "documents";
		if (path == XdgPaths.GetUserDir("PICTURES"))
			return "pictures";
		if (path == XdgPaths.GetUserDir("MUSIC"))
			return "music";
		if (path == XdgPaths.GetUserDir("VIDEOS"))
			return "videos";
		if (path == "/")
			return "drive";
		return "folder";
	}

	public static (string Name, Symbol Icon, IBrush Brush) Describe(string path)
	{
		if (path == TrashService.TrashUri)
			return (Loc.Get("Trash", "Trash"), Symbol.Delete, DriveBrush);
		if (path == XdgPaths.Home)
			return (Path.GetFileName(path), Symbol.Home, HomeBrush);
		if (path == XdgPaths.GetUserDir("DESKTOP"))
			return (Loc.Get("Desktop", "Desktop"), Symbol.Desktop, DesktopBrush);
		if (path == XdgPaths.GetUserDir("DOWNLOAD"))
			return (Loc.Get("Downloads", "Downloads"), Symbol.ArrowDownload, DownloadsBrush);
		if (path == XdgPaths.GetUserDir("DOCUMENTS"))
			return (Loc.Get("Documents", "Documents"), Symbol.Document, DocumentsBrush);
		if (path == XdgPaths.GetUserDir("PICTURES"))
			return (Loc.Get("Pictures", "Pictures"), Symbol.Image, PicturesBrush);
		if (path == XdgPaths.GetUserDir("MUSIC"))
			return (Loc.Get("Music", "Music"), Symbol.MusicNote2, MusicBrush);
		if (path == XdgPaths.GetUserDir("VIDEOS"))
			return (Loc.Get("Videos", "Videos"), Symbol.Video, VideosBrush);
		if (path == "/")
			return (Loc.Get("FileSystem", "File System"), Symbol.HardDrive, DriveBrush);
		return (Path.GetFileName(path.TrimEnd('/')) is { Length: > 0 } n ? n : path, Symbol.Folder, AccentFolder);
	}

	public void Rebuild()
	{
		var selectedPath = SelectedItem?.Path;
		var selectedKind = SelectedItem?.Kind;
		var collapsed = Items.Where(i => i.IsHeader && !i.IsExpanded).Select(i => i.Section).ToHashSet();

		Items.Clear();
		Items.Add(new SidebarItem { Text = Loc.Get("Home", "Home"), Kind = SidebarItemKind.Home, Icon = Symbol.Home, IconBrush = HomeBrush, PlaceKey = "home" });

		Items.Add(new SidebarItem { Text = Loc.Get("Pinned", "Pinned"), Kind = SidebarItemKind.Header, Section = SidebarSection.Pinned, IsExpanded = !collapsed.Contains(SidebarSection.Pinned) });
		foreach (var path in PinnedPaths)
		{
			if (path != TrashService.TrashUri && !Directory.Exists(path))
				continue;
			var (name, icon, brush) = Describe(path);
			Items.Add(new SidebarItem
			{
				Text = name,
				Path = path,
				Icon = icon,
				IconBrush = brush,
				Kind = path == TrashService.TrashUri ? SidebarItemKind.Trash : SidebarItemKind.Pinned,
				Section = SidebarSection.Pinned,
				PlaceKey = PlaceKey(path),
			});
		}

		Items.Add(new SidebarItem { Text = Loc.Get("Drives", "Drives"), Kind = SidebarItemKind.Header, Section = SidebarSection.Drives, IsExpanded = !collapsed.Contains(SidebarSection.Drives) });
		Drives = MountService.GetDrives();
		_mountSignature = string.Join("|", Drives.Select(d => d.MountPoint));
		foreach (var d in Drives)
		{
			Items.Add(new SidebarItem
			{
				Text = d.Name,
				Path = d.MountPoint,
				Icon = d.IsRoot ? Symbol.HardDrive : (d.IsRemovable ? Symbol.UsbStick : Symbol.Storage),
				IconBrush = DriveBrush,
				Kind = SidebarItemKind.Drive,
				Section = SidebarSection.Drives,
				PlaceKey = d.IsRemovable ? "drive-removable" : "drive",
				Drive = ToInfo(d),
			});
		}

		UpdateVisibility();
		SelectedItem = Items.FirstOrDefault(i => i.Kind == selectedKind && i.Path == selectedPath);
		DrivesChanged?.Invoke(this, EventArgs.Empty);
	}

	public void ToggleSection(SidebarItem header)
	{
		header.IsExpanded = !header.IsExpanded;
		UpdateVisibility();
	}

	private void UpdateVisibility()
	{
		var expanded = Items.Where(i => i.IsHeader).ToDictionary(i => i.Section, i => i.IsExpanded);
		foreach (var item in Items)
		{
			if (!item.IsHeader && item.Section != SidebarSection.None)
				item.IsVisible = expanded.GetValueOrDefault(item.Section, true);
		}
	}

	/// <summary>Rebuilds the drive list when drives are mounted or unmounted, and refreshes free space when asked.</summary>
	public async Task CheckMountsAsync(bool refreshSpace)
	{
		if (_checking)
			return;
		_checking = true;
		try
		{
			// Reading mounts and free space can block on slow or stale (network) mounts, so do it off the UI thread.
			IReadOnlyList<DriveEntry> drives;
			try
			{
				drives = await Task.Run(MountService.GetDrives);
			}
			catch
			{
				return; // Try again on the next tick.
			}

			var sig = string.Join("|", drives.Select(d => d.MountPoint));
			if (sig != _mountSignature)
				Rebuild();
			else if (refreshSpace)
				UpdateSpace(drives);
		}
		finally
		{
			_checking = false;
		}
	}

	/// <summary>Updates the free space of the listed drives without rebuilding the sidebar.</summary>
	public void UpdateSpace(IReadOnlyList<DriveEntry> drives)
	{
		var changed = false;
		foreach (var d in drives)
		{
			var item = Items.FirstOrDefault(i => i.Kind == SidebarItemKind.Drive && i.Path == d.MountPoint);
			if (item?.Drive is not { } old || (old.FreeBytes == d.FreeBytes && old.TotalBytes == d.TotalBytes))
				continue;
			item.Drive = ToInfo(d);
			changed = true;
		}
		if (!changed)
			return;
		Drives = drives;
		DrivesChanged?.Invoke(this, EventArgs.Empty);
	}

	private static DriveEntryInfo ToInfo(DriveEntry d)
		=> new(d.MountPoint, d.Device, d.FsType, d.TotalBytes, d.FreeBytes, d.IsRemovable, d.SpaceText, d.UsedPercent, d.IsLowOnSpace);

	/// <summary>Highlights the sidebar entry that matches the current location.</summary>
	public void SyncSelection(string? currentPath)
	{
		SidebarItem? match;
		if (currentPath is null)
			match = Items.FirstOrDefault(i => i.Kind == SidebarItemKind.Home);
		else
			match = Items.FirstOrDefault(i => !i.IsHeader && i.Path == currentPath);
		SelectedItem = match;
	}

	public bool IsPinned(string path) => PinnedPaths.Contains(path);

	public void Pin(string path)
	{
		var list = PinnedPaths.ToList();
		if (list.Contains(path))
			return;
		list.Add(path);
		SettingsService.Current.PinnedFolders = list;
		SettingsService.Save();
		Rebuild();
	}

	public void Unpin(string path)
	{
		var list = PinnedPaths.ToList();
		if (!list.Remove(path))
			return;
		SettingsService.Current.PinnedFolders = list;
		SettingsService.Save();
		Rebuild();
	}

	public void MovePinned(string path, int delta)
	{
		var list = PinnedPaths.ToList();
		var index = list.IndexOf(path);
		var target = index + delta;
		if (index < 0 || target < 0 || target >= list.Count)
			return;
		list.RemoveAt(index);
		list.Insert(target, path);
		SettingsService.Current.PinnedFolders = list;
		SettingsService.Save();
		Rebuild();
	}
}
