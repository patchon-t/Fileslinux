// Copyright (c) Files Community
// Licensed under the MIT License.

using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using Files.App.Linux.Helpers;
using Files.App.Linux.Models;
using Files.App.Linux.Services;
using Files.App.Linux.Services.Icons;
using FluentIcons.Avalonia;
using FluentIcons.Common;
using AvPath = Avalonia.Controls.Shapes.Path;

namespace Files.App.Linux.Controls;

/// <summary>
/// Draws the icon for a <see cref="FileItem"/>: a thumbnail when available, the two-tone Windows 11 style folder,
/// the icon of the app that opens the file (as on Windows), or the colored file-type glyph.
/// </summary>
public sealed class ItemIcon : ContentControl
{
	public static readonly StyledProperty<FileItem?> ItemProperty = AvaloniaProperty.Register<ItemIcon, FileItem?>(nameof(Item));

	public static readonly StyledProperty<double> IconSizeProperty = AvaloniaProperty.Register<ItemIcon, double>(nameof(IconSize), 20);

	// Immutable brushes: these are shared by every icon and may be first touched off the UI thread.
	private static readonly IBrush FolderBack = new ImmutableSolidColorBrush(Color.Parse("#E8A30C"));
	private static readonly IBrush FolderFront = new LinearGradientBrush
	{
		StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
		EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
		GradientStops = { new GradientStop(Color.Parse("#FFD86B"), 0), new GradientStop(Color.Parse("#FFC537"), 1) },
	}.ToImmutable();
	private static readonly Geometry FolderBackGeometry = Geometry.Parse("M4,7 H17 L21,11 H44 A2,2 0 0 1 46,13 V38 A2,2 0 0 1 44,40 H4 A2,2 0 0 1 2,38 V9 A2,2 0 0 1 4,7 Z");
	private static readonly Geometry FolderFrontGeometry = Geometry.Parse("M2,17 A2.5,2.5 0 0 1 4.5,14.5 H43.5 A2.5,2.5 0 0 1 46,17 V38 A2,2 0 0 1 44,40 H4 A2,2 0 0 1 2,38 Z");

	private FileItem? _subscribed;

	public FileItem? Item
	{
		get => GetValue(ItemProperty);
		set => SetValue(ItemProperty, value);
	}

	public double IconSize
	{
		get => GetValue(IconSizeProperty);
		set => SetValue(IconSizeProperty, value);
	}

	public ItemIcon()
	{
		HorizontalContentAlignment = HorizontalAlignment.Center;
		VerticalContentAlignment = VerticalAlignment.Center;
	}

	protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
	{
		base.OnPropertyChanged(change);
		if (change.Property == ItemProperty)
		{
			if (_subscribed is not null)
				_subscribed.PropertyChanged -= OnItemPropertyChanged;
			_subscribed = Item;
			if (_subscribed is not null)
				_subscribed.PropertyChanged += OnItemPropertyChanged;
			Rebuild();
		}
		else if (change.Property == IconSizeProperty)
		{
			Rebuild();
		}
	}

	protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
	{
		base.OnDetachedFromVisualTree(e);
		IconService.Changed -= OnIconStyleChanged;
		if (_subscribed is not null)
			_subscribed.PropertyChanged -= OnItemPropertyChanged;
		_subscribed = null;
	}

	protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
	{
		base.OnAttachedToVisualTree(e);
		IconService.Changed += OnIconStyleChanged;
		if (_subscribed is null && Item is not null)
		{
			_subscribed = Item;
			_subscribed.PropertyChanged += OnItemPropertyChanged;
		}
		// The icon style may have changed while this icon was off screen.
		if (Item is not null)
			Rebuild();
	}

	private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName is nameof(FileItem.Thumbnail) or nameof(FileItem.IsCut))
		{
			Rebuild();
			// Thumbnails fade in over the placeholder icon as they finish loading.
			if (e.PropertyName == nameof(FileItem.Thumbnail) && Content is Visual thumbnail)
				_ = Motion.FadeInAsync(thumbnail);
		}
	}

	private void Rebuild()
	{
		var item = Item;
		var size = IconSize;
		Width = size;
		Height = size;
		if (item is null)
		{
			Content = null;
			return;
		}

		Opacity = item.IsCut ? 0.5 : 1;

		if (item.Thumbnail is { } bmp)
		{
			Content = new Border
			{
				CornerRadius = new CornerRadius(size >= 48 ? 4 : 2),
				ClipToBounds = true,
				HorizontalAlignment = HorizontalAlignment.Center,
				VerticalAlignment = VerticalAlignment.Center,
				Child = new Image { Source = bmp, Stretch = Stretch.Uniform, MaxWidth = size, MaxHeight = size },
			};
			return;
		}

		// Icon theme or icon pack chosen in Settings (null = Files' own icons).
		if (IconService.GetFileIcon(item, PixelSizeFor(size)) is { } custom)
		{
			Content = new Image { Source = custom, Width = size, Height = size, Stretch = Stretch.Uniform };
			return;
		}

		if (item.IsDirectory)
		{
			Content = BuildFolder(size, item.IsSymlink);
			return;
		}

		// Files show the icon of the app that opens them (as on Windows), loaded from the icon theme in the background.
		var pixels = FileIconService.BucketFor(size);
		if (FileIconService.TryGetCached(item, pixels, out var appIcon))
		{
			if (appIcon is not null)
			{
				var image = new Image
				{
					Source = appIcon,
					Width = size,
					Height = size,
					Stretch = Stretch.Uniform,
					HorizontalAlignment = HorizontalAlignment.Center,
					VerticalAlignment = VerticalAlignment.Center,
				};
				RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
				Content = image;
				return;
			}
		}
		else
		{
			_ = LoadIconAsync(item, pixels);
		}

		Content = BuildGlyph(size, item);
	}

	private async Task LoadIconAsync(FileItem item, int pixels)
	{
		try
		{
			await FileIconService.GetIconAsync(item, pixels);
		}
		catch
		{
			return;
		}
		Dispatcher.UIThread.Post(() =>
		{
			if (ReferenceEquals(Item, item))
				Rebuild();
		});
	}

	/// <summary>Fallback when the system has no icon for the file: the file-type glyph on its own, without a page outline.</summary>
	private static Control BuildGlyph(double size, FileItem item) => new SymbolIcon
	{
		Symbol = item.Icon,
		IconVariant = IconVariant.Filled,
		FontSize = size < 32 ? size : size * 0.8,
		Foreground = item.IconBrush,
		HorizontalAlignment = HorizontalAlignment.Center,
		VerticalAlignment = VerticalAlignment.Center,
	};

	/// <summary>Icons are requested at twice their size so they stay sharp on high-DPI screens.</summary>
	internal static int PixelSizeFor(double size) => (int)Math.Clamp(Math.Ceiling(size * 2), 16, 256);

	private void OnIconStyleChanged(object? sender, EventArgs e) => Rebuild();

	public static Control BuildFolder(double size, bool isLink = false)
	{
		var canvas = new Canvas { Width = 48, Height = 48 };
		canvas.Children.Add(new AvPath { Data = FolderBackGeometry, Fill = FolderBack });
		canvas.Children.Add(new AvPath { Data = FolderFrontGeometry, Fill = FolderFront });
		if (isLink)
		{
			var arrow = new SymbolIcon { Symbol = Symbol.ArrowUpRight, IconVariant = IconVariant.Filled, FontSize = 14, Foreground = Brushes.Black };
			Canvas.SetLeft(arrow, 4);
			Canvas.SetTop(arrow, 24);
			canvas.Children.Add(arrow);
		}
		return new Viewbox { Width = size, Height = size, Child = canvas, Stretch = Stretch.Uniform };
	}
}
