using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using DirTrail.Models;
using DirTrail.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;

namespace DirTrail.Views;

public sealed partial class FilePane
{
    internal string[] PinnedLegacyVerbs { get; set; } = Array.Empty<string>();
    internal System.Collections.Generic.Dictionary<string, string> PinnedLegacyLabels { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    internal Task<LegacyContextMenu.Entry[]> GetLegacyCustomizationEntriesAsync()
    {
        if (IsPortableLocation || IsRecycleBinOpen) return Task.FromResult(Array.Empty<LegacyContextMenu.Entry>());
        var selection = SelectedEntries();
        var paths = selection.Length > 0 ? selection.Select(item => item.FullPath).ToArray() : new[] { _currentPath };
        return paths.All(Path.IsPathFullyQualified)
            ? LegacyContextMenu.GetEntriesAsync(paths, backgroundSubmenu: true)
            : Task.FromResult(Array.Empty<LegacyContextMenu.Entry>());
    }

    private Func<Task>? AddLegacyMenuItems(MenuFlyout root, FileItem[] selection, Func<bool> isCurrent, bool sidebar = false)
    {
        if (selection.Length == 0 || selection.Any(item => item.IsPortable || item.RecycleEntry is not null)) return null;
        var paths = selection.Select(item => item.FullPath).ToArray();
        Func<Task>? loadPins = null;
        var pinned = PinnedLegacyVerbs.Where(ContextMenuLayout.CanPinLegacyCommand).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (sidebar) pinned = pinned.Where(ContextMenuLayout.IsSidebarExtension).ToArray();
        if (pinned.Length > 0)
        {
            var menu = new MenuFlyoutSubItem { Text = UiText.Get("PinnedWindowsActions") };
            var placeholder = new MenuFlyoutItem { Text = UiText.Get("Loading"), IsEnabled = false };
            menu.Items.Add(placeholder);
            root.Items.Add(menu);
            loadPins = () => PopulatePinnedLegacyAsync(paths, pinned, menu, placeholder, isCurrent, root);
        }
        if (ShowLegacyShellMenu)
        {
            if (sidebar)
            {
                var extensions = new MenuFlyoutSubItem { Text = UiText.Get("OpenClassicMenu") };
                var placeholder = new MenuFlyoutItem { Text = UiText.Get("Loading"), IsEnabled = false };
                extensions.Items.Add(placeholder);
                root.Items.Add(extensions);
                var loadPinned = loadPins;
                loadPins = async () =>
                {
                    if (loadPinned is not null) await loadPinned();
                    await PopulatePinnedLegacyAsync(paths, Array.Empty<string>(), extensions, placeholder, isCurrent, root, allExtensions: true);
                };
                return loadPins;
            }
            var native = new MenuFlyoutItem { Text = UiText.Get("OpenClassicMenu") };
            native.Click += async (_, _) => await ShowLegacyMenuAsync(paths);
            root.Items.Add(native);
        }

        return loadPins;
    }

    internal static string DefaultLegacyPinLabel(string verb) =>
        ContextMenuLayout.LegacyPinLabelKey(verb) is { } key ? UiText.Get(key) : verb;

    private async Task PopulatePinnedLegacyAsync(string[] paths, string[] pinned, MenuFlyoutSubItem menu,
        MenuFlyoutItem placeholder, Func<bool> isCurrent, MenuFlyout rootMenu, bool allExtensions = false)
    {
        if (!isCurrent()) return;
        LegacyContextMenu.Session? session = null;
        AppLog.Write("legacy-pinned", "query requested=" + string.Join(",", pinned)
            + " count=" + paths.Length + " types=" + string.Join(",", paths.Select(Path.GetExtension).Distinct()));
        try
        {
            session = new LegacyContextMenu.Session(paths);
            var activeSession = session;
            rootMenu.Closed += (_, _) =>
            {
                // MenuFlyout closes around Click; let Click enqueue before releasing the session.
                if (!DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, activeSession.Dispose))
                    activeSession.Dispose();
            };
            var entries = await session.EntriesAsync();
            if (allExtensions)
                pinned = entries.Where(entry => ContextMenuLayout.IsSidebarExtension(entry.Verb))
                    .Select(entry => entry.Verb).ToArray();
            AppLog.Write("legacy-pinned", "available=" + string.Join(",", entries.Select(item => item.Verb)));
            if (!isCurrent()) { session.Dispose(); return; }
            int position = menu.Items.IndexOf(placeholder);
            if (position < 0) { session.Dispose(); AppLog.Write("legacy-pinned", "discard: menu request expired"); return; }
            menu.Items.RemoveAt(position);
            var inserted = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string verb in pinned)
            {
                var entry = LegacyContextMenu.FindPinnedEntry(entries, verb, paths);
                if (entry is null) { AppLog.Write("legacy-pinned", "missing verb=" + verb); continue; }
                if (!inserted.Add(entry.Verb)) continue;
                AppLog.Write("legacy-pinned", $"insert requested={verb} verb={entry.Verb} enabled={entry.Enabled}");
                var item = new MenuFlyoutItem { Icon = new FontIcon { Glyph = "\uE8A5", FontSize = 16 },
                    Text = allExtensions ? entry.Title : PinnedLegacyLabels.TryGetValue(verb, out var label) && !string.IsNullOrWhiteSpace(label)
                        ? label : DefaultLegacyPinLabel(verb),
                    IsEnabled = entry.Enabled && !_modernCommandRunning };
                item.Click += async (_, _) =>
                {
                    if (_modernCommandRunning) return;
                    _modernCommandRunning = true;
                    item.IsEnabled = false;
                    try
                    {
                        await activeSession.InvokeAsync(entry);
                    }
                    catch (Exception ex) { OperationCenter.ReportFailure(UiText.Get("CommandFailed"), UiText.ErrorMessage(ex.Message), ex); }
                    finally { _modernCommandRunning = false; RefreshLocation(); }
                };
                menu.Items.Add(item);
            }
            if (menu.Items.Count == 0)
                menu.Items.Add(new MenuFlyoutItem { Text = UiText.Get("NoAvailableCommands"), IsEnabled = false });
        }
        catch (Exception ex)
        {
            session?.Dispose();
            if (!isCurrent()) return;
            placeholder.Text = UiText.Get("LegacyLoadFailed");
            AppLog.Write("context-menu", "extension query incomplete", ex);
        }
    }

    internal bool ShowLegacyShellMenu { get; set; }
    internal bool ShowModernShellMenu { get; set; }
    internal string ContextMenuCommands { get; set; } = ContextMenuLayout.DefaultOrder;
    internal string NewItemOrder { get; set; } = "";
    internal string HiddenModernCommands { get; set; } = "";
    internal string ModernCommandOrder { get; set; } = "";
    internal Task<ExplorerCommands.Entry[]> GetModernCustomizationEntriesAsync()
    {
        var selection = SelectedEntries();
        return selection.Length > 0
            ? ExplorerCommands.GetAsync(selection.Select(x => x.FullPath).ToArray(), selection.Select(x => x.IsDirectory).ToArray())
            : ExplorerCommands.GetAsync(new[] { _currentPath }, new[] { true });
    }

    private async Task ShowLegacyMenuAsync(string[] paths)
    {
        try { await LegacyContextMenu.ShowAsync(paths, applicationOwner: OwnerWindowHandle); }
        catch (Exception ex) { OperationCenter.ReportFailure(UiText.Get("WindowsMenuFailed"), UiText.ErrorMessage(ex.Message), ex); }
        finally { RefreshLocation(); }
    }

    private bool _modernCommandRunning;
    private async Task PopulateModernMenuAsync(FileItem[] selection, MenuFlyoutSubItem menu, MenuFlyoutItem placeholder, Func<bool> isCurrent)
    {
        string[] paths = selection.Select(item => item.FullPath).ToArray();
        try
        {
            var entries = await ExplorerCommands.GetAsync(paths, selection.Select(item => item.IsDirectory).ToArray(),
                HiddenModernCommands.Split(',', StringSplitOptions.RemoveEmptyEntries), backgroundSubmenu: true);
            MenuFlyoutItemBase Convert(ExplorerCommands.Entry entry)
            {
                if (entry.Children.Length > 0)
                {
                    var parent = new MenuFlyoutSubItem { Icon = new FontIcon { Glyph = "\uE8A5", FontSize = 16 }, Text = entry.Title, IsEnabled = entry.Enabled && !_modernCommandRunning };
                    _ = SetModernMenuIconAsync(parent, entry.IconLocation);
                    foreach (var child in entry.Children) parent.Items.Add(Convert(child));
                    return parent;
                }
                var command = new MenuFlyoutItem { Icon = new FontIcon { Glyph = "\uE8A5", FontSize = 16 }, Text = entry.Title, IsEnabled = entry.Enabled && !_modernCommandRunning };
                _ = SetModernMenuIconAsync(command, entry.IconLocation);
                command.Click += async (_, _) =>
                {
                    if (_modernCommandRunning) return;
                    _modernCommandRunning = true;
                    command.IsEnabled = false;
                    try { await ExplorerCommands.InvokeAsync(entry, paths); }
                    catch (Exception ex) { OperationCenter.ReportFailure(UiText.Get("CommandFailed"), UiText.ErrorMessage(ex.Message), ex); }
                    finally { _modernCommandRunning = false; command.IsEnabled = entry.Enabled; RefreshLocation(); }
                };
                return command;
            }
            if (!isCurrent()) return;
            int insertion = menu.Items.IndexOf(placeholder);
            if (insertion < 0) return;
            menu.Items.RemoveAt(insertion);
            var hidden = HiddenModernCommands.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var order = ModernCommandOrder.Split(',', StringSplitOptions.RemoveEmptyEntries);
            foreach (var entry in entries.Where(entry => !hidden.Contains(entry.ClassId.ToString("D")))
                .OrderBy(entry => { int index = Array.FindIndex(order, id => id.Equals(entry.ClassId.ToString("D"), StringComparison.OrdinalIgnoreCase)); return index < 0 ? int.MaxValue : index; }))
                menu.Items.Insert(insertion++, Convert(entry));
            if (menu.Items.Count == 0) menu.Items.Add(new MenuFlyoutItem { Text = UiText.Get("NoAvailableCommands"), IsEnabled = false });
        }
        catch (Exception ex)
        {
            if (!isCurrent()) return;
            placeholder.Text = UiText.Get("ExtensionLoadFailed");
            AppLog.Write("context-menu", "extension query incomplete", ex);
        }
    }
    private async Task SetModernMenuIconAsync(MenuFlyoutItemBase item, string? location)
    {
        if (string.IsNullOrWhiteSpace(location)) return;
        try
        {
            var size = ShellIconService.PixelSize(16, XamlRoot?.RasterizationScale ?? 1);
            var bytes = await ShellIconService.GetCommandIconAsync(location, size);
            if (bytes is null) return;
            var icon = new ImageIcon { Source = await PreviewImages.GetAsync(bytes) };
            if (item is MenuFlyoutItem command) command.Icon = icon;
            else if (item is MenuFlyoutSubItem parent) parent.Icon = icon;
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Menu icon: {ex.Message}"); }
    }

    private FileItem[] SelectedEntries() => FileList.SelectedItems.OfType<FileItem>().Where(x => x.Name != ".." && x.RecycleEntry is null).ToArray();

    // Opening and preview may use the actual keyboard cursor when nothing is selected.
    // File operations continue to use SelectedEntries exclusively.
    private FileItem[] SelectedOrFocusedEntries()
    {
        var selected = SelectedEntries();
        if (FileList.SelectedItems.Count != 0 || IsRecycleBinOpen || _inlineEditor is not null || !_paneActive ||
            FileList.XamlRoot is not { } root) return selected;
        var focused = FocusManager.GetFocusedElement(root) as DependencyObject;
        if (!IsWithinVisual(focused, FileList)) return selected;
        for (var node = focused; node is not null && node != FileList;
            node = VisualTreeHelper.GetParent(node))
        {
            if (node is ButtonBase or TextBox) break;
            if (node is ListViewItem row)
                return FileList.ItemFromContainer(row) is FileItem item && item.Name != ".." && item.RecycleEntry is null
                    ? new[] { item } : selected;
        }
        return selected;
    }

    internal Func<Task> CaptureOperation(string command)
    {
        if (IsRecycleBinOpen) return () => Task.CompletedTask;
        var entries = SelectedEntries();
        string parent = _currentPath;
        if (IsPortableLocation && command is not ("Open" or "Properties" or "Copy" or "CopyPath" or "CopyNames" or "FolderPath" or "Paste" or "Rename" or "Delete")) return () => Task.CompletedTask;
        if (NetworkShares.IsServer(parent) && command is "Cut" or "Copy" or "Paste" or "Rename" or "Delete")
            return () => Task.CompletedTask;
        return command switch
        {
            "Open" => () => OpenEntriesAsync(entries),
            "Properties" => () => ShowPropertiesAsync(entries, parent),
            "Cut" => () => SetClipboardAsync(true, entries),
            "Copy" => () => SetClipboardAsync(false, entries),
            "Paste" => () => PasteAsync(parent),
            "Rename" => () => RenameSelectedAsync(entries),
            "Delete" => () => DeleteSelectedAsync(entries),
            "CopyPath" => () => CopyPathsAsync(false, entries, parent),
            "CopyNames" => () => CopyNamesAsync(entries),
            "FolderPath" => () => CopyPathsAsync(true, entries, parent),
            _ => () => Task.CompletedTask
        };
    }

    private Task CopyNamesAsync(FileItem[] entries)
    {
        try
        {
            if (entries.Length == 0) return Task.CompletedTask;
            var data = new DataPackage();
            data.SetText(string.Join(Environment.NewLine, entries.Select(item => item.Name)));
            Clipboard.SetContent(data);
            Clipboard.Flush();
            PaneStatus.Text = UiText.Format("NamesCopiedCount", entries.Length);
        }
        catch (Exception ex) { OperationCenter.ReportFailure(UiText.Get("CopyFailed"), UiText.ErrorMessage(ex.Message), ex); }
        return Task.CompletedTask;
    }

    private async Task TransferToOtherPaneAsync(FileItem[] entries, FilePane other, string destination, bool move)
    {
        if (IsRecycleBinOpen || other.IsRecycleBinOpen) return;
        if (PortableLocation.IsPortable(destination))
        {
            if (!move && PortableLocation.CanWriteTo(destination) && entries.Length > 0 && !entries.Any(item => item.IsPortable) && !other.IsOperationBusy)
                await CopyPortableToAsync(entries.Select(item => item.FullPath).ToArray(), destination);
            return;
        }
        if (entries.Any(item => item.IsPortable))
        {
            if (move || entries.Any(item => PortableLocation.Parts(item.FullPath).Length < 2)) return;
            await CopyPortableToAsync(entries.Select(item => item.FullPath).ToArray(), destination);
            return;
        }
        if (NetworkShares.IsServer(_currentPath) || NetworkShares.IsServer(destination)) return;
        if (_copyInProgress || other._copyInProgress || entries.Length == 0) return;
        var sourceParents = entries.Select(item => System.IO.Path.GetDirectoryName(item.FullPath)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        try
        {
            var paths = entries.Select(item => item.FullPath).ToArray();
            await (move ? ShellCopyService.MoveAsync(paths, destination, OwnerWindowHandle)
                : ShellCopyService.CopyAsync(paths, destination, OwnerWindowHandle));
        }
        catch (Exception ex) { OperationCenter.ReportFailure(UiText.Get("OperationFailed"), UiText.ErrorMessage(ex.Message), ex); }
        finally
        {
            FilesCopied?.Invoke(this, destination);
            if (move)
                foreach (string source in sourceParents) FilesCopied?.Invoke(this, source);
        }
    }

    internal Task TransferSelectedByKeyboardAsync(bool move)
    {
        if (!HasFileListKeyboardFocus() || !_paneActive || IsOperationBusy ||
            OtherPane is not { } other || other.IsOperationBusy || other.IsTabSwitching ||
            IsRecycleBinOpen || other.IsRecycleBinOpen || other.CurrentPath.Length == 0)
            return Task.CompletedTask;
        var entries = SelectedEntries();
        if (entries.Length == 0 || !CanCopySelection ||
            (move && (IsPortableLocation || other.IsPortableLocation)) ||
            (other.IsPortableLocation && (IsPortableLocation || !PortableLocation.CanWriteTo(other.CurrentPath))))
            return Task.CompletedTask;
        return TransferToOtherPaneAsync(entries, other, other.CurrentPath, move);
    }

    private bool HasFileListKeyboardFocus()
    {
        if (XamlRoot is null) return false;
        for (var element = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
             element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is TextBox or ButtonBase) return false;
            if (element == FileList) return true;
        }
        return false;
    }

    internal Task CopyPathsAsync(bool currentFolder, FileItem[]? selection = null, string? parent = null)
    {
        try
        {
            var paths = currentFolder ? new[] { parent ?? _currentPath } : (selection ?? SelectedEntries()).Select(x => x.FullPath).ToArray();
            if (paths.Length == 0 || paths.Any(string.IsNullOrEmpty)) return Task.CompletedTask;
            var data = new DataPackage();
            data.SetText(string.Join(Environment.NewLine, paths.Select(p => $"\"{PortableDeviceService.DisplayAddress(p)}\"")));
            Clipboard.SetContent(data);
            Clipboard.Flush();
            PaneStatus.Text = UiText.Get("PathCopied");
        }
        catch (Exception ex) { OperationCenter.ReportFailure(UiText.Get("PathCopyFailed"), UiText.ErrorMessage(ex.Message), ex); }
        return Task.CompletedTask;
    }

    private MenuFlyoutSubItem NewItemMenu(MenuFlyout owner, System.Collections.Generic.Dictionary<MenuFlyoutItem, Func<Task>>? actions = null)
    {
        string parent = _currentPath;
        var menu = new MenuFlyoutSubItem { Text = "新規作成", Icon = new SymbolIcon(Symbol.Add), IsEnabled = !IsPortableLocation && !_copyInProgress && !string.IsNullOrEmpty(_currentPath) };
        foreach (string id in NewItemMenuLayout.Parse(NewItemOrder))
        {
            var item = NewItemMenuLayout.Items.First(entry => entry.Id == id);
            bool folder = id == "folder";
            var command = new MenuFlyoutItem
            {
                Text = UiText.Get(item.Label),
                Icon = new SymbolIcon(folder ? Symbol.Folder : id == "shortcut" ? Symbol.Link : Symbol.Page)
            };
            Func<Task> create = () => CreateAfterMenuClosedAsync(owner, folder, parent, item.Extension, item.NameKey);
            command.Click += async (_, _) => await create();
            actions?.Add(command, create);
            menu.Items.Add(command);
            if (!folder && id != "shortcut") _ = SetNewItemIconAsync(command, item.Extension);
        }
        return menu;
    }

    private async Task SetNewItemIconAsync(MenuFlyoutItem command, string extension)
    {
        try
        {
            int size = ShellIconService.PixelSize(16, XamlRoot?.RasterizationScale ?? 1);
            var bytes = await ShellIconService.GetTypeAsync(extension, false, size, System.Threading.CancellationToken.None);
            if (bytes is not null) command.Icon = new ImageIcon { Source = await PreviewImages.GetAsync(bytes) };
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"New item icon: {ex.Message}"); }
    }

    internal void ShowNewMenu(FrameworkElement anchor, bool keyboard = false)
    {
        var menu = new MenuFlyout();
        var actions = keyboard ? new System.Collections.Generic.Dictionary<MenuFlyoutItem, Func<Task>>() : null;
        var entries = NewItemMenu(menu, actions);
        while (entries.Items.Count > 0)
        {
            var item = entries.Items[0];
            entries.Items.RemoveAt(0);
            item.IsEnabled = entries.IsEnabled;
            menu.Items.Add(item);
        }
        if (actions is not null)
        {
            var keys = new System.Collections.Generic.Dictionary<VirtualKey, MenuFlyoutItem>();
            foreach (var pair in NewItemMenuLayout.Parse(NewItemOrder).Zip(menu.Items.OfType<MenuFlyoutItem>()))
            {
                var key = pair.First switch
                {
                    "folder" => VirtualKey.F, "shortcut" => VirtualKey.S, "text" => VirtualKey.T,
                    "excel" => VirtualKey.X, "word" => VirtualKey.W, "powerpoint" => VirtualKey.P,
                    _ => VirtualKey.None
                };
                if (key == VirtualKey.None) continue;
                var item = pair.Second;
                item.KeyboardAcceleratorTextOverride = key.ToString();
                keys.Add(key, item);
            }
            foreach (var item in keys.Values)
                item.PreviewKeyDown += async (_, args) =>
                {
                    if (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down) ||
                        InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(CoreVirtualKeyStates.Down) ||
                        !keys.TryGetValue(args.Key, out var target) || !target.IsEnabled) return;
                    args.Handled = true;
                    await actions[target]();
                };
            menu.Opened += (_, _) => keys.Values.FirstOrDefault(item => item.IsEnabled)?.Focus(FocusState.Keyboard);
        }
        menu.ShowAt(anchor);
    }

    private async Task CreateItemAsync(bool folder, string? destination = null, string extension = ".txt", string? nameKey = null)
    {
        if (IsRecycleBinOpen) return;
        string parent = destination ?? _currentPath;
        if (PortableLocation.IsPortable(parent) || NetworkShares.IsServer(parent)) return;
        if (_copyInProgress || string.IsNullOrEmpty(parent)) return;
        _copyInProgress = true;
        try
        {
            CancelInlineEdit();
            byte[]? contents = null;
            if (extension == ".lnk")
            {
                string? target = await GetShortcutTargetAsync();
                if (target is null) return;
                contents = await FolderShortcut.CreateContentsAsync(target);
            }
            string stem = UiText.Get(nameKey ?? (folder ? "NewFolderName" : "NewTextName"));
            string path = await NewItemService.CreateUniqueAsync(parent, folder, stem, extension, contents);
            if (string.Equals(parent, _currentPath, StringComparison.OrdinalIgnoreCase))
            {
                // Reveal the created item even when a filter/files-only view would hide it.
                FilterBox.Text = "";
                if (folder) FilesOnly = false;
                _selectionAfterRefresh = new[] { path };
                await LoadDirectoryAsync(parent, NavigationKind.Refresh);
                await BeginCreatedItemEditAsync(path);
            }
            if (OtherPane is { } other) _ = other.RefreshAfterCopyAsync(parent);
        }
        catch (Exception ex) { OperationCenter.ReportFailure(UiText.Get("CreateFailed"), UiText.ErrorMessage(ex.Message), ex); }
        finally { _copyInProgress = false; }
    }

    internal async Task SetClipboardAsync(bool cut, FileItem[]? selection = null)
    {
        if (_copyInProgress) return;
        var entries = selection ?? SelectedEntries();
        if (entries.Any(item => item.IsPortable) && (cut || entries.Any(item => PortableLocation.Parts(item.FullPath).Length < 2))) return;
        if (entries.Length == 0) return;
        _copyInProgress = true;
        try
        {
            await FileClipboard.SetAsync(entries, cut, OwnerWindowHandle);
            PaneStatus.Text = cut ? UiText.Get("CutReady") : UiText.Get("ClipboardCopied");
        }
        catch (Exception ex) { AppLog.Write("clipboard", "set failed", ex); OperationCenter.ReportFailure(UiText.Get("ClipboardFailed"), UiText.ErrorMessage(ex.Message), ex); }
        finally { _copyInProgress = false; }
    }

    internal async Task PasteAsync(string? target = null)
    {
        if (IsRecycleBinOpen) return;
        string destination = target ?? _currentPath;
        if (PortableLocation.IsPortable(destination) && !PortableLocation.CanWriteTo(destination)) return;
        string operationId = Guid.NewGuid().ToString("N");
        var timer = System.Diagnostics.Stopwatch.StartNew();
        string stage = "start";
        void Trace(string message, Exception? ex = null) => AppLog.Write("paste",
            $"id={operationId} stage={stage} elapsed={timer.ElapsedMilliseconds}ms {message}"
            + (AppLog.DetailedLogging ? $" destination={destination}" : ""), ex);
        Trace($"busy={_copyInProgress}");
        if (_copyInProgress || string.IsNullOrEmpty(destination)) { Trace("ignored"); return; }
        bool portableBusy = false;
        string[] paths = Array.Empty<string>();
        bool attempted = false;
        try
        {
            uint sequence = FileClipboard.GetClipboardSequenceNumber();
            stage = "get-clipboard";
            var data = Clipboard.GetContent();
            if (data.Contains(FileClipboard.PortableFormat))
            {
                var json = await data.GetDataAsync(FileClipboard.PortableFormat) as string;
                var portablePaths = System.Text.Json.JsonSerializer.Deserialize<string[]>(json ?? "[]") ?? Array.Empty<string>();
                if (portablePaths.Length == 0 || portablePaths.Length > 10000 || portablePaths.Any(path => path is null || !PortableLocation.IsPortable(path)))
                    throw new InvalidOperationException(UiText.Get("PortableClipboardInvalid"));
                if (_copyInProgress) return;
                _copyInProgress = portableBusy = true;
                attempted = true;
                await PortableDeviceService.CopyPathsAsync(portablePaths, destination, System.Threading.CancellationToken.None);
                return;
            }
            stage = "read-clipboard";
            Trace($"formats={string.Join(",", data.AvailableFormats)} sequence={sequence}");
            paths = (await FileDropData.ReadAsync(data)).ToArray();
            Trace($"count={paths.Length} sources={System.Text.Json.JsonSerializer.Serialize(paths)}");
            if (paths.Length == 0) return;
            stage = "read-effect";
            bool move = await FileClipboard.IsMoveAsync(data);
            if (PortableLocation.IsPortable(destination))
            {
                if (move) throw new InvalidOperationException(UiText.Get("PortableCopyOnly"));
                if (_copyInProgress) return;
                _copyInProgress = portableBusy = true;
                attempted = true;
                await PortableDeviceService.CopyPathsAsync(paths, destination, System.Threading.CancellationToken.None);
                return;
            }
            stage = "shell-operation";
            if (_copyInProgress) return;
            Trace($"move={move}");
            attempted = true;
            bool completed = move
                ? await ShellCopyService.MoveAsync(paths, destination, OwnerWindowHandle)
                : await ShellCopyService.CopyAsync(paths, destination, OwnerWindowHandle);
            Trace($"completed={completed}");
            stage = "completion";
            // Skipped and same-folder moves must not invalidate the clipboard or tell the source to delete anything.
            bool allMoved = move && completed && await DirectoryWork.RunAsync(() => paths.All(p => !File.Exists(p) && !Directory.Exists(p)));
            if (completed && (!move || allMoved))
            {
                try { data.ReportOperationCompleted(move ? DataPackageOperation.Move : DataPackageOperation.Copy); }
                catch (Exception ex) { LogDragDrop($"Clipboard completion notification: {ex.Message}"); }
                if (allMoved && sequence == FileClipboard.GetClipboardSequenceNumber()) Clipboard.Clear();
            }
        }
        catch (Exception ex) { Trace("failed", ex); OperationCenter.ReportFailure(UiText.Get("PasteFailed"), UiText.ErrorMessage(ex.Message), ex); }
        finally
        {
            if (portableBusy) _copyInProgress = false;
            if (attempted) NotifyChanges(paths, destination);
        }
    }

    private void NotifyChanges(string[] paths, string? destination = null)
    {
        foreach (var folder in paths.Select(Path.GetDirectoryName).Append(destination)
            .Where(p => !string.IsNullOrEmpty(p)).Distinct(StringComparer.OrdinalIgnoreCase))
            FilesCopied?.Invoke(this, folder!);
    }

    internal async Task DeleteSelectedAsync(FileItem[]? selection = null, bool permanent = false)
    {
        if (_copyInProgress) return;
        FileItem[] entries = selection ?? SelectedEntries();
        string[] paths = entries.Select(x => x.FullPath).ToArray();
        if (paths.Any(PortableLocation.IsPortable)) { await DeletePortableAsync(paths, entries); return; }
        if (paths.Length == 0) return;
        _copyInProgress = true;
        bool attempted = false;
        try
        {
            attempted = true;
            await ShellCopyService.DeleteAsync(paths, OwnerWindowHandle, permanent);
        }
        catch (Exception ex) { OperationCenter.ReportFailure(UiText.Get("DeleteFailed"), UiText.ErrorMessage(ex.Message), ex); }
        finally { _copyInProgress = false; if (attempted) NotifyChanges(paths); }
    }

    internal async Task RenameSelectedAsync(FileItem[]? selection = null, bool fromSearchResults = false)
    {
        if (_copyInProgress) return;
        var entries = selection ?? SelectedEntries();
        if (entries.Any(item => item.IsPortable))
        {
            if (entries.Length == 1 && PortableLocation.CanModify(entries[0].FullPath))
                await BeginCreatedItemEditAsync(entries[0].FullPath, clearFilterOnSuccess: !fromSearchResults);
            return;
        }
        if (entries.Length > 1) { await MultiRenameAsync(entries); return; }
        if (entries.Length != 1) return;
        var entry = entries[0];
        string? parent = Path.GetDirectoryName(entry.FullPath);
        if (parent is null) return;
        // Search results can refer to an item outside the currently displayed folder.
        if (!string.Equals(parent, _currentPath, StringComparison.OrdinalIgnoreCase))
        {
            if (!await LoadDirectoryAsync(parent, NavigationKind.Navigate)) return;
        }
        if (fromSearchResults) FilterBox.Text = "";
        await BeginCreatedItemEditAsync(entry.FullPath, clearFilterOnSuccess: !fromSearchResults);
    }

    private async void FileList_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_inlineEditor is null && _paneActive && HasFileListKeyboardFocus() &&
            (e.Key == VirtualKey.Application ||
             (e.Key == VirtualKey.F10 && InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down))) &&
            !InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down) &&
            !InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(CoreVirtualKeyStates.Down))
        {
            e.Handled = true;
            var position = new Windows.Foundation.Point(8, 8);
            if (FileList.SelectedItem is { } selected && FileList.ContainerFromItem(selected) is FrameworkElement row)
                position = row.TransformToVisual(FileList).TransformPoint(new Windows.Foundation.Point(8, row.ActualHeight));
            ShowFileContextMenu(position);
            return;
        }
        if (_inlineEditor is not null || e.Key is not (VirtualKey.Enter or VirtualKey.Back or
            VirtualKey.Delete or VirtualKey.F2 or VirtualKey.C or VirtualKey.X or VirtualKey.A or VirtualKey.V or VirtualKey.D)) return;

        for (var source = e.OriginalSource as DependencyObject; source is not null && source != FileList;
             source = VisualTreeHelper.GetParent(source))
        {
            if (source is ButtonBase or TextBox) return;
        }

        const CoreVirtualKeyStates down = CoreVirtualKeyStates.Down;
        bool control = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & down) != 0;
        bool shift = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift) & down) != 0;
        bool alt = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu) & down) != 0;
        bool paste = control && !shift && !alt && e.Key == VirtualKey.V;
        bool deleteShortcut = !alt && ((control && !shift && e.Key == VirtualKey.D) ||
            (!control && shift && e.Key == VirtualKey.Delete));
        bool fileKey = deleteShortcut || e.Key is VirtualKey.Enter or VirtualKey.Back or VirtualKey.Delete or VirtualKey.F2 ||
            (control && e.Key is VirtualKey.C or VirtualKey.X or VirtualKey.A or VirtualKey.V);
        if (!fileKey) return;

        // Intercept stale focus before ListView can apply its own selection shortcuts.
        var active = _paneActive ? this : OtherPane is { _paneActive: true } other ? other : null;
        bool redirect = !_paneActive && paste && active is not null && active._inlineEditor is null;
        if (AppLog.DetailedLogging)
            AppLog.Write("focus-detail", $"list-key key={e.Key} ctrl={control} receiver={Name} active={active?.Name} blocked={!_paneActive && !redirect} destination={(paste ? active?._currentPath : null)}");
        if (!_paneActive)
        {
            e.Handled = true;
            if (redirect && active is not null)
                await active.PasteAsync();
            return;
        }
        if (deleteShortcut)
        {
            e.Handled = true;
            if (!HasFileListKeyboardFocus() || IsOperationBusy || IsTabSwitching) return;
            if (IsRecycleBinOpen) await OperateRecycleSelectionAsync(false);
            else await DeleteSelectedAsync(permanent: shift);
            return;
        }
        if (IsRecycleBinOpen || alt || shift || e.Key is not (VirtualKey.Enter or VirtualKey.Back)) return;

        if (e.Key == VirtualKey.Back)
        {
            if (control) return;
            e.Handled = true;
            GoBack();
            return;
        }

        e.Handled = true;
        var entries = SelectedOrFocusedEntries();
        if (!control) await OpenEntriesAsync(entries);
        else if (entries is [{ IsDirectory: true } folder]) await OpenLocationTabAsync(folder.FullPath);
    }

    private async void FileList_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_inlineEditor is not null) return;
        if (!_paneActive && e.Key is VirtualKey.C or VirtualKey.X or VirtualKey.V or VirtualKey.A or
            VirtualKey.Delete or VirtualKey.F2 or VirtualKey.Enter or VirtualKey.Back) return;
        if (IsRecycleBinOpen)
        {
            bool ctrl = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & CoreVirtualKeyStates.Down) != 0;
            e.Handled = true;
            if (ctrl && e.Key is VirtualKey.Z or VirtualKey.Y) await UndoCopyAsync(e.Key == VirtualKey.Y);
            else if (ctrl && e.Key == VirtualKey.A) FileList.SelectAll();
            else if (e.Key == VirtualKey.Enter) await OperateRecycleSelectionAsync(true);
            else if (e.Key == VirtualKey.Delete) await OperateRecycleSelectionAsync(false);
            else e.Handled = false;
            return;
        }
        bool control = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & CoreVirtualKeyStates.Down) != 0;
        bool shift = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift) & CoreVirtualKeyStates.Down) != 0;
        bool alt = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu) & CoreVirtualKeyStates.Down) != 0;
        if (alt)
        {
            if (e.Key == VirtualKey.Enter && !control && !shift) { e.Handled = true; await ShowPropertiesAsync(SelectedEntries(), _currentPath); }
            return;
        }
        Task? task = null;
        if (control && shift)
        {
            if (e.Key == VirtualKey.N) { e.Handled = true; task = CreateItemAsync(true); }
            else if (e.Key == VirtualKey.C) { e.Handled = true; task = CopyPathsAsync(false); }
        }
        else if (control && !shift)
        {
            switch (e.Key)
            {
                case VirtualKey.C: e.Handled = true; task = SetClipboardAsync(false); break;
                case VirtualKey.X: e.Handled = true; task = SetClipboardAsync(true); break;
                case VirtualKey.V: e.Handled = true; task = PasteAsync(); break;
                case VirtualKey.A: e.Handled = true; FileList.SelectAll(); break;
                case VirtualKey.Z: e.Handled = true; task = UndoCopyAsync(false); break;
                case VirtualKey.Y: e.Handled = true; task = UndoCopyAsync(true); break;
            }
        }
        else if (!control && !shift)
        {
            if (e.Key == VirtualKey.Delete) { e.Handled = true; task = DeleteSelectedAsync(); }
            else if (e.Key == VirtualKey.F2) { e.Handled = true; task = RenameSelectedAsync(); }
        }
        if (task is not null) await task;
    }

    private async Task UndoCopyAsync(bool redo, Action<string>? report = null)
    {
        void Report(string message)
        {
            if (report is null) PaneStatus.Text = message;
            else report(message);
        }
        if (_copyInProgress || OtherPane?.IsOperationBusy == true)
        { Report(UiText.Get("WaitForOperation")); return; }
        string? action = ShellCopyService.HistoryAction(redo, out bool busy);
        if (busy) { Report(UiText.Get("WaitForOperation")); return; }
        if (action is null) { Report(redo ? UiText.Get("NoRedo") : UiText.Get("NoUndo")); return; }
        var other = OtherPane;
        _copyInProgress = true;
        if (other is not null) other._copyInProgress = true;
        try
        {
            foreach (string folder in await ShellCopyService.UndoCopyAsync(OwnerWindowHandle, redo,
                RecycleBinService.RestoreDeletedAsync))
                FilesCopied?.Invoke(this, folder);
            Report(UiText.Format(redo ? "RedoneAction" : "UndoneAction", UiText.OperationLabel(action)));
        }
        catch (Exception ex)
        {
            AppLog.Write("file-operation-undo", $"action={action} redo={redo}", ex);
            if (report is null) OperationCenter.ReportFailure(UiText.Get("OperationFailed"), UiText.ErrorMessage(ex.Message), ex);
            else Report(UiText.ErrorMessage(ex.Message));
        }
        finally { _copyInProgress = false; if (other is not null) other._copyInProgress = false; RefreshLocation(); other?.RefreshLocation(); }
    }

    private void AddHistoryCommands(MenuFlyout menu, bool enabled, Func<bool, Task> invoke)
    {
        foreach (bool redo in new[] { false, true })
        {
            string? action = ShellCopyService.HistoryAction(redo, out bool busy);
            string label = action is null ? UiText.Get(redo ? "Redo" : "Undo")
                : UiText.Format(redo ? "RedoAction" : "UndoAction", UiText.OperationLabel(action));
            var item = new MenuFlyoutItem
            {
                Text = $"{label} (Ctrl+{(redo ? "Y" : "Z")})",
                Icon = new SymbolIcon(redo ? Symbol.Redo : Symbol.Undo),
                IsEnabled = enabled && !busy && action is not null
            };
            item.Click += async (_, _) => await invoke(redo);
            menu.Items.Add(item);
        }
    }

    // Use the same built-in WinUI symbols as the shared command bar.
    // Each item gets its own IconElement so XAML never shares a visual parent.
    private static IconElement? StandardMenuIcon(string label)
    {
        Symbol? symbol = ContextMenuLayout.IdForLabel(label) switch
        {
            "open" => Symbol.OpenFile,
            "tab" => Symbol.NewWindow,
            "properties" => Symbol.Setting,
            "copy" or "names" or "other-copy" => Symbol.Copy,
            "cut" => Symbol.Cut,
            "paste" => Symbol.Paste,
            "rename" => Symbol.Rename,
            "delete" => Symbol.Delete,
            "path" or "folder-path" => Symbol.Link,
            "other-move" => Symbol.Forward,
            "new" => Symbol.Add,
            _ => label is "Windowsの旧メニュー" or "このフォルダーのWindowsメニュー"
                ? Symbol.More : null
        };
        return symbol is { } value ? new SymbolIcon(value) : null;
    }

    private int _contextMenuRequest;
    private void FileList_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        e.Handled = true;
        Activated?.Invoke(this, EventArgs.Empty);
        DependencyObject? element = e.OriginalSource as DependencyObject;
        while (element is not null && element != FileList && element is not ListViewItem)
            element = VisualTreeHelper.GetParent(element);
        if (element is ListViewItem { Content: FileItem clickedItem })
        {
            if (!FileList.SelectedItems.Contains(clickedItem)) { FileList.SelectedItems.Clear(); FileList.SelectedItem = clickedItem; }
        }
        else FileList.SelectedItems.Clear();
        ShowFileContextMenu(e.GetPosition(FileList));
    }

    private void ShowFileContextMenu(Windows.Foundation.Point position)
    {
        int request = ++_contextMenuRequest;
        string location = _currentPath;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var pending = new System.Collections.Generic.List<Func<Task>>();
        if (IsRecycleBinOpen) { ShowRecycleMenu(position); return; }
        var shellSelection = SelectedEntries();
        int count = shellSelection.Length;
        var menu = new MenuFlyout();
        var actions = new System.Collections.Generic.Dictionary<MenuFlyoutItem, Func<Task>>();
        void Add(string text, Func<Task> action, bool enabled)
        {
            if (IsPortableLocation)
            {
                string? id = ContextMenuLayout.IdForLabel(text);
                enabled &= id is "copy" or "path" or "folder-path" or "other-copy" or "paste" or "rename" or "delete" or "properties" || text is "開く (Enter)" or "新しいタブで開く" or "ファイル名のコピー";
                if (id is "copy" or "other-copy") enabled &= CanCopySelection;
                if (id is "rename" or "delete") enabled &= SelectedEntries().All(item => PortableLocation.CanModify(item.FullPath));
                if (id == "rename") enabled &= count == 1;
            }
            var command = new MenuFlyoutItem { Text = text, Icon = StandardMenuIcon(text), IsEnabled = enabled && (!_copyInProgress || text == "開く (Enter)") };
            command.Click += async (_, _) => await action();
            actions.Add(command, action);
            menu.Items.Add(command);
        }
        if (count > 0) Add("開く (Enter)", CaptureOperation("Open"), count > 0);
        if (CanOpenWith(shellSelection)) Add(ContextMenuLayout.OpenWithLabel, () => OpenWithAsync(shellSelection), true);
        if (count == 1) Add("プレビュー", ShowQuickLookAsync, true);
        if (SelectedEntries() is { Length: 1 } selected && selected[0].IsDirectory)
        {
            string tabPath = selected[0].FullPath;
            Add("新しいタブで開く", () => OpenLocationTabAsync(tabPath), true);
            if (FavoriteRequested is not null) Add(UiText.Get("AddSelectedFavorite"), () => { FavoriteRequested?.Invoke(this, tabPath); return Task.CompletedTask; }, true);
        }
        Add("プロパティ (Alt+Enter)", CaptureOperation("Properties"), count > 0 || !string.IsNullOrEmpty(_currentPath));
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("コピー (Ctrl+C)", CaptureOperation("Copy"), count > 0);
        Add("切り取り (Ctrl+X)", CaptureOperation("Cut"), count > 0);
        Add("この場所に貼り付け (Ctrl+V)", CaptureOperation("Paste"),
            FileClipboard.CanPaste(_currentPath, _copyInProgress, FileClipboard.HasFiles()));
        if (count == 0) AddHistoryCommands(menu, !_copyInProgress && OtherPane?.IsOperationBusy != true,
            redo => UndoCopyAsync(redo));
        Add("名前の変更 (F2)", CaptureOperation("Rename"), count > 0);
        var sizeTargets = SelectedEntries().Where(item => item.IsDirectory).ToArray();
        if (sizeTargets.Length > 0) Add("フォルダー容量を取得", () => CalculateFolderSizesAsync(sizeTargets), true);
        Add("削除 (Delete)", CaptureOperation("Delete"), count > 0);
        if (count > 0) Add("パスのコピー (Ctrl+Shift+C)", CaptureOperation("CopyPath"), count > 0);
        if (count > 0) Add("ファイル名のコピー", CaptureOperation("CopyNames"), count > 0);
        if (count > 0 && OtherPane is { } other)
        {
            var selection = SelectedEntries();
            string destination = other.CurrentPath;
            bool targetAvailable = destination.Length > 0 && !other.IsRecycleBinOpen && !other.IsOperationBusy;
            Add("反対のペインへコピー", () => TransferToOtherPaneAsync(selection, other, destination, false), count > 0 && targetAvailable && (!other.IsPortableLocation || !IsPortableLocation && PortableLocation.CanWriteTo(destination)));
            Add("反対のペインへ移動", () => TransferToOtherPaneAsync(selection, other, destination, true), count > 0 && targetAvailable && !other.IsPortableLocation);
        }
        if (count == 0) Add("現在の場所をツリーに表示", () => { RevealInTreeRequested?.Invoke(this, EventArgs.Empty); return Task.CompletedTask; }, !string.IsNullOrEmpty(_currentPath));
        Add("現在のフォルダーのパスをコピー", CaptureOperation("FolderPath"), !string.IsNullOrEmpty(_currentPath));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(NewItemMenu(menu));
        bool closed = false;
        menu.Closed += (_, _) => closed = true;
        bool IsCurrent() => !closed && request == _contextMenuRequest && IsLoaded && location == _currentPath &&
            shellSelection.Select(item => item.FullPath).SequenceEqual(SelectedEntries().Select(item => item.FullPath));
        if (!IsPortableLocation && ShowModernShellMenu && shellSelection.Length > 0)
        {
            var sub = new MenuFlyoutSubItem { Text = UiText.Get("MenuModern") };
            var loading = new MenuFlyoutItem { Text = UiText.Get("Loading"), IsEnabled = false };
            sub.Items.Add(loading);
            menu.Items.Add(sub);
            pending.Add(() => PopulateModernMenuAsync(shellSelection, sub, loading, IsCurrent));
        }
        if (!IsPortableLocation && AddLegacyMenuItems(menu, shellSelection, IsCurrent) is { } loadPins)
            pending.Add(loadPins);
        var built = menu.Items.Where(item => item is not MenuFlyoutSeparator).ToArray();
        menu.Items.Clear();
        string Label(MenuFlyoutItemBase item) => item switch { MenuFlyoutItem command => command.Text, MenuFlyoutSubItem sub => sub.Text, _ => "" };
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled
        };
        foreach (string id in ContextMenuLayout.PrimaryCommands)
        {
            var command = built.OfType<MenuFlyoutItem>().First(item => ContextMenuLayout.IdForLabel(item.Text) == id);
            var button = new Button
            {
                Content = StandardMenuIcon(command.Text),
                IsEnabled = command.IsEnabled,
                Width = 40,
                Height = 36,
                Padding = new Thickness(8),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0)
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, UiText.MenuLabel(command.Text));
            ToolTipService.SetToolTip(button, UiText.MenuLabel(command.Text));
            var action = actions[command];
            button.Click += async (_, _) =>
            {
                // Release menu focus before inline editing or showing an operation dialog.
                menu.Hide();
                await action();
            };
            row.Children.Add(button);
        }
        var host = new MenuFlyoutItem
        {
            Template = (ControlTemplate)Application.Current.Resources["ContextCommandRowTemplate"],
            Tag = row,
            MinWidth = ContextMenuLayout.PrimaryCommands.Length * 44 + 4
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(host,
            Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        host.GotFocus += (_, args) =>
        {
            if (ReferenceEquals(args.OriginalSource, host))
                row.Children.OfType<Button>().FirstOrDefault(button => button.IsEnabled)
                    ?.Focus(host.FocusState == FocusState.Keyboard ? FocusState.Keyboard : FocusState.Programmatic);
        };
        menu.Items.Add(host);
        var remaining = ContextMenuLayout.Parse(ContextMenuCommands).Where(id => !ContextMenuLayout.IsPrimary(id))
            .SelectMany(id => built.Where(item => ContextMenuLayout.IdForLabel(Label(item)) == id)).ToArray();
        if (remaining.Length > 0) menu.Items.Add(new MenuFlyoutSeparator());
        foreach (var item in remaining) menu.Items.Add(item);
        var shellItems = built.Where(item => ContextMenuLayout.IdForLabel(Label(item)) is null).ToArray();
        if (menu.Items.Count > 0 && shellItems.Length > 0) menu.Items.Add(new MenuFlyoutSeparator());
        foreach (var item in shellItems) menu.Items.Add(item);
        if (menu.Items.Count == 0) menu.Items.Add(new MenuFlyoutItem { Text = UiText.Get("ChooseMenuItems"), IsEnabled = false });
        // Ordering and enablement use stable labels above; shell extensions load later.
        foreach (var item in built)
        {
            if (item is MenuFlyoutItem command) command.Text = UiText.MenuLabel(command.Text);
            else if (item is MenuFlyoutSubItem sub) sub.Text = UiText.MenuLabel(sub.Text);
        }
        AppLog.Write("context-menu", $"show request={request} elapsedMs={clock.ElapsedMilliseconds} items={menu.Items.Count} x={position.X:0} y={position.Y:0}");
        try
        {
            menu.ShowAt(FileList, position);
            // Schedule after ShowAt so even synchronously available metadata cannot delay the parent menu.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
            {
                if (!IsCurrent()) return;
                try { await Task.WhenAll(pending.Select(load => load())); }
                catch (Exception ex) { AppLog.Write("context-menu", "submenu load failed", ex); }
                AppLog.Write("context-menu", $"submenus request={request} elapsedMs={clock.ElapsedMilliseconds} current={IsCurrent()}");
            });
        }
        catch (Exception ex) { AppLog.Write("context-menu", "show failed", ex); }
    }
}
