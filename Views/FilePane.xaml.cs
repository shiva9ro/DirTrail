using System;
using System.IO;
using Windows.ApplicationModel.DataTransfer;
using System.Linq;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Data;
using DirTrail.Models;
using DirTrail.Services;
using Windows.Storage;
using System.Threading;
using System.Threading.Tasks;

namespace DirTrail.Views;

public sealed partial class FilePane : UserControl
{
    private readonly FileSystemService _fileSystemService = new();
    private readonly BulkObservableCollection<FileItem> _items = new();
    private NavigationHistory _history = new();
    private bool _operationBusy;
    private bool _copyInProgress
    {
        get => _operationBusy;
        set { _operationBusy = value; if (!value) ReleaseBackgroundItems(); CommandStateChanged?.Invoke(this, EventArgs.Empty); }
    }
    public event EventHandler? CommandStateChanged;
    internal event EventHandler? RevealInTreeRequested;
    internal bool IsOperationBusy => _copyInProgress || _inlineEditor is not null;
    internal bool CanAcceptExternalOpen => _inlineEditor is null && !_copyInProgress && !_switchingTabs && _navigationCancellation is null && SessionPath.Length > 0;
    internal FilePane? OtherPane { get; set; }
    internal bool FilesOnly { get; private set; }
    internal bool ShowHidden { get; private set; }
    internal bool ShowSystem { get; private set; }
    internal void SetHiddenVisibility(bool hidden, bool system)
    { ShowHidden = hidden; ShowSystem = system; ApplySort(); SaveFolderViewSettings(); }
    internal void RefreshFileNames() { foreach (var item in _directoryItems) item.RefreshDisplayName(); }
    internal void SetFilesOnly(bool value) { FilesOnly = value; ApplySort(); }
    internal bool IsPortableLocation => PortableLocation.IsPortable(_currentPath);
    internal bool CanModifyPortableSelection => SelectedEntries() is { Length: > 0 } entries && entries.All(item => PortableLocation.CanModify(item.FullPath));
    internal bool CanCopySelection => SelectedEntries() is { Length: > 0 } selection && selection.All(item => !item.IsPortable || PortableLocation.Parts(item.FullPath).Length > 1);
    internal int SelectionCount => SelectedEntries().Length;
    internal int ViewMode => _viewMode;
    internal string SortColumn => _sortColumn;
    internal bool SortDescending => _sortDescending;
    private CancellationTokenSource? _navigationCancellation;
    private int _navigationVersion;
    private string[]? _selectionAfterRefresh;
    private string? _pendingRefresh;
    private enum NavigationKind { Navigate, Refresh, Back, Forward }
    public IntPtr OwnerWindowHandle { get; set; }
    public event EventHandler<string>? FilesCopied;

    public event EventHandler? Activated;
    internal event EventHandler? ClosePaneRequested;

    internal void SetClosePaneButton(bool visible, string label)
    {
        ClosePaneButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(ClosePaneButton, label);
        AutomationProperties.SetName(ClosePaneButton, label);
    }

    private void ClosePane_Click(object sender, RoutedEventArgs e) => ClosePaneRequested?.Invoke(this, EventArgs.Empty);
    public event EventHandler<string>? CurrentPathChanged;
    public event EventHandler<string>? LocationVisited;

    public string CurrentPath => IsRecycleBinOpen ? "" : _currentPath;
    private string? _pendingStartupPath;
    internal string SessionPath => _pendingStartupPath ?? _currentPath;

    public void NavigateTo(string path) => LoadDirectory(path);
    internal Func<string, Task<bool>>? AddressCommandHandler { get; set; }
    internal int NavigationVersion => _navigationVersion;
    internal int AddressInputVersion { get; private set; }

    internal async Task OpenSearchResultAsync(string path, bool directory)
    {
        string target = directory ? path : Path.GetDirectoryName(path)!;
        await LoadDirectoryAsync(target, NavigationKind.Navigate);
        if (!directory && string.Equals(_currentPath, target, StringComparison.OrdinalIgnoreCase))
        {
            CancelPendingScrollRestore();
            FilterBox.Text = "";
            var item = _items.FirstOrDefault(entry => string.Equals(entry.FullPath, path, StringComparison.OrdinalIgnoreCase));
            if (item is not null) { FileList.SelectedItem = item; FileList.ScrollIntoView(item); }
        }
    }

    internal bool TryApplyExternalSelection(ExternalOpenRequest request)
    {
        if (request.Id is null) return false;
        var owner = PaneTabs.TabItems.OfType<TabViewItem>().Select(tab => tab.Tag)
            .OfType<PaneTabState>().FirstOrDefault(state => state.ExternalRequestId == request.Id);
        if (owner is null) return false;
        if (!request.SelectionUpdate) return true; // Duplicate delivery, not another tab.
        if (!SameTabLocation(owner.Path, request.Path)) return true;
        owner.PendingExternalSelection = request.Selection;
        if (ReferenceEquals(_activeTab?.Tag, owner) && !IsRecycleBinOpen)
            ApplyOrReloadExternalSelection(owner);
        return true;
    }

    internal bool HasExternalOpenTab(ExternalOpenRequest request) =>
        request.Id is not null && PaneTabs.TabItems.OfType<TabViewItem>().Any(tab =>
            tab.Tag is PaneTabState owner && owner.ExternalRequestId == request.Id && !owner.Closed);

    internal bool HasCommittedExternalOpen(ExternalOpenRequest request)
    {
        if (request.Path == RecyclePath) return request.Id is not null && IsRecycleBinOpen &&
            _activeTab?.Tag is PaneTabState recycle && recycle.ExternalRequestId == request.Id && !recycle.Closed &&
            recycle.Error is null && recycle.RecycleTask is { IsCompletedSuccessfully: true } task && task.Result &&
            recycle.Items is not null && _scrollContentReady && FileList.SelectedItems.Count == 0;
        if (request.Id is null || _activeTab?.Tag is not PaneTabState owner ||
            owner.ExternalRequestId != request.Id || owner.Closed || owner.Error is not null ||
            owner.Read.Current is not { } read || !read.Completion.IsCompletedSuccessfully ||
            owner.HistoryApplied != read || owner.Items is null || !_scrollContentReady ||
            _navigationCancellation is not null || owner.PendingExternalSelection is not null || IsRecycleBinOpen ||
            !SameTabLocation(owner.CommittedPath, request.Path) || !SameTabLocation(_currentPath, request.Path))
            return false;
        return new HashSet<string>(SelectedEntries().Select(item => item.FullPath), StringComparer.OrdinalIgnoreCase)
            .SetEquals(request.Selection);
    }

    private void ApplyOrReloadExternalSelection(PaneTabState owner, bool verifyNetwork = false)
    {
        if (_navigationCancellation is not null || owner.PendingExternalSelection is not { } paths) return;
        // A transferred/restored tab may only have cached rows, or the directory may
        // have changed while hidden. Never confirm a network takeover from cache alone.
        if (!_scrollContentReady || owner.Error is not null || owner.Read.Current is not { } read ||
            !read.Completion.IsCompletedSuccessfully || owner.HistoryApplied != read ||
            !SameTabLocation(owner.CommittedPath, owner.Path) ||
            (verifyNetwork && NetworkLocation.IsNetwork(owner.Path)) ||
            (paths.Length > 0 && !_directoryItems.Select(item => item.FullPath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase).IsSupersetOf(paths)))
            _ = LoadDirectoryAsync(owner.Path, NavigationKind.Refresh);
        else ApplyExternalSelection(owner);
    }

    private void ApplyExternalSelection(PaneTabState owner)
    {
        if (owner.PendingExternalSelection is not { } paths || _activeTab?.Tag != owner ||
            !string.Equals(owner.CommittedPath, _currentPath, StringComparison.OrdinalIgnoreCase) || IsRecycleBinOpen) return;
        owner.PendingExternalSelection = null;
        var targets = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        if (paths.Length > 0)
        {
            CancelPendingScrollRestore();
            // Reveal the explicitly requested files if the saved text filter hides them.
            if (FilterBox.Text.Length > 0 && _directoryItems.Any(item => targets.Contains(item.FullPath) &&
                !item.Name.Contains(FilterBox.Text.Trim(), StringComparison.OrdinalIgnoreCase))) FilterBox.Text = "";
        }
        FileList.SelectedItems.Clear();
        FileItem? first = null;
        foreach (var entry in _items.Where(item => targets.Contains(item.FullPath)))
        {
            FileList.SelectedItems.Add(entry);
            first ??= entry;
        }
        owner.Selection = FileList.SelectedItems.OfType<FileItem>().Select(item => item.FullPath).ToArray();
        if (first is not null) FileList.ScrollIntoView(first);
        AppLog.Write("activation", $"selection id={owner.ExternalRequestId} requested={paths.Length} actual={owner.Selection.Length}");
    }

    private bool _paneActive;

    public void SetActive(bool active)
    {
        _paneActive = active;
        if (Resources.ThemeDictionaries.TryGetValue("Dark", out var darkResources) &&
            darkResources is ResourceDictionary selectionResources)
        {
            ((SolidColorBrush)selectionResources["ListViewItemBackgroundSelected"]).Color = active
                ? Windows.UI.Color.FromArgb(255, 22, 61, 96) : Windows.UI.Color.FromArgb(255, 51, 51, 51);
            ((SolidColorBrush)selectionResources["ListViewItemBackgroundSelectedPointerOver"]).Color = active
                ? Windows.UI.Color.FromArgb(255, 32, 79, 120) : Windows.UI.Color.FromArgb(255, 64, 64, 64);
            ((SolidColorBrush)selectionResources["ListViewItemBackgroundSelectedPressed"]).Color = active
                ? Windows.UI.Color.FromArgb(255, 18, 51, 79) : Windows.UI.Color.FromArgb(255, 45, 45, 45);
        }
        PathBox.BorderBrush = active
            ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 55, 145, 225))
            : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 100, 100, 100));
        PathBox.BorderThickness = new Thickness(1);
    }

    private string _currentPath = string.Empty;
    private string _sortColumn = "Name";
    private bool _sortDescending;
    private readonly List<FileItem> _directoryItems = new();
    private readonly Dictionary<FilePreview, FileItem> _previews = new();
    private int _viewMode;
    private double PreviewSize => _viewMode switch { 2 => 48, 3 => 96, 4 => 160, _ => 24 };

    private ItemAutomationIdConverter? _fileAutomationIds;

    internal void InitializeAutomation()
    {
        string paneId = AutomationProperties.GetAutomationId(this);
        AutomationProperties.SetAutomationId(FileList, $"{paneId}.FileList");
        AutomationProperties.SetAutomationId(AddressCrumbs, $"{paneId}.AddressCrumbs");
        AutomationProperties.SetAutomationId(EditAddressButton, $"{paneId}.EditAddress");
        AutomationProperties.SetAutomationId(PathBox, $"{paneId}.AddressEditor");
        AutomationProperties.SetAutomationId(PaneTabs, $"{paneId}.PaneTabs");
        AutomationProperties.SetAutomationId(BackButton, $"{paneId}.BackButton");
        AutomationProperties.SetAutomationId(ForwardButton, $"{paneId}.ForwardButton");
        AutomationProperties.SetAutomationId(ParentButton, $"{paneId}.ParentButton");
        AutomationProperties.SetAutomationId(RefreshButton, $"{paneId}.RefreshButton");
        AutomationProperties.SetAutomationId(ToggleFilterButton, $"{paneId}.ToggleFilterButton");
        AutomationProperties.SetAutomationId(FilterBox, $"{paneId}.FilterBox");
        AutomationProperties.SetAutomationId(PaneStatus, $"{paneId}.PaneStatus");
        AutomationProperties.SetAutomationId(SelectionStatus, $"{paneId}.SelectionStatus");
        AutomationProperties.SetAutomationId(LoadingIndicator, $"{paneId}.LoadingIndicator");
        AutomationProperties.SetAutomationId(ClosePaneButton, $"{paneId}.ClosePaneButton");
        _fileAutomationIds = new ItemAutomationIdConverter(path => ItemAutomationIdConverter.ForPath($"{paneId}.FileItem", path as string));
    }

    private void FileList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            args.ItemContainer.ClearValue(AutomationProperties.AutomationIdProperty);
            args.ItemContainer.ClearValue(AutomationProperties.NameProperty);
        }
        else if (args.Phase == 0 && args.Item is FileItem automationItem)
        {
            args.ItemContainer.SetBinding(AutomationProperties.AutomationIdProperty,
                new Binding { Source = automationItem, Path = new PropertyPath(nameof(FileItem.FullPath)), Converter = _fileAutomationIds });
            args.ItemContainer.SetBinding(AutomationProperties.NameProperty,
                new Binding { Source = automationItem, Path = new PropertyPath(nameof(FileItem.DisplayName)) });
        }

        if (AppLog.DetailedLogging)
            AppLog.Write("preview-detail", $"container pane={Name} recycle={args.InRecycleQueue} phase={args.Phase} item={(args.Item as FileItem)?.FullPath} root={args.ItemContainer.ContentTemplateRoot?.GetType().Name}");
        if (!args.InRecycleQueue && args.ItemContainer.ContentTemplateRoot is Grid { Name: "DetailsRow" } row)
        {
            ApplyColumnWidths(row);
            if (row.FindName("FolderSizeButton") is Button size && args.Item is FileItem rowItem)
            {
                size.IsHitTestVisible = size.IsTabStop = rowItem.RecycleEntry is null && rowItem.IsDirectory;
            }
        }
        if (args.ItemContainer.ContentTemplateRoot is FrameworkElement root && root.FindName("Preview") is FilePreview preview)
        {
            preview.Loaded -= Preview_Loaded;
            preview.Loaded += Preview_Loaded;
            preview.Unloaded -= Preview_Unloaded;
            preview.Unloaded += Preview_Unloaded;
            if (args.InRecycleQueue)
            {
                _previews.Remove(preview);
                preview.SetItem(null, false);
            }
            else if (args.Item is FileItem item)
            {
                _previews[preview] = item;
                preview.SetItem(item, item.RecycleEntry is null && _viewMode >= 2, PreviewSize, allowNetworkThumbnails: _viewMode >= 3);
            }
        }
    }

    private void Preview_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is FilePreview { Item: { } item } preview)
        {
            _previews[preview] = item;
            preview.SetItem(item, item.RecycleEntry is null && _viewMode >= 2, PreviewSize, allowNetworkThumbnails: _viewMode >= 3);
        }
    }

    private void Preview_Unloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FilePreview preview)
            DispatcherQueue.TryEnqueue(() => { if (!preview.IsLoaded) _previews.Remove(preview); });
    }

    internal void SetViewMode(int mode, bool persist = true)
    {
        if (mode < 0 || mode > 4 || mode == _viewMode) return;
        CancelInlineEdit();
        var selected = FileList.SelectedItems.OfType<FileItem>().ToArray();
        string? preferredPath = FileList.SelectedItem is FileItem focusedItem ? focusedItem.FullPath : null;
        // Changing the item template/panel can destroy the focused row. Keep
        // automatic tab/navigation view restoration on its existing focus path.
        var parkedTab = persist ? ParkListFocus(FileList) : null;
        try
        {
            _viewMode = mode;
            FileList.ItemTemplate = (DataTemplate)Resources[_viewMode == 0 ? "DetailsTemplate" : _viewMode == 1 ? "ListTemplate" : "TilesTemplate"];
            FileList.ItemsPanel = (ItemsPanelTemplate)Resources[_viewMode switch { 2 => "MediumTilesPanel", 3 => "LargeTilesPanel", 4 => "ExtraLargeTilesPanel", _ => "RowsPanel" }];
            ColumnHeaders.Visibility = _viewMode == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateColumnGutter();
            foreach (var pair in _previews.ToArray()) pair.Key.SetItem(pair.Value, pair.Value.RecycleEntry is null && _viewMode >= 2, PreviewSize, allowNetworkThumbnails: _viewMode >= 3);
            foreach (var item in selected) if (!FileList.SelectedItems.Contains(item)) FileList.SelectedItems.Add(item);
        }
        finally { RestoreListFocusAfterLayout(parkedTab, preferredPath); }
        if (persist) SaveFolderViewSettings();
        CommandStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private static int _startupPaneSequence;

    public FilePane()
    {
        // XAML assigns the pane's Name after construction; use creation order.
        string startupPhase = $"window.filepane.{++_startupPaneSequence}";
        StartupTiming.Mark(startupPhase + ".begin");
        InitializeComponent();
        StartupTiming.Mark(startupPhase + ".xaml.end");
        InitializeMouseSelection();
        InitializeDirectoryWatching();
        InitializeTabs();
        InitializeScrollPreservation();
        StartupTiming.Mark(startupPhase + ".services.end");

        FileList.ItemsSource = _items;
        FileList.SizeChanged += (_, _) => UpdateColumnGutter();
        FileList.SelectionChanged += (_, _) => { QueueSelectionStatus(); CommandStateChanged?.Invoke(this, EventArgs.Empty); };
        FileList.GotFocus += (_, _) => CommandStateChanged?.Invoke(this, EventArgs.Empty);
        FileList.LostFocus += (_, _) => CommandStateChanged?.Invoke(this, EventArgs.Empty);
        Unloaded += (_, _) => { CancelTabReads(); CancelFolderSizes(); CancelInlineEdit(); };
        // Include pointer events already handled by child controls such as ListView and TextBox.
        AddHandler(UIElement.PointerPressedEvent,
            new PointerEventHandler(Pane_PointerPressed), true);
        GotFocus += (sender, args) =>
        {
            if (AppLog.DetailedLogging)
            {
                var focus = XamlRoot is null ? null : FocusManager.GetFocusedElement(XamlRoot);
                AppLog.Write("focus-detail", $"pane-got-focus pane={Name} path={_currentPath} source={args.OriginalSource?.GetType().Name} focus={focus?.GetType().Name}:{(focus as FrameworkElement)?.Name} inline={_inlineEditor is not null}");
                LogGroupFocus("pane-got-focus", _groupFocusProbeId,
                    $"source={args.OriginalSource?.GetType().Name}");
            }
            Activated?.Invoke(this, EventArgs.Empty);
        };
        StartupTiming.Mark(startupPhase + ".end");
    }


    // Keep transfer diagnostics available for physical Explorer interoperability checks.
    internal event EventHandler<string>? FavoriteRequested;
    private static void LogDragDrop(string message)
    {
        if (AppLog.DetailedLogging) AppLog.Write("dragdrop", message);
    }

    private IReadOnlyList<string> _dragPaths = Array.Empty<string>();
    private Task<IReadOnlyList<string>>? _dragRead;
    private int _dragVersion;
    private DataPackageOperation DropEffect(DragEventArgs e, IReadOnlyList<string> paths, string destination) =>
        NetworkShares.IsServer(destination) ? DataPackageOperation.None : (DataPackageOperation)DropOperationPolicy.Choose(paths, destination, (uint)e.AllowedOperations,
            e.Modifiers.HasFlag(Windows.ApplicationModel.DataTransfer.DragDrop.DragDropModifiers.Control),
            e.Modifiers.HasFlag(Windows.ApplicationModel.DataTransfer.DragDrop.DragDropModifiers.Shift),
            e.Modifiers.HasFlag(Windows.ApplicationModel.DataTransfer.DragDrop.DragDropModifiers.Alt));

    private async void FileList_DragEnter(object sender, DragEventArgs e)
    {
        LogDragDrop($"DragEnter entry pane={Name} target={_currentPath}");
        var storageItems = e.DataView.Contains(StandardDataFormats.StorageItems);
        LogDragDrop($"Formats={string.Join(",", e.DataView.AvailableFormats)} storageItems={storageItems}");
        e.AcceptedOperation = DataPackageOperation.None;
        if (!CanReceiveCopy(e)) return;
        int version = ++_dragVersion;
        _dragPaths = Array.Empty<string>();
        var deferral = e.GetDeferral();
        try
        {
            _dragRead = FileDropData.ReadAsync(e.DataView);
            var paths = await _dragRead;
            if (version != _dragVersion) return;
            _dragPaths = paths;
            e.AcceptedOperation = DropEffect(e, paths, GetDropDestination(e));
        }
        catch (Exception ex) { AppLog.Write("dragdrop", "DragEnter read failed", ex); }
        finally { deferral.Complete(); }
    }

    private void FileList_DragOver(object sender, DragEventArgs e)
    {
        // DragOver fires repeatedly; log only DragEnter / Drop / DragLeave.
        e.AcceptedOperation = CanReceiveCopy(e) ? DropEffect(e, _dragPaths, GetDropDestination(e)) : DataPackageOperation.None;
        if (e.AcceptedOperation != DataPackageOperation.None)
            e.DragUIOverride.Caption = (e.AcceptedOperation == DataPackageOperation.Move ? UiText.Get("MoveDestinationPrefix") : UiText.Get("CopyDestinationPrefix")) + GetDropDestination(e);
    }

    private void FileList_DragLeave(object sender, DragEventArgs e)
    {
        LogDragDrop($"DragLeave target={_currentPath}");
        _dragVersion++;
        _dragPaths = Array.Empty<string>();
        _dragRead = null;
    }

    private async void FileList_Drop(object sender, DragEventArgs e)
    {
        LogDragDrop($"Drop entry pane={Name} target={GetDropDestination(e)}");
        e.Handled = true;
        var deferral = e.GetDeferral();
        e.AcceptedOperation = DataPackageOperation.None;
        if (!CanReceiveCopy(e)) { deferral.Complete(); return; }
        string destination = GetDropDestination(e); // Capture before any asynchronous work.
        var read = _dragRead;
        _dragVersion++; _dragPaths = Array.Empty<string>(); _dragRead = null;
        bool attempted = false;
        string[] movedParents = Array.Empty<string>();
        try
        {
            // Prefer the complete Shell path list; never concatenate duplicate formats.
            var paths = await (read ?? FileDropData.ReadAsync(e.DataView));
            LogDragDrop($"Received count={paths.Count}");
            if (AppLog.DetailedLogging)
                foreach (var path in paths)
                    LogDragDrop($"Received {path}");
            if (paths.Count == 0) return;
            var effect = DropEffect(e, paths, destination);
            if (effect == DataPackageOperation.None) return;
            bool move = effect == DataPackageOperation.Move;
            if (move) movedParents = paths.Select(Path.GetDirectoryName).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            attempted = true;
            LogDragDrop($"CopyStart count={paths.Count} destination={destination}");
            bool completed = move ? await ShellCopyService.MoveAsync(paths, destination, OwnerWindowHandle)
                : await ShellCopyService.CopyAsync(paths, destination, OwnerWindowHandle);
            e.AcceptedOperation = completed ? effect : DataPackageOperation.None;
            AppLog.Write("dragdrop", $"operation={effect} completed={completed} count={paths.Count}");
        }
        catch (Exception ex)
        {
            AppLog.Write("dragdrop", "Receive failed", ex);
            OperationCenter.ReportFailure(UiText.Get("OperationFailed"), UiText.ErrorMessage(ex.Message), ex);
        }
        finally
        {
            deferral.Complete();
            if (attempted) FilesCopied?.Invoke(this, destination);
            if (attempted)
                foreach (string parent in movedParents) FilesCopied?.Invoke(this, parent);
        }
    }

    private bool CanReceiveCopy(DragEventArgs e) =>
        FileList.AllowDrop && !IsRecycleBinOpen && !IsPortableLocation && !_copyInProgress && (e.AllowedOperations & (DataPackageOperation.Copy | DataPackageOperation.Move)) != 0 &&
        (e.DataView.Contains(StandardDataFormats.StorageItems) || e.DataView.Contains(FileDropData.Format));

    private string GetDropDestination(DragEventArgs e)
    {
        var element = e.OriginalSource as DependencyObject;
        while (element is not null && element != FileList)
        {
            if (element is ListViewItem { Content: FileItem item })
                return item.IsDirectory && item.Name != ".." ? item.FullPath : _currentPath;
            element = VisualTreeHelper.GetParent(element);
        }
        return _currentPath;
    }

    internal void ShowZoxideUnavailableNotice(string message)
        => OperationCenter.ReportFailure("zoxide", message, hasFailureHeadline: false);

    public async System.Threading.Tasks.Task RefreshAfterCopyAsync(string destination)
    {
        if (IsRecycleBinOpen) return;
        if (!string.Equals(Path.TrimEndingDirectorySeparator(_currentPath), Path.TrimEndingDirectorySeparator(destination), StringComparison.OrdinalIgnoreCase)) return;
        bool trace = AppLog.DetailedLogging && !PortableLocation.IsPortable(destination);
        if (_inlineEditor is not null)
        {
            if (trace) AppLog.Write("file-operation-refresh", $"pane={Name} phase=deferred reason=inline-edit path={destination}");
            _watchDirty = true; _watchTimer.Start(); return;
        }
        if (_navigationCancellation is not null)
        {
            if (trace) AppLog.Write("file-operation-refresh", $"pane={Name} phase=deferred reason=navigation path={destination}");
            _pendingRefresh = destination; return;
        }
        if (trace) AppLog.Write("file-operation-refresh", $"pane={Name} phase=begin path={destination}");
        await LoadDirectoryAsync(destination, NavigationKind.Refresh, background: true);
        if (trace && string.Equals(Path.TrimEndingDirectorySeparator(_currentPath),
            Path.TrimEndingDirectorySeparator(destination), StringComparison.OrdinalIgnoreCase))
        {
            var displayed = _items.Take(64).Select(item => new { item.Name, item.Size, item.Modified });
            AppLog.Write("file-operation-refresh", $"pane={Name} phase=returned path={destination} listed={_directoryItems.Count} displayed={_items.Count} sample={System.Text.Json.JsonSerializer.Serialize(displayed)}");
        }
    }

    private bool _nativeSourceRunning;
    private Windows.Foundation.Point? _nativeDragOrigin;
    private ListViewItem? _nativeDragItem;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
    private static bool IsNativeLeftButtonDown => (GetAsyncKeyState(1) & 0x8000) != 0;

    private void TryStartNativeDrag(PointerRoutedEventArgs e)
    {
        if (IsRecycleBinOpen) return;
        if (_nativeDragOrigin is not { } origin || _nativeDragItem is not { } container || _nativeSourceRunning) return;
        if (!IsNativeLeftButtonDown) { _nativeDragOrigin = null; _nativeDragItem = null; return; }
        var point = e.GetCurrentPoint(FileList).Position;
        if (Math.Abs(point.X - origin.X) < 5 && Math.Abs(point.Y - origin.Y) < 5) return;
        _nativeDragOrigin = null; _nativeDragItem = null;
        if (_copyInProgress || NetworkShares.IsServer(_currentPath)) return;
        if (FileList.ItemFromContainer(container) is not FileItem item || item.Name == "..") return;
        var paths = (FileList.SelectedItems.Contains(item) ? FileList.SelectedItems.OfType<FileItem>() : new[] { item })
            .Where(entry => entry.Name != "..").Select(entry => entry.FullPath).ToArray();
        if (IsPortableLocation && !paths.All(PortableLocation.CanModify)) return;
        container.ReleasePointerCaptures();
        EndMouseSelection();
        e.Handled = true;
        StartNativeDrag(paths);
    }

    private void FileList_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        e.Cancel = true; // All sources and targets use OLE, including same-window drags.
    }

    internal event Action<FilePane, string[]>? LocalDragRequested;
    internal void EndLocalDrag()
    {
        _nativeSourceRunning = false;
        ClearNativeDropFeedback();
        EndMouseSelection();
    }
    private void StartNativeDrag(string[] paths)
    {
        if (_nativeSourceRunning || OleFileSender.IsRunning || _copyInProgress || paths.Length == 0) return;
        _nativeSourceRunning = true;
        try
        {
            if (LocalDragRequested is null) EndLocalDrag();
            else LocalDragRequested(this, paths);
        }
        catch { EndLocalDrag(); throw; }
    }
    private void FileList_DragStarting(UIElement sender, DragStartingEventArgs e)
    {
        e.AllowedOperations = DataPackageOperation.Copy | DataPackageOperation.Move;
    }

    private void FileList_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs e)
    {
        LogDragDrop($"DragItemsCompleted result={e.DropResult}");
        if (e.DropResult == DataPackageOperation.Move) RefreshLocation();
    }

    internal async Task InitializeLocationAsync(string path, StartupDirectoryRead? startupRead = null)
    {
        _pendingStartupPath = path;
        if (_activeTab?.Tag is PaneTabState owner) owner.RestorePending = true;
        if (NetworkLocation.IsNetwork(path))
        {
            // Restore the location immediately, but start network I/O only after startup unlocks the UI.
            UpdateTabLocation(path);
            UpdateAddressCrumbs();
            PaneTitle.Text = TabLocationTitle(path);
            PaneStatus.Text = UiText.Get("ConnectionWaiting");
            CloseLocationWarning();
            return;
        }
        await LoadDirectoryAsync(path, NavigationKind.Navigate, restoreLocation: true, startupRead: startupRead);
        // Keep expected unavailable locations. Other startup failures retain the
        // existing home fallback and have already been reported as errors.
        if (_currentPath.Length == 0 && !IsLocationWarningOpen)
        {
            _pendingStartupPath = null;
            if (_activeTab?.Tag is PaneTabState failed) failed.RestorePending = false;
            await LoadDirectoryAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), NavigationKind.Navigate);
        }
    }

    internal void StartPendingNetworkRestore()
    {
        if (_pendingStartupPath is { } path && !IsLocationWarningOpen)
        {
            AppLog.Write("startup-network", AppLog.DetailedLogging ? $"connect path={path}" : "connect");
            _ = LoadDirectoryAsync(path, NavigationKind.Navigate, restoreLocation: true);
        }
    }

    // Only the display paths call FindName, which realizes the x:Load elements.
    // Closing, polling and ordinary navigation must not instantiate either banner.
    private InfoBar? _locationWarning;
    private Button? _locationRetry;
    private bool _locationRetryEnabled = true;
    private bool IsLocationWarningOpen => _locationWarning?.IsOpen == true;
    internal InfoBar? ExistingOperationFailureBanner { get; private set; }
    internal event EventHandler? OperationFailureDetailsRequested;

    internal InfoBar EnsureOperationFailureBanner()
    {
        return ExistingOperationFailureBanner ??= (InfoBar)FindName("OperationFailureBanner");
    }

    private void OperationFailureDetails_Click(object sender, RoutedEventArgs e)
        => OperationFailureDetailsRequested?.Invoke(this, EventArgs.Empty);

    private void CloseLocationWarning()
    {
        if (_locationWarning is not null) _locationWarning.IsOpen = false;
    }

    private void SetLocationRetryEnabled(bool enabled)
    {
        _locationRetryEnabled = enabled;
        if (_locationRetry is not null) _locationRetry.IsEnabled = enabled;
    }

    private void LocationRetry_Click(object sender, RoutedEventArgs e) => RefreshLocation();

    private void ShowLocationWarning(string title, string message)
    {
        if (_locationWarning is null)
        {
            _locationWarning = (InfoBar)FindName("LocationWarningBanner");
            _locationRetry = (Button)_locationWarning.ActionButton;
            string paneId = AutomationProperties.GetAutomationId(this);
            AutomationProperties.SetAutomationId(_locationWarning, $"{paneId}.LocationWarning");
            AutomationProperties.SetAutomationId(_locationRetry, $"{paneId}.LocationRetry");
            _locationRetry.IsEnabled = _locationRetryEnabled;
        }
        _locationWarning.Title = title;
        _locationWarning.Message = message;
        _locationWarning.IsOpen = true;
    }

    private Task<bool> LoadDirectory(string path, bool addHistory = true)
    {
        if (_switchingTabs) return Task.FromResult(false);
        if (addHistory) CloseRecycleBin();
        return LoadDirectoryAsync(path, addHistory ? NavigationKind.Navigate : NavigationKind.Refresh);
    }

    private async Task<bool> LoadDirectoryAsync(string path, NavigationKind kind, bool background = false, bool resumeTab = false, bool restoreLocation = false,
        [System.Runtime.CompilerServices.CallerMemberName] string caller = "", StartupDirectoryRead? startupRead = null)
    {
        TraceTab("read-request", detail: $"caller={caller} kind={kind} background={background} requested={path}");
        if (IsRecycleBinOpen)
        {
            if (background) return false;
            CloseRecycleBin();
        }
        if (_backgroundSuspended) { TraceTab("read-rejected", detail: "reason=background-suspended"); return false; }
        using var measurement = !background && kind != NavigationKind.Refresh ? DirectoryBench.NavigationMeasurement.Begin("DirTrail", path) : null;
        if (!background) CancelInlineEdit();
        if (kind != NavigationKind.Refresh || !string.Equals(path, _currentPath, StringComparison.OrdinalIgnoreCase))
            CancelFolderSizes();
        if (_activeTab?.Tag is not PaneTabState owner) return false;
        SetLocationRetryEnabled(false);
        restoreLocation |= resumeTab && owner.RestorePending && owner.ExternalRequestId is null;
        if (!resumeTab) CaptureFolderScroll(owner);
        CancellationTokenSource cancellation = null!;
        TabDirectoryRead<TabDirectoryResult>.Request? request = null;
        int version = ++_navigationVersion;
        string originPath = _currentPath;
        var readStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        string readOutcome = "superseded-or-incomplete";
        TraceTab("read-start", detail: $"request={version} caller={caller} requested={path}");
        LoadingIndicator.IsActive = !background;
        LoadingIndicator.Visibility = background ? Visibility.Collapsed : Visibility.Visible;
        if (!background) PaneStatus.Text = UiText.Get("Loading");
        bool portableCommitted = false, portableFinished = false;
        try
        {
            path = path.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException(UiText.Get("FolderPathRequired"));
            bool portable = PortableLocation.IsPortable(path);
            if (!portable) path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Environment.ExpandEnvironmentVariables(path),
                string.IsNullOrEmpty(_currentPath) || IsPortableLocation ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : _currentPath));
            async Task<TabDirectoryResult> ReadAsync()
            {
                FileItem[] entries;
                int skippedPortableItems = 0;
                if (portable)
                {
                    var readToken = cancellation.Token;
                    void Heartbeat()
                    {
                        // Timeout means no progress, not a limit on the size of a folder.
                        if (!readToken.IsCancellationRequested)
                            try { cancellation.CancelAfter(TimeSpan.FromSeconds(30)); }
                            catch (ObjectDisposedException) { } // A native call can return after navigation has ended.
                    }
                    Heartbeat();
                    var progress = new Progress<PortableReadProgress>(update =>
                    {
                        if (portableFinished || version != _navigationVersion || readToken.IsCancellationRequested || _activeTab?.Tag != owner) return;
                        bool first = !portableCommitted;
                        bool changed = first && !string.Equals(_currentPath, path, StringComparison.OrdinalIgnoreCase);
                        if (first)
                        {
                            if (changed && !background && !resumeTab && kind != NavigationKind.Refresh)
                                _ = ParkListFocus(FileList) ?? ParkListFocus(PathBox);
                            CaptureFolderScroll(owner);
                            InvalidateScrollContent();
                            _currentPath = path;
                            _pendingStartupPath = null;
                            owner.RestorePending = false;
                            WatchDirectory(path);
                            _watchRetryTimer.Stop();
                            CloseLocationWarning();
                            GroupByCreated = false;
                            if (changed) FilterBox.Text = "";
                            UpdateTabLocation(path);
                            UpdateAddressCrumbs();
                            PaneTitle.Text = PortableDeviceService.DisplayName(path);
                            portableCommitted = true;
                            if (changed) CurrentPathChanged?.Invoke(this, path);
                        }
                        _directoryItems.Clear();
                        _directoryItems.AddRange(update.Items);
                        ApplySort(incremental: !first);
                        // Partial portable results may be shorter than the saved offset.
                        // Restore the saved position only after the complete list arrives.
                        if (changed && VisualChild<ScrollViewer>(FileList) is { } partialScroll)
                            partialScroll.ChangeView(null, 0, null, true);
                        PaneStatus.Text = UiText.Format("ItemsLoaded", update.Items.Length);
                        CommandStateChanged?.Invoke(this, EventArgs.Empty);
                    });
                    (entries, skippedPortableItems) = await PortableDeviceService.RunAsync(
                        () => PortableDeviceService.ReadLocationAsync(path, readToken, progress, Heartbeat), readToken, waitForPrevious: true);
                    portableFinished = true;
                }
                else
                {
                    var prefetched = startupRead is null ? null : await startupRead.TryTakeAsync(path, cancellation.Token);
                    entries = prefetched ?? await DirectoryWork.RunAsync(() => _fileSystemService.GetEntries(path).ToArray(), cancellation.Token, network: NetworkLocation.IsNetwork(path));
                }
                FolderViewSettings? settings = null;
                if (!portable && kind != NavigationKind.Refresh && !string.Equals(owner.CommittedPath, path, StringComparison.OrdinalIgnoreCase))
                {
                    try { settings = await FolderViewSettingsStore.Shared.LoadAsync(path); }
                    catch (Exception ex)
                    {
                        AppLog.Write("directory-read", "view settings failed: " + path, ex);
                    }
                }
                return new TabDirectoryResult(entries, skippedPortableItems, settings);
            }
            if (resumeTab && owner.Read.Current is { } existing && string.Equals(existing.Path, path, StringComparison.OrdinalIgnoreCase) &&
                !(restoreLocation && (existing.Completion.IsFaulted || existing.Completion.IsCanceled)))
            {
                request = existing; cancellation = existing.Cancellation;
            }
            else
            {
                owner.CommittedPath = _currentPath;
                if (!string.Equals(Path.TrimEndingDirectorySeparator(owner.Path), Path.TrimEndingDirectorySeparator(path), StringComparison.OrdinalIgnoreCase))
                { owner.PendingExternalSelection = null; owner.ExternalRequestId = owner.ExternalCreatedRequestId = null; }
                owner.Path = path; owner.ReadKind = kind; owner.Error = null;
                request = owner.Read.Start(path, source => { cancellation = source; return ReadAsync(); });
            }
            _navigationCancellation = cancellation;
            var result = await request.Completion;
            if (owner.Closed || owner.Read.Current != request) return false;
            FileItem[] entries = result.Entries;
            int skippedPortableItems = result.Skipped;
            FolderViewSettings? settings = result.Settings;
            if (owner.HistoryApplied != request)
            {
                if (owner.ReadKind == NavigationKind.Back) owner.History.Back(owner.CommittedPath);
                else if (owner.ReadKind == NavigationKind.Forward) owner.History.Forward(owner.CommittedPath);
                else if (owner.ReadKind == NavigationKind.Navigate) owner.History.Navigate(owner.CommittedPath, path);
                if (owner.ReadKind != NavigationKind.Refresh && !string.Equals(owner.CommittedPath, path, StringComparison.OrdinalIgnoreCase))
                {
                    owner.Filter = ""; owner.Selection = Array.Empty<string>();
                }
                owner.HistoryApplied = request;
                owner.CommittedPath = path; owner.Path = path; owner.Items = entries; owner.Error = null;
                owner.RestorePending = false;
                if (settings is not null)
                {
                    owner.View = settings.ViewMode; owner.Sort = settings.SortColumn; owner.Descending = settings.SortDescending;
                    owner.Hidden = settings.ShowHidden; owner.System = settings.ShowSystem;
                    owner.VisibleColumns = settings.VisibleColumns; owner.DateGrouping = settings.GroupByCreated ?? DownloadDateGroups.IsDownloads(path);
                }
            }
            if (version != _navigationVersion || _activeTab?.Tag != owner)
            {
                foreach (var tab in PaneTabs.TabItems.OfType<TabViewItem>())
                    if (ReferenceEquals(tab.Tag, owner))
                    {
                        tab.Header = portable ? PortableDeviceService.DisplayName(path) : Path.GetFileName(path) is { Length: > 0 } tabName ? tabName : path;
                        ToolTipService.SetToolTip(tab, path);
                        break;
                    }
                readOutcome = "cached-in-hidden-tab";
                return false;
            }
            bool recovering = IsLocationWarningOpen;
            CloseLocationWarning();
            _watchRetryTimer.Stop();
            WatchDirectory(path);
            if (background && !recovering && string.Equals(_currentPath, path, StringComparison.OrdinalIgnoreCase) &&
                _directoryItems.Count == entries.Length &&
                _directoryItems.Select(ItemSnapshot).ToHashSet().SetEquals(entries.Select(ItemSnapshot)))
            { ApplyExternalSelection(owner); readOutcome = "unchanged"; return true; }
            bool pathChanged = !string.Equals(_currentPath, path, StringComparison.OrdinalIgnoreCase);
            bool navigationFocus = !background && !resumeTab && kind != NavigationKind.Refresh &&
                !string.Equals(originPath, path, StringComparison.OrdinalIgnoreCase);
            if (navigationFocus && pathChanged) _ = ParkListFocus(FileList) ?? ParkListFocus(PathBox);
            bool visited = kind != NavigationKind.Refresh && pathChanged;
            bool restoreAfterFocus = pathChanged || resumeTab || !_scrollContentReady;
            if (!portableCommitted) CaptureFolderScroll(owner);
            InvalidateScrollContent();
            if (kind != NavigationKind.Refresh || _pendingStartupPath is not null)
            {
                _pendingStartupPath = null;
            }
            if (visited) FilterBox.Text = "";
            _currentPath = path;
            UpdateTabLocation(path);
            WatchDirectory(path);
            if (!background || pathChanged)
            {
                UpdateAddressCrumbs();
            }
            PaneTitle.Text = PortableLocation.IsPortable(path) ? PortableDeviceService.DisplayName(path) : Path.GetFileName(path) is { Length: > 0 } name ? name : path;
            bool reuseRows = !pathChanged && !_switchingTabs && (background || kind == NavigationKind.Refresh);
            if (reuseRows)
            {
                var previous = _directoryItems.ToDictionary(item => item.FullPath, StringComparer.OrdinalIgnoreCase);
                var changedPreviews = new HashSet<FileItem>();
                for (int i = 0; i < entries.Length; i++)
                {
                    if (!previous.TryGetValue(entries[i].FullPath, out var old) || old.IsDirectory != entries[i].IsDirectory) continue;
                    if (old.UpdateFrom(entries[i])) changedPreviews.Add(old);
                    entries[i] = old;
                }
                foreach (var pair in _previews.ToArray())
                {
                    if (changedPreviews.Contains(pair.Value)) pair.Key.RefreshMetadata();
                    else if (!background) pair.Key.RetryMissing();
                }
            }
            if (!background) ApplyFolderSizeCache(entries);
            _directoryItems.Clear();
            _directoryItems.AddRange(entries);
            if (portable) GroupByCreated = false;
            if (settings is not null)
            {
                GroupByCreated = settings.GroupByCreated ?? DownloadDateGroups.IsDownloads(path);
                if (AppLog.DetailedLogging)
                    LogGroupFocus("folder-settings", _groupFocusProbeId,
                        $"savedGrouping={settings.GroupByCreated?.ToString() ?? "null"} defaultDownloads={DownloadDateGroups.IsDownloads(path)}");
                // Column widths are transient tab state, not folder preferences.
                RestoreVisibleColumns(settings.VisibleColumns);
                ShowHidden = settings.ShowHidden;
                ShowSystem = settings.ShowSystem;
                SetViewMode(settings.ViewMode, persist: false);
                SetSort(settings.SortColumn, settings.SortDescending, persist: false);
            }
            else ApplySort(incremental: reuseRows);
            RestoreFolderScroll(owner, afterFocus: restoreAfterFocus);
            ApplyExternalSelection(owner);
            if (navigationFocus && FileList.SelectedItems.Count == 0 && owner.PendingExternalSelection is not { Length: > 0 })
            {
                var focusTab = ParkListFocus(FileList);
                if (focusTab is not null)
                    RestoreListFocusAfterLayout(focusTab, kind == NavigationKind.Back ? originPath : null, navigationFocus: true);
            }
            // A refresh is not navigation. Notifying the tree writes its diagnostic
            // log, which otherwise triggers another refresh when Downloads is open.
            if (pathChanged) CurrentPathChanged?.Invoke(this, path);
            if (visited && !portable) LocationVisited?.Invoke(this, path);
            CommandStateChanged?.Invoke(this, EventArgs.Empty);
            if (skippedPortableItems > 0)
                OperationCenter.ReportFailure(UiText.Get("SomeItemsUnreadable"), UiText.Format("ItemsSkipped", skippedPortableItems));
            readOutcome = "success";
            measurement?.Complete(_items.Count, cancellation.IsCancellationRequested);
            return true;
        }
        catch (OperationCanceledException)
        {
            readOutcome = "cancelled";
            if (version == _navigationVersion)
                PaneStatus.Text = portableCommitted ? UiText.Format("LoadingCanceledPartial", _directoryItems.Count) : UiText.Get("LoadingCanceled");
        }
        catch (Exception ex)
        {
            readOutcome = ex.GetType().Name;
            if (!owner.Closed && request is not null && owner.Read.Current == request) owner.Error = ex.Message;
            bool unavailable = !portableCommitted && LocationReadFailure.IsUnavailable(ex, restoreLocation,
                kind == NavigationKind.Refresh && owner.PendingExternalSelection is null && SameTabLocation(originPath, path));
            AppLog.Write("directory-read", $"failed background={background} restore={restoreLocation} unavailable={unavailable} active={_activeTab?.Tag == owner} path={path}", ex);
            if (version == _navigationVersion)
            {
                if (background || (unavailable && !restoreLocation))
                {
                    PauseDirectoryWatching(ex);
                    if (!background) PaneStatus.Text = UiText.Get("LoadingFailed");
                }
                else
                {
                    PathBox.Text = PortableDeviceService.DisplayAddress(SessionPath);
                    if (_pendingStartupPath is { } pendingPath) owner.Path = pendingPath;
                    PaneStatus.Text = portableCommitted ? UiText.Format("LoadingFailedPartial", _directoryItems.Count) : UiText.Get("LoadingFailed");
                    if (unavailable && restoreLocation)
                    {
                        UpdateTabLocation(SessionPath);
                        UpdateAddressCrumbs();
                        PaneTitle.Text = TabLocationTitle(SessionPath);
                        ShowLocationWarning(UiText.Get("LocationUnavailable"), UiText.ErrorMessage(ex.Message));
                    }
                    else OperationCenter.ReportFailure(UiText.Get("FolderOpenFailed"), UiText.ErrorMessage(ex.Message), ex);
                }
            }
        }
        finally
        {
            portableFinished = true;
            TraceTab("read-end", detail: $"request={version} caller={caller} requested={path} outcome={readOutcome} elapsedMs={System.Diagnostics.Stopwatch.GetElapsedTime(readStarted).TotalMilliseconds:F0}");
            if (version == _navigationVersion)
            {
                if (portableCommitted && _activeTab?.Tag == owner) _scrollContentReady = true;
                _navigationCancellation = null;
                SetLocationRetryEnabled(true);
                LoadingIndicator.IsActive = false;
                LoadingIndicator.Visibility = Visibility.Collapsed;
                BackButton.IsEnabled = _history.BackTarget is not null;
                ForwardButton.IsEnabled = _history.ForwardTarget is not null;
                var pending = _pendingRefresh;
                _pendingRefresh = null;
                if (pending is not null) _ = RefreshAfterCopyAsync(pending);
            }
        }
        return false;
    }

    public void GoBack()
    {
        if (IsRecycleBinOpen) return;
        if (_switchingTabs) return;
        if (_history.BackTarget is { } path) _ = LoadDirectoryAsync(path, NavigationKind.Back);
    }
    public void GoForward()
    {
        if (IsRecycleBinOpen) return;
        if (_switchingTabs) return;
        if (_history.ForwardTarget is { } path) _ = LoadDirectoryAsync(path, NavigationKind.Forward);
    }
    public void GoUp()
    {
        if (IsRecycleBinOpen) return;
        if (_switchingTabs) return;
        if (IsPortableLocation) { if (PortableLocation.Parent(_currentPath) is { } parentLocation) NavigateTo(parentLocation); return; }
        if (NetworkShares.IsServer(_currentPath)) return;
        if (_currentPath.StartsWith(@"\\")) { int cut = _currentPath.TrimEnd('\\').LastIndexOf('\\'); if (cut > 1) LoadDirectory(_currentPath.Substring(0, cut)); return; }
        if (!string.IsNullOrEmpty(_currentPath) && Path.GetDirectoryName(_currentPath) is { Length: > 0 } parent)
            LoadDirectory(parent);
    }
    public void RefreshLocation() => _ = RefreshLocationAsync();

    private Task RefreshLocationAsync()
    {
        if (IsRecycleBinOpen) return RunRecycleAsync();
        if (_pendingStartupPath is { } pending) return LoadDirectoryAsync(pending, NavigationKind.Navigate, restoreLocation: true);
        if (string.IsNullOrEmpty(_currentPath)) return Task.CompletedTask;
        StopDirectoryWatching();
        return LoadDirectory(_currentPath, false);
    }
    public void FocusAddress(FocusState focusState = FocusState.Programmatic)
    {
        if (IsRecycleBinOpen) { FocusFilter(); return; }
        if (PathBox.Visibility != Visibility.Visible) PathBox.Text = PortableDeviceService.DisplayAddress(SessionPath);
        AddressCrumbs.Visibility = Visibility.Collapsed;
        PathBox.Visibility = Visibility.Visible;
        PathBox.Focus(focusState);
        PathBox.SelectAll();
    }
    // Keep focus inside this pane while the grouped ListView replaces its item containers.
    // The active tab outlives the list containers and is already selected.
    private TabViewItem? _parkedFocusTab;
    private bool _parkedTabSystemFocusVisuals;
    private int _focusRestoreVersion;

    private static bool IsWithinVisual(DependencyObject? element, DependencyObject ancestor)
    {
        for (var node = element; node is not null; node = VisualTreeHelper.GetParent(node))
            if (ReferenceEquals(node, ancestor)) return true;
        return false;
    }

    // Preserve the original internal static entry point used by other FilePane code.
    // Delegate to the owning pane so the same tab-based parking is used everywhere.
    internal static void PreserveListFocus(FrameworkElement scope)
    {
        for (DependencyObject? node = scope; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is not FilePane pane) continue;
            var parkedTab = pane.ParkListFocus(scope);
            pane.RestoreListFocusAfterLayout(parkedTab);
            return;
        }
    }

    private TabViewItem? ParkListFocus(FrameworkElement scope)
    {
        if (scope.XamlRoot is null) return null;
        var focused = FocusManager.GetFocusedElement(scope.XamlRoot) as DependencyObject;

        // A preceding ApplySort may already have parked focus while folder settings
        // cause a second rebuild. Keep that reservation instead of losing it.
        if (_parkedFocusTab is { } pending && IsWithinVisual(focused, pending))
            return pending;

        if (!IsWithinVisual(focused, scope)) return null;
        var tab = _activeTab;
        if (tab is null || !ReferenceEquals(PaneTabs.SelectedItem, tab)) return null;

        if (AppLog.DetailedLogging)
            AppLog.Write("group-focus", $"stage=park-before pane={Name} focus={DescribeGroupFocusElement(focused)} target={DescribeGroupFocusElement(tab)}");
        if (_parkedFocusTab is { } previous) ReleaseParkedTab(previous);
        _parkedFocusTab = tab;
        _parkedTabSystemFocusVisuals = tab.UseSystemFocusVisuals;
        bool parked = false;
        try
        {
            tab.UseSystemFocusVisuals = false;
            bool moved = tab.Focus(FocusState.Programmatic);
            var actual = FocusManager.GetFocusedElement(scope.XamlRoot) as DependencyObject;
            parked = moved && IsWithinVisual(actual, tab);
            if (AppLog.DetailedLogging)
                AppLog.Write("group-focus", $"stage=park-after pane={Name} intended=ActiveTab success={moved} parked={parked} actual={DescribeGroupFocusElement(actual)}");
            return parked ? tab : null;
        }
        finally { if (!parked) ReleaseParkedTab(tab); }
    }

    private void ReleaseParkedTab(TabViewItem tab)
    {
        tab.UseSystemFocusVisuals = _parkedTabSystemFocusVisuals;
        _parkedFocusTab = null;
    }

    private void RestoreListFocusAfterLayout(TabViewItem? tab, string? preferredPath = null, bool navigationFocus = false)
    {
        if (tab is null) return;
        int version = ++_focusRestoreVersion;
        int navigationVersion = _navigationVersion;
        // Queue at low priority; update layout explicitly when the callback runs.
        bool queued = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (version != _focusRestoreVersion || !ReferenceEquals(_parkedFocusTab, tab)) return;
            try
            {
                if (!ReferenceEquals(_activeTab, tab) || !ReferenceEquals(PaneTabs.SelectedItem, tab) || XamlRoot is null) return;
                var current = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
                // Do not steal focus back after a click, tab change, or keyboard action.
                if (!IsWithinVisual(current, tab))
                {
                    if (AppLog.DetailedLogging) AppLog.Write("group-focus", $"stage=restore-skipped pane={Name} reason=focus-changed actual={DescribeGroupFocusElement(current)}");
                    return;
                }
                bool restored = false;
                if (navigationFocus && navigationVersion == _navigationVersion && FileList.SelectedItems.Count == 0)
                {
                    var target = preferredPath is null ? null : _items.FirstOrDefault(item => item.IsDirectory &&
                        string.Equals(item.FullPath, preferredPath, StringComparison.OrdinalIgnoreCase));
                    // A revisited folder may have a saved scroll offset. Initialize
                    // its cursor in the restored viewport rather than scrolling it back to the top.
                    if (target is null)
                    {
                        FileList.UpdateLayout();
                        int index = VisualChild<ScrollViewer>(FileList) is { VerticalOffset: > 0 } ?
                            FileList.ItemsPanelRoot switch
                            {
                                ItemsStackPanel rows => rows.FirstVisibleIndex,
                                ItemsWrapGrid tiles => tiles.FirstVisibleIndex,
                                _ => -1
                            } : 0;
                        if (index >= 0 && index < FileList.Items.Count)
                            target = FileList.Items[index] as FileItem;
                    }
                    if (target is not null)
                    {
                        FileList.ScrollIntoView(target);
                        FileList.UpdateLayout();
                        if (FileList.ContainerFromItem(target) is ListViewItem row)
                            restored = row.Focus(FocusState.Programmatic);
                    }
                }
                else if (preferredPath is not null && navigationVersion == _navigationVersion &&
                    FileList.SelectedItem is FileItem selected &&
                    string.Equals(selected.FullPath, preferredPath, StringComparison.OrdinalIgnoreCase))
                {
                    FileList.ScrollIntoView(selected);
                    FileList.UpdateLayout();
                    if (FileList.ContainerFromItem(selected) is ListViewItem row)
                        restored = row.Focus(FocusState.Programmatic);
                }
                if (!restored)
                {
                    FileList.UpdateLayout();
                    restored = FileList.Focus(FocusState.Programmatic);
                }
                if (AppLog.DetailedLogging)
                    AppLog.Write("group-focus", $"stage=restore-after pane={Name} success={restored} actual={DescribeGroupFocusElement(FocusManager.GetFocusedElement(XamlRoot))}");
            }
            finally
            {
                if (version == _focusRestoreVersion && ReferenceEquals(_parkedFocusTab, tab))
                    ReleaseParkedTab(tab);
            }
        });
        if (!queued && ReferenceEquals(_parkedFocusTab, tab)) ReleaseParkedTab(tab);
    }

    public void FocusFileList()
    {
        FileList.Focus(FocusState.Programmatic);
    }
    internal bool IsAddressRegionFocus(DependencyObject? focus) =>
        IsWithinVisual(focus, AddressNavigation) || IsWithinVisual(focus, FilterBox);

    internal bool TryFocusAddressRegion()
    {
        if (IsRecycleBinOpen || XamlRoot is not { } root) return false;
        FocusAddress(FocusState.Keyboard);
        return IsWithinVisual(FocusManager.GetFocusedElement(root) as DependencyObject, PathBox);
    }

    internal bool TryFocusFileListRegion()
    {
        if (XamlRoot is not { } root || FileList.Visibility != Visibility.Visible) return false;
        FocusListBackground(VisualChild<ScrollViewer>(FileList), FocusState.Keyboard);
        return IsWithinVisual(FocusManager.GetFocusedElement(root) as DependencyObject, FileList);
    }
    public void FocusFilter()
    {
        FilterBox.Visibility = Visibility.Visible;
        FilterBox.Focus(FocusState.Programmatic);
    }
    private void Filter_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (FilterBox.Text.Length > 0) FilterBox.Visibility = Visibility.Visible;
        if (FileList is not null && PaneStatus is not null) ApplySort();
    }

    private void Pane_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        Activated?.Invoke(this, EventArgs.Empty);
        var kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        if (kind == Microsoft.UI.Input.PointerUpdateKind.XButton1Pressed) { GoBack(); e.Handled = true; }
        else if (kind == Microsoft.UI.Input.PointerUpdateKind.XButton2Pressed) { GoForward(); e.Handled = true; }
    }

    private static (string, bool, long, DateTime, System.IO.FileAttributes, DateTime) ItemSnapshot(FileItem item)
        => (item.FullPath, item.IsDirectory, item.Size, item.Modified, item.Attributes, item.Created);

    internal void RefreshCutAppearance()
    {
        foreach (var item in _directoryItems) item.SetCut(CutSelection.Contains(item.FullPath));
    }

    // Diagnostic only: describe visual ancestors without manipulating focus or layout.
    private static string DescribeGroupFocusElement(object? focused)
    {
        if (focused is not DependencyObject root) return focused?.GetType().Name ?? "null";
        var chain = new System.Collections.Generic.List<string>();
        int depth = 0;
        for (DependencyObject? node = root; node is not null && depth < 18; node = VisualTreeHelper.GetParent(node), depth++)
        {
            if (ReferenceEquals(node, root) || node is Button or ListViewItem or ListViewHeaderItem or ScrollViewer or ListView or TabViewItem or FilePane)
            {
                var name = (node as FrameworkElement)?.Name ?? "";
                var aid = AutomationProperties.GetAutomationId(node);
                var state = node is UIElement ui ? ui.FocusState.ToString() : "n/a";
                chain.Add($"{node.GetType().Name}[name={name},aid={aid},state={state}]");
            }
        }
        return $"depth={depth} chain={string.Join(" > ", chain)}";
    }

    // Diagnostic only. Never changes focus, selection, collection, or layout.
    private int _groupFocusProbeId;
    private string GroupFocusSnapshot()
    {
        if (XamlRoot is null) return "focus=(no-xaml-root)";
        var focused = FocusManager.GetFocusedElement(XamlRoot);
        var node = focused as DependencyObject;
        string owner = "outside";
        for (; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (ReferenceEquals(node, FileList)) { owner = "file-list"; break; }
            if (ReferenceEquals(node, PaneTabs)) { owner = "tabs"; break; }
            if (ReferenceEquals(node, this)) { owner = "pane-other"; break; }
        }
        return $"focus={DescribeGroupFocusElement(focused)} owner={owner}";
    }

    private void LogGroupFocus(string stage, int id, string extra = "")
    {
        if (!AppLog.DetailedLogging) return;
        AppLog.Write("group-focus", $"id={id} stage={stage} pane={Name} grouped={GroupByCreated} view={_viewMode} " +
            $"items={_items.Count} entries={_directoryItems.Count} selected={FileList.SelectedItems.Count} " +
            $"path={_currentPath} {GroupFocusSnapshot()} {extra}");
    }

    private void ApplySort(bool incremental = false, bool replaceSortedGroupRows = false)
    {
        var selection = new HashSet<string>(_selectionAfterRefresh ?? FileList.SelectedItems.OfType<FileItem>().Select(x => x.FullPath).ToArray(), StringComparer.OrdinalIgnoreCase);
        _selectionAfterRefresh = null;

        RefreshCutAppearance();
        string query = FilterBox.Text.Trim();
        var eligible = (IsRecycleBinOpen ? _recycleItems.AsEnumerable() : _directoryItems).Where(item =>
            (ShowHidden || (item.Attributes & System.IO.FileAttributes.Hidden) == 0) &&
            (ShowSystem || (item.Attributes & System.IO.FileAttributes.System) == 0)).ToArray();
        var visible = eligible.Where(item => (!FilesOnly || !item.IsDirectory) &&
            (item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                IsRecycleBinOpen && item.OriginalLocation.Contains(query, StringComparison.OrdinalIgnoreCase)));
        IEnumerable<FileItem> directories = visible.Where(item => item.IsDirectory);
        IEnumerable<FileItem> files = visible.Where(item => !item.IsDirectory);

        // フォルダを常に先頭に配置し、各グループ内でソートする。
        var sorted = SortItems(directories).Concat(SortItems(files)).ToArray();
        if (GroupByCreated)
        {
            var today = DateTime.Today;
            var groups = sorted.GroupBy(item => DownloadDateGroups.Bucket(GroupDate(item), today));
            // Bucket 1 is today; larger keys are older. Only date sort changes group direction.
            sorted = ((_sortColumn is "Modified" or "Created" or "Deleted") && !_sortDescending
                ? groups.OrderByDescending(group => group.Key)
                : groups.OrderBy(group => group.Key)).SelectMany(group => group).ToArray();
        }
        // Diagnostic snapshots bracket the existing focus-preservation and collection mutations.
        int probe = AppLog.DetailedLogging ? ++_groupFocusProbeId : 0;
        if (probe != 0)
        {
            var buckets = GroupByCreated
                ? sorted.GroupBy(item => DownloadDateGroups.Bucket(GroupDate(item), DateTime.Today))
                    .Select(group => $"{group.Key}:{group.Count()}")
                : Enumerable.Empty<string>();
            LogGroupFocus("sort-before", probe,
                $"incremental={incremental} next={sorted.Length} buckets={string.Join(",", buckets)}");
        }
        // Also covers deletion and a renamed item being replaced in a date group.
        var parkedTab = !incremental || !_items.SequenceEqual(sorted) ? ParkListFocus(FileList) : null;
        if (probe != 0) LogGroupFocus("sort-after-park", probe);
        bool rebuiltEmptyRows = false;
        if (incremental) rebuiltEmptyRows = CollectionReconciler.ApplyRows(_items, sorted);
        else _items.ReplaceAll(sorted);
        if (probe != 0) LogGroupFocus("sort-after-items", probe);
        // A suspended grouped list can still have old group rows even though
        // the backing items were released. Do not reconcile them one by one.
        UpdateDateGroups(replaceSortedGroupRows || rebuiltEmptyRows);
        if (probe != 0)
        {
            LogGroupFocus("sort-after-groups", probe);
            // A layout/focus transition may be deferred until the dispatcher runs.
            DispatcherQueue.TryEnqueue(() => LogGroupFocus("sort-dispatcher", probe));
        }
        foreach (var item in _items.Where(item => selection.Contains(item.FullPath)))
            if (!FileList.SelectedItems.Contains(item)) FileList.SelectedItems.Add(item);
        PaneStatus.Text = _items.Count == eligible.Length ? UiText.Format("ItemCount", _items.Count) : UiText.Format("FilteredCount", _items.Count, eligible.Length);
        RestoreListFocusAfterLayout(parkedTab);
    }

    private IEnumerable<FileItem> SortItems(IEnumerable<FileItem> items)
    {
        return _sortColumn switch
        {
            "Type" => _sortDescending
                ? items.OrderByDescending(item => item.Type, StringComparer.CurrentCultureIgnoreCase)
                       .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                : items.OrderBy(item => item.Type, StringComparer.CurrentCultureIgnoreCase)
                       .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase),
            "Size" => _sortDescending
                ? items.OrderByDescending(item => item.RecycleEntry?.Size ?? (item.IsDirectory ? item.FolderBytes ?? -1 : item.Size)).ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                : items.OrderBy(item => item.RecycleEntry?.Size ?? (item.IsDirectory ? item.FolderBytes ?? -1 : item.Size)).ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase),
            "OriginalLocation" => _sortDescending
                ? items.OrderByDescending(item => item.OriginalLocation, StringComparer.CurrentCultureIgnoreCase)
                : items.OrderBy(item => item.OriginalLocation, StringComparer.CurrentCultureIgnoreCase),
            "Deleted" => _sortDescending ? items.OrderByDescending(item => item.Deleted) : items.OrderBy(item => item.Deleted),
            "Created" => _sortDescending
                ? items.OrderByDescending(item => item.Created).ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                : items.OrderBy(item => item.Created).ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase),
            "Extension" => _sortDescending
                ? items.OrderByDescending(item => item.Extension, StringComparer.CurrentCultureIgnoreCase).ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                : items.OrderBy(item => item.Extension, StringComparer.CurrentCultureIgnoreCase).ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase),
            "Attributes" => _sortDescending
                ? items.OrderByDescending(item => item.AttributesText, StringComparer.Ordinal).ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                : items.OrderBy(item => item.AttributesText, StringComparer.Ordinal).ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase),
            "Modified" => _sortDescending
                ? items.OrderByDescending(item => item.Modified).ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                : items.OrderBy(item => item.Modified).ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => _sortDescending
                ? items.OrderByDescending(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                : items.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
        };
    }

    private void Sort_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string column)
            return;
        SetSort(column, _sortColumn == column && !_sortDescending);
    }

    internal void SetSort(string column, bool descending, bool persist = true)
    {
        if (!AvailableDetailColumns.Any(entry => entry.Key == column)) return;
        bool sortChanged = _sortColumn != column || _sortDescending != descending;
        _sortColumn = column;
        _sortDescending = descending;
        UpdateSortHeaders();

        ApplySort(replaceSortedGroupRows: persist && sortChanged);
        if (persist) SaveFolderViewSettings();
        CommandStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private async void SaveFolderViewSettings()
    {
        if (IsRecycleBinOpen || IsPortableLocation || string.IsNullOrEmpty(_currentPath)) return;
        string path = _currentPath;
        var settings = new FolderViewSettings(_viewMode, _sortColumn, _sortDescending, ShowHidden, ShowSystem, new FolderViewSettings().ColumnWidths, GroupByCreated, VisibleColumnSettings);
        try { await FolderViewSettingsStore.Shared.SaveAsync(path, settings); }
        catch (Exception ex)
        {
            AppLog.Write("folder-view", $"save failed path={path} mode={settings.ViewMode}", ex);
            OperationCenter.ReportFailure(UiText.Get("ViewSaveFailed"), UiText.ErrorMessage(ex.Message), ex);
        }
    }

    private void Refresh()
    {
        RefreshLocation();
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        GoBack();
    }

    private void Forward_Click(object sender, RoutedEventArgs e)
    {
        GoForward();
    }

    private void Parent_Click(object sender, RoutedEventArgs e)
    {
        GoUp();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        Refresh();
    }

    private async void FileList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (_inlineEditor is not null || _nativeSourceRunning || OleFileSender.IsRunning) { e.Handled = true; return; }
        var node = e.OriginalSource as DependencyObject;
        while (node is not null && node != FileList && node is not ListViewItem)
        {
            if (node is Button or TextBox) return;
            node = VisualTreeHelper.GetParent(node);
        }
        if (node is ListViewItem { Content: FileItem item })
        {
            e.Handled = true;
            if (item.RecycleEntry is { } recycled) await OperateRecycleSelectionAsync(true, new[] { recycled });
            else await OpenEntriesAsync(new[] { item });
        }
    }

    private async void PathBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            e.Handled = true;
            AddressInputVersion++;
            string input = PathBox.Text;
            try
            {
                string address = input.Trim();
                bool candidateOnly = string.Equals(address, ":phonebench1000new", StringComparison.OrdinalIgnoreCase);
                bool largePortableBenchmark = candidateOnly || string.Equals(address, ":phonebench1000", StringComparison.OrdinalIgnoreCase);
                if (largePortableBenchmark || string.Equals(address, ":phonebench", StringComparison.OrdinalIgnoreCase))
                {
                    UpdateAddressCrumbs();
                    FileList.Focus(FocusState.Programmatic);
                    await MeasurePortablePreviewAsync(largePortableBenchmark, candidateOnly);
                    return;
                }
                string? portable = PortableLocation.IsPortable(SessionPath) &&
                    string.Equals(input, PortableDeviceService.DisplayAddress(SessionPath), StringComparison.Ordinal)
                    ? SessionPath : PortableDeviceService.ResolveDisplayAddress(input);
                if (portable is not null) { _ = LoadDirectory(portable); return; }
                if (AddressCommandHandler is not null && await AddressCommandHandler(input)) return;
                _ = LoadDirectory(input);
            }
            catch (Exception ex) { OperationCenter.ReportFailure(UiText.Get("NavigateFailed"), UiText.ErrorMessage(ex.Message), ex); }
        }
        else if (e.Key == Windows.System.VirtualKey.Escape) { AddressInputVersion++; UpdateAddressCrumbs(); FileList.Focus(FocusState.Programmatic); e.Handled = true; }
    }
}
