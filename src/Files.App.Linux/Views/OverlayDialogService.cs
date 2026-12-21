// Copyright (c) Files Community
// Licensed under the MIT License.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Files.App.Linux.Helpers;
using Files.App.Linux.Services;

namespace Files.App.Linux.Views;

/// <summary>Shows dialogs as a centered card over a dimmed window, like WinUI's ContentDialog.</summary>
public sealed class OverlayDialogService(MainWindow window) : IDialogService
{
	private readonly SemaphoreSlim _gate = new(1, 1);
	private Action<object?, KeyEventArgs>? _keyHandler;

	/// <summary>Chooses the primary button of the open dialog (e.g. double-clicking an app in "Open with").</summary>
	private Action? _acceptPrimary;

	/// <summary>Called by the window for every key press while a dialog is open (Enter = primary, Esc = cancel).</summary>
	public void HandleKey(KeyEventArgs e) => _keyHandler?.Invoke(this, e);

	private Panel Layer => window.DialogLayer;

	private Border Card => window.DialogCard;

	private async Task<T> ShowAsync<T>(string title, Control? body, IReadOnlyList<(string Text, T Result, bool IsPrimary, bool IsDestructive)> buttons, T cancelResult, Control? initialFocus = null, Func<T, bool>? validate = null)
	{
		await _gate.WaitAsync();
		try
		{
			var previousFocus = window.FocusManager?.GetFocusedElement() as IInputElement;
			var tcs = new TaskCompletionSource<T>();

			var content = new StackPanel { Margin = new Thickness(24, 24, 24, 24), Spacing = 12 };
			content.Children.Add(new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
			if (body is not null)
				content.Children.Add(body);

			var footer = new Grid { Margin = new Thickness(24, 20), ColumnDefinitions = new ColumnDefinitions(string.Join(",", Enumerable.Repeat("*", buttons.Count))) };
			Button? primary = null;
			for (int i = 0; i < buttons.Count; i++)
			{
				var (text, result, isPrimary, isDestructive) = buttons[i];
				var button = new Button
				{
					Content = text,
					HorizontalAlignment = HorizontalAlignment.Stretch,
					HorizontalContentAlignment = HorizontalAlignment.Center,
					Margin = new Thickness(i == 0 ? 0 : 4, 0, i == buttons.Count - 1 ? 0 : 4, 0),
					MinWidth = 96,
				};
				if (isDestructive)
					button.Classes.Add("danger");
				else if (isPrimary)
					button.Classes.Add("accent");
				if (isPrimary)
					primary ??= button;
				button.Click += (_, _) =>
				{
					if (validate is null || validate(result))
						tcs.TrySetResult(result);
				};
				Grid.SetColumn(button, i);
				footer.Children.Add(button);
			}

			var root = new DockPanel { LastChildFill = true };
			var footerBorder = new Border { Child = footer }.WithResource(Border.BackgroundProperty, "App.Theme.DialogFooterBrush");
			DockPanel.SetDock(footerBorder, Dock.Bottom);
			root.Children.Add(footerBorder);
			root.Children.Add(content);

			Card.Child = root;
			Layer.IsVisible = true;
			_ = Motion.DialogInAsync(Card, Layer);

			void OnKey(object? s, KeyEventArgs e)
			{
				if (e.Key == Key.Escape)
				{
					tcs.TrySetResult(cancelResult);
					e.Handled = true;
				}
				else if (e.Key == Key.Enter && primary is not null && !(e.Source is TextBox { AcceptsReturn: true }))
				{
					var (_, result, _, _) = buttons.First(b => b.IsPrimary);
					if (validate is null || validate(result))
						tcs.TrySetResult(result);
					e.Handled = true;
				}
			}

			_keyHandler = OnKey;
			_acceptPrimary = () =>
			{
				if (buttons.FirstOrDefault(b => b.IsPrimary) is { Text: not null } p && (validate is null || validate(p.Result)))
					tcs.TrySetResult(p.Result);
			};
			Dispatcher.UIThread.Post(() => (initialFocus ?? primary ?? (Control?)footer.Children.OfType<Button>().FirstOrDefault())?.Focus(), DispatcherPriority.Background);

			var value = await tcs.Task;
			_keyHandler = null;
			_acceptPrimary = null;
			Layer.IsHitTestVisible = false;
			await Task.WhenAny(Motion.DialogOutAsync(Card, Layer), Task.Delay(Motion.Normal));
			Layer.IsHitTestVisible = true;
			Layer.IsVisible = false;
			Card.Child = null;
			previousFocus?.Focus();
			return value;
		}
		finally
		{
			_gate.Release();
		}
	}

	public async Task<string?> PromptAsync(string title, string? message, string initialText, string primaryText, bool selectNameWithoutExtension = true)
	{
		var panel = new StackPanel { Spacing = 8, Width = 400 };
		if (message is not null)
			panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
		var box = new TextBox { Text = initialText };
		var error = new TextBlock { IsVisible = false, TextWrapping = TextWrapping.Wrap, FontSize = 12 }.WithResource(TextBlock.ForegroundProperty, "App.Theme.CriticalBrush");
		panel.Children.Add(box);
		panel.Children.Add(error);

		box.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() =>
		{
			if (!box.IsVisible)
				return;
			box.Focus();
			var dot = initialText.LastIndexOf('.');
			box.SelectionStart = 0;
			box.SelectionEnd = selectNameWithoutExtension && dot > 0 ? dot : initialText.Length;
		}, DispatcherPriority.Background);

		bool Validate(bool accepted)
		{
			if (!accepted)
				return true;
			try
			{
				FileOperationsService.ValidateName(box.Text ?? string.Empty);
				return true;
			}
			catch (Exception ex)
			{
				error.Text = ex.Message;
				error.IsVisible = true;
				return false;
			}
		}

		var ok = await ShowAsync(title, panel, [(primaryText, true, true, false), (Loc.Get("Cancel", "Cancel"), false, false, false)], false, box, Validate);
		return ok ? box.Text?.Trim() : null;
	}

	public async Task<(bool Accepted, bool Checked)> ConfirmAsync(string title, string message, string primaryText, string? checkBoxText = null, bool isChecked = false, bool isDestructive = false)
	{
		var panel = new StackPanel { Spacing = 12, MaxWidth = 460 };
		panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
		CheckBox? check = null;
		if (checkBoxText is not null)
		{
			check = new CheckBox { Content = checkBoxText, IsChecked = isChecked };
			panel.Children.Add(check);
		}
		var ok = await ShowAsync(title, panel, [(primaryText, true, true, isDestructive), (Loc.Get("Cancel", "Cancel"), false, false, false)], false);
		return (ok, check?.IsChecked == true);
	}

	public async Task<ConflictResolution> ResolveConflictAsync(string path)
	{
		var panel = new StackPanel { Spacing = 12, MaxWidth = 460 };
		panel.Children.Add(new TextBlock { Text = $"\"{Path.GetFileName(path)}\" already exists in \"{Path.GetDirectoryName(path)}\".", TextWrapping = TextWrapping.Wrap });
		var all = new CheckBox { Content = Loc.Get("ApplyToAll", "Do this for all conflicts") };
		panel.Children.Add(all);
		var choice = await ShowAsync(Loc.Get("ItemAlreadyExistsDialogTitle", "Item already exists"), panel,
		[
			(Loc.Get("ReplaceExisting", "Replace existing"), ConflictChoice.Replace, true, false),
			(Loc.Get("GenerateNewName", "Generate new name"), ConflictChoice.KeepBoth, false, false),
			(Loc.Get("Skip", "Skip"), ConflictChoice.Skip, false, false),
			(Loc.Get("Cancel", "Cancel"), ConflictChoice.Cancel, false, false),
		], ConflictChoice.Cancel);
		return new ConflictResolution(choice, all.IsChecked == true);
	}

	public async Task ShowErrorAsync(string title, string message)
	{
		var text = new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 };
		await ShowAsync(title, text, [(Loc.Get("OK", "OK"), true, true, false)], true);
	}

	public void ShowProperties(IReadOnlyList<string> paths)
	{
		var properties = new PropertiesWindow(paths);
		properties.Show(window);
	}

	public void ShowSettings()
	{
		var settings = new SettingsWindow();
		_ = settings.ShowDialog(window);
	}

	private static Control Row(string label, Control field)
	{
		var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("140,*") };
		var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
		Grid.SetColumn(field, 1);
		grid.Children.Add(text);
		grid.Children.Add(field);
		return grid;
	}

	public async Task<PrintOptions?> ShowPrintAsync(IReadOnlyList<string> files, IReadOnlyList<PrinterInfo> printers)
	{
		var panel = new StackPanel { Spacing = 10, Width = 440 };
		panel.Children.Add(new TextBlock
		{
			Text = files.Count == 1 ? Path.GetFileName(files[0]) : $"{files.Count} files",
			TextTrimming = TextTrimming.CharacterEllipsis,
		}.WithResource(TextBlock.ForegroundProperty, "App.Theme.TextSecondaryBrush"));

		var printer = new ComboBox
		{
			HorizontalAlignment = HorizontalAlignment.Stretch,
			ItemsSource = printers.Select(p => p.IsDefault ? $"{p.Name} ({Loc.Get("Default", "default").ToLowerInvariant()})" : p.Name).ToList(),
			SelectedIndex = printers.Count > 0 ? 0 : -1,
			IsEnabled = printers.Count > 0,
			PlaceholderText = "No printers found",
		};
		var copies = new NumericUpDown { Minimum = 1, Maximum = 999, Value = 1, Increment = 1, FormatString = "0", HorizontalAlignment = HorizontalAlignment.Stretch };
		var collate = new CheckBox { Content = "Collate", IsChecked = true };
		var allPages = new RadioButton { Content = "All pages", IsChecked = true, GroupName = "pages" };
		var somePages = new RadioButton { Content = "Pages", GroupName = "pages" };
		var ranges = new TextBox { PlaceholderText = "e.g. 1-3, 5", IsEnabled = false, Width = 180 };
		somePages.IsCheckedChanged += (_, _) => ranges.IsEnabled = somePages.IsChecked == true;
		var orientation = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = new[] { "Portrait", "Landscape" }, SelectedIndex = 0 };
		var sides = new ComboBox
		{
			HorizontalAlignment = HorizontalAlignment.Stretch,
			ItemsSource = new[] { "Print one side", "Both sides, flip on long edge", "Both sides, flip on short edge" },
			SelectedIndex = 0,
		};
		var color = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = new[] { "Color", "Black and white" }, SelectedIndex = 0 };
		var paper = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = PrintService.PaperSizes, SelectedIndex = 0 };
		var perSheet = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = PrintService.PagesPerSheetChoices, SelectedIndex = 0 };
		var fit = new CheckBox { Content = "Fit to page", IsChecked = true };
		var error = new TextBlock { IsVisible = false, TextWrapping = TextWrapping.Wrap, FontSize = 12 }.WithResource(TextBlock.ForegroundProperty, "App.Theme.CriticalBrush");

		panel.Children.Add(Row("Printer", printer));
		panel.Children.Add(Row("Copies", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { new Border { Width = 120, Child = copies }, collate } }));
		panel.Children.Add(Row("Pages", new StackPanel { Spacing = 6, Children = { allPages, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { somePages, ranges } } } }));
		panel.Children.Add(Row("Orientation", orientation));
		panel.Children.Add(Row("Two-sided", sides));
		panel.Children.Add(Row("Color", color));
		panel.Children.Add(Row("Paper size", paper));
		panel.Children.Add(Row("Pages per sheet", perSheet));
		panel.Children.Add(Row(string.Empty, fit));
		panel.Children.Add(error);

		bool Validate(bool accepted)
		{
			if (!accepted)
				return true;
			if (printers.Count == 0)
			{
				error.Text = "No printer is set up. Add one in your system's printer settings.";
				error.IsVisible = true;
				return false;
			}
			if (somePages.IsChecked == true && !PrintService.IsValidPageRange(ranges.Text))
			{
				error.Text = "Type pages like 1-3, 5.";
				error.IsVisible = true;
				return false;
			}
			return true;
		}

		var ok = await ShowAsync(Loc.Get("Key.Print", "Print"), panel, [(Loc.Get("Key.Print", "Print"), true, true, false), (Loc.Get("Cancel", "Cancel"), false, false, false)], false, printer, Validate);
		if (!ok)
			return null;
		return new PrintOptions(
			Printer: printer.SelectedIndex >= 0 ? printers[printer.SelectedIndex].Name : null,
			Copies: (int)(copies.Value ?? 1),
			PageRanges: somePages.IsChecked == true ? ranges.Text : null,
			Landscape: orientation.SelectedIndex == 1,
			Sides: (PrintSides)Math.Max(0, sides.SelectedIndex),
			Grayscale: color.SelectedIndex == 1,
			PaperSize: paper.SelectedItem as string,
			FitToPage: fit.IsChecked == true,
			Collate: collate.IsChecked == true,
			PagesPerSheet: perSheet.SelectedItem is int n ? n : 1);
	}

	public async Task<(DesktopApp App, bool Always)?> ChooseAppAsync(string fileDescription, IReadOnlyList<DesktopApp> apps)
	{
		var panel = new StackPanel { Spacing = 10, Width = 440 };
		panel.Children.Add(new TextBlock { Text = fileDescription, TextWrapping = TextWrapping.Wrap }.WithResource(TextBlock.ForegroundProperty, "App.Theme.TextSecondaryBrush"));
		var search = new TextBox { PlaceholderText = Loc.Get("Search", "Search") };
		var list = new ListBox { Height = 300, SelectionMode = SelectionMode.Single };
		var always = new CheckBox { Content = "Always use this app for this kind of file" };
		panel.Children.Add(search);
		panel.Children.Add(list);
		panel.Children.Add(always);

		Control Entry(DesktopApp app)
		{
			var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Tag = app };
			if (FileIconService.GetAppIcon(app, 48) is { } icon)
				row.Children.Add(new Image { Source = icon, Width = 24, Height = 24 });
			else
				row.Children.Add(new FluentIcons.Avalonia.SymbolIcon { Symbol = FluentIcons.Common.Symbol.AppGeneric, FontSize = 22 });
			row.Children.Add(new TextBlock { Text = app.Name, VerticalAlignment = VerticalAlignment.Center });
			return row;
		}

		void Fill()
		{
			var query = search.Text?.Trim() ?? string.Empty;
			list.ItemsSource = apps
				.Where(a => query.Length == 0 || a.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) || a.Id.Contains(query, StringComparison.OrdinalIgnoreCase))
				.Select(Entry)
				.ToList();
			list.SelectedIndex = list.ItemCount > 0 ? 0 : -1;
		}

		search.TextChanged += (_, _) => Fill();
		Fill();
		DesktopApp? Selected() => (list.SelectedItem as Control)?.Tag as DesktopApp;
		list.DoubleTapped += (_, _) => _acceptPrimary?.Invoke();

		var ok = await ShowAsync(Loc.Get("OpenWith", "Open with"), panel, [(Loc.Get("Open", "Open"), true, true, false), (Loc.Get("Cancel", "Cancel"), false, false, false)], false, search, accepted => !accepted || Selected() is not null);
		return ok && Selected() is { } app ? (app, always.IsChecked == true) : null;
	}
}
