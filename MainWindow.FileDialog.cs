using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DirTrail.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Windows.Graphics;
using Windows.System;

namespace DirTrail;

public sealed partial class MainWindow
{
    private GlobalHotkey? _fileDialogHotkey;
    private string? _fileDialogHotkeyError;
    private Window? _fileDialogPicker;
    private CancellationTokenSource? _fileDialogPickerCancellation;
    private bool _fileDialogPreparing;

    private void ApplyFileDialogHotkey(bool throwOnError)
    {
        if (!_preferences.FileDialogNavigationEnabled)
        {
            DisposeFileDialogIntegration();
            _fileDialogHotkeyError = null;
            return;
        }
        if (_fileDialogHotkey is not null) return;
        try
        {
            _fileDialogHotkeyError = null;
            _fileDialogHotkey = new GlobalHotkey(WinRT.Interop.WindowNative.GetWindowHandle(this), DispatcherQueue,
                target => _ = ShowFileDialogPickerAsync(target), error => _fileDialogHotkeyError = error);
            UpdateFileDialogHotkeyAvailability();
            AppLog.Write("file-dialog", "foreground monitoring enabled for Ctrl+G");
        }
        catch (Exception ex)
        {
            _fileDialogHotkeyError = ex.Message;
            AppLog.Write("file-dialog", "hotkey registration failed", ex);
            if (throwOnError) throw;
        }
    }

    private void UpdateFileDialogHotkeyAvailability()
        => _fileDialogHotkey?.SetSuspended(_fileDialogPreparing || _fileDialogPicker is not null);

    private void DisposeFileDialogIntegration()
    {
        _fileDialogHotkey?.Dispose();
        _fileDialogHotkey = null;
        _fileDialogPickerCancellation?.Cancel();
        _fileDialogPicker?.Close();
    }

    private FileDialogNavigation.Candidate[] FileDialogCandidates()
    {
        var values = new List<FileDialogNavigation.Candidate>();
        void Add(string path, string group) => values.Add(new(path, UiText.Get(group)));
        if (!ActivePane.IsRecycleBinOpen && !ActivePane.IsPortableLocation) Add(ActivePane.SessionPath, "FileDialogCurrent");
        foreach (string path in LeftPane.FileDialogTabPaths()) Add(path, "FileDialogLeftTabs");
        foreach (string path in RightPane.FileDialogTabPaths()) Add(path, "FileDialogRightTabs");
        foreach (string path in SharedTree.FavoritePaths) Add(path, "FileDialogFavorites");
        foreach (string path in SharedTree.HistoryPaths) Add(path, "FileDialogHistory");
        return FileDialogNavigation.Deduplicate(values);
    }

    private async Task ShowFileDialogPickerAsync(FileDialogNavigation.Target target)
    {
        if (!_sessionReady || _closing || _endingSession || !_preferences.FileDialogNavigationEnabled ||
            _fileDialogPreparing || _fileDialogPicker is not null) return;
        _fileDialogPreparing = true;
        UpdateFileDialogHotkeyAvailability();
        Guid request = Guid.NewGuid();
        try
        {
            // Only the original foreground dialog may trigger a picker. The UIA
            // query is on a worker because an external provider can be slow.
            if (!FileDialogNavigation.IsForeground(target)) return;
            if (!await Task.Run(() => FileDialogNavigation.IsSupported(target)).WaitAsync(TimeSpan.FromSeconds(5)))
            { AppLog.Write("file-dialog", $"request={request:N} unsupported dialog pid={target.Process}"); return; }
            if (!FileDialogNavigation.IsForeground(target) || _closing || !_preferences.FileDialogNavigationEnabled) return;
            AppLog.Write("file-dialog", $"request={request:N} stage=picker-open target=0x{target.Window.ToInt64():X} pid={target.Process}");
            var window = new Window { Title = UiText.Get("FileDialogPickerTitle") };
            _fileDialogPicker = window;
            var cancellation = new CancellationTokenSource();
            _fileDialogPickerCancellation = cancellation;
            CancellationToken token = cancellation.Token;
            bool busy = false, closed = false, activated = false, finishing = false;
            window.Closed += (_, _) =>
            {
                closed = true;
                AppLog.Write("file-dialog", $"request={request:N} picker closed activated={activated} busy={busy} finishing={finishing}");
                cancellation.Cancel(); cancellation.Dispose();
                if (ReferenceEquals(_fileDialogPicker, window)) { _fileDialogPicker = null; _fileDialogPickerCancellation = null; }
                UpdateFileDialogHotkeyAvailability();
            };
            var query = new TextBox { PlaceholderText = UiText.Get("LocationFilter") };
            AutomationProperties.SetAutomationId(query, "FileDialogPicker.Query");
            var list = new ListView { SelectionMode = ListViewSelectionMode.Single };
            AutomationProperties.SetAutomationId(list, "FileDialogPicker.Results");
            list.ItemContainerStyle = new Style(typeof(ListViewItem));
            list.ItemContainerStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            list.ItemTemplate = (DataTemplate)XamlReader.Load("""
                <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                  <Grid ColumnSpacing="10" Padding="0,4">
                    <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                    <StackPanel Spacing="2">
                      <TextBlock Text="{Binding Name}" TextTrimming="CharacterEllipsis"/>
                      <TextBlock Text="{Binding Path}" FontSize="12" Opacity="0.7" TextTrimming="CharacterEllipsis"/>
                    </StackPanel>
                    <TextBlock Grid.Column="1" Text="{Binding Group}" FontSize="12" Opacity="0.7" VerticalAlignment="Center"/>
                  </Grid>
                </DataTemplate>
                """);
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            AutomationProperties.SetAutomationId(status, "FileDialogPicker.Status");
            var root = new Grid { Padding = new Thickness(12), RowSpacing = 8, RequestedTheme = ElementTheme.Dark,
                Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DirTrailCanvasBackground"] };
            root.RowDefinitions.Add(new() { Height = GridLength.Auto });
            root.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new() { Height = GridLength.Auto });
            root.Children.Add(query); Grid.SetRow(list, 1); root.Children.Add(list); Grid.SetRow(status, 2); root.Children.Add(status);
            window.Content = root;
            window.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "DirTrail.ico"));
            window.AppWindow.IsShownInSwitchers = false;
            if (window.AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.IsMaximizable = false;
                presenter.IsMinimizable = false;
                // Even if Windows denies foreground activation, the user can
                // click this temporary picker above the original file dialog.
                presenter.IsAlwaysOnTop = true;
            }
            var monitor = DisplayArea.GetFromWindowId(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(target.Window), DisplayAreaFallback.Primary).WorkArea;
            double scale = Math.Max(1, GetPickerDpi(target.Window) / 96.0);
            int width = Math.Min(monitor.Width, (int)(560 * scale)), height = Math.Min(monitor.Height, (int)(480 * scale));
            window.AppWindow.MoveAndResize(new RectInt32(monitor.X + (monitor.Width - width) / 2, monitor.Y + (monitor.Height - height) / 2, width, height));
            IntPtr pickerHandle = WinRT.Interop.WindowNative.GetWindowHandle(window);
            var candidates = FileDialogCandidates();

            void Filter()
            {
                string? selected = (list.SelectedItem as FileDialogNavigation.Candidate)?.Path;
                var matches = candidates.Where(item => FileSearch.MatchesLocation(item.Path, query.Text)).Take(100).ToArray();
                list.ItemsSource = matches;
                int index = Array.FindIndex(matches, item => string.Equals(item.Path, selected, StringComparison.OrdinalIgnoreCase));
                list.SelectedIndex = index >= 0 ? index : matches.Length == 0 ? -1 : 0;
            }
            void ShowError(string text)
            {
                if (closed) return;
                status.Text = text;
                status.Visibility = Visibility.Visible;
            }
            void CancelPicker()
            {
                if (closed || finishing) return;
                finishing = true;
                cancellation.Cancel();
                if (FileDialogNavigation.GetForegroundWindow() == pickerHandle) FileDialogNavigation.RestoreForeground(target);
                window.Close();
            }
            async Task ConfirmAsync()
            {
                if (busy || closed || list.SelectedItem is not FileDialogNavigation.Candidate selected) return;
                busy = true; query.IsEnabled = list.IsEnabled = false;
                status.Visibility = Visibility.Collapsed;
                try
                {
                    if (!await Task.Run(() => Directory.Exists(selected.Path)).WaitAsync(TimeSpan.FromSeconds(8), token))
                        throw new DirectoryNotFoundException(selected.Path);
                    token.ThrowIfCancellationRequested();
                    if (FileDialogNavigation.GetForegroundWindow() != pickerHandle || !FileDialogNavigation.RestoreForeground(target))
                        throw new InvalidOperationException(UiText.Get("FileDialogFocusFailed"));
                    await Task.Run(() => FileDialogNavigation.Transfer(target, selected.Path, token, request), token);
                    if (!closed) { finishing = true; window.Close(); }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    AppLog.Write("file-dialog", $"request={request:N} transfer failed", ex);
                    if (!closed)
                    {
                        ShowError(UiText.Get("FileDialogTransferFailed") + " " + UiText.ErrorMessage(ex.Message));
                        // Only reclaim focus from the original dialog, never another app.
                        if (FileDialogNavigation.IsForeground(target))
                        {
                            window.Activate();
                            bool requested = SetForegroundWindow(pickerHandle);
                            AppLog.Write("file-dialog", $"request={request:N} picker retry foreground requested={requested} actual=0x{GetForegroundWindow().ToInt64():X}");
                        }
                        else if (FileDialogNavigation.GetForegroundWindow() != pickerHandle) CancelPicker();
                    }
                }
                finally
                {
                    busy = false;
                    if (!closed && !finishing)
                    {
                        query.IsEnabled = list.IsEnabled = true;
                        if (FileDialogNavigation.GetForegroundWindow() == pickerHandle) query.Focus(FocusState.Programmatic);
                    }
                }
            }
            query.TextChanged += (_, _) => Filter();
            root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(async (_, args) =>
            {
                if (args.Key == VirtualKey.Escape) { args.Handled = true; CancelPicker(); }
                else if (args.Key == VirtualKey.Enter) { args.Handled = true; await ConfirmAsync(); }
                else if (!busy && query.FocusState != FocusState.Unfocused && args.Key is VirtualKey.Up or VirtualKey.Down)
                {
                    args.Handled = true;
                    if (list.Items.Count == 0) return;
                    list.SelectedIndex = Math.Clamp(list.SelectedIndex + (args.Key == VirtualKey.Up ? -1 : 1), 0, list.Items.Count - 1);
                    if (list.SelectedItem is { } item) list.ScrollIntoView(item);
                }
            }), true);
            list.DoubleTapped += async (_, args) =>
            {
                for (DependencyObject? node = args.OriginalSource as DependencyObject; node is not null && node != list;
                    node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node))
                    if (node is ListViewItem) { await ConfirmAsync(); break; }
            };
            root.Loaded += (_, _) => query.Focus(FocusState.Programmatic);
            window.Activated += (_, args) =>
            {
                IntPtr foreground = GetForegroundWindow();
                AppLog.Write("file-dialog", $"request={request:N} picker activation state={args.WindowActivationState} picker=0x{pickerHandle.ToInt64():X} foreground=0x{foreground.ToInt64():X} confirmed={activated}");
                if (args.WindowActivationState != WindowActivationState.Deactivated)
                {
                    // WinUI activation notifications alone do not prove the
                    // native HWND became foreground. Only dismiss on focus
                    // loss after a real, confirmed activation.
                    if (foreground == pickerHandle && !activated)
                    {
                        activated = true;
                        query.Focus(FocusState.Programmatic);
                    }
                }
                else if (activated && foreground != pickerHandle && !busy && !finishing)
                {
                    AppLog.Write("file-dialog", $"request={request:N} picker dismissed after confirmed foreground loss");
                    finishing = true; window.Close();
                }
            };
            Filter();
            window.Activate();
            bool foregroundRequested = SetForegroundWindow(pickerHandle);
            AppLog.Write("file-dialog", $"request={request:N} picker foreground requested={foregroundRequested} picker=0x{pickerHandle.ToInt64():X} actual=0x{GetForegroundWindow().ToInt64():X}");
            // Observe delayed activation for diagnostics, not as a deadline
            // for destroying the window. A denied request leaves it clickable.
            var activation = System.Diagnostics.Stopwatch.StartNew();
            while (!closed && FileDialogNavigation.GetForegroundWindow() != pickerHandle && activation.ElapsedMilliseconds < 1000)
                await Task.Delay(50);
            if (closed) return;
            IntPtr actualForeground = GetForegroundWindow();
            if (actualForeground == pickerHandle)
            {
                activated = true;
                query.Focus(FocusState.Programmatic);
            }
            AppLog.Write("file-dialog", $"request={request:N} picker foreground confirmed={actualForeground == pickerHandle} actual=0x{actualForeground.ToInt64():X} elapsedMs={activation.ElapsedMilliseconds}; keeping picker open");
            // HistoryPaths already includes zoxide. Refresh it only on demand,
            // without delaying initial display or replacing the current selection.
            if (_preferences.ZoxideEnabled)
            {
                async Task RefreshAsync()
                {
                    try
                    {
                        await RefreshZoxideHistoryAsync();
                        if (!closed && !busy) { candidates = FileDialogCandidates(); Filter(); }
                    }
                    catch (Exception ex) { AppLog.Write("file-dialog", "picker history refresh failed", ex); }
                }
                _ = RefreshAsync();
            }
        }
        catch (Exception ex)
        {
            AppLog.Write("file-dialog", $"request={request:N} picker failed", ex);
            _fileDialogPicker?.Close();
            _fileDialogPicker = null; _fileDialogPickerCancellation = null;
        }
        finally { _fileDialogPreparing = false; UpdateFileDialogHotkeyAvailability(); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetDpiForWindow")]
    private static extern uint GetPickerDpi(IntPtr window);
}
