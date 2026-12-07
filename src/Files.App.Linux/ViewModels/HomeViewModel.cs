// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Files.App.Linux.Models;
using Files.App.Linux.Services;
using FluentIcons.Common;

namespace Files.App.Linux.ViewModels;

public sealed record QuickAccessCard(string Name, string Path, Symbol Icon, IBrush Brush, IImage? CustomIcon = null)
{
	public bool HasCustomIcon => CustomIcon is not null;

	public bool UsesBuiltinArt => CustomIcon is null;

	/// <summary>Folders show the folder artwork with a small badge; the trash shows its own icon only.</summary>
	public bool ShowBadge => CustomIcon is null && Path != TrashService.TrashUri && Icon != Symbol.Folder;
}

public sealed record DriveCard(string Name, string Path, Symbol Icon, string SpaceText, double UsedPercent, bool IsLowOnSpace, string FsType, IImage? CustomIcon = null, bool IsRoot = false, bool IsRemovable = false)
{
	public bool HasCustomIcon => CustomIcon is not null;

	public bool UsesBuiltinArt => CustomIcon is null;
}

/// <summary>Home page widgets: Quick access, Drives, Recent files (as on Windows).</summary>
public sealed partial class HomeViewModel : ObservableObject
{
	public ObservableCollection<QuickAccessCard> QuickAccess { get; } = [];

	public ObservableCollection<DriveCard> Drives { get; } = [];

	public ObservableCollection<FileItem> RecentFiles { get; } = [];

	[ObservableProperty]
	public partial bool HasRecentFiles { get; set; }

	/// <summary>Updates the drive cards in place, so the page doesn't flicker when only free space changed.</summary>
	public void UpdateDrives(SidebarViewModel sidebar)
	{
		var cards = sidebar.Drives.Select(d => new DriveCard(
			d.Name,
			d.MountPoint,
			d.IsRoot ? Symbol.HardDrive : (d.IsRemovable ? Symbol.UsbStick : Symbol.Storage),
			d.SpaceText,
			d.UsedPercent,
			d.IsLowOnSpace,
			d.FsType,
			Services.Icons.IconService.GetPlaceIcon(d.IsRemovable ? "drive-removable" : "drive", 64),
			d.IsRoot,
			d.IsRemovable)).ToList();

		if (cards.Select(c => c.Path).SequenceEqual(Drives.Select(c => c.Path)))
		{
			for (var i = 0; i < cards.Count; i++)
			{
				if (Drives[i] != cards[i])
					Drives[i] = cards[i];
			}
			return;
		}

		Drives.Clear();
		foreach (var card in cards)
			Drives.Add(card);
	}

	public void Load(SidebarViewModel sidebar)
	{
		QuickAccess.Clear();
		foreach (var path in SidebarViewModel.PinnedPaths)
		{
			if (path != TrashService.TrashUri && !Directory.Exists(path))
				continue;
			var (name, icon, brush) = SidebarViewModel.Describe(path);
			QuickAccess.Add(new QuickAccessCard(name, path, icon, brush, Services.Icons.IconService.GetPlaceIcon(SidebarViewModel.PlaceKey(path), 96)));
		}

		UpdateDrives(sidebar);

		_ = Task.Run(() =>
		{
			var recent = FileSystemService.GetRecentFiles();
			Dispatcher.UIThread.Post(() =>
			{
				RecentFiles.Clear();
				foreach (var r in recent)
					RecentFiles.Add(r);
				HasRecentFiles = RecentFiles.Count > 0;
			});
		});
	}
}
