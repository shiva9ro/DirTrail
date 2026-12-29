using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Windows.ApplicationModel.DataTransfer;

namespace DirTrail;

public sealed partial class MainWindow : Window
{
    // Startup A/B experiment: false = native Windows title bar; true = original DirTrail title bar.
    private static readonly bool UseCustomTitleBar = false;
    private bool _leftActive = true;
    private Services.OleDropDiagnostic? _oleDiagnostic;
    private Services.WindowResizeBorder? _resizeBorder;

    public MainWindow()
    {
        StartupTiming.Mark("window.constructor.begin");
        InitializeComponent();
        StartupTiming.Mark("window.xaml.end");
        InitializeAdditionalShortcuts();
        LeftPane.InitializeAutomation();
        RightPane.InitializeAutomation();
        InitializeStatusCenter();
        StartupTiming.Mark("window.automation-status.end");
        LeftPane.PreviewRequested += (_, _) => { Activate(true); SetPreviewVisible(true); };
        RightPane.PreviewRequested += (_, _) => { Activate(false); SetPreviewVisible(true); };
        StartupTiming.Mark("window.titlebar.begin");
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
        {
            // Avoid requesting a native window style update when it already matches.
            if (!presenter.IsResizable)
            {
                presenter.IsResizable = true;
                StartupTiming.Mark("window.titlebar.resizable.applied");
            }
            StartupTiming.Mark("window.titlebar.resizable.end");
            if (!presenter.HasBorder || !presenter.HasTitleBar)
            {
                presenter.SetBorderAndTitleBar(true, true);
                StartupTiming.Mark("window.titlebar.border.applied");
            }
        }
        StartupTiming.Mark("window.titlebar.presenter.end");
        if (UseCustomTitleBar)
        {
            // Extend the app background into the caption, retaining native caption
            // buttons and the resizable window frame. Only this row is draggable.
            ExtendsContentIntoTitleBar = true;
            StartupTiming.Mark("window.titlebar.extend.end");
            SetTitleBar(AppTitleBar);
            StartupTiming.Mark("window.titlebar.drag-region.end");
            var caption = AppWindow.TitleBar;
            if (caption.PreferredHeightOption != Microsoft.UI.Windowing.TitleBarHeightOption.Standard)
            {
                caption.PreferredHeightOption = Microsoft.UI.Windowing.TitleBarHeightOption.Standard;
                StartupTiming.Mark("window.titlebar.height.applied");
            }
            StartupTiming.Mark("window.titlebar.height.end");
            caption.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
            caption.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
            caption.ButtonForegroundColor = Microsoft.UI.Colors.White;
            caption.ButtonInactiveForegroundColor = Microsoft.UI.Colors.Gray;
            caption.ButtonHoverBackgroundColor = Microsoft.UI.ColorHelper.FromArgb(255, 55, 55, 55);
            caption.ButtonHoverForegroundColor = Microsoft.UI.Colors.White;
            caption.ButtonPressedBackgroundColor = Microsoft.UI.ColorHelper.FromArgb(255, 70, 70, 70);
            caption.ButtonPressedForegroundColor = Microsoft.UI.Colors.White;
        }
        else
        {
            // WinUI's default native title bar is already enabled. Do not request a style update.
            AppTitleBar.Visibility = Visibility.Collapsed;
            StartupTiming.Mark("window.titlebar.native-test");
            ApplyNativeTitleBarColors();
        }
        StartupTiming.Mark("window.titlebar.end");
        LeftPane.FavoriteRequested += (_, path) => SharedTree.AddFavoritePath(path);
        SharedTree.AddLocationCommands = (menu, path) => ActivePane.AddSidebarCommands(menu, path);
        RightPane.FavoriteRequested += (_, path) => SharedTree.AddFavoritePath(path);
        LeftPane.TabsChanged += (_, _) => SaveSession();
        RightPane.TabsChanged += (_, _) => SaveSession();
        Title = "DirTrail";
        StartupTiming.Mark("window.icon.begin");
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "DirTrail.ico"));
        StartupTiming.Mark("window.icon.end");
        LeftPane.AddressCommandHandler = input => HandleAddressCommandAsync(LeftPane, input);
        RightPane.AddressCommandHandler = input => HandleAddressCommandAsync(RightPane, input);
        LeftPane.OtherPane = RightPane;
        RightPane.OtherPane = LeftPane;
        void FirstLoading(FrameworkElement sender, object args)
        {
            WindowRoot.Loading -= FirstLoading;
            StartupTiming.Mark("window.loading.first");
        }
        void FirstLayoutUpdated(object? sender, object args)
        {
            WindowRoot.LayoutUpdated -= FirstLayoutUpdated;
            StartupTiming.Mark("window.layout-updated.first");
        }
        WindowRoot.Loading += FirstLoading;
        WindowRoot.LayoutUpdated += FirstLayoutUpdated;
        WindowRoot.Loaded += Startup_Loaded;
        AppWindow.Closing += Window_Closing;
        WindowRoot.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(Window_PointerPressed), true);
        // Diagnostic only: capture a focus transition before GotFocus changes the active pane.
        WindowRoot.GettingFocus += (_, e) => LogFocusTransition("getting", e.OldFocusedElement, e.NewFocusedElement,
            e.FocusState.ToString(), e.InputDevice.ToString());
        WindowRoot.LosingFocus += (_, e) => LogFocusTransition("losing", e.OldFocusedElement, e.NewFocusedElement,
            e.FocusState.ToString(), e.InputDevice.ToString());
        SharedTree.RecycleBinRequested += RecycleBin_Requested;
        SharedTree.IsRecycleBinOpen = () => ActivePane.IsRecycleBinOpen;
        StartupTiming.Mark("window.native-hooks.begin");
        LeftPane.OwnerWindowHandle = RightPane.OwnerWindowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _sessionEndMonitor = new Services.SessionEndMonitor(LeftPane.OwnerWindowHandle, OnSessionEnd);
        _resizeBorder = new Services.WindowResizeBorder(LeftPane.OwnerWindowHandle);
        _resizeBorder.DevicesChanged = () => DispatcherQueue.TryEnqueue(() => SharedTree.NotifyDrivesChanged());
        _resizeBorder.MinimizedSizeChanged = ObserveRestoreSize;
        StartupTiming.Mark("window.native-hooks.end");
        LeftPane.FilesCopied += RefreshCopiedLocation;
        RightPane.FilesCopied += RefreshCopiedLocation;
        LeftPane.RevealInTreeRequested += (_, _) => RevealPaneInTree(true);
        RightPane.RevealInTreeRequested += (_, _) => RevealPaneInTree(false);
        Activated += MainWindow_Activated;
        Closed += MainWindow_Closed;
        LeftPane.Activated += (sender, args) => Activate(true);
        RightPane.Activated += (sender, args) => Activate(false);
        LeftPane.ClosePaneRequested += LeftPane_CloseRequested;
        RightPane.ClosePaneRequested += RightPane_CloseRequested;
        LeftPane.CurrentPathChanged += (sender, path) => { if (_leftActive) SharedTree.FollowPath(path); SaveSession(); };
        RightPane.CurrentPathChanged += (sender, path) => { if (!_leftActive) SharedTree.FollowPath(path); SaveSession(); };
        LeftPane.LocationVisited += (_, path) => RecordLocationVisit(path);
        RightPane.LocationVisited += (_, path) => RecordLocationVisit(path);
        LeftPane.CommandStateChanged += (_, _) => QueueCommandUpdate();
        RightPane.CommandStateChanged += (_, _) => QueueCommandUpdate();
        StartupTiming.Mark("window.clipboard.begin");
        Clipboard.ContentChanged += Clipboard_Changed;
        Services.CutSelection.Changed += RefreshCutAppearance;
        RefreshClipboardState();
        StartupTiming.Mark("window.clipboard.end");
        Activate(true);
        StartupTiming.Mark("window.constructor.end");
    }

    // Keep the native caption and caption buttons; change only its colors via DWM.
    private void ApplyNativeTitleBarColors()
    {
        const uint DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        const uint DWMWA_CAPTION_COLOR = 35;
        const uint DWMWA_TEXT_COLOR = 36;
        StartupTiming.Mark("window.titlebar.native-colors.begin");
        IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        uint dark = 1, black = 0x000000, white = 0x00FFFFFF;
        int darkResult = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(uint));
        int backgroundResult = DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref black, sizeof(uint));
        int textResult = DwmSetWindowAttribute(hwnd, DWMWA_TEXT_COLOR, ref white, sizeof(uint));
        StartupTiming.Mark("window.titlebar.native-colors.end");
        // A rejected color attribute must not prevent the window from opening.
        if (darkResult < 0 || backgroundResult < 0 || textResult < 0)
            Services.AppLog.Write("titlebar", $"DWM colors: dark=0x{darkResult:X8} background=0x{backgroundResult:X8} text=0x{textResult:X8}");
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, uint attribute, ref uint value, uint attributeSize);

    // Diagnostic only: identify the actual focused control and its visual ancestry.
    private string DescribeFocusElement(object? element)
    {
        if (element is not DependencyObject root) return element?.GetType().Name ?? "null";
        var parts = new System.Collections.Generic.List<string>();
        string owner = "outside";
        int depth = 0;
        for (DependencyObject? node = root; node is not null && depth < 18; node = VisualTreeHelper.GetParent(node), depth++)
        {
            if (ReferenceEquals(node, root) || node is Button or ListViewItem or ListViewHeaderItem or TabViewItem or ListView or ScrollViewer or Views.FilePane)
            {
                string type = node.GetType().Name;
                string name = (node as FrameworkElement)?.Name ?? "";
                string automationId = AutomationProperties.GetAutomationId(node);
                string state = node is UIElement ui ? ui.FocusState.ToString() : "n/a";
                parts.Add($"{type}[name={name},aid={automationId},state={state}]");
            }
            if (ReferenceEquals(node, LeftPane)) { owner = "left"; break; }
            if (ReferenceEquals(node, RightPane)) { owner = "right"; break; }
        }
        return $"owner={owner} depth={depth} chain={string.Join(" > ", parts)}";
    }

    private void LogFocusTransition(string stage, object? oldElement, object? newElement,
        string focusState, string inputDevice)
    {
        if (!Services.AppLog.DetailedLogging) return;
        Services.AppLog.Write("group-focus", $"stage=window-{stage} active={(_leftActive ? "left" : "right")} " +
            $"old=({DescribeFocusElement(oldElement)}) new=({DescribeFocusElement(newElement)}) " +
            $"state={focusState} input={inputDevice}");
    }

    private void MainWindow_Activated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated)
        {
            long restoreId = ObserveRestoreActivation();
            MeasureRestoreRefresh(restoreId, "drives", SharedTree.RefreshDrivesAsync);
            if (_sessionReady && _preferences.ZoxideEnabled)
                MeasureRestoreRefresh(restoreId, "zoxide", RefreshZoxideHistoryAsync);
        }
        // Explicit diagnostic mode keeps the native test window out of normal startup.
        if (_oleDiagnostic is not null) return;
        var arguments = Environment.GetCommandLineArgs();
        bool ole = Array.Exists(arguments, arg => arg == "--drop-diagnostic=ole");
        bool legacy = Array.Exists(arguments, arg => arg == "--drop-diagnostic=legacy");
        if (!ole && !legacy) return;
        _oleDiagnostic = new Services.OleDropDiagnostic(ole);
        _oleDiagnostic.Initialize(WinRT.Interop.WindowNative.GetWindowHandle(this));
    }

    private async void RefreshCopiedLocation(object? sender, string path)
    {
        if (Services.PortableLocation.IsPortable(path))
        {
            // Device queries share one native work slot; refresh the two views in order.
            await LeftPane.RefreshAfterCopyAsync(path);
            await RightPane.RefreshAfterCopyAsync(path);
        }
        else await System.Threading.Tasks.Task.WhenAll(LeftPane.RefreshAfterCopyAsync(path), RightPane.RefreshAfterCopyAsync(path));
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        DisposeFileDialogIntegration();
        DisposeExplorerTakeover();
        _forceCloseSettings?.Invoke();
        CompositionTarget.Rendering -= RestoreRendering;
        StopTrayRestoreRendering();
        ++_previewVersion; SharedPreview.Clear();
        Services.ShellProperties.Shutdown();
        _sessionEndMonitor?.Dispose();
        _sessionEndMonitor = null;
        _tray?.Dispose();
        _tray = null;
        _oleReceiver?.Dispose();
        _oleReceiver = null;
        _resizeBorder?.Dispose();
        _resizeBorder = null;
        Clipboard.ContentChanged -= Clipboard_Changed;
        Services.CutSelection.Changed -= RefreshCutAppearance;
        _oleDiagnostic?.Dispose();
        _oleDiagnostic = null;
    }

    private void Activate(bool left)
    {
        if (!_dualPane && left != _leftActive) return;
        if (Services.AppLog.DetailedLogging && left != _leftActive)
        {
            var focus = WindowRoot.XamlRoot is null ? null : FocusManager.GetFocusedElement(WindowRoot.XamlRoot);
            Services.AppLog.Write("focus-detail", $"active-pane from={(_leftActive ? "left" : "right")} to={(left ? "left" : "right")} focus={focus?.GetType().Name}:{(focus as FrameworkElement)?.Name} caller={new System.Diagnostics.StackTrace(1, false)}");
        }
        _leftActive = left;
        var accent = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 55, 145, 225));
        var normal = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 100, 100, 100));
        LeftBorder.BorderBrush = left ? accent : normal;
        RightBorder.BorderBrush = left ? normal : accent;
        LeftPane.SetActive(left);
        RightPane.SetActive(!left);
        LeftBorder.BorderThickness = new Thickness(left ? 3 : 1);
        LeftBorder.Padding = new Thickness(left ? 0 : 2);
        RightBorder.BorderThickness = new Thickness(left ? 1 : 3);
        RightBorder.Padding = new Thickness(left ? 2 : 0);
        SharedTree.SetActivePane(left, left ? LeftPane.CurrentPath : RightPane.CurrentPath);
        UpdateCommands();
        SaveSession();
    }

    private void Tree_NavigateRequested(object sender, string path)
    {
        if (_leftActive) LeftPane.NavigateTo(path);
        else RightPane.NavigateTo(path);
    }

    private void SwitchPane_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!_dualPane) { args.Handled = true; return; }
        Activate(!_leftActive);
        ActivePane.FocusFileList();
        args.Handled = true;
    }

    private Views.FilePane ActivePane => _leftActive ? LeftPane : RightPane;
    private void Window_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        // FilePane handles its own side buttons. Elsewhere, include events handled by
        // controls such as the sidebar so the active pane still receives navigation.
        for (var source = e.OriginalSource as DependencyObject; source is not null; source = VisualTreeHelper.GetParent(source))
            if (source is Views.FilePane) return;
        var kind = e.GetCurrentPoint(WindowRoot).Properties.PointerUpdateKind;
        if (kind == Microsoft.UI.Input.PointerUpdateKind.XButton1Pressed) { ActivePane.GoBack(); e.Handled = true; }
        else if (kind == Microsoft.UI.Input.PointerUpdateKind.XButton2Pressed) { ActivePane.GoForward(); e.Handled = true; }
    }
    private void NavigateBack_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { ActivePane.GoBack(); args.Handled = true; }
    private void NavigateForward_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { ActivePane.GoForward(); args.Handled = true; }
    private void NavigateUp_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { ActivePane.GoUp(); args.Handled = true; }
    private void Refresh_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { ActivePane.RefreshLocation(); args.Handled = true; }
    private void Address_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { ActivePane.FocusAddress(); args.Handled = true; }
}
