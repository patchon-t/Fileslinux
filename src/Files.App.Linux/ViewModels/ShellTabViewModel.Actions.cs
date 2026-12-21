// Copyright (c) Files Community
// Licensed under the MIT License.

using CommunityToolkit.Mvvm.Input;
using Files.App.Linux.Models;
using Files.App.Linux.Services;

namespace Files.App.Linux.ViewModels;

/// <summary>Right-click menu actions: open with, print, duplicate, links, archives, send to, wallpaper, rotate, templates.</summary>
public sealed partial class ShellTabViewModel
{
	private List<string> SelectedPaths => SelectedItems.Select(i => i.FullPath).ToList();

	private List<string> SelectedFiles => SelectedItems.Where(i => !i.IsDirectory && i.TrashEntry is null).Select(i => i.FullPath).ToList();

	/// <summary>Opens the selected files with the given app (all of them at once, as one launch).</summary>
	public void OpenWith(DesktopApp app, IReadOnlyList<string>? files = null)
	{
		files ??= SelectedFiles;
		if (files.Count == 0)
			return;
		try
		{
			LauncherService.LaunchApp(app, files);
		}
		catch (Exception ex)
		{
			_ = Dialogs.ShowErrorAsync(Loc.Get("OpenWith", "Open with"), ex.Message);
		}
	}

	/// <summary>"Choose another app": every installed app, optionally made the default for this type.</summary>
	[RelayCommand]
	private async Task ChooseAppAsync()
	{
		var files = SelectedFiles;
		if (files.Count == 0)
			return;
		var mime = FileIconService.GetMimeType(Path.GetFileName(files[0]));
		var description = files.Count == 1 ? Path.GetFileName(files[0]) : $"{files.Count} files";
		if (mime is not null)
			description += $" ({mime})";
		var candidates = FileActionsService.AppsForAll(files);
		var others = LauncherService.GetInstalledApps().Where(a => candidates.All(c => c.Id != a.Id));
		var choice = await Dialogs.ChooseAppAsync(description, [.. candidates, .. others]);
		if (choice is not { } picked)
			return;
		if (picked.Always && mime is not null && !FileActionsService.SetDefaultApp(picked.App, mime))
			await Dialogs.ShowErrorAsync(Loc.Get("OpenWith", "Open with"), $"Couldn't make {picked.App.Name} the default app.");
		OpenWith(picked.App, files);
		if (picked.Always)
			await LoadAsync(); // File icons follow the default app.
	}

	// ---------------- Print ----------------

	public bool SelectionCanPrint => SelectedFiles is { Count: > 0 } files && files.Count == SelectedItems.Count && files.All(PrintService.CanPrint);

	[RelayCommand]
	private async Task PrintAsync()
	{
		var files = SelectedFiles;
		if (files.Count == 0)
			return;
		var title = Loc.Get("Key.Print", "Print");
		if (!PrintService.IsAvailable)
		{
			await Dialogs.ShowErrorAsync(title, "Printing needs CUPS. Install the \"cups\" and \"cups-client\" packages.");
			return;
		}
		var options = await Dialogs.ShowPrintAsync(files, await Task.Run(PrintService.GetPrinters));
		if (options is null)
			return;
		var op = _main.Operations.Start($"{title}: {(files.Count == 1 ? Path.GetFileName(files[0]) : $"{files.Count} files")}");
		try
		{
			await PrintService.PrintAsync(files, options, op.Cancellation.Token);
			_main.Operations.Complete(op);
		}
		catch (OperationCanceledException)
		{
			_main.Operations.Complete(op);
		}
		catch (Exception ex)
		{
			_main.Operations.Complete(op, ex.Message);
			await Dialogs.ShowErrorAsync(title, ex.Message);
		}
	}

	// ---------------- Duplicate, links, new folder with selection ----------------

	[RelayCommand]
	private async Task DuplicateAsync()
	{
		if (!HasSelection || !IsFolder || IsSearchResults)
			return;
		var sources = SelectedPaths;
		var op = _main.Operations.Start(Loc.Get("Copy", "Copy") + ": " + (sources.Count == 1 ? Path.GetFileName(sources[0]) : $"{sources.Count} items"));
		var created = new List<string>();
		try
		{
			var log = new List<(string Source, string Target)>();
			foreach (var source in sources)
			{
				var target = FileActionsService.DuplicateName(source);
				// A hidden scratch folder next to the original keeps the copy on the same drive, so the final move is a rename.
				var temp = Path.Combine(Path.GetDirectoryName(target)!, ".files-dup-" + Guid.NewGuid().ToString("N")[..8]);
				Directory.CreateDirectory(temp);
				try
				{
					// Copy into a scratch folder, then move the copy next to the original under its new name.
					var copies = await FileOperationsService.TransferAsync([source], temp, move: false, _ => Task.FromResult(new ConflictResolution(ConflictChoice.KeepBoth, true)), null, op.Cancellation.Token);
					foreach (var copy in copies)
					{
						await Task.Run(() =>
						{
							if (Directory.Exists(copy) && new DirectoryInfo(copy).LinkTarget is null)
								Directory.Move(copy, target);
							else
								File.Move(copy, target);
						});
						created.Add(target);
						log.Add((source, target));
					}
				}
				finally
				{
					try
					{
						Directory.Delete(temp, recursive: true);
					}
					catch
					{
					}
				}
			}
			_main.Operations.Complete(op);
			if (log.Count > 0)
				UndoService.Record(UndoService.ForCopy(log));
		}
		catch (OperationCanceledException)
		{
			_main.Operations.Complete(op);
		}
		catch (Exception ex)
		{
			_main.Operations.Complete(op, ex.Message);
			await Dialogs.ShowErrorAsync(Loc.Get("Copy", "Copy"), ex.Message);
		}
		SelectAfterRefresh(created);
	}

	[RelayCommand]
	private async Task CreateLinkAsync()
	{
		if (!HasSelection || !IsFolder || IsSearchResults)
			return;
		var created = new List<string>();
		try
		{
			foreach (var path in SelectedPaths)
			{
				var link = FileActionsService.CreateLink(path, CurrentPath!);
				created.Add(link);
				UndoService.Record(UndoService.ForCreate(link));
			}
		}
		catch (Exception ex)
		{
			await Dialogs.ShowErrorAsync(Loc.Get("CreateShortcut", "Create shortcut"), ex.Message);
		}
		SelectAfterRefresh(created);
	}

	[RelayCommand]
	private async Task MoveToNewFolderAsync()
	{
		if (!HasSelection || !IsFolder || IsSearchResults)
			return;
		var sources = SelectedPaths;
		var title = "Move to new folder";
		var name = await Dialogs.PromptAsync(title, null, UniqueChildName(Loc.Get("NewFolder", "New folder")), Loc.Get("Move", "Move"), selectNameWithoutExtension: false);
		if (string.IsNullOrWhiteSpace(name))
			return;
		try
		{
			var folder = FileOperationsService.CreateFolder(CurrentPath!, name.Trim());
			await _main.TransferAsync(sources, folder, move: true);
			SelectAfterRefresh([folder]);
		}
		catch (Exception ex)
		{
			await Dialogs.ShowErrorAsync(title, ex.Message);
		}
	}

	[RelayCommand]
	private async Task CopyNameAsync()
	{
		if (HasSelection)
			await ClipboardService.SetTextAsync(string.Join("\n", SelectedItems.Select(i => i.Name)));
	}

	// ---------------- Archives ----------------

	[RelayCommand]
	private async Task CompressAsAsync(ArchiveFormat format)
	{
		if (!HasSelection || !IsFolder)
			return;
		var items = SelectedItems.ToList();
		var parent = items[0].ParentPath ?? CurrentPath!;
		var baseName = items.Count == 1
			? (items[0].IsDirectory ? items[0].Name : Path.GetFileNameWithoutExtension(items[0].Name))
			: Path.GetFileName(CurrentPath!.TrimEnd('/')) is { Length: > 0 } n ? n : "Archive";
		var op = _main.Operations.Start(Loc.Get("Compress", "Compress") + ": " + baseName + FileActionsService.Extension(format));
		try
		{
			var target = await FileActionsService.CompressAsync(items.Select(i => i.FullPath).ToList(), Path.Combine(parent, baseName), format, op.Cancellation.Token);
			_main.Operations.Complete(op);
			UndoService.Record(UndoService.ForCreate(target));
			SelectAfterRefresh([target]);
		}
		catch (OperationCanceledException)
		{
			_main.Operations.Complete(op);
		}
		catch (Exception ex)
		{
			_main.Operations.Complete(op, ex.Message);
			await Dialogs.ShowErrorAsync(Loc.Get("Compress", "Compress"), ex.Message);
		}
	}

	/// <summary>Extracts the archive's contents straight into the current folder (Extract here).</summary>
	[RelayCommand]
	private async Task ExtractHereAsync()
	{
		if (!SelectionIsArchive || !IsFolder)
			return;
		var item = SelectedItems[0];
		var op = _main.Operations.Start(Loc.Get("ExtractHere", "Extract here") + ": " + item.Name);
		try
		{
			// Extract into a scratch folder, then move the contents here, so name clashes ask like any other move.
			var temp = Path.Combine(CurrentPath!, ".files-extract-" + Guid.NewGuid().ToString("N")[..8]);
			try
			{
				await FileOperationsService.ExtractAsync(item.FullPath, temp, op.Cancellation.Token);
				var entries = Directory.EnumerateFileSystemEntries(temp).ToList();
				_main.Operations.Complete(op);
				var created = await _main.TransferAsync(entries, CurrentPath!, move: true);
				SelectAfterRefresh(created);
			}
			finally
			{
				if (Directory.Exists(temp))
					Directory.Delete(temp, recursive: true);
			}
		}
		catch (OperationCanceledException)
		{
			_main.Operations.Complete(op);
		}
		catch (Exception ex)
		{
			_main.Operations.Complete(op, ex.Message);
			await Dialogs.ShowErrorAsync(Loc.Get("ExtractHere", "Extract here"), ex.Message);
		}
	}

	// ---------------- Images ----------------

	public bool SelectionIsImage => SelectedItems.Count == 1 && !SelectedItems[0].IsDirectory && FileActionsService.IsImage(SelectedItems[0].FullPath);

	public bool SelectionCanRotate => SelectedItems.Count > 0 && SelectedItems.All(i => !i.IsDirectory && FileActionsService.CanRotate(i.FullPath));

	[RelayCommand]
	private async Task SetAsWallpaperAsync()
	{
		if (!SelectionIsImage)
			return;
		var path = SelectedItems[0].FullPath;
		if (!await Task.Run(() => FileActionsService.SetWallpaper(path)))
			await Dialogs.ShowErrorAsync(Loc.Get("SetAsBackground", "Set as desktop background"), "Files couldn't change the background on this desktop.");
	}

	[RelayCommand]
	private async Task RotateAsync(bool clockwise)
	{
		if (!SelectionCanRotate)
			return;
		var paths = SelectedPaths;
		try
		{
			foreach (var path in paths)
				await FileActionsService.RotateAsync(path, clockwise);
		}
		catch (Exception ex)
		{
			await Dialogs.ShowErrorAsync(Loc.Get("FailedToRotateImage", "Failed to rotate the image"), ex.Message);
		}
		foreach (var item in Items.Where(i => paths.Contains(i.FullPath)))
			item.Thumbnail = null;
		SelectAfterRefresh(paths);
	}

	// ---------------- Send to ----------------

	public async Task SendToAsync(SendTarget target)
	{
		var paths = SelectedPaths;
		if (paths.Count == 0)
			return;
		try
		{
			switch (target.Kind)
			{
				case "desktop":
					Directory.CreateDirectory(target.Path!);
					foreach (var p in paths)
						FileActionsService.CreateLink(p, target.Path!);
					break;
				case "folder":
				case "drive":
					await _main.TransferAsync(paths, target.Path!, move: false);
					break;
				default:
					FileActionsService.Send(target, SelectedFiles);
					break;
			}
		}
		catch (Exception ex)
		{
			await Dialogs.ShowErrorAsync(Loc.Get("SendTo", "Send to"), ex.Message);
		}
	}

	// ---------------- New from template ----------------

	/// <summary>Files in ~/Templates, offered under New (as in GNOME Files and Dolphin).</summary>
	public static IReadOnlyList<string> GetTemplates()
	{
		var dir = XdgPaths.GetUserDir("TEMPLATES");
		if (!Directory.Exists(dir) || Path.GetFullPath(dir).TrimEnd('/') == Path.GetFullPath(XdgPaths.Home).TrimEnd('/'))
			return [];
		try
		{
			return Directory.EnumerateFiles(dir).Where(f => !Path.GetFileName(f).StartsWith('.')).OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase).Take(30).ToList();
		}
		catch
		{
			return [];
		}
	}

	public async Task NewFromTemplateAsync(string template)
	{
		if (!CanCreateItems)
			return;
		var title = Loc.Get("BaseLayoutContextFlyoutNew.Label", "New");
		var name = await Dialogs.PromptAsync(title, null, UniqueChildName(Path.GetFileName(template)), Loc.Get("Create", "Create"));
		if (string.IsNullOrWhiteSpace(name))
			return;
		try
		{
			FileOperationsService.ValidateName(name.Trim());
			var target = Path.Combine(CurrentPath!, name.Trim());
			if (FileOperationsService.Exists(target))
				throw new IOException($"\"{name.Trim()}\" already exists.");
			await Task.Run(() => File.Copy(template, target));
			UndoService.Record(UndoService.ForCreate(target));
			_pendingSelectPath = target;
			await LoadAsync();
		}
		catch (Exception ex)
		{
			await Dialogs.ShowErrorAsync(title, ex.Message);
		}
	}
}
