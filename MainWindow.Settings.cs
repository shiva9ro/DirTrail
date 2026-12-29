using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using DirTrail.Services;

namespace DirTrail;

public sealed partial class MainWindow
{
    private readonly AppPreferencesStore _preferencesStore = new(Path.Combine(AppDataPaths.DirectoryPath, "settings.json"));
    private AppPreferences _preferences = new();
    private StartupDirectoryRead? _leftStartupRead, _rightStartupRead;
    private bool _startupStarted, _sessionReady, _settingsWritable, _closing, _allowClose;
    private Task _lastSave = Task.CompletedTask;
    private bool _dialogOpen;
    private Window? _settingsWindow;
    private bool _settingsOpening;
    private Func<Task<bool>>? _closeSettingsAsync;
    private Action? _forceCloseSettings;
    private Action<string>? _selectSettingsCategory;
    private readonly CancellationTokenSource _zoxideShutdown = new();
    private Task _zoxideWrites = Task.CompletedTask;
    private int _zoxideHistoryRequest;

    private async void RecordLocationVisit(string path)
    {
        bool sync = _sessionReady && _preferences.ZoxideRecordVisits;
        string executable = _preferences.ZoxidePath;
        if (!_preferences.RecordHistory || HistoryPreferences.IsExcluded(path, _preferences.HistoryExcludedPaths)) return;
        bool saved = await SharedTree.RecordVisitAsync(path);
        ZoxideService.Log($"visit path={path} localSaved={saved} recordEnabled={sync} closing={_closing} exe={executable}");
        if (NetworkShares.IsServer(path)) return;
        if (saved && sync && !_closing)
            _zoxideWrites = AddZoxideVisitAsync(_zoxideWrites, executable, path);
    }

    private async Task AddZoxideVisitAsync(Task previous, string executable, string path)
    {
        await previous;
        try { await new ZoxideService(SearchTools.ResolveBundled("zoxide", executable) ?? "", PowerShellZoxideProfile.DataDirectory).AddAsync(path, _zoxideShutdown.Token); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("zoxide add: " + ex.Message); }
    }

    private async Task RefreshZoxideHistoryAsync()
    {
        ZoxideService.Log($"history enabled={_preferences.ZoxideEnabled} recordVisits={_preferences.ZoxideRecordVisits} exe={_preferences.ZoxidePath}");
        int request = ++_zoxideHistoryRequest;
        if (!_preferences.ZoxideEnabled) { SharedTree.SetExternalHistory(Array.Empty<string>()); return; }
        try
        {
            var paths = await new ZoxideService(ZoxideExecutable(), PowerShellZoxideProfile.DataDirectory).QueryAsync(_zoxideShutdown.Token);
            if (request == _zoxideHistoryRequest && !_closing) SharedTree.SetExternalHistory(paths);
        }
        catch (Exception ex) { ZoxideService.Log("history failed: " + ex.Message); }
    }

    private void ApplyMenuSettings()
    {
        AppLog.Configure(_preferences.LogRetentionDays, _preferences.DetailedLogging);
        FolderViewSettingsStore.Remember = _preferences.RememberFolderViews;
        DirTrail.Models.FileItem.ShowExtensions = _preferences.ShowFileExtensions;
        LeftPane.RefreshFileNames(); RightPane.RefreshFileNames();
        OperationCenter.ApplyRetention(_preferences.CompletedOperationLimit);
        LeftPane.PinnedLegacyVerbs = RightPane.PinnedLegacyVerbs = _preferences.PinnedLegacyVerbs;
        LeftPane.PinnedLegacyLabels = RightPane.PinnedLegacyLabels = new System.Collections.Generic.Dictionary<string, string>(
            _preferences.PinnedLegacyLabels, StringComparer.OrdinalIgnoreCase);
        LeftPane.ContextMenuCommands = RightPane.ContextMenuCommands = _preferences.ContextMenuCommands;
        LeftPane.NewItemOrder = RightPane.NewItemOrder = _preferences.NewItemOrder;
        LeftPane.HiddenModernCommands = RightPane.HiddenModernCommands = _preferences.HiddenModernCommands;
        LeftPane.ModernCommandOrder = RightPane.ModernCommandOrder = _preferences.ModernCommandOrder;
        LeftPane.ShowLegacyShellMenu = RightPane.ShowLegacyShellMenu = _preferences.ShowLegacyShellMenu;
        LeftPane.ShowModernShellMenu = RightPane.ShowModernShellMenu = _preferences.ShowModernShellMenu;
    }

    private void ReportError(string title, Exception error, bool hasFailureHeadline = true)
    {
        OperationCenter.ReportFailure(title, UiText.ErrorMessage(error.Message), error, hasFailureHeadline);
    }

    private async void Startup_Loaded(object sender, RoutedEventArgs e)
    {
        if (_startupStarted) return;
        _startupStarted = true;
        StartupTiming.Mark("loaded.begin");
        WindowRoot.IsHitTestVisible = false;
        LeftPane.IsEnabled = RightPane.IsEnabled = SharedTree.IsEnabled = SharedCommands.IsEnabled = false;
        bool startupCompleted = false;
        try
        {
            AppLog.Configure(_preferences.LogRetentionDays, _preferences.DetailedLogging);
            FolderViewSettingsStore.Remember = _preferences.RememberFolderViews;
            DirTrail.Models.FileItem.ShowExtensions = _preferences.ShowFileExtensions;
            SharedTree.RemoveSharedHistory = async paths =>
            {
                var previous = _zoxideWrites;
                async Task RemoveAsync()
                {
                    await previous;
                    var service = new ZoxideService(ZoxideExecutable(), PowerShellZoxideProfile.DataDirectory);
                    var existing = (await service.QueryAsync(_zoxideShutdown.Token)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach (string path in paths.Where(existing.Contains)) await service.RemoveAsync(path, _zoxideShutdown.Token);
                }
                var removal = RemoveAsync();
                _zoxideWrites = removal.ContinueWith(_ => { }, TaskScheduler.Default);
                await removal;
                await RefreshZoxideHistoryAsync();
            };
            StartupTiming.Mark("loaded.history.begin");
            await SharedTree.ConfigureHistoryAsync(_preferences.HistoryLimit);
            StartupTiming.Mark("loaded.history.end");
            SharedTree.ConfigureHome(_preferences.HomeFolders);
            StartupTiming.Mark("loaded.sidebar.end");
            async Task InitializePaneAsync(Views.FilePane pane, string path, StartupDirectoryRead? read, string phase)
            {
                StartupTiming.Mark(phase + ".begin");
                try { await pane.InitializeLocationAsync(path, read); }
                finally
                {
                    StartupTiming.Mark(phase + ".prefetch." + (read?.Outcome ?? "skipped"));
                    StartupTiming.Mark(phase + ".end");
                }
            }
            await Task.WhenAll(InitializePaneAsync(LeftPane, _preferences.StartPath(true), _leftStartupRead, "loaded.left"),
                InitializePaneAsync(RightPane, _preferences.StartPath(false), _rightStartupRead, "loaded.right"));
            StartupTiming.Mark("loaded.panes.end");
            if (_closing) return;
            if (_preferences.RestoreSession)
            {
                StartupTiming.Mark("loaded.tabs.left.begin");
                await LeftPane.RestoreTabsAsync(_preferences.LeftTabs);
                StartupTiming.Mark("loaded.tabs.left.end");
                await RightPane.RestoreTabsAsync(_preferences.RightTabs);
                StartupTiming.Mark("loaded.tabs.right.end");
            }
            // Refresh the saved active pane after the folder and tab state is
            // restored. The layout itself was applied before window activation.
            StartupTiming.Mark("loaded.active-pane.begin");
            Activate(!_preferences.RestoreSession || _preferences.LeftActive);
            StartupTiming.Mark("loaded.active-pane.end");

            _sessionReady = true;
            ApplyFileDialogHotkey(false);
            ApplyExplorerTakeover(false);
            StartupTiming.Mark("loaded.shell-integration.end");
            if (ShellRegistration.SupportsMenu)
                _ = Task.Run(() =>
                {
                    try { PowerShellZoxideProfile.Refresh(); }
                    catch (Exception ex) { AppLog.Write("zoxide", $"PowerShell executable refresh failed: {ex.GetType().Name}"); }
                });
            InitializeNativeDrop();
            StartupTiming.Mark("loaded.drop.end");
            ApplyMenuSettings();
            StartupTiming.Mark("loaded.menu.end");
            _ = RefreshZoxideHistoryAsync();
            StartupTiming.Mark("loaded.zoxide-dispatched");
            startupCompleted = true;
        }
        finally
        {
            _leftStartupRead?.Dispose(); _leftStartupRead = null;
            _rightStartupRead?.Dispose(); _rightStartupRead = null;
            WindowRoot.IsHitTestVisible = true;
            LeftPane.IsEnabled = RightPane.IsEnabled = SharedTree.IsEnabled = SharedCommands.IsEnabled = true;
            StartupTiming.Mark("loaded.ui-enabled");
            // Disabling the initially focused command bar can move keyboard focus
            // to the status center. Return it to the active list only on startup
            // and only while this window remains in the foreground.
            if (startupCompleted && !_closing && !_background &&
                StatusCenterButton.FocusState == FocusState.Keyboard &&
                GetForegroundWindow() == WinRT.Interop.WindowNative.GetWindowHandle(this))
            {
                ActivePane.FocusFileList();
                // An empty list may require its existing scroll-view focus fallback.
                if (StatusCenterButton.FocusState != FocusState.Unfocused)
                    ActivePane.TryFocusFileListRegion();
            }
            StartupTiming.CompleteUi(startupCompleted && !_closing);
        }
        if (!_closing && _sessionReady)
        {
            LeftPane.StartPendingNetworkRestore();
            RightPane.StartPendingNetworkRestore();
        }
    }

    private void SaveSession()
    {
        if (_background || LeftPane.IsTabSwitching || RightPane.IsTabSwitching) return;
        if (!_sessionReady || !_settingsWritable || _closing) return;
        var next = _preferences with { LastLeft = LeftPane.SessionPath, LastRight = RightPane.SessionPath, LeftActive = _leftActive, DualPane = _dualPane,
            LeftTabs = LeftPane.ExportTabs(), RightTabs = RightPane.ExportTabs() };
        if (next == _preferences) return;
        _preferences = next;
        _lastSave = PersistPreferencesAsync(_preferences);
    }

    private async Task PersistPreferencesAsync(AppPreferences snapshot)
    {
        try { await _preferencesStore.SaveAsync(snapshot); }
        catch (Exception ex) { ReportError(UiText.Get("SettingsSaveFailed"), ex); }
    }

    private async void Window_Closing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        if (_allowClose) return;
        args.Cancel = true;
        AppLog.Write("lifetime", $"window-close endingSession={_endingSession} forceExit={_forceExit} background={_background}");
        if (_endingSession) return; // Wait for confirmation/cancellation of the system request.
        await CloseOrBackgroundAsync();
    }

    private async Task CloseOrBackgroundAsync()
    {
        if (_allowClose || _endingSession) return;
        if (_nativeDropRunning || _localDragSource is not null || OleFileSender.IsRunning) { _forceExit = false; return; }
        if (_closing || _dialogOpen) { _forceExit = false; return; }
        if (_settingsOpening) { _forceExit = false; return; }
        if (_closeSettingsAsync is { } closeSettings && !await closeSettings()) { _forceExit = false; return; }
        if (!_forceExit && _preferences.LeaveAppRunning && _sessionReady && EnterBackground()) return;
        try { if (!await ConfirmExitAsync()) { _forceExit = false; return; } }
        catch (Exception ex) { _forceExit = false; AppLog.Write("lifetime", "exit confirmation failed", ex); return; }
        SaveSession();
        if (!_background) SaveWindowPlacement();
        _closing = true;
        DisposeExplorerTakeover();
        _zoxideShutdown.Cancel();
        _cancelSearch?.Invoke();
        await _lastSave;
        await _zoxideWrites;
        _allowClose = true;
        Close();
    }

    private async void Settings_Click(object sender, RoutedEventArgs e) => await ShowSettingsAsync();

    private async Task ShowSettingsAsync(string initialCategory = "起動")
    {
        if (_settingsOpening) return;
        if (_settingsWindow is { } existing)
        {
            if (existing.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter &&
                presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized) presenter.Restore();
            _selectSettingsCategory?.Invoke(initialCategory);
            existing.Activate();
            return;
        }
        if (_settingsOpening || _dialogOpen || !_sessionReady || _closing) return;
        _settingsOpening = true;
        var settingsWindow = new Window { Title = "DirTrail — " + UiText.Get("Settings") };
        _settingsWindow = settingsWindow;
        _forceCloseSettings = () => settingsWindow.Close();
        var settingsClosed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        settingsWindow.Closed += (_, _) =>
        {
            if (ReferenceEquals(_settingsWindow, settingsWindow))
            {
                _settingsWindow = null; _settingsOpening = false;
                _closeSettingsAsync = null; _forceCloseSettings = null; _selectSettingsCategory = null;
            }
            settingsClosed.TrySetResult(true);
        };
        try
        {
            Action refreshSettingsHooks = () => { };
            Func<Action> refreshDiscoveredSettings = () => () => { };
            Func<Button, Task<bool>> confirmSettingsReset = _ => Task.FromResult(false);
            var language = new ComboBox { Header = UiText.Get("Language"), ItemsSource = new[] { UiText.Get("LanguageSystem"), "日本語", "English" },
                SelectedIndex = _preferences.UiLanguage == "ja" ? 1 : _preferences.UiLanguage == "en" ? 2 : 0 };
            var restore = new ToggleSwitch { Header = UiText.Get("RestoreSession"), IsOn = _preferences.RestoreSession };
            var leaveRunning = new ToggleSwitch { Header = UiText.Get("LeaveRunning"), IsOn = _preferences.LeaveAppRunning };
            var restoreWindow = new ToggleSwitch { Header = UiText.Get("RestoreWindow"), IsOn = _preferences.RestoreWindow };
            var left = new TextBox { Header = UiText.Get("StartLeft"), Text = _preferences.LeftStart };
            var right = new TextBox { Header = UiText.Get("StartRight"), Text = _preferences.RightStart };
            void UpdateStarts() { left.IsEnabled = right.IsEnabled = !restore.IsOn; }
            restore.Toggled += (_, _) => UpdateStarts();
            UpdateStarts();
            var contentExclusions = new TextBox { Header = UiText.Get("SearchExcluded"), Text = _preferences.ContentSearchExcludedExtensions, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
            var resetContentExclusions = new Button { Content = UiText.Get("SearchExcludedReset") };
            var searchAllocations = new[] { UiText.Get("SearchAllocationDocuments"), UiText.Get("SearchAllocationText") };
            (ComboBox Parallelism, RadioButtons Allocation) AddSearchSettings(StackPanel parent, string parallelismKey, string allocationKey, int value, bool preferRipgrep)
            {
                var parallelism = new ComboBox
                {
                    Header = UiText.Get(parallelismKey),
                    ItemsSource = new[] { 4, 8, 12 },
                    SelectedItem = SearchOptions.NormalizeSearchParallelism(value),
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                var allocation = new RadioButtons
                {
                    Header = UiText.Get(allocationKey),
                    ItemsSource = searchAllocations,
                    SelectedIndex = preferRipgrep ? 1 : 0,
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                var summary = new TextBlock { TextWrapping = TextWrapping.Wrap };
                void UpdateSummary()
                {
                    int total = (int)parallelism.SelectedItem;
                    int rg = SearchOptions.GetRipgrepThreads(total, allocation.SelectedIndex == 1);
                    summary.Text = UiText.Format("SearchAllocationSummary", rg, total - rg);
                }
                parallelism.SelectionChanged += (_, _) => UpdateSummary();
                allocation.SelectionChanged += (_, _) => UpdateSummary();
                UpdateSummary();
                parent.Children.Add(parallelism);
                parent.Children.Add(allocation);
                parent.Children.Add(summary);
                return (parallelism, allocation);
            }
            var searchTimeout = new NumberBox { Header = UiText.Get("SearchTimeout"), Minimum = 1, Maximum = 3600, Value = _preferences.SearchTimeoutSeconds };
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
            Action<string> selectCategory = _ => { };
            bool legacyZoxideMode = _preferences.ZoxideEnabled != _preferences.ZoxideRecordVisits;
            var zoxide = new ToggleSwitch
            {
                Header = UiText.Get("ZoxideSharing"),
                IsOn = _preferences.ZoxideEnabled && _preferences.ZoxideRecordVisits
            };
            var recordHistory = new ToggleSwitch { Header = UiText.Get("RecordVisits"), IsOn = _preferences.RecordHistory };
            var historyLimit = new NumberBox { Header = UiText.Get("HistoryLimit"), Minimum = 100, Maximum = 10000, Value = _preferences.HistoryLimit, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
            var excludedHistory = new TextBox { Header = UiText.Get("HistoryExclude"), AcceptsReturn = true, Text = _preferences.HistoryExcludedPaths, MinHeight = 80 };
            var rememberViews = new ToggleSwitch { Header = UiText.Get("RememberView"), IsOn = _preferences.RememberFolderViews };
            var extensions = new ToggleSwitch { Header = UiText.Get("ShowExtensions"), IsOn = _preferences.ShowFileExtensions };
            var hidden = new ToggleSwitch { Header = UiText.Get("SettingsShowHidden"), IsOn = LeftPane.ShowHidden && RightPane.ShowHidden };
            var system = new ToggleSwitch { Header = UiText.Get("SettingsShowSystem"), IsOn = LeftPane.ShowSystem && RightPane.ShowSystem };
            var completedLimit = new NumberBox { Header = UiText.Get("CompletedLimit"), Minimum = 5, Maximum = 100, Value = _preferences.CompletedOperationLimit, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
            var powershellPath = new TextBox { Header = UiText.Get("ToolPowerShell"), Text = _preferences.PowerShellPath };
            var displayPanel = new StackPanel { Spacing = 12 };
            displayPanel.Children.Add(new TextBlock { Text = UiText.Get("SettingsAllPanes"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            displayPanel.Children.Add(extensions); displayPanel.Children.Add(rememberViews);
            displayPanel.Children.Add(hidden); displayPanel.Children.Add(system);
            var paneVisibilityNote = new TextBlock { TextWrapping = TextWrapping.Wrap };
            displayPanel.Children.Add(paneVisibilityNote);
            displayPanel.Children.Add(new TextBlock { Text = UiText.Get("Operations"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            displayPanel.Children.Add(completedLimit);
            displayPanel.Children.Add(new TextBlock { Text = UiText.Get("CompletionHelp"), TextWrapping = TextWrapping.Wrap });
            var terminalPanel = new StackPanel { Spacing = 12 };
            terminalPanel.Children.Add(new TextBlock { Text = UiText.Get("TerminalHelp"), TextWrapping = TextWrapping.Wrap });
            terminalPanel.Children.Add(powershellPath);
            var pickedPathHandlers = new System.Collections.Generic.Dictionary<TextBox, Func<Task>>();
            Task CommitPickedPath(TextBox input) => pickedPathHandlers.TryGetValue(input, out var save) ? save() : Task.CompletedTask;
            bool pickingFolderApp = false;
            AddBrowse(terminalPanel, powershellPath, false, () => CommitPickedPath(powershellPath));
            RadioButtons AddToolStatus(StackPanel parent, TextBox input, Func<string?> find, string? automatic = null, string? checkId = null)
            {
                var mode = new RadioButtons { Header = UiText.Get("SettingsExecutableSource"), ItemsSource = new[] { UiText.Get("AutoDetect"), UiText.Get("SpecifiedPath") }, SelectedIndex = string.IsNullOrWhiteSpace(input.Text) ? 0 : 1 };
                parent.Children.Insert(Math.Max(0, parent.Children.IndexOf(input)), mode);
                input.IsEnabled = mode.SelectedIndex == 1;
                string customPath = input.Text;
                mode.SelectionChanged += (_, _) => {
                    if (mode.SelectedIndex == 0) { customPath = input.Text; input.Text = ""; }
                    else input.Text = customPath;
                    input.IsEnabled = mode.SelectedIndex == 1;
                };
                input.PlaceholderText = UiText.Get("ToolFullPath");
                parent.Children.Add(new TextBlock { Text = automatic ?? UiText.Get("AutomaticToolHelp"), TextWrapping = TextWrapping.Wrap });
                var state = new TextBlock { TextWrapping = TextWrapping.Wrap };
                var check = new Button { Content = UiText.Get("CheckExecutable") };
                if (checkId is not null)
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(check, checkId);
                int version = 0;
                async Task Update()
                {
                    int current = ++version;
                    string configured = input.Text.Trim().Trim('"');
                    state.Text = UiText.Get("Checking");
                    try
                    {
                        string? resolved = await Task.Run(() => configured.Length == 0 ? find() : configured);
                        bool exists = resolved is not null && await Task.Run(() => File.Exists(resolved));
                        if (current != version) return;
                        string source = configured.Length == 0 ? UiText.Get("AutoDetect") : UiText.Get("SpecifiedPath");
                        state.Text = exists ? source + ": " + resolved : source + UiText.Get("ToolNotFoundSuffix");
                    }
                    catch (Exception ex) { if (current == version) state.Text = UiText.Get("CheckFailedPrefix") + UiText.ErrorMessage(ex.Message); }
                }
                check.Click += async (_, _) => await Update();
                input.TextChanged += (_, _) => { ++version; state.Text = UiText.Get("PathChanged"); };
                parent.Children.Add(state); parent.Children.Add(check);
                _ = Update();
                return mode;
            }
            var powershellMode = AddToolStatus(terminalPanel, powershellPath, () => ShellLauncher.FindPowerShell());
            var folderAppPanel = new StackPanel { Spacing = 12 };
            var appInputs = new StackPanel { Spacing = 12 };
            var folderAppName = new TextBox { Header = UiText.Get("DisplayName"), Text = _preferences.FolderAppName };
            var folderAppPath = new TextBox { Header = UiText.Get("ExecutablePath"), Text = _preferences.FolderAppPath };
            var folderAppArguments = new TextBox { Header = UiText.Get("LaunchArguments"), Text = _preferences.FolderAppArguments, PlaceholderText = UiText.Get("ArgsExample") };
            folderAppPanel.Children.Add(new TextBlock { Text = UiText.Get("FolderAppHelp"), TextWrapping = TextWrapping.Wrap });
            appInputs.Children.Add(folderAppName);
            appInputs.Children.Add(folderAppPath);
            AddBrowse(appInputs, folderAppPath, false, () => CommitPickedPath(folderAppPath), active => pickingFolderApp = active, "Settings.ExternalApp.Browse");
            AddToolStatus(appInputs, folderAppPath, FolderAppLauncher.FindVSCode, UiText.Get("FolderAppDetection"), "Settings.ExternalApp.CheckExecutable");
            appInputs.Children.Add(folderAppArguments);
            appInputs.Children.Add(new TextBlock { Text = UiText.Get("FolderAppArgs"), TextWrapping = TextWrapping.Wrap });
            folderAppPanel.Children.Add(appInputs);
            var panel = new StackPanel { Spacing = 12 };
            var generalPanel = panel;
            var homeOptions = HomeFolders.Get().Select(entry => new CheckBox {
                Content = entry.Name, Tag = entry.Flag, IsChecked = (_preferences.HomeFolders & entry.Flag) != 0 }).ToArray();
            displayPanel.Children.Add(new TextBlock { Text = UiText.Get("HomeFolders"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            var homeChoices = new StackPanel { Spacing = 12 };
            foreach (var option in homeOptions) homeChoices.Children.Add(option);
            displayPanel.Children.Add(homeChoices);
            displayPanel.Children.Add(new TextBlock { Text = UiText.Get("HomeImportHelp"), TextWrapping = TextWrapping.Wrap });
            var searchPanel = new StackPanel { Spacing = 12 };
            var historyPanel = new StackPanel { Spacing = 12 };
            var menuPanel = new StackPanel { Spacing = 12 };
            var extensionPanel = new StackPanel { Spacing = 12 };
            var legacy = new ToggleSwitch { Header = UiText.Get("LegacyMenuSetting"), IsOn = _preferences.ShowLegacyShellMenu };
            var modern = new ToggleSwitch { Header = UiText.Get("ModernMenuSetting"), IsOn = _preferences.ShowModernShellMenu };
            panel.Children.Add(language);
            panel.Children.Add(new TextBlock { Text = UiText.Get("LanguageRestart"), TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(leaveRunning);
            panel.Children.Add(restoreWindow);
            panel.Children.Add(new TextBlock { Text = UiText.Get("DefaultWindowHelp"), TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(restore); panel.Children.Add(left); AddBrowse(panel, left, true, () => CommitPickedPath(left)); panel.Children.Add(right); AddBrowse(panel, right, true, () => CommitPickedPath(right));
            searchPanel.Children.Add(new TextBlock { Text = UiText.Get("SearchSettingsHelp"), TextWrapping = TextWrapping.Wrap });
            var searchAdvanced = new StackPanel { Spacing = 12 };
            searchAdvanced.Children.Add(new TextBlock { Text = UiText.Get("SearchParallelHelp"), TextWrapping = TextWrapping.Wrap });
            var (localParallelism, localSearchAllocation) = AddSearchSettings(searchAdvanced, "LocalSearchParallelism", "LocalSearchAllocation", _preferences.LocalSearchParallelism, _preferences.LocalSearchPreferRipgrep);
            var (networkParallelism, networkSearchAllocation) = AddSearchSettings(searchAdvanced, "NetworkSearchParallelism", "NetworkSearchAllocation", _preferences.NetworkSearchParallelism, _preferences.NetworkSearchPreferRipgrep);
            searchPanel.Children.Add(searchTimeout);
            searchPanel.Children.Add(new Expander { Header = UiText.Get("SettingsAdvanced"), Content = searchAdvanced, HorizontalAlignment = HorizontalAlignment.Stretch });
            searchPanel.Children.Add(contentExclusions);
            searchPanel.Children.Add(resetContentExclusions);
            searchPanel.Children.Add(new TextBlock { Text = UiText.Get("SearchExcludeHelp"), TextWrapping = TextWrapping.Wrap });
            historyPanel.Children.Add(new TextBlock { Text = UiText.Get("SettingsHistoryRecording"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            historyPanel.Children.Add(recordHistory); historyPanel.Children.Add(historyLimit); historyPanel.Children.Add(excludedHistory);
            historyPanel.Children.Add(new TextBlock { Text = UiText.Get("HistoryRetentionHelp"), TextWrapping = TextWrapping.Wrap });
            var clearHistory = new Button { Content = UiText.Get("ClearHistory") };
            var confirmClear = new Flyout();
            var confirmBody = new StackPanel { Spacing = 8 };
            confirmBody.Children.Add(new TextBlock { Text = UiText.Get("ClearHistoryHelp"), TextWrapping = TextWrapping.Wrap, MaxWidth = 320 });
            var executeClear = new Button { Content = UiText.Get("ClearHistoryConfirm") };
            confirmBody.Children.Add(executeClear); confirmClear.Content = confirmBody; clearHistory.Flyout = confirmClear;
            executeClear.Click += async (_, _) => { executeClear.IsEnabled = false; try { await SharedTree.ClearVisitHistoryAsync(); confirmClear.Hide(); } catch (Exception ex) { error.Text = UiText.ErrorMessage(ex.Message); } finally { executeClear.IsEnabled = true; } };
            historyPanel.Children.Add(new TextBlock { Text = UiText.Get("SettingsHistoryCleanup"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            historyPanel.Children.Add(clearHistory);
            var historyCleanup = AddHistoryCleanup(historyPanel);
            historyPanel.Children.Add(new TextBlock { Text = "zoxide", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            historyPanel.Children.Add(zoxide);
            var zoxideLegacy = new TextBlock
            {
                Text = UiText.Get(_preferences.ZoxideEnabled ? "ZoxideLegacyRead" : "ZoxideLegacyWrite"),
                TextWrapping = TextWrapping.Wrap,
                Visibility = legacyZoxideMode ? Visibility.Visible : Visibility.Collapsed
            };
            var zoxideTip = new TextBlock
            {
                Text = UiText.Get("ZoxideSharingTip"),
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed
            };
            historyPanel.Children.Add(zoxideLegacy);
            historyPanel.Children.Add(zoxideTip);
            zoxide.Toggled += (_, _) =>
            {
                if (!zoxide.IsOn) zoxideTip.Visibility = Visibility.Collapsed;
            };
            historyPanel.Children.Add(new TextBlock { Text = UiText.Get("ZoxideHelp"), TextWrapping = TextWrapping.Wrap });
            var openPowerShell = new Button { Content = UiText.Get("SettingsOpenPowerShell") };
            var shellStatus = new TextBlock { TextWrapping = TextWrapping.Wrap };
            openPowerShell.Click += async (_, _) => {
                openPowerShell.IsEnabled = false;
                try {
                    string directory = ActivePane.CurrentPath;
                    if (ActivePane.IsPortableLocation || !Path.IsPathFullyQualified(directory))
                        directory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    string? executable = _preferences.ZoxideRecordVisits
                        ? await Task.Run(() => ShellLauncher.PrepareZoxide(_preferences.ZoxidePath, ShellRegistration.SupportsMenu)) : null;
                    ShellLauncher.Open(directory, executable, _preferences.PowerShellPath, PowerShellZoxideProfile.DataDirectory);
                    shellStatus.Text = "";
                } catch (Exception ex) { shellStatus.Text = UiText.ErrorMessage(ex.Message); }
                finally { openPowerShell.IsEnabled = true; }
            };
            historyPanel.Children.Add(openPowerShell); historyPanel.Children.Add(shellStatus);
            var historyDependency = new TextBlock { TextWrapping = TextWrapping.Wrap };
            void UpdateHistoryDependency() => historyDependency.Text = !recordHistory.IsOn && zoxide.IsOn
                ? UiText.Get("SettingsHistoryDependency") : "";
            recordHistory.Toggled += (_, _) => UpdateHistoryDependency();
            zoxide.Toggled += (_, _) => UpdateHistoryDependency();
            UpdateHistoryDependency();
            historyPanel.Children.Add(historyDependency);
            var disableLegacySharing = new Button { Content = UiText.Get("SettingsDisableLegacySharing"), Visibility = legacyZoxideMode ? Visibility.Visible : Visibility.Collapsed };
            historyPanel.Children.Add(disableLegacySharing);
            var toTerminal = new Button { Content = UiText.Get("SettingsGoTerminal") };
            toTerminal.Click += (_, _) => selectCategory("ターミナル");
            historyPanel.Children.Add(toTerminal);
            var toHistory = new Button { Content = UiText.Get("SettingsGoHistory") };
            toHistory.Click += (_, _) => selectCategory("履歴");
            terminalPanel.Children.Add(toHistory);
            Func<bool> profileBusy = () => false;
            if (ShellRegistration.SupportsMenu)
                profileBusy = AddPowerShellProfileSetting(terminalPanel);
            panel = menuPanel;
            panel.Children.Add(legacy); panel.Children.Add(modern);
            panel.Children.Add(new TextBlock { Text = UiText.Get("ShellMenuHelp"), TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(new TextBlock { Text = UiText.Get("MenuOrder"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            Grid CreateOrderRow(string id)
            {
                var row = new Grid { ColumnSpacing = 6, Tag = id };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                return row;
            }
            var menuRows = new StackPanel { Spacing = 4 };
            var selectedCommands = ContextMenuLayout.Parse(_preferences.ContextMenuCommands);
            void FillMenuRows(string[] selected)
            {
                menuRows.Children.Clear();
                foreach (var id in System.Linq.Enumerable.Concat(selected, System.Linq.Enumerable.Select(ContextMenuLayout.Commands, x => x.Id)))
                {
                    if (ContextMenuLayout.IsPrimary(id)) continue;
                    if (System.Linq.Enumerable.Any(menuRows.Children.OfType<Grid>(), row => (string)row.Tag == id)) continue;
                    var entry = System.Linq.Enumerable.First(ContextMenuLayout.Commands, x => x.Id == id);
                    var row = CreateOrderRow(id);
                    var check = new CheckBox { Content = new TextBlock { Text = UiText.MenuLabel(entry.Label), TextWrapping = TextWrapping.Wrap }, IsChecked = System.Linq.Enumerable.Contains(selected, id) };
                    var up = new Button { Content = "↑" };
                    var down = new Button { Content = "↓" };
                    void Move(int delta)
                    {
                        int index = menuRows.Children.IndexOf(row), next = index + delta;
                        if (next < 0 || next >= menuRows.Children.Count) return;
                        menuRows.Children.RemoveAt(index); menuRows.Children.Insert(next, row); UpdateMoveButtons(menuRows);
                    }
                    up.Click += (_, _) => Move(-1); down.Click += (_, _) => Move(1);
                    Grid.SetColumn(up, 1); Grid.SetColumn(down, 2);
                    row.Children.Add(check); row.Children.Add(up); row.Children.Add(down); menuRows.Children.Add(row); UpdateMoveButtons(menuRows);
                }
            }
            FillMenuRows(selectedCommands);
            UpdateMoveButtons(menuRows);
            panel.Children.Add(menuRows);
            var resetMenu = new Button { Content = UiText.Get("MenuReset") };
            panel.Children.Add(resetMenu);
            panel.Children.Add(new TextBlock { Text = UiText.Get("NewItemOrder"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            var newItemRows = new StackPanel { Spacing = 4 };
            void FillNewItemRows(string? order)
            {
                newItemRows.Children.Clear();
                foreach (string id in NewItemMenuLayout.Parse(order))
                {
                    var item = NewItemMenuLayout.Items.First(entry => entry.Id == id);
                    string label = UiText.Get(item.Label);
                    var row = CreateOrderRow(id);
                    row.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
                    void AddMoveButton(string glyph, string nameKey, int offset)
                    {
                        var button = new Button { Content = glyph };
                        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, UiText.Format(nameKey, label));
                        button.Click += (_, _) =>
                        {
                            int index = newItemRows.Children.IndexOf(row);
                            int next = index + offset;
                            if (next < 0 || next >= newItemRows.Children.Count) return;
                            newItemRows.Children.RemoveAt(index);
                            newItemRows.Children.Insert(next, row); UpdateMoveButtons(newItemRows);
                            button.Focus(FocusState.Programmatic);
                        };
                        Grid.SetColumn(button, row.Children.Count);
                        row.Children.Add(button);
                    }
                    AddMoveButton("↑", "NewItemMoveUp", -1);
                    AddMoveButton("↓", "NewItemMoveDown", 1);
                    newItemRows.Children.Add(row); UpdateMoveButtons(newItemRows);
                }
            }
            FillNewItemRows(_preferences.NewItemOrder);
            panel.Children.Add(newItemRows);
            var resetNewItems = new Button { Content = UiText.Get("NewItemReset") };
            panel.Children.Add(resetNewItems);
            panel = extensionPanel;

            await ExplorerCommands.ResolveSavedTitlesAsync(
                _preferences.HiddenModernCommands.Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Concat(_preferences.ModernCommandOrder.Split(',', StringSplitOptions.RemoveEmptyEntries)));
            var knownMenus = await MenuDiscoveryStore.ReadAsync();
            var legacyRows = new StackPanel { Spacing = 4 };
            var legacyChosen = _preferences.PinnedLegacyVerbs.ToHashSet(StringComparer.OrdinalIgnoreCase);
            void AddLegacyCandidates(System.Collections.Generic.IEnumerable<MenuCandidate> candidates)
            {
                foreach (var entry in candidates.Where(entry => ContextMenuLayout.CanPinLegacyCommand(entry.Id)))
                {
                    var existing = legacyRows.Children.OfType<CheckBox>().FirstOrDefault(row =>
                        string.Equals((string)row.Tag, entry.Id, StringComparison.OrdinalIgnoreCase));
                    if (existing is not null) existing.Content = entry.Title;
                    else legacyRows.Children.Add(new CheckBox { Content = entry.Title, Tag = entry.Id,
                        IsChecked = legacyChosen.Contains(entry.Id) });
                }
            }

            AddLegacyCandidates(MenuDiscoveryStore.Merge(
                _preferences.PinnedLegacyVerbs.Select(verb => new MenuCandidate(verb,
                    _preferences.PinnedLegacyLabels.TryGetValue(verb, out var label) && !string.IsNullOrWhiteSpace(label)
                        ? label : Views.FilePane.DefaultLegacyPinLabel(verb))), knownMenus.Legacy));

            var scanLegacy = new Button { Content = UiText.Get("LoadLegacyCommands") };
            var loadLegacy = new Button { Content = UiText.Get("AddDynamicCommands") };
            var dynamicLegacy = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var legacyNote = new TextBlock { Text = UiText.Get("LegacyPinsHelp"), TextWrapping = TextWrapping.Wrap };
            extensionPanel.Children.Add(new TextBlock { Text = UiText.Get("PinnedLegacy"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            extensionPanel.Children.Add(legacyNote);
            extensionPanel.Children.Add(scanLegacy);
            extensionPanel.Children.Add(dynamicLegacy);
            extensionPanel.Children.Add(loadLegacy);
            extensionPanel.Children.Add(legacyRows);

            async Task LoadLegacyCandidatesAsync(TextBlock status, Func<Task> load)
            {
                scanLegacy.IsEnabled = loadLegacy.IsEnabled = false;
                status.Text = UiText.Get("Loading");
                try { await load(); }
                catch (Exception ex) { status.Text = UiText.Get("LoadCommandsFailed") + UiText.ErrorMessage(ex.Message); }
                finally { scanLegacy.IsEnabled = loadLegacy.IsEnabled = true; refreshSettingsHooks(); }
            }

            scanLegacy.Click += async (_, _) => await LoadLegacyCandidatesAsync(dynamicLegacy, async () =>
            {
                var result = await LegacyMenuCatalog.ReadAsync();
                var saved = await MenuDiscoveryStore.ReadAsync();
                var candidates = MenuDiscoveryStore.Merge(result.Commands, saved.Legacy);
                await MenuDiscoveryStore.RememberLegacyAsync(candidates);
                AddLegacyCandidates(candidates);
                dynamicLegacy.Text = UiText.Format("LegacyCounts", result.Commands.Length, result.DynamicExtensions.Length)
                    + (result.Skipped > 0 ? UiText.Format("UnreadableCount", result.Skipped) : "")
                    + UiText.Get("DynamicPrefix") + string.Join("、", result.DynamicExtensions)
                    + UiText.Get("DynamicHelp");
                AppLog.Write("legacy-discovery", $"commands={result.Commands.Length} handlers={result.DynamicExtensions.Length} skipped={result.Skipped}");
            });
            loadLegacy.Click += async (_, _) => await LoadLegacyCandidatesAsync(legacyNote, async () =>
            {
                var entries = await ActivePane.GetLegacyCustomizationEntriesAsync();
                var candidates = entries.Where(entry => ContextMenuLayout.CanPinLegacyCommand(entry.Verb))
                    .Select(entry => new MenuCandidate(entry.Verb, entry.Title)).ToArray();
                await MenuDiscoveryStore.RememberLegacyAsync(candidates);
                AddLegacyCandidates(candidates);
                legacyNote.Text = UiText.Get(candidates.Length == 0 ? "NoNewCommands" : "LegacyPinsHelp");
            });
            panel.Children.Add(new TextBlock { Text = UiText.Get("ModernExtensions"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            panel.Children.Add(new TextBlock { Text = UiText.Get("ModernExtensionsHelp"), TextWrapping = TextWrapping.Wrap });
            var modernRows = new StackPanel { Spacing = 4 };
            var hiddenModern = _preferences.HiddenModernCommands.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var modernOrder = _preferences.ModernCommandOrder.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
            var modernKnown = MenuDiscoveryStore.Merge(
                hiddenModern.Concat(modernOrder).Select((id, index) => new MenuCandidate(id, UiText.Format("UnknownExtension", index + 1))), knownMenus.Modern);
            void AddModernRows(System.Collections.Generic.IEnumerable<MenuCandidate> candidates)
            {
                foreach (var entry in candidates.OrderBy(entry => {
                    int i = modernOrder.FindIndex(id => id.Equals(entry.Id, StringComparison.OrdinalIgnoreCase));
                    return i < 0 ? int.MaxValue : i;
                }))
                {
                    string id = entry.Id;
                    var existing = modernRows.Children.OfType<Grid>()
                        .FirstOrDefault(row => string.Equals((string)row.Tag, id, StringComparison.OrdinalIgnoreCase));
                    if (existing is not null) { ((TextBlock)((CheckBox)existing.Children[0]).Content).Text = entry.Title; continue; }
                    var row = CreateOrderRow(id);
                    var check = new CheckBox { Content = new TextBlock { Text = entry.Title, TextWrapping = TextWrapping.Wrap }, IsChecked = !hiddenModern.Contains(id) };
                    var up = new Button { Content = "↑" }; var down = new Button { Content = "↓" };
                    void Move(int delta)
                    {
                        int i = modernRows.Children.IndexOf(row), next = i + delta;
                        if (next < 0 || next >= modernRows.Children.Count) return;
                        modernRows.Children.RemoveAt(i); modernRows.Children.Insert(next, row); UpdateMoveButtons(modernRows);
                    }
                    up.Click += (_, _) => Move(-1); down.Click += (_, _) => Move(1);
                    Grid.SetColumn(up, 1); Grid.SetColumn(down, 2);
                    row.Children.Add(check); row.Children.Add(up); row.Children.Add(down); modernRows.Children.Add(row); UpdateMoveButtons(modernRows);
                }
            }
            AddModernRows(modernKnown);
            var modernResult = new TextBlock { TextWrapping = TextWrapping.Wrap };
            panel.Children.Add(modernResult);
            var loadModern = new Button { Content = UiText.Get("LoadModernCommands") };
            loadModern.Click += async (_, _) =>
            {
                loadModern.IsEnabled = false;
                try
                {
                    var entries = await ActivePane.GetModernCustomizationEntriesAsync();
                    var candidates = entries.Select(entry => new MenuCandidate(entry.ClassId.ToString("D"), entry.Title)).ToArray();
                    modernKnown = MenuDiscoveryStore.Merge(modernKnown, candidates);
                    var updateBaseline = refreshDiscoveredSettings();
                    AddModernRows(candidates);
                    updateBaseline();
                    modernResult.Text = entries.Length == 0 ? UiText.Get("NoNewCommands") : UiText.Format("AddedCount", entries.Length);
                }
                catch (Exception ex) { modernResult.Text = UiText.ErrorMessage(ex.Message); }
                finally { loadModern.IsEnabled = true; refreshSettingsHooks(); }
            };
            panel.Children.Add(loadModern); panel.Children.Add(modernRows);
            var resetModern = new Button { Content = UiText.Get("ResetModernCommands") };
            panel.Children.Add(resetModern);
            menuPanel.Children.Add(new Expander { Header = UiText.Get("OtherAppCommands"), Content = extensionPanel, HorizontalAlignment = HorizontalAlignment.Stretch });
            var logDays = new NumberBox { Header = UiText.Get("LogRetention"), Minimum = 1, Maximum = 90, Value = _preferences.LogRetentionDays, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
            var detailedLogs = new ToggleSwitch { Header = UiText.Get("DetailedLogs"), IsOn = _preferences.DetailedLogging };
            var diagnosticsPanel = new StackPanel { Spacing = 12 };
            diagnosticsPanel.Children.Add(logDays); diagnosticsPanel.Children.Add(detailedLogs);
            diagnosticsPanel.Children.Add(new TextBlock { Text = UiText.Get("LogPrivacy"), TextWrapping = TextWrapping.Wrap });
            diagnosticsPanel.Children.Add(new TextBlock { Text = AppLog.DirectoryPath, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
            var openLogs = new Button { Content = UiText.Get("OpenLogs") };
            ToolTipService.SetToolTip(openLogs, UiText.Get("OpenLogsHelp"));
            diagnosticsPanel.Children.Add(openLogs);
            var integrationPanel = new StackPanel { Spacing = 12 };
            integrationPanel.Children.Add(new TextBlock { Text = UiText.Get("WindowsImmediate"), TextWrapping = TextWrapping.Wrap });
            var registerMenu = new ToggleSwitch { Header = UiText.Get("RegisterContext") };
            bool canRegisterFolders = ShellRegistration.SupportsMenu;
            var setDefault = new ToggleSwitch { Header = UiText.Get(canRegisterFolders ? "OpenFoldersDirTrail" : "ExplorerTakeoverSetting") };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(setDefault, "Settings.WindowsIntegration.ExplorerTakeover");
            var menuResult = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var defaultResult = new TextBlock { TextWrapping = TextWrapping.Wrap };

            var fileDialogAutoShow = new ToggleSwitch { Header = UiText.Get("FileDialogAutoShowSetting"),
                IsOn = _preferences.FileDialogAutoShowEnabled };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(fileDialogAutoShow, "Settings.WindowsIntegration.FileDialogAutoShow");
            var fileDialogHotkeyState = new TextBlock { TextWrapping = TextWrapping.Wrap,
                Text = _fileDialogHotkeyError is null ? UiText.Get("FileDialogNavigationHelp") : UiText.Format("FileDialogHotkeyFailed", _fileDialogHotkeyError) };
            bool refreshingIntegration = false, changingIntegration = false;
            void RefreshIntegration()
            {
                refreshingIntegration = true;
                try
                {
                    if (!canRegisterFolders)
                    {
                        registerMenu.IsOn = false;
                        registerMenu.IsEnabled = false;
                        menuResult.Text = UiText.Get("InstalledVersionOnly");
                        setDefault.IsOn = _preferences.ExplorerTakeoverEnabled;
                        setDefault.IsEnabled = !changingIntegration;
                        return;
                    }
                    var state = ShellRegistration.ReadStatus();
                    registerMenu.IsOn = state.Menu == "登録済み";
                    // Keep partial ownership switchable off so it can be restored safely.
                    setDefault.IsOn = state.Default == "DirTrail" || state.Incomplete;
                    registerMenu.IsEnabled = setDefault.IsEnabled = !changingIntegration;
                    ApplyExplorerTakeover(false);
                    if (state.Incomplete) defaultResult.Text = UiText.Get("IncompleteFolderRegistration");
                    else if (state.Default == "DirTrail" && _explorerTakeover is null)
                        defaultResult.Text = UiText.Get("FolderCaptureUnavailable");
                    else if (defaultResult.Text == UiText.Get("IncompleteFolderRegistration") ||
                        defaultResult.Text == UiText.Get("FolderCaptureUnavailable")) defaultResult.Text = "";
                }
                catch (Exception ex)
                {
                    DisposeExplorerTakeover();
                    registerMenu.IsEnabled = setDefault.IsEnabled = false;
                    menuResult.Text = UiText.Get("RegistrationCheckFailed") + UiText.ErrorMessage(ex.Message);
                }
                finally { refreshingIntegration = false; }
            }
            async Task ChangeIntegrationAsync(int scope, bool enabled)
            {
                if (refreshingIntegration || changingIntegration) return;
                changingIntegration = true;
                registerMenu.IsEnabled = setDefault.IsEnabled = false;
                var result = scope == 0 ? menuResult : defaultResult;
                result.Text = UiText.Get("Changing");
                try
                {
                    if (scope == 1 && !enabled) DisposeExplorerTakeover();
                    await Task.Run(() => { if (scope == 0) ShellRegistration.SetMenuEnabled(enabled); else ShellRegistration.SetDefaultEnabled(enabled); });
                    var state = ShellRegistration.ReadStatus();
                    bool actual = scope == 0 ? state.Menu == "登録済み" : state.Default == "DirTrail";
                    result.Text = actual == enabled && !(scope == 1 && state.Incomplete) ? UiText.Get("SettingsSaved") : UiText.Get("RegistrationUnconfirmed");
                }
                catch (Exception ex) { result.Text = UiText.ErrorMessage(ex.Message); AppLog.Write("shell-registration", "failed", ex); }
                finally { changingIntegration = false; RefreshIntegration(); }
            }
            registerMenu.Toggled += async (_, _) => await ChangeIntegrationAsync(0, registerMenu.IsOn);
            if (canRegisterFolders)
                setDefault.Toggled += async (_, _) => await ChangeIntegrationAsync(1, setDefault.IsOn);

            integrationPanel.Children.Add(registerMenu); integrationPanel.Children.Add(menuResult);
            integrationPanel.Children.Add(setDefault);
            integrationPanel.Children.Add(new TextBlock { Text = UiText.Get(canRegisterFolders ? "RegistrationRestoreHelp" : "ExplorerTakeoverHelp"), TextWrapping = TextWrapping.Wrap });
            integrationPanel.Children.Add(defaultResult);

            integrationPanel.Children.Add(fileDialogAutoShow);
            integrationPanel.Children.Add(new TextBlock { Text = UiText.Get("FileDialogAutoShowHelp"), TextWrapping = TextWrapping.Wrap });
            integrationPanel.Children.Add(fileDialogHotkeyState);
            RefreshIntegration();
            var favoritesPanel = new StackPanel { Spacing = 12 };
            favoritesPanel.Children.Add(new TextBlock { Text = UiText.Get("FavoritesTransferHelp"), TextWrapping = TextWrapping.Wrap });
            var importFavorites = new Button { Content = UiText.Get("ImportFavorites") };
            var importResult = new TextBlock { TextWrapping = TextWrapping.Wrap };
            importFavorites.Click += async (_, _) =>
            {
                importFavorites.IsEnabled = false; importResult.Text = UiText.Get("Importing");
                try { int added = await SharedTree.ImportExplorerFavoritesAsync(); importResult.Text = added == 0 ? UiText.Get("NoNewFolders") : UiText.Format("AddedCount", added); }
                catch (Exception ex) { importResult.Text = UiText.Get("ImportFailed") + UiText.ErrorMessage(ex.Message); AppLog.Write("favorites-import", "failed", ex); }
                finally { importFavorites.IsEnabled = true; }
            };
            favoritesPanel.Children.Add(importFavorites); favoritesPanel.Children.Add(importResult);
            var exportFavorites = new Button { Content = UiText.Get("ExportFavorites") };
            var chooseFavorites = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
            chooseFavorites.Children.Add(new TextBlock { Text = UiText.Get("SelectExportFavorites"), TextWrapping = TextWrapping.Wrap });
            var favoriteList = new ListView { SelectionMode = ListViewSelectionMode.Multiple, MaxHeight = 220 };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(favoriteList, UiText.Get("ExportFavoritesTitle"));
            var applyFavorites = new Button { Content = UiText.Get("AddSelectedFolders"), IsEnabled = false };
            var exportResult = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            favoriteList.SelectionChanged += (_, _) => applyFavorites.IsEnabled = favoriteList.SelectedItems.Count > 0;
            exportFavorites.Click += (_, _) =>
            {
                favoriteList.ItemsSource = SharedTree.FavoritePaths;
                chooseFavorites.Visibility = Visibility.Visible;
                exportResult.Text = favoriteList.Items.Count == 0 ? UiText.Get("NoFavorites") : "";
            };
            applyFavorites.Click += async (_, _) =>
            {
                var paths = favoriteList.SelectedItems.Cast<string>().ToArray();
                if (paths.Length == 0) return;
                applyFavorites.IsEnabled = exportFavorites.IsEnabled = importFavorites.IsEnabled = favoriteList.IsEnabled = false;
                exportResult.Text = UiText.Get("AddingToExplorer");
                try
                {
                    var result = await ExplorerFavorites.AddAsync(paths);
                    exportResult.Text = UiText.Format("FavoritesAddedCounts", result.Added, result.Existing)
                        + (result.Failed.Length == 0 ? "" : UiText.Format("FavoritesUnconfirmed", result.Failed.Length) + string.Join("\n", result.Failed));
                }
                catch (Exception ex) { exportResult.Text = UiText.Get("AddFailed") + UiText.ErrorMessage(ex.Message); AppLog.Write("favorites-export", "failed", ex); }
                finally
                {
                    exportFavorites.IsEnabled = importFavorites.IsEnabled = favoriteList.IsEnabled = true;
                    applyFavorites.IsEnabled = favoriteList.SelectedItems.Count > 0;
                }
            };
            var selectionCount = new TextBlock();
            favoriteList.SelectionChanged += (_, _) => selectionCount.Text = UiText.Format("SettingsSelectedCount", favoriteList.SelectedItems.Count);
            selectionCount.Text = UiText.Format("SettingsSelectedCount", 0);
            var selectionActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var selectAll = new Button { Content = UiText.Get("SettingsSelectAll") };
            var selectNone = new Button { Content = UiText.Get("SettingsSelectNone") };
            var closeSelection = new Button { Content = UiText.Get("Close") };
            selectAll.Click += (_, _) => { if (favoriteList.IsEnabled) favoriteList.SelectAll(); };
            selectNone.Click += (_, _) => { if (favoriteList.IsEnabled) favoriteList.SelectedItems.Clear(); };
            closeSelection.Click += (_, _) => { if (favoriteList.IsEnabled) chooseFavorites.Visibility = Visibility.Collapsed; };
            selectionActions.Children.Add(selectAll); selectionActions.Children.Add(selectNone); selectionActions.Children.Add(closeSelection);
            chooseFavorites.Children.Add(selectionActions); chooseFavorites.Children.Add(selectionCount);
            chooseFavorites.Children.Add(favoriteList); chooseFavorites.Children.Add(applyFavorites);
            favoritesPanel.Children.Add(exportFavorites); favoritesPanel.Children.Add(chooseFavorites); favoritesPanel.Children.Add(exportResult);
            integrationPanel.Children.Add(new TextBlock { Text = UiText.Get("ExternalFolderHelp"), TextWrapping = TextWrapping.Wrap });
            var aboutPanel = new StackPanel { Spacing = 12 };
            string version = typeof(MainWindow).Assembly.GetName().Version?.ToString() ?? "";
            if (ShellRegistration.SupportsMenu)
            {
                var packageVersion = Windows.ApplicationModel.Package.Current.Id.Version;
                version = $"{packageVersion.Major}.{packageVersion.Minor}.{packageVersion.Build}.{packageVersion.Revision}";
            }
            aboutPanel.Children.Add(new TextBlock { Text = UiText.Format("AppVersion", version) });
            var manualButton = new Button { Content = UiText.Get("UserManual") };
            var manualStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            manualButton.Click += async (_, _) =>
            {
                bool opened = await TryOpenManualAsync();
                manualStatus.Text = opened ? "" : UiText.Get("UserManualOpenFailed");
                manualStatus.Visibility = opened ? Visibility.Collapsed : Visibility.Visible;
            };
            aboutPanel.Children.Add(manualButton);
            aboutPanel.Children.Add(manualStatus);
            var pages = new[] { generalPanel, displayPanel, searchPanel, historyPanel, menuPanel, terminalPanel, folderAppPanel, integrationPanel, favoritesPanel, diagnosticsPanel, aboutPanel };
            var pageIds = new[] { "Startup", "View", "Search", "History", "ContextMenu", "Terminal",
                "ExternalApps", "WindowsIntegration", "Favorites", "Diagnostics", "About" };
            FrameworkElement[] pageControls = [language, extensions, searchTimeout, recordHistory, legacy,
                powershellPath, folderAppName, setDefault, importFavorites, logDays, manualButton];
            var labels = new[] { "起動", "表示", "検索", "履歴", "右クリックメニュー", "ターミナル", "外部アプリ", "Windows連携", "お気に入り", "診断", "アプリ情報" };
            var category = new ListView { SelectionMode = ListViewSelectionMode.Single };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(category, UiText.Get("SettingsCategories"));
            var displayLabels = labels.Select(label => UiText.Get(label switch { "起動" => "SettingsGeneralStartup", "表示" => "View", "検索" => "Search", "履歴" => "History", "右クリックメニュー" => "ContextMenu", "ターミナル" => "Terminal", "外部アプリ" => "ExternalApps", "Windows連携" => "WindowsIntegration", "お気に入り" => "Favorites", "診断" => "Diagnostics", "アプリ情報" => "AppInformation", _ => throw new InvalidOperationException("Unknown settings category") })).ToArray();
            for (int i = 0; i < displayLabels.Length; i++)
            {
                var row = new ListViewItem { Content = new TextBlock { Text = displayLabels[i], TextWrapping = TextWrapping.Wrap },
                    HorizontalContentAlignment = HorizontalAlignment.Stretch };
                Identify(row, $"Settings.Category.{pageIds[i]}");
                if (pageControls[i] != folderAppName)
                    Identify(pageControls[i], $"Settings.Page.{pageIds[i]}.FirstControl");
                category.Items.Add(row);
            }
            var heading = new TextBlock { Text = displayLabels[0], FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 16), TextWrapping = TextWrapping.Wrap };
            Identify(heading, "Settings.PageHeading");
            var pageHost = new ScrollViewer { Content = generalPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Disabled };
            foreach (var page in pages) page.Padding = new Thickness(0, 0, 20, 12);
            var rightContent = new Grid();
            rightContent.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rightContent.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            rightContent.Children.Add(heading);
            Grid.SetRow(pageHost, 1); rightContent.Children.Add(pageHost);
            Action<object?> categoryLeaving = _ => { };
            category.SelectionChanged += (_, _) =>
            {
                if (category.SelectedIndex < 0) return;
                if (pages[category.SelectedIndex] == integrationPanel) RefreshIntegration();
                heading.Text = displayLabels[category.SelectedIndex];
                categoryLeaving(pageHost.Content);
                pageHost.Content = pages[category.SelectedIndex];
                pageHost.ChangeView(0, 0, null);
            };
            selectCategory = name => category.SelectedIndex = Math.Max(0, Array.IndexOf(labels, name));
            _selectSettingsCategory = selectCategory;
            selectCategory(initialCategory);
            var body = new Grid { ColumnSpacing = 20 };
            var navigationWidth = new ColumnDefinition { Width = new GridLength(180) };
            body.ColumnDefinitions.Add(navigationWidth);
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            body.Children.Add(category);
            Grid.SetColumn(rightContent, 1); body.Children.Add(rightContent);
            var layout = new Grid { RowSpacing = 12 };
            layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout.Children.Add(body);
            Grid.SetRow(error, 1); layout.Children.Add(error);
            var black = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DirTrailCanvasBackground"];
            var content = new Grid { Background = black, Padding = new Thickness(20), RequestedTheme = ElementTheme.Dark };
            content.Children.Add(layout);
            settingsWindow.Content = content;
            settingsWindow.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "DirTrail.ico"));
            double scale = WindowRoot.XamlRoot.RasterizationScale;
            var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary).WorkArea;
            int width = Math.Min((int)(1000 * scale), area.Width);
            int height = Math.Min((int)(720 * scale), area.Height);
            settingsWindow.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(
                area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
            content.SizeChanged += (_, _) => navigationWidth.Width = new GridLength(content.ActualWidth < 600 ? 140 : 180);
            var fields = new System.Collections.Generic.List<SettingsField>();
            var saveGate = new SemaphoreSlim(1);
            bool settingsClosePending = false, settingsDialogOpen = false, savingField = false;
            var initialPreferences = _preferences;
            bool settingsVisible = false;
            bool refreshingPaneVisibility = false;
            Action refreshPaneSettings = () => { };
            void RefreshSaveStatus()
            {
                for (int i = 0; i < pages.Length; i++)
                    ((TextBlock)((ListViewItem)category.Items[i]).Content).Text = displayLabels[i]
                        + (fields.Any(f => f.Page == pages[i] && f.Status.Visibility == Visibility.Visible && f.Dirty) ? " •" : "");
            }
            void ClearError(SettingsField field)
            {
                if (field.Status.Visibility == Visibility.Visible && !field.Dirty) field.Status.Visibility = Visibility.Collapsed;
                RefreshSaveStatus();
            }
            int? confirmedHistoryRemovals = null;
            async Task ApplySettingsAsync(AppPreferences next)
            {
                var previous = _preferences;
                if (System.Text.Json.JsonSerializer.Serialize(next) == System.Text.Json.JsonSerializer.Serialize(previous)) return;
                _preferences = next;
                bool settingsWritten = false;
                try
                {
                    if (previous.ExplorerTakeoverEnabled != next.ExplorerTakeoverEnabled) ApplyExplorerTakeover(true);
                    _lastSave = _preferencesStore.SaveAsync(next);
                    await _lastSave;
                    settingsWritten = true;
                    if (previous.HistoryLimit != next.HistoryLimit &&
                        !await SharedTree.TryConfigureHistoryAsync(next.HistoryLimit, confirmedHistoryRemovals ?? 0))
                        throw new InvalidOperationException(UiText.Get("SettingsHistoryChanged"));
                }
                catch
                {
                    bool changedDuringSave = !ReferenceEquals(_preferences, next);
                    _preferences = SettingsPreferenceUpdate.Rollback(_preferences, previous, next);
                    if (previous.ExplorerTakeoverEnabled != next.ExplorerTakeoverEnabled) ApplyExplorerTakeover(false);
                    if (changedDuringSave || settingsWritten)
                    {
                        _lastSave = PersistPreferencesAsync(_preferences);
                        await _lastSave;
                    }
                    throw;
                }
                SharedTree.ConfigureHome(next.HomeFolders);
                ApplyMenuSettings();
                UpdateCommands();
                if (previous.ZoxideEnabled != next.ZoxideEnabled || previous.ZoxideRecordVisits != next.ZoxideRecordVisits)
                {
                    if (next.ZoxideEnabled && next.ZoxideRecordVisits)
                    {
                        string path = ActivePane.CurrentPath;
                        if (next.RecordHistory && !ActivePane.IsPortableLocation && Path.IsPathFullyQualified(path)
                            && !NetworkShares.IsServer(path) && !HistoryPreferences.IsExcluded(path, next.HistoryExcludedPaths))
                        {
                            _zoxideWrites = AddZoxideVisitAsync(_zoxideWrites, next.ZoxidePath, path);
                            await _zoxideWrites;
                        }
                    }
                    zoxideLegacy.Visibility = disableLegacySharing.Visibility = Visibility.Collapsed;
                    if (!previous.ZoxideSharingTipShown && next.ZoxideSharingTipShown) zoxideTip.Visibility = Visibility.Visible;
                    _ = RefreshZoxideHistoryAsync();
                }
            }
            async Task CommitAsync(SettingsField field)
            {
                await saveGate.WaitAsync();
                try
                {
                    if (!settingsVisible || !field.Dirty) return;
                    if (!_settingsWritable) throw new IOException(UiText.Get("SettingsReadFailed"));
                    savingField = true;
                    await field.Save();
                }
                catch (Exception ex)
                {
                    field.Status.Text = UiText.Get("SettingsSaveFailed") + " " + UiText.ErrorMessage(ex.Message);
                    field.Status.Visibility = Visibility.Visible;
                }
                finally { savingField = false; saveGate.Release(); ClearError(field); refreshPaneSettings(); }
            }
            SettingsField Bind(UIElement control, StackPanel container, StackPanel page, Func<AppPreferences, AppPreferences> change,
                bool grouped = false, Func<Task>? after = null, Func<AppPreferences, Task<bool>>? before = null,
                Func<string>? capture = null, string? automationId = null)
            {
                var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(status, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
                if (automationId is not null)
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(status, automationId);
                int index = container.Children.IndexOf(control);
                if (index >= 0) container.Children.Insert(index + 1, status); else container.Children.Add(status);
                string Capture()
                {
                    try { return System.Text.Json.JsonSerializer.Serialize(change(initialPreferences)); }
                    catch (ArgumentException) when (control is TextBox text) { return "invalid:" + text.Text; }
                    catch (ArgumentException) when (control is NumberBox number) { return "invalid:" + number.Text; }
                }
                var field = new SettingsField(page, control, status, capture ?? Capture);
                field.Save = async () => {
                    string draft = field.Capture();
                    var next = change(_preferences);
                    if (before is not null)
                    {
                        if (!await before(next) || draft != field.Capture()) return;
                        next = change(_preferences);
                    }
                    await ApplySettingsAsync(next);
                    if (after is not null) await after();
                    field.Saved = draft;
                    field.Status.Visibility = Visibility.Collapsed;
                };
                fields.Add(field);
                var watched = new System.Collections.Generic.HashSet<UIElement>();
                void Mark()
                {
                    if (settingsVisible && !refreshingPaneVisibility) ClearError(field);
                }
                async void Save(object? sender, RoutedEventArgs args)
                {
                    if (!settingsVisible || refreshingPaneVisibility || grouped || settingsClosePending || settingsDialogOpen) return;
                    if (field.Dirty || savingField) await CommitAsync(field);
                }
                void Watch(UIElement item)
                {
                    if (watched.Add(item))
                    {
                        if (item is ToggleSwitch toggle) toggle.Toggled += Save;
                        else if (item is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase button)
                        {
                            if (!grouped) button.Click += Save;
                        }
                        else if (item is TextBox text) { text.TextChanged += (_, _) => Mark(); if (!grouped) text.LostFocus += Save; }
                        else if (item is NumberBox number) { number.ValueChanged += (_, _) => Mark(); number.LostFocus += Save; }
                        else if (item is ComboBox combo) combo.SelectionChanged += (_, _) => Save(combo, new RoutedEventArgs());
                        else if (item is RadioButtons radio) radio.SelectionChanged += (_, _) => Save(radio, new RoutedEventArgs());
                        if (item is TextBox or NumberBox)
                            item.AddHandler(UIElement.KeyUpEvent, new Microsoft.UI.Xaml.Input.KeyEventHandler((_, args) => {
                                if (args.Key == Windows.System.VirtualKey.Enter) Save(item, args);
                            }), true);
                    }
                    if (item is Panel panel) foreach (var child in panel.Children) Watch(child);
                }
                field.Watch = () => Watch(control);
                field.Watch();
                return field;
            }
            static int Integer(NumberBox input, int min, int max)
            {
                double value = input.Value;
                if (!double.IsFinite(value) || value != Math.Truncate(value) || value < min || value > max)
                    throw new ArgumentException(UiText.Format("SettingsIntegerRange", min, max));
                return (int)value;
            }
            static string StartPath(TextBox input)
            {
                string value = Environment.ExpandEnvironmentVariables(input.Text.Trim().Trim('"'));
                if (value.Length == 0) return "";
                if (!Path.IsPathFullyQualified(value)) throw new ArgumentException(UiText.Get("StartPathInvalid"));
                return Path.GetFullPath(value);
            }
            Bind(language, generalPanel, generalPanel, p => p with { UiLanguage = language.SelectedIndex == 1 ? "ja" : language.SelectedIndex == 2 ? "en" : "" });
            Bind(fileDialogAutoShow, integrationPanel, integrationPanel, p => p with { FileDialogAutoShowEnabled = fileDialogAutoShow.IsOn });
            if (!canRegisterFolders)
                Bind(setDefault, integrationPanel, integrationPanel, p => p with { ExplorerTakeoverEnabled = setDefault.IsOn });
            Bind(leaveRunning, generalPanel, generalPanel, p => p with { LeaveAppRunning = leaveRunning.IsOn });
            Bind(restoreWindow, generalPanel, generalPanel, p => p with { RestoreWindow = restoreWindow.IsOn });
            Bind(restore, generalPanel, generalPanel, p => p with { RestoreSession = restore.IsOn });
            var leftField = Bind(left, generalPanel, generalPanel, p => p with { LeftStart = StartPath(left) });
            pickedPathHandlers[left] = () => CommitAsync(leftField);
            var rightField = Bind(right, generalPanel, generalPanel, p => p with { RightStart = StartPath(right) });
            pickedPathHandlers[right] = () => CommitAsync(rightField);
            Bind(homeChoices, displayPanel, displayPanel, p => p with { HomeFolders = homeOptions.Where(c => c.IsChecked == true).Sum(c => (int)c.Tag) });
            Bind(extensions, displayPanel, displayPanel, p => p with { ShowFileExtensions = extensions.IsOn });
            Bind(rememberViews, displayPanel, displayPanel, p => p with { RememberFolderViews = rememberViews.IsOn });
            var hiddenField = Bind(hidden, displayPanel, displayPanel, p => p, after: () => {
                bool value = hidden.IsOn;
                refreshingPaneVisibility = true;
                try { LeftPane.SetHiddenVisibility(value, LeftPane.ShowSystem); RightPane.SetHiddenVisibility(value, RightPane.ShowSystem); }
                finally { refreshingPaneVisibility = false; }
                return Task.CompletedTask;
            }, capture: () => hidden.IsOn.ToString());
            var systemField = Bind(system, displayPanel, displayPanel, p => p, after: () => {
                bool value = system.IsOn;
                refreshingPaneVisibility = true;
                try { LeftPane.SetHiddenVisibility(LeftPane.ShowHidden, value); RightPane.SetHiddenVisibility(RightPane.ShowHidden, value); }
                finally { refreshingPaneVisibility = false; }
                return Task.CompletedTask;
            }, capture: () => system.IsOn.ToString());
            void RefreshPaneVisibility(object? sender, EventArgs args)
            {
                if (refreshingPaneVisibility) return;
                refreshingPaneVisibility = true;
                try {
                    if (!hiddenField.Dirty) { hidden.IsOn = LeftPane.ShowHidden && RightPane.ShowHidden; hiddenField.Saved = hiddenField.Capture(); }
                    if (!systemField.Dirty) { system.IsOn = LeftPane.ShowSystem && RightPane.ShowSystem; systemField.Saved = systemField.Capture(); }
                    paneVisibilityNote.Text = UiText.Get(LeftPane.ShowHidden != RightPane.ShowHidden || LeftPane.ShowSystem != RightPane.ShowSystem
                        ? "SettingsPaneVisibilityMixed" : "SettingsPaneVisibilityShared");
                } finally { refreshingPaneVisibility = false; }
            }
            LeftPane.CommandStateChanged += RefreshPaneVisibility;
            RightPane.CommandStateChanged += RefreshPaneVisibility;
            refreshPaneSettings = () => RefreshPaneVisibility(null, EventArgs.Empty);
            refreshPaneSettings();
            Bind(completedLimit, displayPanel, displayPanel, p => p with { CompletedOperationLimit = Integer(completedLimit, 5, 100) });
            Bind(localParallelism, searchAdvanced, searchPanel, p => p with { LocalSearchParallelism = (int)localParallelism.SelectedItem });
            Bind(networkParallelism, searchAdvanced, searchPanel, p => p with { NetworkSearchParallelism = (int)networkParallelism.SelectedItem });
            Bind(localSearchAllocation, searchAdvanced, searchPanel, p => p with { LocalSearchPreferRipgrep = localSearchAllocation.SelectedIndex == 1 });
            Bind(networkSearchAllocation, searchAdvanced, searchPanel, p => p with { NetworkSearchPreferRipgrep = networkSearchAllocation.SelectedIndex == 1 });
            Bind(searchTimeout, searchPanel, searchPanel, p => p with { SearchTimeoutSeconds = Integer(searchTimeout, 1, 3600) });
            var exclusionsField = Bind(contentExclusions, searchPanel, searchPanel, p => { FileSearch.ParseExtensions(contentExclusions.Text); return p with { ContentSearchExcludedExtensions = contentExclusions.Text.Trim() }; });
            Bind(recordHistory, historyPanel, historyPanel, p => p with { RecordHistory = recordHistory.IsOn });
            ContentDialog SettingsDialog(string id, string title, string message, string primary, string close)
            {
                var dialog = new ContentDialog { XamlRoot = content.XamlRoot, Title = title,
                    Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                    PrimaryButtonText = primary, CloseButtonText = close, DefaultButton = ContentDialogButton.Close };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(dialog, id);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(dialog, title);
                Style ActionStyle(string suffix)
                {
                    var style = new Style { TargetType = typeof(Button) };
                    style.Setters.Add(new Setter(Microsoft.UI.Xaml.Automation.AutomationProperties.AutomationIdProperty, $"{id}.{suffix}"));
                    return style;
                }
                dialog.PrimaryButtonStyle = ActionStyle("Confirm");
                dialog.CloseButtonStyle = ActionStyle("Cancel");
                return dialog;
            }
            async Task<ContentDialogResult> ShowSettingsDialogAsync(ContentDialog dialog)
            {
                settingsDialogOpen = true;
                try { return await dialog.ShowAsync(); }
                finally { settingsDialogOpen = false; }
            }
            async Task<bool> ConfirmHistoryLimitAsync(AppPreferences next)
            {
                confirmedHistoryRemovals = null;
                int removed = await SharedTree.GetHistoryTrimCountAsync(next.HistoryLimit);
                if (removed == 0) return true;
                var dialog = SettingsDialog("Settings.History.TrimConfirmation", UiText.Get("HistoryLimit"),
                    UiText.Format("SettingsTrimConfirmation", removed), UiText.Get("SettingsConfirmHistoryTrim"), UiText.Get("Cancel"));
                if (await ShowSettingsDialogAsync(dialog) == ContentDialogResult.Primary)
                {
                    confirmedHistoryRemovals = removed;
                    return historyLimit.Value == next.HistoryLimit;
                }
                historyLimit.Value = _preferences.HistoryLimit;
                return false;
            }
            Bind(historyLimit, historyPanel, historyPanel, p => p with { HistoryLimit = Integer(historyLimit, 100, 10000) },
                before: ConfirmHistoryLimitAsync, automationId: "Settings.History.LimitError");
            Bind(excludedHistory, historyPanel, historyPanel, p => {
                foreach (string path in excludedHistory.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    if (!Path.IsPathFullyQualified(path)) throw new ArgumentException(UiText.Get("HistoryPathInvalid"));
                return p with { HistoryExcludedPaths = excludedHistory.Text.Trim() };
            });
            var sharingField = Bind(zoxide, historyPanel, historyPanel, p => p with { ZoxideEnabled = zoxide.IsOn, ZoxideRecordVisits = zoxide.IsOn, ZoxideSharingTipShown = p.ZoxideSharingTipShown || zoxide.IsOn });
            disableLegacySharing.Click += async (_, _) => {
                zoxide.IsOn = false; await CommitAsync(sharingField);
            };
            var powershellField = Bind(powershellPath, terminalPanel, terminalPanel, p => {
                string path = powershellPath.Text.Trim().Trim('"');
                if (path.Length > 0 && !Path.IsPathFullyQualified(path)) throw new ArgumentException(UiText.Get("PowerShellPathInvalid"));
                return p with { PowerShellPath = path };
            });
            pickedPathHandlers[powershellPath] = () => CommitAsync(powershellField);
            powershellMode.SelectionChanged += async (_, _) => await CommitAsync(powershellField);
            TextBox folderAppErrorInput = folderAppPath;
            var appField = Bind(appInputs, folderAppPanel, folderAppPanel, p => {
                folderAppErrorInput = folderAppArguments;
                FolderAppLauncher.ExpandArguments(folderAppArguments.Text, @"C:\");
                folderAppErrorInput = folderAppPath;
                if (!string.IsNullOrWhiteSpace(folderAppPath.Text)) FolderAppLauncher.CreateStartInfo(folderAppPath.Text, folderAppArguments.Text, @"C:\");
                return p with { FolderAppName = folderAppName.Text.Trim(), FolderAppPath = folderAppPath.Text.Trim().Trim('"'), FolderAppArguments = folderAppArguments.Text };
            }, grouped: true, capture: () => System.Text.Json.JsonSerializer.Serialize(new[] {
                folderAppName.Text.Trim(), folderAppPath.Text.Trim().Trim('"'), folderAppArguments.Text }),
                automationId: "Settings.ExternalApp.Error");
            pickedPathHandlers[folderAppPath] = () => CommitAsync(appField);
            categoryLeaving = page => {
                if (ReferenceEquals(page, folderAppPanel) && !pickingFolderApp && !settingsClosePending)
                    _ = CommitAsync(appField);
            };
            appInputs.LostFocus += (_, _) => appInputs.DispatcherQueue.TryEnqueue(() => {
                if (!settingsVisible || pickingFolderApp || settingsClosePending || settingsDialogOpen || content.XamlRoot is null || !ReferenceEquals(pageHost.Content, folderAppPanel)) return;
                for (var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(content.XamlRoot) as DependencyObject;
                    focused is not null; focused = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(focused))
                    if (ReferenceEquals(focused, appInputs)) return;
                _ = CommitAsync(appField);
            });
            void Identify(FrameworkElement control, string id) =>
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(control, id);
            Identify(folderAppName, "Settings.ExternalApp.DisplayName");
            Identify(folderAppPath, "Settings.ExternalApp.ExecutablePath");
            Identify(folderAppArguments, "Settings.ExternalApp.Arguments");
            Identify(historyLimit, "Settings.History.Limit");
            Bind(legacy, menuPanel, menuPanel, p => p with { ShowLegacyShellMenu = legacy.IsOn });
            Bind(modern, menuPanel, menuPanel, p => p with { ShowModernShellMenu = modern.IsOn });
            var menuField = Bind(menuRows, menuPanel, menuPanel, p => p with { ContextMenuCommands = string.Join(",", menuRows.Children.OfType<Grid>().Where(r => ((CheckBox)r.Children[0]).IsChecked == true).Select(r => (string)r.Tag)) });
            var newItemsField = Bind(newItemRows, menuPanel, menuPanel, p => p with { NewItemOrder = string.Join(",", newItemRows.Children.OfType<Grid>().Select(r => (string)r.Tag)) });
            Bind(legacyRows, extensionPanel, menuPanel, p => p with { PinnedLegacyVerbs = legacyRows.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToArray() });
            var modernField = Bind(modernRows, extensionPanel, menuPanel, p => {
                var rows = modernRows.Children.OfType<Grid>().ToArray();
                var hiddenCommands = hiddenModern.ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var row in rows) if (((CheckBox)row.Children[0]).IsChecked == true) hiddenCommands.Remove((string)row.Tag); else hiddenCommands.Add((string)row.Tag);
                var ids = rows.Select(r => (string)r.Tag).ToArray();
                return p with { HiddenModernCommands = string.Join(",", hiddenCommands.OrderBy(x => x)), ModernCommandOrder = string.Join(",", ids.Concat(modernOrder.Where(id => !ids.Contains(id)))) };
            });
            void BindReset(Button button, SettingsField field, Action reset) => button.Click += async (_, _) => {
                if (!await confirmSettingsReset(button)) return;
                reset();
                field.Watch();
                await CommitAsync(field);
            };
            confirmSettingsReset = async button => !settingsDialogOpen && await ShowSettingsDialogAsync(SettingsDialog("Settings.ResetConfirmation",
                (string)button.Content, UiText.Get("SettingsResetConfirmation"), UiText.Get("SettingsReset"), UiText.Get("Cancel")))
                == ContentDialogResult.Primary;
            BindReset(resetContentExclusions, exclusionsField, () => contentExclusions.Text = SearchOptions.DefaultContentExcludedExtensions);
            BindReset(resetMenu, menuField, () => FillMenuRows(ContextMenuLayout.Parse(ContextMenuLayout.DefaultOrder)));
            BindReset(resetNewItems, newItemsField, () => FillNewItemRows(null));
            BindReset(resetModern, modernField, () => {
                hiddenModern.Clear(); modernOrder.Clear(); modernRows.Children.Clear(); AddModernRows(modernKnown);
            });
            refreshSettingsHooks = () => { foreach (var field in fields) field.Watch(); };
            refreshDiscoveredSettings = () => {
                var clean = fields.Where(f => f.Page == menuPanel && !f.Dirty).ToArray();
                return () => { foreach (var field in clean) field.Saved = field.Capture(); };
            };
            Bind(logDays, diagnosticsPanel, diagnosticsPanel, p => p with { LogRetentionDays = Integer(logDays, 1, 90) });
            Bind(detailedLogs, diagnosticsPanel, diagnosticsPanel, p => p with { DetailedLogging = detailedLogs.IsOn });
            bool allowSettingsClose = false;
            async Task<bool> CloseSettingsAsync()
            {
                if (settingsClosePending || settingsDialogOpen) return false;
                if (pickingFolderApp || changingIntegration || profileBusy() || historyCleanup.IsRemoving() || !importFavorites.IsEnabled || !scanLegacy.IsEnabled || !loadModern.IsEnabled || !openPowerShell.IsEnabled)
                {
                    error.Text = UiText.Get("SettingsWaitForOperation");
                    settingsWindow.Activate();
                    return false;
                }
                settingsClosePending = true;
                try
                {
                    // Leaving the focused editor also commits NumberBox's internal text.
                    category.Focus(FocusState.Programmatic);
                    category.IsEnabled = pageHost.IsEnabled = false;
                    foreach (var field in fields) await CommitAsync(field);
                    if (fields.FirstOrDefault(f => f.Dirty) is { } problem)
                    {
                        var dialog = SettingsDialog("Settings.UnsavedChanges", UiText.Get("SettingsUnsaved"),
                            string.IsNullOrEmpty(problem.Status.Text) ? UiText.Get("SettingsSaveFailed") : problem.Status.Text,
                            UiText.Get("DiscardSettings"), UiText.Get("SettingsReturn"));
                        if (await ShowSettingsDialogAsync(dialog) != ContentDialogResult.Primary)
                        {
                            category.IsEnabled = pageHost.IsEnabled = true;
                            category.SelectedIndex = Array.IndexOf(pages, problem.Page);
                            var target = ReferenceEquals(problem, appField) ? folderAppErrorInput : problem.Control;
                            target.StartBringIntoView();
                            if (target is Control input) input.Focus(FocusState.Programmatic);
                            settingsWindow.Activate();
                            return false;
                        }
                    }
                    allowSettingsClose = true; settingsWindow.Close(); return true;
                }
                finally
                {
                    if (!allowSettingsClose) category.IsEnabled = pageHost.IsEnabled = true;
                    settingsClosePending = false;
                }
            }
            _closeSettingsAsync = CloseSettingsAsync;
            _forceCloseSettings = () => { allowSettingsClose = true; settingsWindow.Close(); };
            settingsWindow.AppWindow.Closing += async (_, args) => {
                if (allowSettingsClose) return;
                args.Cancel = true;
                await CloseSettingsAsync();
            };
            content.KeyDown += async (_, args) => {
                if (args.Key != Windows.System.VirtualKey.Escape || args.Handled) return;
                args.Handled = true; await CloseSettingsAsync();
            };
            openLogs.Click += async (_, _) => {
                openLogs.IsEnabled = false;
                try {
                    await Task.Run(() => Directory.CreateDirectory(AppLog.DirectoryPath));
                    var folder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(AppLog.DirectoryPath);
                    if (!await Windows.System.Launcher.LaunchFolderAsync(folder)) throw new IOException(UiText.Get("LogsOpenFailed"));
                } catch (Exception ex) { error.Text = UiText.ErrorMessage(ex.Message); }
                finally { openLogs.IsEnabled = true; }
            };
            foreach (var page in pages) ArrangeSettingsToggles(page);
            settingsVisible = true;
            if (!_settingsWritable) error.Text = UiText.Get("SettingsReadFailed");
            _settingsOpening = false;
            try { settingsWindow.Activate(); await settingsClosed.Task; }
            finally
            {
                settingsVisible = false;
                historyCleanup.Cancel();
                LeftPane.CommandStateChanged -= RefreshPaneVisibility;
                RightPane.CommandStateChanged -= RefreshPaneVisibility;
            }
        }
        catch (Exception ex)
        {
            _forceCloseSettings?.Invoke();
            ReportError(UiText.Get("Settings"), ex, hasFailureHeadline: false);
        }
        finally
        {
            if (ReferenceEquals(_settingsWindow, settingsWindow))
            {
                _settingsWindow = null; _settingsOpening = false;
                _closeSettingsAsync = null; _forceCloseSettings = null; _selectSettingsCategory = null;
            }
        }
    }
}
