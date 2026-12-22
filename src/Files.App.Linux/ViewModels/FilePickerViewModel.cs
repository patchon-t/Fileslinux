// Copyright (c) Files Community
// Licensed under the MIT License.

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Files.App.Linux.Models;
using Files.App.Linux.Services;

namespace Files.App.Linux.ViewModels;

public enum FilePickerMode
{
	/// <summary>Choose one or more existing files.</summary>
	Open,

	/// <summary>Choose a folder and a name to save to.</summary>
	Save,

	/// <summary>Choose a folder.</summary>
	Folder,
}

/// <summary>A file type choice: patterns are globs ("*.png"); MIME types are turned into their globs.</summary>
public sealed record FilePickerFilter(string Name, IReadOnlyList<string> Globs, IReadOnlyList<string> MimeTypes)
{
	private IReadOnlyList<string>? _all;

	public IReadOnlyList<string> AllGlobs => _all ??= Globs.Concat(MimeTypes.SelectMany(MimeGlobs.GlobsFor)).Distinct().ToList();

	public bool Matches(string name) => AllGlobs.Count == 0 || AllGlobs.Any(g => g == "*" || MimeGlobs.Match(g, name));

	public override string ToString() => Name;
}

/// <summary>What an app asked for (through the xdg-desktop-portal FileChooser, or from inside Files).</summary>
public sealed record FilePickerRequest(FilePickerMode Mode)
{
	public string? Title { get; init; }

	public string? AcceptLabel { get; init; }

	public bool Multiple { get; init; }

	public IReadOnlyList<FilePickerFilter> Filters { get; init; } = [];

	public int CurrentFilter { get; init; }

	/// <summary>Suggested file name when saving.</summary>
	public string? CurrentName { get; init; }

	public string? CurrentFolder { get; init; }

	/// <summary>An existing file to save over (its folder and name are suggested).</summary>
	public string? CurrentFile { get; init; }

	/// <summary>Saving several files (SaveFiles): their names; the user picks the folder.</summary>
	public IReadOnlyList<string> SaveFileNames { get; init; } = [];

	/// <summary>The asking app's window ("x11:&lt;hex id&gt;" or "wayland:&lt;handle&gt;"), to stay above it.</summary>
	public string? ParentWindow { get; init; }

	/// <summary>The portal's request object path, so the portal can close this dialog.</summary>
	public string? Handle { get; init; }
}

public sealed record FilePickerResult(IReadOnlyList<string> Paths, FilePickerFilter? Filter);

/// <summary>
/// Turns a Files window into a file dialog, like the Windows app's file picker: browse with all of Files, then
/// pick with the bar at the bottom (file name, type, Open/Save and Cancel).
/// </summary>
public sealed partial class FilePickerViewModel : ObservableObject
{
	private readonly TaskCompletionSource<FilePickerResult?> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly MainWindowViewModel _main;

	public FilePickerViewModel(MainWindowViewModel main, FilePickerRequest request)
	{
		_main = main;
		Request = request;
		Filters = request.Filters;
		SelectedFilter = Filters.Count == 0 ? null : Filters[Math.Clamp(request.CurrentFilter, 0, Filters.Count - 1)];
		FileName = request.CurrentName ?? (request.CurrentFile is { } f ? Path.GetFileName(f) : string.Empty);
	}

	public FilePickerRequest Request { get; }

	public FilePickerMode Mode => Request.Mode;

	public string? Handle => Request.Handle;

	public bool IsSave => Mode == FilePickerMode.Save;

	public bool ShowsFileName => Mode != FilePickerMode.Folder;

	public IReadOnlyList<FilePickerFilter> Filters { get; }

	public bool HasFilters => Filters.Count > 1;

	public string Title => Request.Title ?? Mode switch
	{
		FilePickerMode.Save => Loc.Get("SaveAs", "Save as"),
		FilePickerMode.Folder => Loc.Get("SelectFolder", "Select folder"),
		_ => Loc.Get("Open", "Open"),
	};

	public string AcceptLabel => StripMnemonic(Request.AcceptLabel) ?? Mode switch
	{
		FilePickerMode.Save => Loc.Get("Save", "Save"),
		FilePickerMode.Folder => Loc.Get("SelectFolder", "Select folder"),
		_ => Loc.Get("Open", "Open"),
	};

	/// <summary>The folder the dialog starts in.</summary>
	public string? StartFolder => Request.CurrentFolder is { } f && Directory.Exists(f) ? f
		: Request.CurrentFile is { } file && Path.GetDirectoryName(file) is { } dir && Directory.Exists(dir) ? dir
		: Mode == FilePickerMode.Save ? XdgPaths.GetUserDir("DOWNLOAD") is { } dl && Directory.Exists(dl) ? dl : XdgPaths.Home
		: XdgPaths.Home;

	[ObservableProperty]
	public partial string FileName { get; set; } = string.Empty;

	[ObservableProperty]
	public partial FilePickerFilter? SelectedFilter { get; set; }

	partial void OnSelectedFilterChanged(FilePickerFilter? value)
	{
		_main.SelectedTab?.RefreshCommand.Execute(null);
		// Saving: switch the typed name to the new type's extension, as Windows does.
		if (IsSave && value?.Globs.FirstOrDefault(g => g.StartsWith("*.", StringComparison.Ordinal) && g.IndexOfAny(['*', '?', '['], 1) < 0) is { } glob
			&& !string.IsNullOrWhiteSpace(FileName))
			FileName = Path.GetFileNameWithoutExtension(FileName) + glob[1..];
	}

	public Task<FilePickerResult?> Completion => _done.Task;

	public bool IsDone => _done.Task.IsCompleted;

	/// <summary>Raised when the dialog finished, so its window closes.</summary>
	public event EventHandler? Finished;

	/// <summary>Whether a file shows in the list: folders always, files when they match the type.</summary>
	public bool Shows(FileItem item) => item.IsDirectory || (Mode != FilePickerMode.Folder && (SelectedFilter?.Matches(item.Name) ?? true));

	/// <summary>Saving: picking a file copies its name into the name box.</summary>
	public void OnSelectionChanged(IReadOnlyList<FileItem> selection)
	{
		if (Mode != FilePickerMode.Folder && selection.Count == 1 && !selection[0].IsDirectory)
			FileName = selection[0].Name;
		else if (Mode == FilePickerMode.Open && selection.Count > 1)
			FileName = string.Join(" ", selection.Where(i => !i.IsDirectory).Select(i => "\"" + i.Name + "\""));
	}

	/// <summary>Double-clicking a file (or Enter) picks it instead of opening it.</summary>
	public bool TryPickItem(FileItem item)
	{
		if (item.IsDirectory || Mode == FilePickerMode.Folder)
			return false;
		FileName = item.Name;
		_ = AcceptAsync();
		return true;
	}

	[RelayCommand]
	private async Task AcceptAsync()
	{
		var tab = _main.SelectedTab;
		var folder = tab?.CurrentPath;
		if (IsDone || tab is null)
			return;

		switch (Mode)
		{
			case FilePickerMode.Folder:
			{
				var selectedFolders = tab.SelectedItems.Where(i => i.IsDirectory).ToList();
				var chosen = selectedFolders.Count == 1 ? selectedFolders[0].FullPath : folder;
				if (chosen is not null && Directory.Exists(chosen))
					Complete(Request.SaveFileNames.Count > 0 ? Request.SaveFileNames.Select(n => Path.Combine(chosen, n)).ToList() : [chosen]);
				return;
			}
			case FilePickerMode.Open:
			{
				var files = tab.SelectedItems.Where(i => !i.IsDirectory).Select(i => i.FullPath).ToList();
				if (files.Count == 0 && folder is not null && ResolveTyped(folder) is { } typed)
				{
					if (Directory.Exists(typed))
					{
						tab.NavigateTo(typed);
						FileName = string.Empty;
						return;
					}
					if (File.Exists(typed))
						files.Add(typed);
				}
				if (files.Count == 0 && tab.SelectedItems.Count == 1 && tab.SelectedItems[0].IsDirectory)
				{
					tab.NavigateTo(tab.SelectedItems[0].FullPath);
					return;
				}
				if (files.Count > 0)
					Complete(Request.Multiple ? files : [files[0]]);
				return;
			}
			default:
			{
				if (folder is null || ResolveTyped(folder) is not { } target)
					return;
				if (Directory.Exists(target))
				{
					tab.NavigateTo(target);
					FileName = string.Empty;
					return;
				}
				if (File.Exists(target))
				{
					var (overwrite, _) = await _main.Dialogs.ConfirmAsync(
						Loc.Get("ConfirmSaveAs", "Confirm Save As"),
						string.Format(Loc.Get("ReplaceFileQuestion", "\"{0}\" already exists. Do you want to replace it?"), Path.GetFileName(target)),
						Loc.Get("Replace", "Replace"),
						null);
					if (!overwrite)
						return;
				}
				Complete([target]);
				return;
			}
		}
	}

	/// <summary>The typed name as a full path (it may be relative to the current folder, absolute, or use ~).</summary>
	internal string? ResolveTyped(string folder)
	{
		var name = FileName.Trim().Trim('"');
		if (name.Length == 0)
			return null;
		if (name == "~" || name.StartsWith("~/", StringComparison.Ordinal))
			name = XdgPaths.Home + name[1..];
		return Path.GetFullPath(Path.IsPathRooted(name) ? name : Path.Combine(folder, name));
	}

	[RelayCommand]
	public void Cancel()
	{
		if (_done.TrySetResult(null))
			Finished?.Invoke(this, EventArgs.Empty);
	}

	private void Complete(IReadOnlyList<string> paths)
	{
		if (_done.TrySetResult(new FilePickerResult(paths, SelectedFilter)))
			Finished?.Invoke(this, EventArgs.Empty);
	}

	/// <summary>GTK labels mark the access key with an underscore ("_Save").</summary>
	private static string? StripMnemonic(string? label) => label?.Replace("__", "\u0001", StringComparison.Ordinal).Replace("_", string.Empty, StringComparison.Ordinal).Replace('\u0001', '_');
}
