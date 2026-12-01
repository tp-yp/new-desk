using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ManagedShell.ShellFolders;
using ManagedShell.ShellFolders.Enums;
using NewDesk.Core;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>
/// The desktop's right-click menus. Like Windows 11: a short, modern menu with the common actions
/// (and icon buttons for cut, copy, rename, delete), and "Show more options" for Windows' full,
/// classic menu with every program's items. Shift+right-click opens the classic menu directly.
/// Windows' own modern menu can't be used: it lives inside Explorer and has no interface for other programs.
/// </summary>
public partial class DesktopWindow
{
    // Our own commands in the classic menus (above the shell's 1-30000 range and ManagedShell's 30001-30002).
    private const uint CmdRefresh = 31001, CmdPaste = (uint)CommonContextMenuItem.Paste,
        CmdAdd = 31010, CmdFolder = 31011, CmdWallpaper = 31012, CmdWindowsWallpaper = 31013, CmdWholePicture = 31014,
        CmdRenamePage = 31015, CmdRemovePage = 31016, CmdMoveEarlier = 31017, CmdMoveLater = 31018,
        CmdOpenFolder = 31020, CmdPersonalize = 31021, CmdDisplay = 31022, CmdTurnOff = 31030;

    private const string IconFont = "Segoe Fluent Icons, Segoe MDL2 Assets";

    /// <summary>A NewDesk item of the background menu, shown in both the modern and the classic menu.</summary>
    private sealed record DesktopCommand(uint Id, string Label, string Glyph, bool Enabled = true, bool Checked = false);

    private Cell? _menuCell;
    private Point? _menuWidgetPoint;
    private Point? _menuSpot;

    private void OnRightClick(object sender, MouseButtonEventArgs e)
    {
        if (PageBar.IsMouseOver || _renaming is not null) return;
        // A widget has its own menu.
        if (e.OriginalSource is DependencyObject source && WidgetLayer.IsAncestorOf(source)) return;
        e.Handled = true;
        _menuWidgetPoint = e.GetPosition(WidgetLayer);
        if (TileAt(Icons, e.OriginalSource as DependencyObject) is { } tile)
        {
            Icons.UnselectAll();
            Icons.SelectedItem = tile;
            ShowGroupMenu(tile);
            return;
        }
        var classic = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        var item = ItemAt(e.OriginalSource as DependencyObject);
        _menuCell = _panel?.CellAt(e.GetPosition(_panel));
        _menuSpot = _panel is not null ? e.GetPosition(_panel) : null;
        if (item is not null && _folder is not null)
        {
            if (!Icons.SelectedItems.Contains(item))
            {
                Icons.UnselectAll();
                Icons.SelectedItem = item;
            }
            ShowItemMenu(Selected(), classic);
        }
        else
        {
            Icons.UnselectAll();
            ShowBackgroundMenu(classic);
        }
    }

    // ---- Icons ----

    private void ShowItemMenu(IReadOnlyList<ShellItem> items, bool classic)
    {
        if (items.Count == 0 || _folder is null) return;
        // System icons (the Recycle Bin) have their own items ("Empty Recycle Bin"), which only Windows' menu has.
        if (classic || items.Any(i => !i.IsFileSystem))
        {
            ShowClassicItemMenu(items);
            return;
        }
        var single = items.Count == 1 ? items[0] : null;
        var menu = NewMenu();
        if (single is null)
        {
            menu.Items.Add(new MenuItem
            {
                Header = string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.MenuSelectedCount, items.Count),
                IsEnabled = false,
                FontWeight = FontWeights.SemiBold,
            });
        }
        menu.Items.Add(ButtonRow(menu,
            ("\uE8C6", Strings.MenuCut, true, () => ToClipboard(items, cut: true)),
            ("\uE8C8", Strings.MenuCopy, true, () => ToClipboard(items, cut: false)),
            ("\uE8AC", Strings.MenuRename, single is not null, () => { if (single is not null) BeginRename(single); }),
            ("\uE74D", Strings.MenuDelete, true, () => DeleteItems(items, permanently: false))));
        menu.Items.Add(new Separator());
        var open = Item(single is null ? Strings.MenuOpenAll : Strings.MenuOpen, "\uE8E5", () => Open(items));
        open.FontWeight = FontWeights.SemiBold;
        menu.Items.Add(open);
        if (single is { IsFolder: false } && !IsShortcut(single.Path))
            menu.Items.Add(OpenWithMenu(single.Path));
        // Move the selection to another desktop page (its folder), like dragging it onto that page.
        var others = _set.Pages.Select((p, i) => (Page: p, Index: i))
            .Where(p => p.Index != _set.Current && Directory.Exists(FolderOf(p.Page)) && !FileOps.SameFolder(FolderOf(p.Page), _folder.Path)).ToList();
        if (others.Count > 0)
        {
            var move = Item(Strings.MenuMoveToDesktop, "\uE8DE", null);
            foreach (var (page, _) in others)
            {
                var target = FolderOf(page);
                move.Items.Add(Item(page.Name, "\uE7F4", () => FileOps.Move(items.Select(i => i.Path).ToList(), target)));
            }
            menu.Items.Add(move);
        }
        if (single is null)
        {
            // Several icons: one folder tile for them, on screen only (nothing moves on disk).
            var keys = items.Select(KeyOf).ToList();
            var at = _menuCell;
            menu.Items.Add(Item(Strings.MenuGroup, "\uF168", () => Group(keys, at)));
        }
        menu.Items.Add(Item(single is null ? Strings.MenuCopyPaths : Strings.MenuCopyPath, "\uE62F", () => CopyPaths(items)));
        menu.Items.Add(Item(Strings.MenuProperties, "\uE946", () =>
        {
            // Several items: one Properties window for all of them (total size, count), as in Explorer.
            var paths = items.Select(i => i.Path).ToList();
            Dispatcher.BeginInvoke(() => ShellVerbs.ShowProperties(paths, _handle));
        }));
        AddShellItems(menu, items);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(Strings.MenuMoreOptions, "\uE712", () => Dispatcher.BeginInvoke(() => ShowClassicItemMenu(items))));
        menu.IsOpen = true;
    }

    /// <summary>Verbs this menu already has in its own words, so Windows' copies of them are left out.</summary>
    private static readonly HashSet<string> OwnVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "open", "opennew", "openas", "cut", "copy", "paste", "delete", "rename", "properties", "copyaspath", "link",
    };

    /// <summary>
    /// The items other programs (7-Zip, an antivirus, "Send to", "Run as administrator"…) put in the
    /// item's Windows menu, right in this menu. Picked items run as they would from Explorer's menu.
    /// </summary>
    private void AddShellItems(ContextMenu menu, IReadOnlyList<ShellItem> items)
    {
        var paths = items.Where(i => i.IsFileSystem).Select(i => i.Path).ToList();
        if (paths.Count == 0) return;
        var shellMenu = NewDesk.Platform.ShellMenu.For(paths, _handle);
        if (shellMenu is null) return;
        // The Windows menu is needed until the user picked an item (or closed the menu).
        menu.Closed += (_, _) => Dispatcher.BeginInvoke(shellMenu.Dispose, System.Windows.Threading.DispatcherPriority.Background);
        var added = Fill(menu.Items, shellMenu.Entries, shellMenu, top: true);
        if (added > 0) menu.Items.Insert(menu.Items.Count - added, new Separator());
    }

    /// <summary>Adds the entries (dropping ours and empty sub-menus); returns how many were added.</summary>
    private int Fill(ItemCollection target, IReadOnlyList<NewDesk.Platform.ShellMenuEntry> entries, NewDesk.Platform.ShellMenu shellMenu, bool top)
    {
        var start = target.Count;
        foreach (var entry in entries)
        {
            if (entry.IsSeparator)
            {
                // No separators at the start, at the end, or two in a row.
                if (target.Count > start && target[^1] is not Separator) target.Add(new Separator());
                continue;
            }
            var text = Clean(entry.Text);
            if (text.Length == 0 || (entry.Verb is { } verb && OwnVerbs.Contains(verb))) continue;
            if (entry.Children.Count > 0)
            {
                // "Open with" is already in this menu.
                if (top && entry.Children.Any(c => c.Verb is { } v && v.Equals("openas", StringComparison.OrdinalIgnoreCase))) continue;
                var parent = new MenuItem { Header = new TextBlock { Text = text }, IsEnabled = entry.Enabled };
                if (Fill(parent.Items, entry.Children, shellMenu, top: false) == 0) continue;
                target.Add(parent);
                continue;
            }
            // A sub-menu that could not be read has no command of its own.
            if (entry.Id is < 1 or > 0x7FFF) continue;
            var picked = entry;
            var item = new MenuItem { Header = new TextBlock { Text = text }, IsEnabled = entry.Enabled };
            item.Click += (_, _) =>
            {
                Popups.AllowAnyForeground();
                shellMenu.Invoke(picked);
            };
            target.Add(item);
        }
        while (target.Count > start && target[^1] is Separator) target.RemoveAt(target.Count - 1);
        return target.Count - start;
    }

    /// <summary>Menu text without its keyboard marks ("&amp;Scan" shows as "Scan", "&amp;&amp;" as "&amp;").</summary>
    private static string Clean(string text)
    {
        var tab = text.IndexOf('\t');
        if (tab >= 0) text = text[..tab];
        return text.Replace("&&", "\u0001").Replace("&", "").Replace("\u0001", "&").Trim();
    }

    private void ShowClassicItemMenu(IReadOnlyList<ShellItem> items)
    {
        if (items.Count == 0 || _folder is null) return;
        Popups.AllowAnyForeground();
        try
        {
            _ = new ShellItemContextMenu([.. items], _folder, _handle, OnItemCommand, true, true, new ShellMenuCommandBuilder(), new ShellMenuCommandBuilder());
        }
        catch (Exception ex)
        {
            Log.Write($"Desktop: item menu failed: {ex.Message}");
        }
    }

    /// <summary>Windows' menu runs every command itself, except rename, which the window showing the icons must do.</summary>
    private bool OnItemCommand(string command, ShellItem[] items, bool allFolders)
    {
        if (!string.Equals(command, CommonContextMenuVerb.Rename, StringComparison.OrdinalIgnoreCase) || items.Length == 0) return false;
        var item = items[0];
        Dispatcher.BeginInvoke(() => BeginRename(item));
        return true;
    }

    // ---- Desktop background ----

    private List<DesktopCommand> DesktopCommands()
    {
        var list = new List<DesktopCommand>
        {
            new(CmdAdd, Strings.DesktopAdd, ""),
            new(CmdFolder, Strings.DesktopChooseFolder, ""),
            new(CmdWallpaper, Strings.DesktopChooseWallpaper, ""),
        };
        if (Page.Wallpaper is not null)
        {
            list.Add(new(CmdWholePicture, Strings.DesktopWholePicture, "", Checked: Page.Fit == WallpaperFit.Fit));
            list.Add(new(CmdWindowsWallpaper, Strings.DesktopUseWindowsWallpaper, ""));
        }
        list.Add(new(CmdRenamePage, Strings.DesktopRename, ""));
        if (_set.Count > 1)
        {
            list.Add(new(CmdMoveEarlier, Strings.DesktopMoveEarlier, _rtl ? "" : "", _set.Current > 0));
            list.Add(new(CmdMoveLater, Strings.DesktopMoveLater, _rtl ? "" : "", _set.Current < _set.Count - 1));
            list.Add(new(CmdRemovePage, Strings.DesktopRemove, ""));
        }
        return list;
    }

    private void ShowBackgroundMenu(bool classic)
    {
        if (classic)
        {
            ShowClassicBackgroundMenu();
            return;
        }
        var menu = NewMenu();
        var hasFolder = _folder is not null;
        var newMenu = Item(Strings.MenuNew, "", null, hasFolder);
        var cell = _menuCell;
        var spot = _menuSpot;
        newMenu.Items.Add(Item(Strings.MenuNewFolder, "", () => CreateFolder(cell, spot)));
        newMenu.Items.Add(new Separator());
        newMenu.Items.Add(Item(Strings.MenuMoreOptions, "", () => Dispatcher.BeginInvoke(ShowClassicBackgroundMenu)));
        menu.Items.Add(newMenu);
        menu.Items.Add(Item(Strings.DesktopPaste, "", Paste, hasFolder && ClipboardHasFiles()));
        menu.Items.Add(Item(Strings.DesktopRefresh, "", Refresh));
        menu.Items.Add(AddWidgetMenu(_menuWidgetPoint));
        menu.Items.Add(new Separator());
        foreach (var command in DesktopCommands())
        {
            var id = command.Id;
            var item = Item(command.Label, command.Glyph, () => OnBackgroundCommand(id), command.Enabled);
            if (command.Checked) item.IsChecked = true;
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(Strings.DesktopOpenFolder, "", () => OnBackgroundCommand(CmdOpenFolder), Directory.Exists(FolderOf(Page))));
        menu.Items.Add(Item(Strings.DesktopDisplaySettings, "", () => OnBackgroundCommand(CmdDisplay)));
        menu.Items.Add(Item(Strings.DesktopPersonalize, "", () => OnBackgroundCommand(CmdPersonalize)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(Strings.DesktopTurnOff, "", () => OnBackgroundCommand(CmdTurnOff)));
        if (hasFolder)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(Strings.MenuMoreOptions, "", () => Dispatcher.BeginInvoke(ShowClassicBackgroundMenu)));
        }
        menu.IsOpen = true;
    }

    /// <summary>Windows' classic menu for the folder (its "New" list, paste), with NewDesk's items added.</summary>
    private void ShowClassicBackgroundMenu()
    {
        if (_folder is null) return;
        var builder = new ShellMenuCommandBuilder();
        void Add(uint id, string label, bool enabled = true, bool check = false) =>
            builder.AddCommand(new ShellMenuCommand
            {
                UID = id,
                Label = label,
                Flags = MFT.BYCOMMAND | (enabled ? 0 : MFT.GRAYED) | (check ? MFT.CHECKED : 0),
            });
        Add(CmdRefresh, Strings.DesktopRefresh);
        Add(CmdPaste, Strings.DesktopPaste, ClipboardHasFiles());
        builder.AddSeparator();
        builder.AddShellNewMenu();
        builder.AddSeparator();
        foreach (var command in DesktopCommands()) Add(command.Id, command.Label, command.Enabled, command.Checked);
        builder.AddSeparator();
        Add(CmdOpenFolder, Strings.DesktopOpenFolder);
        Add(CmdDisplay, Strings.DesktopDisplaySettings);
        Add(CmdPersonalize, Strings.DesktopPersonalize);
        builder.AddSeparator();
        Add(CmdTurnOff, Strings.DesktopTurnOff);
        try
        {
            _ = new ShellFolderContextMenu(_folder, (uid, _) => Dispatcher.BeginInvoke(() => OnBackgroundCommand(uid)), builder);
        }
        catch (Exception ex)
        {
            Log.Write($"Desktop: background menu failed: {ex.Message}");
        }
    }

    private void OnBackgroundCommand(uint uid)
    {
        switch (uid)
        {
            case CmdRefresh: Refresh(); break;
            case CmdPaste: Paste(); break;
            case CmdAdd: AddPage(); break;
            case CmdFolder: ChooseFolder(); break;
            case CmdWallpaper: ChooseWallpaper(); break;
            case CmdWholePicture:
                _set.ReplaceCurrent(Page with { Fit = Page.Fit == WallpaperFit.Fit ? WallpaperFit.Fill : WallpaperFit.Fit });
                PageChanged(0);
                break;
            case CmdWindowsWallpaper:
                _set.ReplaceCurrent(Page with { Wallpaper = null });
                PageChanged(0);
                break;
            case CmdRenamePage: RenamePage(); break;
            case CmdMoveEarlier:
                if (_set.MoveCurrent(-1)) PageChanged(0);
                break;
            case CmdMoveLater:
                if (_set.MoveCurrent(1)) PageChanged(0);
                break;
            case CmdRemovePage: RemovePage(); break;
            case CmdOpenFolder: Launch(FolderOf(Page)); break;
            case CmdDisplay: Launch("ms-settings:display"); break;
            case CmdPersonalize: Launch("ms-settings:personalization-background"); break;
            case CmdTurnOff: TurnOffRequested?.Invoke(); break;
        }
    }

    // ---- Building menus ----

    private ContextMenu NewMenu() => new()
    {
        FlowDirection = _rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        Placement = PlacementMode.MousePoint,
        PlacementTarget = this,
        MinWidth = 240,
    };

    private static MenuItem Item(string text, string glyph, Action? action, bool enabled = true)
    {
        var item = new MenuItem
        {
            Header = text,
            IsEnabled = enabled,
            Icon = new TextBlock { Text = glyph, FontFamily = new FontFamily(IconFont), FontSize = 15, VerticalAlignment = VerticalAlignment.Center },
        };
        if (action is not null) item.Click += (_, _) => action();
        return item;
    }

    /// <summary>The row of icon buttons at the top of Windows 11's menu.</summary>
    private MenuItem ButtonRow(ContextMenu menu, params (string Glyph, string Tip, bool Enabled, Action Action)[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (glyph, tip, enabled, action) in buttons)
        {
            var button = new Button
            {
                Content = glyph,
                ToolTip = tip,
                IsEnabled = enabled,
                Style = (Style)FindResource("MenuIconButton"),
            };
            button.Click += (_, _) =>
            {
                menu.IsOpen = false;
                action();
            };
            row.Children.Add(button);
        }
        return new MenuItem { Header = row, StaysOpenOnClick = true, Focusable = false };
    }

    private static bool IsShortcut(string path) =>
        Path.GetExtension(path) is { } ext && (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) || ext.Equals(".url", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// "Open with" as in Windows 11: the programs Windows recommends for the file's type, then "Choose another app"
    /// (Windows' own box). Works for every file type, also those that have no "openas" command of their own.
    /// </summary>
    private MenuItem OpenWithMenu(string path)
    {
        var menu = Item(Strings.MenuOpenWithShort, "\uE7AC", null);
        foreach (var app in ShellVerbs.OpenWithApps(path))
        {
            var id = app.Id;
            var item = new MenuItem { Header = app.Name };
            if (app.IconPath is { } iconPath && AppIcon(iconPath, app.IconIndex) is { } icon)
                item.Icon = new Image { Source = icon, Width = 16, Height = 16 };
            item.Click += (_, _) =>
            {
                if (!ShellVerbs.OpenWith(path, id)) ShellVerbs.ChooseOpenWith(path, _handle);
            };
            menu.Items.Add(item);
        }
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        menu.Items.Add(Item(Strings.MenuChooseApp, "\uE71E", () => Dispatcher.BeginInvoke(() => ShellVerbs.ChooseOpenWith(path, _handle))));
        return menu;
    }

    private static ImageSource? AppIcon(string file, int index)
    {
        var handle = ShellVerbs.SmallIcon(file, index);
        if (handle == 0) return null;
        try
        {
            var image = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(handle, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentException) { return null; }
        finally { ShellVerbs.DestroyIcon(handle); }
    }

    private static void Launch(string target)
    {
        Popups.AllowAnyForeground();
        Launcher.Open(target);
    }
}
