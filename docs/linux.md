# Files for Linux

`src/Files.App.Linux` is a Linux port of Files. The Windows app is built on WinUI 3, which only runs on Windows, so the Linux port uses [Avalonia](https://avaloniaui.net/), a cross-platform UI framework with the same C#/XAML model. The layout, colors, icons (Fluent UI System Icons) and translations follow the Windows app.

It targets Debian 12 and 13 and should also work on Ubuntu and other Debian-based distributions. It runs on X11, and on Wayland through XWayland.

## Install on Debian

Download `files-app_<version>_amd64.deb` (or `arm64`) from the **Files Linux CI** workflow artifacts, or build it yourself (see below), then:

```sh
sudo apt install ./files-app_1.0.0_amd64.deb
```

Start it from the app menu (**Files**) or run `files` (optionally with a folder: `files ~/Downloads`).

To make Files the default file manager (for "Open folder" actions in other apps):

```sh
xdg-mime default files-app.desktop inode/directory
```

The package is self-contained: it does not need a .NET runtime on the machine. ICU (`libicu*`) is only recommended; if no version is installed, the `files` launcher starts the app in invariant globalization mode (translations still follow `LANG`, dates use a neutral format). Uninstall with `sudo apt remove files-app`.

## Build from source

You need the .NET 10 SDK. On Debian, install it from Microsoft's package repository (see [Install .NET on Debian](https://learn.microsoft.com/dotnet/core/install/linux-debian)); on Ubuntu 24.04+ `sudo apt install dotnet-sdk-10.0` works.

```sh
# Run from source
dotnet run --project src/Files.App.Linux

# Run the tests (unit tests + headless UI tests)
dotnet run --project tests/Files.App.Linux.Tests

# Build a .deb (amd64 or arm64) into artifacts/linux/
packaging/linux/build-deb.sh amd64 1.0.0
```

Set `FILES_SCREENSHOT_DIR=/some/folder` when running the tests to save screenshots of the main screens.

## Publish a release

The **Files Linux Release** workflow (`.github/workflows/cd-linux-release.yml`) tests the app, builds the amd64 and arm64 `.deb` packages and publishes them, with a `SHA256SUMS` file, as a GitHub release.

- **From a tag:** push a tag named `linux-v<version>`, for example `git tag linux-v1.0.1 && git push origin linux-v1.0.1`. The packages get the same version.
- **From the Actions tab:** run *Files Linux Release* with a tag (created if missing) and, optionally, a different version for the packages. For example, tag `linux-v1.0.0` with package version `1.1.8`.

Release notes come from `packaging/linux/release-notes/<tag>.md` when that file exists. Otherwise GitHub writes them from the merged pull requests. Running the workflow again for an existing release replaces its packages.

## Features

| Area | What works |
| --- | --- |
| Window | Drag tabs to reorder them, or drag a tab out of the tab bar to open it in its own window (it keeps its back/forward history). Tabs in the title bar with Windows-style minimize/maximize/close buttons (drag the empty area to move, double-click to maximize; Settings → Appearance → *Use the system title bar* switches back to the desktop's title bar; with a compositor the floating window has rounded corners, as on Windows 11), tabs (new, close, duplicate, reopen closed, close others/to the right, middle-click to open in a new tab), multiple windows, session restore. The layout adapts to narrow windows: the sidebar hides itself below 760 px (the sidebar button still shows it), toolbar labels then the Sort and Layout buttons collapse |
| Navigation | Back/forward (with history menus), up, refresh, breadcrumb bar with sub-folder menus, mouse back/forward buttons |
| Address bar | Click an empty part (or the folder icon, Ctrl+L, Alt+D, F4) to type. Like Windows: a path goes there (`~`, `..` and relative paths work), a file opens, **`cmd`** / `terminal` / `powershell` / `wt` opens a terminal in the current folder, a program runs in the current folder (`code .`, `gedit notes.txt`), and a command-line tool runs in a terminal that stays open (`ls -la`, `htop`, `./build.sh`). Suggestions appear while typing (Up/Down + Enter, Tab to fill in). Right-click: Edit address, Copy address, Open in Terminal |
| Sidebar | Home, pinned folders (pin/unpin/reorder), Trash, drives with free space (auto-updates when USB drives are plugged in; free space refreshes every minute and after copy/move), eject removable drives, collapsible sections, drag and drop onto items |
| Home page | Quick access, drives (Windows 11-style drive pictures, a USB stick for removable drives, the distribution's logo or Tux on the system drive, thick blue usage bars that turn red when a drive is almost full), recent files (shared with GTK apps) |
| Layouts | Details (sortable, resizable columns), List, Grid (small/medium/large) with image thumbnails. **Each folder remembers its own layout and sort**: a folder opens with the default from Settings until you change it there, and the change applies to that folder only (Layout menu → *Use the default view for this folder* undoes it; Settings → *Reset folder views* resets all). Ctrl + mouse wheel changes the item size. **Group by** (Sort menu, or right-click → Group by): name, date modified, date created, type or size, with collapsible group headers (Today, Yesterday, Earlier this week, Last week, Earlier this month, Last month, Earlier this year, Last year, A long time ago). Like Windows, **Downloads** opens grouped by date modified, newest first; other folders are not grouped unless you choose to, per folder |
| Files | Open, open with (installed apps from `.desktop` files), cut/copy/paste (also published to the system clipboard in the `x-special/gnome-copied-files` and `text/uri-list` formats other file managers use), rename, new folder/file, delete to trash or permanently, drag and drop of one or many files, within Files and to/from other apps (XDND): move within a drive and copy across drives by default, Shift to move, Ctrl to copy, drag with the right mouse button for a "Copy here / Move here" menu, and the default can be changed in Settings; the target folder is highlighted with a "Move to …" label, drag-select box (press on empty space and drag), undo/redo for rename, new, copy, move and delete to trash, compress to ZIP, extract ZIP/TAR/TAR.GZ, copy path, open in terminal |
| Right-click menu | Like Dolphin and Windows: *Open with {default app}* (with its icon), an **Open with** submenu of every app that can open the selection plus *Choose another app…* (searchable, with *Always use this app for this kind of file*, which sets the default through `xdg-mime`), open in new tab/window/terminal, **Print…** (Ctrl+P), cut, copy, copy path, copy name, **Duplicate** (Ctrl+Shift+D), create shortcut (symlink), rename, delete, *Move to new folder…*, **Send to** (Desktop, Documents, mail, Bluetooth, KDE Connect devices, removable drives), **Compress** to ZIP, TAR.GZ, TAR.XZ or 7z, **Extract** here or to a folder (ZIP, TAR, TAR.GZ/XZ/BZ2/ZST, 7z, RAR), rotate images left/right, *Set as desktop background* (KDE, GNOME, Cinnamon, MATE, Xfce, feh), pin, properties. Right-click on empty space: **New** folder, file or anything from `~/Templates`, paste, paste as link, open in new window, invert selection |
| Printing | Print dialog with printer, copies and collate, page range, portrait/landscape, two-sided, color or black and white, paper size, pages per sheet and fit to page, sent through CUPS (`lp`). PDF, images and text print directly; Office documents are converted to PDF with LibreOffice first |
| Trash | freedesktop.org Trash spec (same trash as GNOME/KDE/XFCE, including trash folders on other drives), restore, restore all, empty |
| Search | Recursive search from the current folder, with `*`/`?` wildcards |
| Details pane | Preview of images and text files, file details |
| Properties | Size (with folder contents count), dates, symlink target, owner/group, editable permissions |
| Status center | Progress for copy/move/delete/compress/extract, with cancel |
| Animations | Windows (WinUI) motion: opening a folder zooms in, going up zooms out, jumps and search slide, tabs and layouts cross-fade, added files grow in and removed files shrink away, pressed items shrink a little, the sidebar slides, dialogs scale in, menus slide down, hover colors fade. On by default (Settings → Appearance → *Animations*). See [Animations reference](linux-animations.md) |
| Icons | With Files' own icons, files show the icon of the app that opens them, as on Windows (the default app from `mimeapps.list`/`xdg-mime`, its icon from your icon theme, PNG or SVG), or else the file-type glyph. You can also choose your desktop's icon theme, any installed icon theme (Papirus, Adwaita…), or your own icon pack (one `icons.json` file). A pack can be imported from a `.zip` and installed as a system icon theme for all apps. See [Custom icons](linux-icons.md) |
| Look | **Window background** (Settings → Appearance): *Mica* (default) lays a heavily blurred copy of your desktop wallpaper behind the tabs, address bar and sidebar, lined up with where the wallpaper is on screen (KDE, GNOME, Cinnamon, MATE and Xfce wallpapers, KDE wallpaper packages and GNOME slideshows); *Acrylic* asks the compositor to blur the windows behind (KDE Plasma's blur effect) and falls back to Mica elsewhere; *Solid* turns it off. The file area stays a solid card, as on Windows. **Accent color**: follows the desktop's accent (KDE `kdeglobals`, GNOME 47+ `accent-color`) or pick one of the Windows 11 colors or any `#RRGGBB`; it colors selection, the sidebar pill, buttons, check boxes, progress and filled icons. Icons are outline by default and **filled** where something is on or selected (toggled buttons, the selected Settings page, the location icon in tabs and the address bar, *New*). The search box is a **pill** that widens while you search |
| File dialogs and Show in folder | **Save and Open dialogs for other apps**, like the file picker in Files on Windows: when you download a file in a web browser, Files opens and asks where to save it, with the file name (only the name is selected, so typing keeps the extension), the file type, **Save** and **Cancel** at the bottom, and all of Files above to browse, make folders or rename. Only folders and files of the chosen type are listed; picking a file fills in its name; saving over a file asks first; typing a folder name opens it; double-clicking a file in an Open dialog picks it; Enter accepts and Esc or closing the window cancels. **Show in folder** in a browser's downloads opens Files with the file selected. Files offers to turn both on the first time it starts; the switches are in Settings → Files & folders → *Web browsers and other apps*. Close and reopen the browser afterwards. If another file manager is already running in the background (Dolphin does this), it keeps answering *Show in folder* until it quits or you log in again: Files waits in line for `org.freedesktop.FileManager1` and starts at login (`~/.config/autostart/files-app-service.desktop`) to be first. *Show in folder* also makes Files the default app for folders; turning it off puts the previous one back. How it works: Files is an `xdg-desktop-portal` FileChooser backend (`files.portal`, bus name `org.freedesktop.impl.portal.desktop.files`) and an `org.freedesktop.FileManager1` service, both started on demand by D-Bus as `files --service`. The switch sets `org.freedesktop.impl.portal.FileChooser=files` in `~/.config/xdg-desktop-portal/<desktop>-portals.conf` (keeping the desktop's own portals for everything else) and restarts the portal; for Firefox it also writes `widget.use-xdg-desktop-portal.file-picker=1` and `browser.download.useDownloadDir=false` (always ask where to save) to each profile's `user.js` (restart Firefox). Chrome and Chromium use the portal on recent versions; turn on *Ask where to save each file before downloading* in their settings. Flatpak apps use it too. Needs the `.deb` (it installs `files.portal`) |
| Settings | Theme (system/light/dark), animations on/off (on by default), language (all Windows translations), startup behavior, default layout, hidden files, file extensions, thumbnails, delete confirmation, folders first, drag and drop action, terminal command, Files as the file dialog and Show in folder handler |

### Keyboard shortcuts

| Shortcut | Action |
| --- | --- |
| Ctrl+T / Ctrl+W / Ctrl+Shift+T | New tab / close tab / reopen closed tab |
| Ctrl+Tab, Ctrl+Shift+Tab, Ctrl+1…9 | Switch tabs |
| Ctrl+N | New window |
| Alt+Left / Alt+Right / Alt+Up / Backspace | Back / forward / up / back |
| Ctrl+L, Alt+D, F4 | Edit the path |
| Ctrl+F, Ctrl+E, F3 | Search |
| F5, Ctrl+R | Refresh |
| Enter / Ctrl+Enter / Alt+Enter | Open / open in new tab / properties |
| Ctrl+C / Ctrl+X / Ctrl+V | Copy / cut / paste |
| Ctrl+Z / Ctrl+Y (or Ctrl+Shift+Z) | Undo / redo |
| Ctrl+D | Move to trash |
| Ctrl + mouse wheel | Bigger / smaller items |
| Ctrl+Shift+C | Copy path |
| F2 | Rename |
| Delete / Shift+Delete | Move to trash / delete permanently |
| Ctrl+Shift+N | New folder |
| Ctrl+A / Esc | Select all / clear selection |
| Ctrl+H | Show hidden files |
| Ctrl+Shift+1…5 | Details / List / Small / Medium / Large icons |
| Ctrl+Shift+B / Alt+P | Toggle sidebar / details pane |
| Ctrl+Alt+T | Open in terminal |
| Ctrl+, | Settings |
| Typing letters | Jump to the first matching item |

### Not ported yet

These Windows features depend on Windows-only APIs and are not in the Linux port yet: dual pane, Columns layout, Cards layout, file tags, Git integration, FTP and network locations, cloud drive detection, the Shelf, the command palette, and inline rename (rename uses a dialog).

## Code layout

```text
src/Files.App.Linux
├── Services     // File system, file operations, freedesktop trash, mounts/drives, settings, clipboard, launcher, localization
├── Models       // FileItem, SidebarItem
├── ViewModels   // MainWindow (tabs), ShellTab (navigation, items, commands), Sidebar, Home, Preview, Properties, Settings
├── Views        // MainWindow, ShellView (toolbar + layouts + status bar), Home, details pane, dialogs, Settings, Properties
├── Controls     // ItemIcon (folder art, file icons, thumbnails), DetailsRowPanel (shared column widths)
└── Styles       // Control styles matching the Windows app
packaging/linux  // .deb build script, .desktop entry, AppStream metadata, icons, portal backend (files.portal + D-Bus service)
tests/Files.App.Linux.Tests // MSTest unit tests and Avalonia headless UI tests
```

Strings come from `src/Files.App/Strings/<language>/Resources.resw`, the same files the Windows app uses, so translations stay in one place.

Settings are stored in `~/.config/files/settings.json`.
