using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using DirTrail.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;

namespace DirTrail;

public sealed partial class MainWindow
{
    private GlobalHotkey? _fileDialogHotkey;
    private string? _fileDialogHotkeyError;
    private Window? _fileDialogPicker;
    private IntPtr _fileDialogPickerHandle;
    private FileDialogNavigation.Target? _fileDialogPickerTarget, _fileDialogDismissedTarget;
    private Action? _activateFileDialogPicker;
    private RectInt32 _fileDialogPickerBounds;
    private bool _fileDialogPickerManual;

    private void ApplyFileDialogHotkey(bool throwOnError)
    {
        if (_fileDialogHotkey is not null) return;
        try
        {
            _fileDialogHotkeyError = null;
            _fileDialogHotkey = new GlobalHotkey(WinRT.Interop.WindowNative.GetWindowHandle(this), DispatcherQueue,
                target => OpenFileDialogPicker(target, true), error => _fileDialogHotkeyError = error,
                UpdateFileDialogPicker, hwnd => hwnd != IntPtr.Zero && hwnd == _fileDialogPickerHandle);
            AppLog.Write("file-dialog", "foreground monitoring enabled for Ctrl+G");
        }
        catch (Exception ex)
        {
            _fileDialogHotkeyError = ex.Message;
            AppLog.Write("file-dialog", "hotkey registration failed", ex);
            if (throwOnError) throw;
        }
    }

    private void DisposeFileDialogIntegration()
    {
        _fileDialogHotkey?.Dispose();
        _fileDialogHotkey = null;
        CloseFileDialogPicker();
    }

    private void CloseFileDialogPicker()
    {
        try { _fileDialogPicker?.Close(); }
        catch (Exception ex) { AppLog.Write("file-dialog", "picker close failed", ex); }
    }

    private void UpdateFileDialogPicker(FileDialogNavigation.Target? target)
    {
        if (target is null)
        {
            _fileDialogDismissedTarget = null;
            CloseFileDialogPicker();
            return;
        }
        if (!_sessionReady || _closing || _endingSession) { CloseFileDialogPicker(); return; }
        if (_fileDialogPickerTarget == target && _fileDialogPicker is { } window)
        {
            if (!FileDialogNavigation.IsForeground(target)) return; // The picker itself is foreground.
            if (!_preferences.FileDialogAutoShowEnabled && !_fileDialogPickerManual) { CloseFileDialogPicker(); return; }
            if (TryGetFileDialogPickerBounds(target, false, out var bounds))
            {
                if (!_fileDialogPickerBounds.Equals(bounds)) { window.AppWindow.MoveAndResize(bounds); _fileDialogPickerBounds = bounds; }
            }
            else if (!_fileDialogPickerManual) CloseFileDialogPicker();
            return;
        }
        if (_preferences.FileDialogAutoShowEnabled && _fileDialogDismissedTarget != target)
            OpenFileDialogPicker(target, false);
    }

    private sealed record FileDialogRow(string Path, string Group, bool Current = false)
    {
        public string Name => System.IO.Path.GetFileName(Path) is { Length: > 0 } name ? name : Path;
        public string Label => Current ? "✓ " + Group : Group;
        public SolidColorBrush IconBrush => Views.IconPalette.Brush(Path.StartsWith(@"\\", StringComparison.Ordinal) ? 0x65D5D0u : 0x80B7FFu);
        public SolidColorBrush? CurrentBackground => Current ? Views.IconPalette.Brush(0x142A3Bu) : null;
        public SolidColorBrush? CurrentAccent => Current ? Views.IconPalette.Brush(0x3791E1u) : null;
    }

    private (FileDialogRow[] Tabs, FileDialogRow[] History, FileDialogRow[] All) FileDialogRows()
    {
        FileDialogRow[] Rows(System.Collections.Generic.IEnumerable<string> paths, string group, bool activePane = false)
            => FileDialogNavigation.Deduplicate(paths.Select(path => new FileDialogNavigation.Candidate(path, UiText.Get(group))))
                .Select(item => new FileDialogRow(item.Path, item.Group, activePane && FileDialogNavigation.SamePath(item.Path, ActivePane.SessionPath))).ToArray();
        // Preserve a tab in each pane even when both panes open the same folder.
        var tabs = Rows(LeftPane.FileDialogTabPaths(), "FileDialogLeftTabs", ReferenceEquals(ActivePane, LeftPane))
            .Concat(Rows(RightPane.FileDialogTabPaths(), "FileDialogRightTabs", ReferenceEquals(ActivePane, RightPane))).ToArray();
        var paths = new System.Collections.Generic.HashSet<string>(tabs.Select(item => item.Path), StringComparer.OrdinalIgnoreCase);
        var history = Rows(SharedTree.HistoryPaths, "FileDialogHistory").Where(item => paths.Add(item.Path)).ToArray();
        var favorites = Rows(SharedTree.FavoritePaths, "FileDialogFavorites").Where(item => paths.Add(item.Path));
        var all = tabs.GroupBy(item => item.Path, StringComparer.OrdinalIgnoreCase).Select(group => group.FirstOrDefault(item => item.Current) ?? group.First())
            .Concat(history).Concat(favorites).ToArray();
        return (tabs, history, all);
    }

    private void OpenFileDialogPicker(FileDialogNavigation.Target target, bool manual)
    {
        if (!_sessionReady || _closing || _endingSession || !FileDialogNavigation.IsForeground(target)) return;
        if (_fileDialogPickerTarget == target && _fileDialogPicker is not null)
        {
            if (manual) { _fileDialogPickerManual = true; _activateFileDialogPicker?.Invoke(); }
            return;
        }
        if (!TryGetFileDialogPickerBounds(target, manual, out var bounds)) return;
        if (_fileDialogPicker is not null) CloseFileDialogPicker();
        var request = Guid.NewGuid();
        try
        {
            var window = new Window { Title = UiText.Get("FileDialogPickerTitle") };
            _fileDialogPicker = window;
            _fileDialogPickerTarget = target;
            _fileDialogPickerManual = manual;
            _fileDialogPickerBounds = bounds;
            var cancellation = new CancellationTokenSource();
            var token = cancellation.Token;
            bool closed = false, busy = false, focusRequested = manual;
            var handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
            _fileDialogPickerHandle = handle;
            window.Closed += (_, _) =>
            {
                closed = true;
                cancellation.Cancel(); cancellation.Dispose();
                if (ReferenceEquals(_fileDialogPicker, window))
                {
                    _fileDialogPicker = null; _fileDialogPickerHandle = IntPtr.Zero;
                    _fileDialogPickerTarget = null; _activateFileDialogPicker = null;
                }
                AppLog.Write("file-dialog", $"request={request:N} picker closed busy={busy}");
            };

            var query = new TextBox { PlaceholderText = UiText.Get("FileDialogFilter") };
            AutomationProperties.SetAutomationId(query, "FileDialogPicker.Query");
            var close = new Button { Content = new SymbolIcon(Symbol.Cancel), VerticalAlignment = VerticalAlignment.Stretch, IsTabStop = false };
            AutomationProperties.SetAutomationId(close, "FileDialogPicker.Close");
            AutomationProperties.SetName(close, UiText.Get("Close"));
            var header = new Grid { ColumnSpacing = 6 };
            header.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            header.Children.Add(query); Grid.SetColumn(close, 1); header.Children.Add(close);

            const double rowHeight = 36, visibleRows = 6;
            var template = (DataTemplate)XamlReader.Load("""
                <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                  <Border Background="{Binding CurrentBackground}" BorderBrush="{Binding CurrentAccent}" BorderThickness="3,0,0,0" CornerRadius="4" ToolTipService.ToolTip="{Binding Path}">
                    <Grid ColumnSpacing="6" Padding="4,0">
                      <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                      <FontIcon Glyph="&#xE8B7;" Foreground="{Binding IconBrush}" FontSize="16" VerticalAlignment="Center"/>
                      <StackPanel Grid.Column="1" VerticalAlignment="Center">
                        <TextBlock Text="{Binding Name}" TextTrimming="CharacterEllipsis" FontSize="14"/>
                        <TextBlock Text="{Binding Path}" TextTrimming="CharacterEllipsis" FontSize="12" Foreground="{ThemeResource TextFillColorSecondaryBrush}"/>
                      </StackPanel>
                      <TextBlock Grid.Column="2" Text="{Binding Label}" FontSize="12" Foreground="{ThemeResource TextFillColorSecondaryBrush}" VerticalAlignment="Center"/>
                    </Grid>
                  </Border>
                </DataTemplate>
                """);
            ListView MakeList(string id)
            {
                var list = new ListView { SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = true, MaxHeight = rowHeight * visibleRows, ItemTemplate = template };
                AutomationProperties.SetAutomationId(list, id);
                list.ItemContainerStyle = new Style(typeof(ListViewItem));
                list.ItemContainerStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
                list.ItemContainerStyle.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Stretch));
                list.ItemContainerStyle.Setters.Add(new Setter(FrameworkElement.HeightProperty, rowHeight));
                list.ItemContainerStyle.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, rowHeight));
                list.ItemContainerStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(4, 0, 4, 0)));
                ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
                return list;
            }
            var tabs = MakeList("FileDialogPicker.Results");
            var history = MakeList("FileDialogPicker.History");
            var tabsTitle = new TextBlock { Text = UiText.Get("FileDialogTabs") };
            var historyTitle = new TextBlock { Text = UiText.Get("FileDialogHistory") };
            Grid MakeColumn(TextBlock title, ListView list)
            {
                var panel = new Grid { RowSpacing = 2 };
                panel.RowDefinitions.Add(new() { Height = GridLength.Auto });
                panel.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
                panel.Children.Add(title); Grid.SetRow(list, 1); panel.Children.Add(list);
                return panel;
            }
            var tabsPanel = MakeColumn(tabsTitle, tabs);
            var historyPanel = MakeColumn(historyTitle, history);
            var columns = new Grid { ColumnSpacing = 8 };
            columns.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            columns.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            columns.Children.Add(tabsPanel); Grid.SetColumn(historyPanel, 1); columns.Children.Add(historyPanel);
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            AutomationProperties.SetAutomationId(status, "FileDialogPicker.Status");
            var root = new Grid { Padding = new Thickness(8), RowSpacing = 4, RequestedTheme = ElementTheme.Dark,
                Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DirTrailCanvasBackground"] };
            root.RowDefinitions.Add(new() { Height = GridLength.Auto });
            root.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new() { Height = GridLength.Auto });
            root.Children.Add(header); Grid.SetRow(columns, 1); root.Children.Add(columns); Grid.SetRow(status, 2); root.Children.Add(status);
            AutomationProperties.SetAutomationId(root, "FileDialogPicker.Root");
            window.Content = root;
            window.AppWindow.IsShownInSwitchers = false;
            if (window.AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.SetBorderAndTitleBar(false, false);
                presenter.IsResizable = presenter.IsMinimizable = presenter.IsMaximizable = false;
                presenter.IsAlwaysOnTop = true;
            }
            window.AppWindow.MoveAndResize(bounds);
            var rows = FileDialogRows();
            ListView selectedList = tabs;

            void Filter(bool preserveSelection = false)
            {
                var previousList = selectedList;
                var previous = preserveSelection ? selectedList.SelectedItem as FileDialogRow : null;
                bool search = !string.IsNullOrWhiteSpace(query.Text);
                tabsTitle.Visibility = search ? Visibility.Collapsed : Visibility.Visible;
                historyPanel.Visibility = search ? Visibility.Collapsed : Visibility.Visible;
                Grid.SetColumnSpan(tabsPanel, search ? 2 : 1);
                tabs.ItemsSource = search ? rows.All.Where(item => FileSearch.MatchesLocation(item.Path, query.Text)).Take(100).ToArray() : rows.Tabs;
                history.ItemsSource = rows.History;
                tabs.SelectedIndex = -1; history.SelectedIndex = -1;
                selectedList = search || tabs.Items.Count > 0 ? tabs : history;
                if (previous is not null && (!search || previousList == tabs))
                {
                    var match = previousList.Items.OfType<FileDialogRow>().FirstOrDefault(item => item.Path == previous.Path && item.Group == previous.Group);
                    if (match is not null) { selectedList = previousList; previousList.SelectedItem = match; return; }
                }
                if ((search || focusRequested || GetForegroundWindow() == handle) && selectedList.Items.Count > 0) selectedList.SelectedIndex = 0;
            }
            void Dismiss()
            {
                if (closed) return;
                _fileDialogDismissedTarget = target;
                cancellation.Cancel();
                if (GetForegroundWindow() == handle) FileDialogNavigation.RestoreForeground(target);
                window.Close();
            }
            async Task ConfirmAsync(FileDialogRow? selected)
            {
                if (busy || closed || selected is null) return;
                if (GetForegroundWindow() != handle && !FileDialogNavigation.IsForeground(target)) return;
                busy = true; query.IsEnabled = tabs.IsEnabled = history.IsEnabled = false;
                status.Visibility = Visibility.Collapsed;
                var transfer = Guid.NewGuid();
                AppLog.Write("file-dialog", $"request={transfer:N} stage=picker-transfer pickerRequest={request:N} group={selected.Group} destination={selected.Path}");
                try
                {
                    if (!await Task.Run(() => Directory.Exists(selected.Path)).WaitAsync(TimeSpan.FromSeconds(8), token))
                        throw new DirectoryNotFoundException(selected.Path);
                    token.ThrowIfCancellationRequested();
                    if (!FileDialogNavigation.IsForeground(target) && (GetForegroundWindow() != handle || !FileDialogNavigation.RestoreForeground(target)))
                        throw new InvalidOperationException(UiText.Get("FileDialogFocusFailed"));
                    await Task.Run(() => FileDialogNavigation.Transfer(target, selected.Path, token, transfer), token);
                    if (!closed) Dismiss();
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    AppLog.Write("file-dialog", $"request={transfer:N} transfer failed", ex);
                    if (!closed)
                    {
                        status.Text = UiText.Get("FileDialogTransferFailed") + " " + UiText.ErrorMessage(ex.Message);
                        status.Visibility = Visibility.Visible;
                    }
                }
                finally
                {
                    busy = false;
                    if (!closed) query.IsEnabled = tabs.IsEnabled = history.IsEnabled = true;
                }
            }
            void ActivatePicker()
            {
                if (closed || busy) return;
                focusRequested = true;
                if (selectedList.SelectedIndex < 0 && selectedList.Items.Count > 0) selectedList.SelectedIndex = 0;
                window.Activate();
                bool requested = SetForegroundWindow(handle);
                FocusQueryIfRequested();
                AppLog.Write("file-dialog", $"request={request:N} picker foreground requested={requested} actual=0x{GetForegroundWindow().ToInt64():X}");
            }
            void FocusQueryIfRequested()
            {
                if (focusRequested && GetForegroundWindow() == handle && query.Focus(FocusState.Programmatic)) focusRequested = false;
            }
            _activateFileDialogPicker = ActivatePicker;
            query.TextChanged += (_, _) => Filter();
            tabs.SelectionChanged += (_, _) => { if (tabs.SelectedItem is not null) selectedList = tabs; };
            history.SelectionChanged += (_, _) => { if (history.SelectedItem is not null) selectedList = history; };
            tabs.ItemClick += async (_, args) => await ConfirmAsync(args.ClickedItem as FileDialogRow);
            history.ItemClick += async (_, args) => await ConfirmAsync(args.ClickedItem as FileDialogRow);
            close.Click += (_, _) => Dismiss();
            root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(async (_, args) =>
            {
                if (args.Key == VirtualKey.Escape) { args.Handled = true; Dismiss(); }
                else if (args.Key == VirtualKey.Enter) { args.Handled = true; await ConfirmAsync(selectedList.SelectedItem as FileDialogRow); }
                else if (!busy && query.FocusState != FocusState.Unfocused && args.Key is VirtualKey.Up or VirtualKey.Down)
                {
                    args.Handled = true;
                    if (selectedList.Items.Count == 0) return;
                    selectedList.SelectedIndex = Math.Clamp(selectedList.SelectedIndex + (args.Key == VirtualKey.Up ? -1 : 1), 0, selectedList.Items.Count - 1);
                    if (selectedList.SelectedItem is { } item) selectedList.ScrollIntoView(item);
                }
                else if (!busy && query.FocusState != FocusState.Unfocused && string.IsNullOrEmpty(query.Text) && args.Key is VirtualKey.Left or VirtualKey.Right)
                {
                    var next = args.Key == VirtualKey.Left ? tabs : history;
                    if (next.Items.Count == 0) return;
                    args.Handled = true;
                    selectedList.SelectedIndex = -1; selectedList = next; next.SelectedIndex = 0;
                }
            }), true);
            root.Loaded += (_, _) => FocusQueryIfRequested();
            window.Activated += (_, _) => FocusQueryIfRequested();
            Filter();
            if (!FileDialogNavigation.IsForeground(target)) { window.Close(); return; }
            if (manual) ActivatePicker();
            else
            {
                window.AppWindow.Show(false);
                if (GetForegroundWindow() == handle)
                {
                    FileDialogNavigation.RestoreForeground(target);
                    throw new InvalidOperationException("File dialog picker unexpectedly activated.");
                }
            }
            AppLog.Write("file-dialog", $"request={request:N} stage=picker-open target=0x{target.Window.ToInt64():X} picker=0x{handle.ToInt64():X} manual={manual}");
            if (manual && _preferences.ZoxideEnabled)
            {
                async Task RefreshAsync()
                {
                    try
                    {
                        await RefreshZoxideHistoryAsync();
                        if (!closed && !busy) { rows = FileDialogRows(); Filter(true); }
                    }
                    catch (Exception ex) { AppLog.Write("file-dialog", "picker history refresh failed", ex); }
                }
                _ = RefreshAsync();
            }
        }
        catch (Exception ex)
        {
            _fileDialogDismissedTarget = target;
            AppLog.Write("file-dialog", $"request={request:N} picker failed", ex);
            CloseFileDialogPicker();
        }
    }

    private static bool TryGetFileDialogPickerBounds(FileDialogNavigation.Target target, bool manual, out RectInt32 bounds)
    {
        bounds = default;
        if (!GetFileDialogPickerRect(target.Window, out var rect)) return false;
        var area = DisplayArea.GetFromWindowId(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(target.Window), DisplayAreaFallback.Primary).WorkArea;
        double scale = Math.Max(1, GetPickerDpi(target.Window) / 96.0);
        int width = Math.Min(area.Width, (int)Math.Ceiling(560 * scale)), height = Math.Min(area.Height, (int)Math.Ceiling(300 * scale)), gap = (int)Math.Ceiling(4 * scale);
        int x = Math.Clamp(rect.Left, area.X, area.X + area.Width - width), y;
        if (rect.Bottom + gap + height <= area.Y + area.Height) y = Math.Max(area.Y, rect.Bottom + gap);
        else if (rect.Top - gap - height >= area.Y) y = Math.Min(area.Y + area.Height - height, rect.Top - gap - height);
        else
        {
            y = Math.Clamp(rect.Top, area.Y, area.Y + area.Height - height);
            if (rect.Right + gap + width <= area.X + area.Width) x = Math.Max(area.X, rect.Right + gap);
            else if (rect.Left - gap - width >= area.X) x = Math.Min(area.X + area.Width - width, rect.Left - gap - width);
            else
            {
                int below = area.Y + area.Height - Math.Max(area.Y, rect.Bottom + gap);
                int above = Math.Min(area.Y + area.Height, rect.Top - gap) - area.Y;
                if (Math.Max(above, below) >= (int)Math.Ceiling(160 * scale))
                {
                    height = Math.Min(height, Math.Max(above, below));
                    y = below >= above ? Math.Max(area.Y, rect.Bottom + gap) : Math.Min(area.Y + area.Height, rect.Top - gap) - height;
                }
                else if (manual) { x = area.X + (area.Width - width) / 2; y = area.Y + (area.Height - height) / 2; }
                else return false;
            }
        }
        bounds = new RectInt32(x, y, width, height);
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileDialogPickerRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", EntryPoint = "GetWindowRect")]
    private static extern bool GetFileDialogPickerRect(IntPtr hwnd, out FileDialogPickerRect rect);
    [DllImport("user32.dll", EntryPoint = "GetDpiForWindow")]
    private static extern uint GetPickerDpi(IntPtr window);
}
