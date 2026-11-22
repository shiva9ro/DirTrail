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
    private readonly AppPreferencesStore _preferencesStore = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DirTrail", "settings.json"));
    private AppPreferences _preferences = new();
    private bool _startupStarted, _sessionReady, _settingsWritable, _closing, _allowClose;
    private Task _lastSave = Task.CompletedTask;
    private bool _dialogOpen;
    private readonly CancellationTokenSource _zoxideShutdown = new();
    private Task _zoxideWrites = Task.CompletedTask;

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
        try { await new ZoxideService(string.IsNullOrWhiteSpace(executable) ? ZoxideService.FindExecutable() ?? "" : executable).AddAsync(path, _zoxideShutdown.Token); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("zoxide add: " + ex.Message); }
    }

    private async Task RefreshZoxideHistoryAsync()
    {
        ZoxideService.Log($"history enabled={_preferences.ZoxideEnabled} recordVisits={_preferences.ZoxideRecordVisits} exe={_preferences.ZoxidePath}");
        if (!_preferences.ZoxideEnabled) { SharedTree.SetExternalHistory(Array.Empty<string>()); return; }
        try { SharedTree.SetExternalHistory(await new ZoxideService(ZoxideExecutable()).QueryAsync(_zoxideShutdown.Token)); }
        catch (Exception ex) { ZoxideService.Log("history failed: " + ex.Message); }
    }

    private void ApplyMenuSettings()
    {
        AppLog.Configure(_preferences.LogRetentionDays, _preferences.DetailedLogging);
        FolderViewSettingsStore.Remember = _preferences.RememberFolderViews;
        DirTrail.Models.FileItem.ShowExtensions = _preferences.ShowFileExtensions;
        LeftPane.RefreshFileNames(); RightPane.RefreshFileNames();
        OperationCenter.ApplyRetention(_preferences.CompletedOperationLimit);
        LeftPane.OfficePreviewToolPath = RightPane.OfficePreviewToolPath = _preferences.OfficeOxidePath;
        LeftPane.PinnedLegacyVerbs = RightPane.PinnedLegacyVerbs = _preferences.PinnedLegacyVerbs;
        LeftPane.ContextMenuCommands = RightPane.ContextMenuCommands = _preferences.ContextMenuCommands;
        LeftPane.NewItemOrder = RightPane.NewItemOrder = _preferences.NewItemOrder;
        LeftPane.HiddenModernCommands = RightPane.HiddenModernCommands = _preferences.HiddenModernCommands;
        LeftPane.ModernCommandOrder = RightPane.ModernCommandOrder = _preferences.ModernCommandOrder;
        LeftPane.ShowLegacyShellMenu = RightPane.ShowLegacyShellMenu = _preferences.ShowLegacyShellMenu;
        LeftPane.ShowModernShellMenu = RightPane.ShowModernShellMenu = _preferences.ShowModernShellMenu;
    }

    private void ReportError(string title, Exception error)
    {
        AppStatus.Title = title;
        AppStatus.Message = UiText.ErrorMessage(error.Message);
        AppStatus.IsOpen = true;
    }

    private async void Startup_Loaded(object sender, RoutedEventArgs e)
    {
        if (_startupStarted) return;
        _startupStarted = true;
        WindowRoot.IsHitTestVisible = false;
        LeftPane.IsEnabled = RightPane.IsEnabled = SharedTree.IsEnabled = SharedCommands.IsEnabled = false;
        try
        {
            AppLog.Configure(_preferences.LogRetentionDays, _preferences.DetailedLogging);
            FolderViewSettingsStore.Remember = _preferences.RememberFolderViews;
            DirTrail.Models.FileItem.ShowExtensions = _preferences.ShowFileExtensions;
            await SharedTree.ConfigureHistoryAsync(_preferences.HistoryLimit);
            _previewVisible = _preferences.PreviewVisible;
            _previewWidth = double.IsFinite(_preferences.PreviewWidth) ? Math.Clamp(_preferences.PreviewWidth, 180, 800) : 320;
            _sidebarWidth = double.IsFinite(_preferences.SidebarWidth) ? Math.Clamp(_preferences.SidebarWidth, 140, 600) : 220;
            ApplySidebarWidth();
            SharedTree.ConfigureHome(_preferences.HomeFolders);
            await Task.WhenAll(LeftPane.InitializeLocationAsync(_preferences.StartPath(true)),
                RightPane.InitializeLocationAsync(_preferences.StartPath(false)));
            if (_closing) return;
            if (_preferences.RestoreSession)
            {
                LeftPane.RestoreTabs(_preferences.LeftTabs);
                RightPane.RestoreTabs(_preferences.RightTabs);
            }
            Activate(!_preferences.RestoreSession || _preferences.LeftActive);
            _dualPane = _preferences.DualPane;
            ApplyPaneMode();

            _sessionReady = true;
            InitializeNativeDrop();
            ApplyMenuSettings();
            _ = RefreshZoxideHistoryAsync();
        }
        finally
        {
            WindowRoot.IsHitTestVisible = true;
            LeftPane.IsEnabled = RightPane.IsEnabled = SharedTree.IsEnabled = SharedCommands.IsEnabled = true;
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
        if (!_forceExit && _preferences.LeaveAppRunning && _sessionReady && EnterBackground()) return;
        try { if (!await ConfirmExitAsync()) { _forceExit = false; return; } }
        catch (Exception ex) { _forceExit = false; AppLog.Write("lifetime", "exit confirmation failed", ex); return; }
        SaveSession();
        if (!_background) SaveWindowPlacement();
        _closing = true;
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
        if (_dialogOpen || !_sessionReady) return;
        bool openLogsAfterClose = false;
        _dialogOpen = true;
        try
        {
            Action refreshSettingsHooks = () => { };
            var language = new ComboBox { Header = UiText.Get("Language"), ItemsSource = new[] { UiText.Get("LanguageSystem"), "日本語", "English" },
                SelectedIndex = _preferences.UiLanguage == "ja" ? 1 : _preferences.UiLanguage == "en" ? 2 : 0 };
            var restore = new CheckBox { Content = UiText.Get("RestoreSession"), IsChecked = _preferences.RestoreSession };
            var leaveRunning = new CheckBox { Content = UiText.Get("LeaveRunning"), IsChecked = _preferences.LeaveAppRunning };
            var restoreWindow = new CheckBox { Content = UiText.Get("RestoreWindow"), IsChecked = _preferences.RestoreWindow };
            var left = new TextBox { Header = UiText.Get("StartLeft"), Text = _preferences.LeftStart };
            var right = new TextBox { Header = UiText.Get("StartRight"), Text = _preferences.RightStart };
            void UpdateStarts() { left.IsEnabled = right.IsEnabled = restore.IsChecked != true; }
            restore.Checked += (_, _) => UpdateStarts();
            restore.Unchecked += (_, _) => UpdateStarts();
            UpdateStarts();
            var executable = new TextBox { Header = UiText.Get("ToolRg"), Text = _preferences.RipgrepPath };
            var officePath = new TextBox { Header = UiText.Get("ToolOffice"), Text = _preferences.OfficeOxidePath };
            var contentExclusions = new TextBox { Header = UiText.Get("SearchExcluded"), Text = _preferences.ContentSearchExcludedExtensions, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
            var resetContentExclusions = new Button { Content = UiText.Get("SearchExcludedReset") };
            resetContentExclusions.Click += (_, _) => contentExclusions.Text = SearchOptions.DefaultContentExcludedExtensions;
            var localEnumeration = new NumberBox { Header = UiText.Get("LocalEnumParallel"), Minimum = 1, Maximum = SearchOptions.MaxEnumerationParallelism, Value = _preferences.LocalFolderDiscoveryParallelism };
            var networkEnumeration = new NumberBox { Header = UiText.Get("NetworkEnumParallel"), Minimum = 1, Maximum = SearchOptions.MaxEnumerationParallelism, Value = _preferences.NetworkFolderDiscoveryParallelism };
            var networkSearchAllocation = new ComboBox
            {
                Header = UiText.Get("NetworkSearchAllocation"),
                ItemsSource = new[] { UiText.Get("NetworkSearchAllocationDefault"), UiText.Get("NetworkSearchAllocationRipgrep") },
                SelectedIndex = _preferences.NetworkSearchPreferRipgrep ? 1 : 0,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            var searchTimeout = new NumberBox { Header = UiText.Get("SearchTimeout"), Minimum = 1, Maximum = 3600, Value = _preferences.SearchTimeoutSeconds };
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var zoxide = new CheckBox { Content = UiText.Get("ZoxideCandidates"), IsChecked = _preferences.ZoxideEnabled };
            var record = new CheckBox { Content = UiText.Get("ZoxideRecord"), IsChecked = _preferences.ZoxideRecordVisits };
            var zoxidePath = new TextBox { Header = UiText.Get("ToolZoxide"), Text = _preferences.ZoxidePath };
            var recordHistory = new CheckBox { Content = UiText.Get("RecordVisits"), IsChecked = _preferences.RecordHistory };
            var historyLimit = new NumberBox { Header = UiText.Get("HistoryLimit"), Minimum = 100, Maximum = 10000, Value = _preferences.HistoryLimit, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
            var excludedHistory = new TextBox { Header = UiText.Get("HistoryExclude"), AcceptsReturn = true, Text = _preferences.HistoryExcludedPaths, MinHeight = 80 };
            var rememberViews = new CheckBox { Content = UiText.Get("RememberView"), IsChecked = _preferences.RememberFolderViews };
            var extensions = new CheckBox { Content = UiText.Get("ShowExtensions"), IsChecked = _preferences.ShowFileExtensions };
            var hidden = new CheckBox { Content = UiText.Get("ShowHiddenActive"), IsChecked = ActivePane.ShowHidden };
            var system = new CheckBox { Content = UiText.Get("ShowSystemActive"), IsChecked = ActivePane.ShowSystem };
            var completedLimit = new NumberBox { Header = UiText.Get("CompletedLimit"), Minimum = 5, Maximum = 100, Value = _preferences.CompletedOperationLimit, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
            var powershellPath = new TextBox { Header = UiText.Get("ToolPowerShell"), Text = _preferences.PowerShellPath };
            var displayPanel = new StackPanel { Spacing = 12 };
            displayPanel.Children.Add(extensions); displayPanel.Children.Add(rememberViews);
            displayPanel.Children.Add(hidden); displayPanel.Children.Add(system);
            displayPanel.Children.Add(new TextBlock { Text = UiText.Get("ViewSettingsHelp"), TextWrapping = TextWrapping.Wrap });
            var operationPanel = new StackPanel { Spacing = 12 };
            operationPanel.Children.Add(new TextBlock { Text = UiText.Get("DeleteBehaviorHelp"), TextWrapping = TextWrapping.Wrap });
            operationPanel.Children.Add(completedLimit);
            operationPanel.Children.Add(new TextBlock { Text = UiText.Get("CompletionHelp"), TextWrapping = TextWrapping.Wrap });
            var terminalPanel = new StackPanel { Spacing = 12 };
            terminalPanel.Children.Add(new TextBlock { Text = UiText.Get("TerminalHelp"), TextWrapping = TextWrapping.Wrap });
            terminalPanel.Children.Add(powershellPath);
            void AddToolStatus(StackPanel parent, TextBox input, Func<string?> find, string? automatic = null, bool userTools = false)
            {
                input.PlaceholderText = UiText.Get("ToolFullPath");
                parent.Children.Add(new TextBlock { Text = automatic ?? UiText.Get("AutomaticToolHelp"), TextWrapping = TextWrapping.Wrap });
                var state = new TextBlock { TextWrapping = TextWrapping.Wrap };
                var check = new Button { Content = userTools ? UiText.Get("Redetect") : UiText.Get("CheckExecutable") };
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
                if (userTools)
                {
                    parent.Children.Add(new TextBlock { Text = UiText.Get("ToolDirectoryPrefix") + SearchTools.UserToolsDirectory +
                        UiText.Get("ToolDirectoryHelp"), TextWrapping = TextWrapping.Wrap });
                    var openTools = new Button { Content = UiText.Get("OpenToolsFolder") };
                    openTools.Click += (_, _) =>
                    {
                        try
                        {
                            string path = SearchTools.UserToolsDirectory;
                            Directory.CreateDirectory(path);
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
                        }
                        catch (Exception ex) { state.Text = UiText.Get("OpenFailedPrefix") + UiText.ErrorMessage(ex.Message); }
                    };
                    parent.Children.Add(openTools);
                }
                _ = Update();
            }
            AddToolStatus(terminalPanel, powershellPath, () => ShellLauncher.FindPowerShell());
            var folderAppPanel = new StackPanel { Spacing = 12 };
            var folderAppName = new TextBox { Header = UiText.Get("DisplayName"), Text = _preferences.FolderAppName };
            var folderAppPath = new TextBox { Header = UiText.Get("ExecutablePath"), Text = _preferences.FolderAppPath };
            var folderAppArguments = new TextBox { Header = UiText.Get("LaunchArguments"), Text = _preferences.FolderAppArguments, PlaceholderText = UiText.Get("ArgsExample") };
            folderAppPanel.Children.Add(new TextBlock { Text = UiText.Get("FolderAppHelp"), TextWrapping = TextWrapping.Wrap });
            folderAppPanel.Children.Add(folderAppName);
            folderAppPanel.Children.Add(folderAppPath);
            AddToolStatus(folderAppPanel, folderAppPath, FolderAppLauncher.FindVSCode, UiText.Get("FolderAppDetection"));
            folderAppPanel.Children.Add(folderAppArguments);
            folderAppPanel.Children.Add(new TextBlock { Text = UiText.Get("FolderAppArgs"), TextWrapping = TextWrapping.Wrap });
            var panel = new StackPanel { Spacing = 12 };
            var generalPanel = panel;
            var homeOptions = HomeFolders.Get().Select(entry => new CheckBox {
                Content = entry.Name, Tag = entry.Flag, IsChecked = (_preferences.HomeFolders & entry.Flag) != 0 }).ToArray();
            panel.Children.Add(new TextBlock { Text = UiText.Get("HomeFolders"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            foreach (var option in homeOptions) panel.Children.Add(option);
            panel.Children.Add(new TextBlock { Text = UiText.Get("HomeImportHelp"), TextWrapping = TextWrapping.Wrap });
            var searchPanel = new StackPanel { Spacing = 12 };
            var toolsPanel = new StackPanel { Spacing = 12 };
            var historyPanel = new StackPanel { Spacing = 12 };
            var menuPanel = new StackPanel { Spacing = 12 };
            var extensionPanel = new StackPanel { Spacing = 12 };
            var legacy = new CheckBox { Content = UiText.Get("LegacyMenuSetting"), IsChecked = _preferences.ShowLegacyShellMenu };
            var modern = new CheckBox { Content = UiText.Get("ModernMenuSetting"), IsChecked = _preferences.ShowModernShellMenu };
            panel.Children.Add(language);
            panel.Children.Add(new TextBlock { Text = UiText.Get("LanguageRestart"), TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(leaveRunning);
            panel.Children.Add(restoreWindow);
            panel.Children.Add(new TextBlock { Text = UiText.Get("DefaultWindowHelp"), TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(restore); panel.Children.Add(left); panel.Children.Add(right);
            toolsPanel.Children.Add(new TextBlock { Text = UiText.Get("ToolsHelp"), TextWrapping = TextWrapping.Wrap });
            toolsPanel.Children.Add(executable);
            AddToolStatus(toolsPanel, executable, () => FileSearch.FindRipgrep(), userTools: true);
            toolsPanel.Children.Add(officePath);
            AddToolStatus(toolsPanel, officePath, () => SearchTools.Resolve("office-oxide", ""), userTools: true);
            searchPanel.Children.Add(new TextBlock { Text = UiText.Get("SearchSettingsHelp"), TextWrapping = TextWrapping.Wrap });
            searchPanel.Children.Add(new TextBlock { Text = UiText.Get("SearchParallelHelp"), TextWrapping = TextWrapping.Wrap });
            searchPanel.Children.Add(localEnumeration); searchPanel.Children.Add(networkEnumeration);
            searchPanel.Children.Add(networkSearchAllocation); searchPanel.Children.Add(searchTimeout);
            searchPanel.Children.Add(contentExclusions);
            searchPanel.Children.Add(resetContentExclusions);
            searchPanel.Children.Add(new TextBlock { Text = UiText.Get("SearchExcludeHelp"), TextWrapping = TextWrapping.Wrap });
            historyPanel.Children.Add(recordHistory); historyPanel.Children.Add(historyLimit); historyPanel.Children.Add(excludedHistory);
            historyPanel.Children.Add(new TextBlock { Text = UiText.Get("HistoryRetentionHelp"), TextWrapping = TextWrapping.Wrap });
            var clearHistory = new Button { Content = UiText.Get("ClearHistory") };
            var confirmClear = new Flyout();
            var confirmBody = new StackPanel { Spacing = 8 };
            confirmBody.Children.Add(new TextBlock { Text = UiText.Get("ClearHistoryHelp"), TextWrapping = TextWrapping.Wrap, MaxWidth = 320 });
            var executeClear = new Button { Content = UiText.Get("ClearHistoryConfirm") };
            confirmBody.Children.Add(executeClear); confirmClear.Content = confirmBody; clearHistory.Flyout = confirmClear;
            executeClear.Click += async (_, _) => { executeClear.IsEnabled = false; try { await SharedTree.ClearVisitHistoryAsync(); confirmClear.Hide(); } catch (Exception ex) { error.Text = UiText.ErrorMessage(ex.Message); } finally { executeClear.IsEnabled = true; } };
            historyPanel.Children.Add(clearHistory);
            historyPanel.Children.Add(new TextBlock { Text = UiText.Get("ZoxideIntegration"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            historyPanel.Children.Add(record); historyPanel.Children.Add(zoxide);
            toolsPanel.Children.Add(zoxidePath);
            AddToolStatus(toolsPanel, zoxidePath, () => ZoxideService.FindExecutable(), userTools: true);
            historyPanel.Children.Add(new TextBlock { Text = UiText.Get("ZoxideHelp"), TextWrapping = TextWrapping.Wrap });
            panel = menuPanel;
            panel.Children.Add(legacy); panel.Children.Add(modern);
            panel.Children.Add(new TextBlock { Text = UiText.Get("ShellMenuHelp"), TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(new TextBlock { Text = UiText.Get("MenuOrder"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            var menuRows = new StackPanel { Spacing = 4 };
            var selectedCommands = ContextMenuLayout.Parse(_preferences.ContextMenuCommands);
            void FillMenuRows(string[] selected)
            {
                menuRows.Children.Clear();
                foreach (var id in System.Linq.Enumerable.Concat(selected, System.Linq.Enumerable.Select(ContextMenuLayout.Commands, x => x.Id)))
                {
                    if (ContextMenuLayout.IsPrimary(id)) continue;
                    if (System.Linq.Enumerable.Any(menuRows.Children.OfType<StackPanel>(), row => (string)row.Tag == id)) continue;
                    var entry = System.Linq.Enumerable.First(ContextMenuLayout.Commands, x => x.Id == id);
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Tag = id };
                    var check = new CheckBox { Content = UiText.MenuLabel(entry.Label), IsChecked = System.Linq.Enumerable.Contains(selected, id), Width = 310 };
                    var up = new Button { Content = "↑" };
                    var down = new Button { Content = "↓" };
                    void Move(int delta)
                    {
                        int index = menuRows.Children.IndexOf(row), next = index + delta;
                        if (next < 0 || next >= menuRows.Children.Count) return;
                        menuRows.Children.RemoveAt(index); menuRows.Children.Insert(next, row);
                    }
                    up.Click += (_, _) => Move(-1); down.Click += (_, _) => Move(1);
                    row.Children.Add(check); row.Children.Add(up); row.Children.Add(down); menuRows.Children.Add(row);
                }
            }
            FillMenuRows(selectedCommands);
            panel.Children.Add(menuRows);
            var resetMenu = new Button { Content = UiText.Get("MenuReset") };
            resetMenu.Click += (_, _) => FillMenuRows(ContextMenuLayout.Parse(ContextMenuLayout.DefaultOrder));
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
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Tag = id };
                    row.Children.Add(new TextBlock { Text = label, Width = 310, VerticalAlignment = VerticalAlignment.Center });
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
                            newItemRows.Children.Insert(next, row);
                            button.Focus(FocusState.Programmatic);
                        };
                        row.Children.Add(button);
                    }
                    AddMoveButton("↑", "NewItemMoveUp", -1);
                    AddMoveButton("↓", "NewItemMoveDown", 1);
                    newItemRows.Children.Add(row);
                }
            }
            FillNewItemRows(_preferences.NewItemOrder);
            panel.Children.Add(newItemRows);
            var resetNewItems = new Button { Content = UiText.Get("NewItemReset") };
            resetNewItems.Click += (_, _) => FillNewItemRows(null);
            panel.Children.Add(resetNewItems);
            panel = extensionPanel;

            await ExplorerCommands.ResolveSavedTitlesAsync(
                _preferences.HiddenModernCommands.Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Concat(_preferences.ModernCommandOrder.Split(',', StringSplitOptions.RemoveEmptyEntries)));
            var knownMenus = await MenuDiscoveryStore.ReadAsync();
            var legacyRows = new StackPanel { Spacing = 4 };
            var legacyChosen = _preferences.PinnedLegacyVerbs.ToList();
            foreach (string verb in legacyChosen.Concat(knownMenus.Legacy.Select(item => item.Id)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string title = knownMenus.Legacy.FirstOrDefault(item => item.Id.Equals(verb, StringComparison.OrdinalIgnoreCase))?.Title ?? UiText.Get("LegacyUnknown");
                legacyRows.Children.Add(new CheckBox { Content = title, Tag = verb,
                    IsChecked = legacyChosen.Contains(verb, StringComparer.OrdinalIgnoreCase) });
            }
            var loadLegacy = new Button { Content = UiText.Get("AddDynamicCommands") };
            var scanLegacy = new Button { Content = UiText.Get("LoadLegacyCommands") };
            var dynamicLegacy = new TextBlock { TextWrapping = TextWrapping.Wrap };
            scanLegacy.Click += async (_, _) =>
            {
                scanLegacy.IsEnabled = false;
                loadLegacy.IsEnabled = false;
                try
                {
                    var result = await LegacyMenuCatalog.ReadAsync();
                    // Preserve names learned from an actual Shell menu in preference to registry fallbacks.
                    var saved = await MenuDiscoveryStore.ReadAsync();
                    var candidates = MenuDiscoveryStore.Merge(result.Commands, saved.Legacy);
                    await MenuDiscoveryStore.RememberAsync(false, candidates);
                    foreach (var entry in candidates)
                    {
                        var row = legacyRows.Children.OfType<CheckBox>().FirstOrDefault(c =>
                            string.Equals(c.Tag as string, entry.Id, StringComparison.OrdinalIgnoreCase));
                        if (row is null) legacyRows.Children.Add(new CheckBox { Content = entry.Title, Tag = entry.Id,
                            IsChecked = legacyChosen.Contains(entry.Id, StringComparer.OrdinalIgnoreCase) });
                        else row.Content = entry.Title;
                    }
                    dynamicLegacy.Text = UiText.Format("LegacyCounts", result.Commands.Length, result.DynamicExtensions.Length)
                        + (result.Skipped > 0 ? UiText.Format("UnreadableCount", result.Skipped) : "")
                        + UiText.Get("DynamicPrefix") + string.Join("、", result.DynamicExtensions)
                        + UiText.Get("DynamicHelp");
                    AppLog.Write("legacy-discovery", $"commands={result.Commands.Length} handlers={result.DynamicExtensions.Length} skipped={result.Skipped}");
                }
                catch (Exception ex) { dynamicLegacy.Text = UiText.Get("LoadCommandsFailed") + UiText.ErrorMessage(ex.Message); AppLog.Write("legacy-discovery", "failed", ex); }
                finally { scanLegacy.IsEnabled = true; loadLegacy.IsEnabled = true; refreshSettingsHooks(); }
            };
            var legacyNote = new TextBlock {
                Text = UiText.Get("LegacyPinsHelp"),
                TextWrapping = TextWrapping.Wrap };
            extensionPanel.Children.Add(new TextBlock { Text = UiText.Get("PinnedLegacy"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            extensionPanel.Children.Add(legacyNote);
            extensionPanel.Children.Add(scanLegacy);
            extensionPanel.Children.Add(dynamicLegacy);
            extensionPanel.Children.Add(loadLegacy);
            extensionPanel.Children.Add(legacyRows);
            loadLegacy.Click += async (_, _) =>
            {
                loadLegacy.IsEnabled = false;
                try
                {
                    var entries = await ActivePane.GetLegacyCustomizationEntriesAsync();
                    foreach (var entry in entries)
                    {
                        var existing = legacyRows.Children.OfType<CheckBox>()
                            .FirstOrDefault(row => string.Equals((string)row.Tag, entry.Verb, StringComparison.OrdinalIgnoreCase));
                        if (existing is not null) existing.Content = entry.Title;
                        else legacyRows.Children.Add(new CheckBox { Content = entry.Title, Tag = entry.Verb, IsChecked = false });
                    }
                    legacyNote.Text = entries.Length == 0 ? UiText.Get("NoNewCommands")
                        : UiText.Get("PinnedLegacyHelp");
                }
                catch (Exception ex) { legacyNote.Text = UiText.Get("LoadCommandsFailed") + UiText.ErrorMessage(ex.Message); }
                finally { loadLegacy.IsEnabled = true; refreshSettingsHooks(); }
            };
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
                    var existing = modernRows.Children.OfType<StackPanel>()
                        .FirstOrDefault(row => string.Equals((string)row.Tag, id, StringComparison.OrdinalIgnoreCase));
                    if (existing is not null) { ((CheckBox)existing.Children[0]).Content = entry.Title; continue; }
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Tag = id };
                    var check = new CheckBox { Content = entry.Title, IsChecked = !hiddenModern.Contains(id), Width = 310 };
                    var up = new Button { Content = "↑" }; var down = new Button { Content = "↓" };
                    void Move(int delta)
                    {
                        int i = modernRows.Children.IndexOf(row), next = i + delta;
                        if (next < 0 || next >= modernRows.Children.Count) return;
                        modernRows.Children.RemoveAt(i); modernRows.Children.Insert(next, row);
                    }
                    up.Click += (_, _) => Move(-1); down.Click += (_, _) => Move(1);
                    row.Children.Add(check); row.Children.Add(up); row.Children.Add(down); modernRows.Children.Add(row);
                }
            }
            AddModernRows(modernKnown);
            var loadModern = new Button { Content = UiText.Get("LoadModernCommands") };
            loadModern.Click += async (_, _) =>
            {
                loadModern.IsEnabled = false;
                try
                {
                    var entries = await ActivePane.GetModernCustomizationEntriesAsync();
                    var candidates = entries.Select(entry => new MenuCandidate(entry.ClassId.ToString("D"), entry.Title)).ToArray();
                    modernKnown = MenuDiscoveryStore.Merge(modernKnown, candidates);
                    AddModernRows(candidates);
                    if (entries.Length == 0) error.Text = UiText.Get("NoNewCommands");
                }
                catch (Exception ex) { error.Text = UiText.ErrorMessage(ex.Message); }
                finally { loadModern.IsEnabled = true; refreshSettingsHooks(); }
            };
            panel.Children.Add(loadModern); panel.Children.Add(modernRows);
            var resetModern = new Button { Content = UiText.Get("ResetModernCommands") };
            resetModern.Click += (_, _) => {
                hiddenModern.Clear(); modernOrder.Clear(); modernRows.Children.Clear(); AddModernRows(modernKnown);
            };
            panel.Children.Add(resetModern);
            menuPanel.Children.Add(new Expander { Header = UiText.Get("OtherAppCommands"), Content = extensionPanel, HorizontalAlignment = HorizontalAlignment.Stretch });
            var logDays = new NumberBox { Header = UiText.Get("LogRetention"), Minimum = 1, Maximum = 90, Value = _preferences.LogRetentionDays, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
            var detailedLogs = new CheckBox { Content = UiText.Get("DetailedLogs"), IsChecked = _preferences.DetailedLogging };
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
            var setDefault = new ToggleSwitch { Header = UiText.Get("OpenFoldersDirTrail") };
            var menuResult = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var defaultResult = new TextBlock { TextWrapping = TextWrapping.Wrap };
            bool refreshingIntegration = false, changingIntegration = false;
            void RefreshIntegration()
            {
                refreshingIntegration = true;
                try
                {
                    var state = ShellRegistration.ReadStatus();
                    registerMenu.IsOn = state.Menu == "登録済み";
                    setDefault.IsOn = state.Default == "DirTrail";
                    registerMenu.IsEnabled = !changingIntegration && ShellRegistration.SupportsMenu;
                    setDefault.IsEnabled = !changingIntegration;
                    menuResult.Text = state.Menu is "登録済み" or "未登録" ? "" : UiText.Get("InstalledVersionOnly");
                }
                catch (Exception ex)
                {
                    registerMenu.IsEnabled = setDefault.IsEnabled = false;
                    menuResult.Text = UiText.Get("RegistrationCheckFailed") + UiText.ErrorMessage(ex.Message);
                }
                finally { refreshingIntegration = false; }
            }
            async Task ChangeIntegrationAsync(bool menu, bool enabled)
            {
                if (refreshingIntegration || changingIntegration) return;
                changingIntegration = true;
                registerMenu.IsEnabled = setDefault.IsEnabled = false;
                var result = menu ? menuResult : defaultResult;
                result.Text = UiText.Get("Changing");
                try
                {
                    await Task.Run(() => { if (menu) ShellRegistration.SetMenuEnabled(enabled); else ShellRegistration.SetDefaultEnabled(enabled); });
                    var state = ShellRegistration.ReadStatus();
                    bool actual = menu ? state.Menu == "登録済み" : state.Default == "DirTrail";
                    result.Text = actual == enabled ? "" : UiText.Get("RegistrationUnconfirmed");
                }
                catch (Exception ex) { result.Text = UiText.ErrorMessage(ex.Message); AppLog.Write("shell-registration", "failed", ex); }
                finally { changingIntegration = false; RefreshIntegration(); }
            }
            registerMenu.Toggled += async (_, _) => await ChangeIntegrationAsync(true, registerMenu.IsOn);
            setDefault.Toggled += async (_, _) => await ChangeIntegrationAsync(false, setDefault.IsOn);
            integrationPanel.Children.Add(registerMenu); integrationPanel.Children.Add(menuResult);
            integrationPanel.Children.Add(setDefault);
            integrationPanel.Children.Add(new TextBlock { Text = UiText.Get("RegistrationRestoreHelp"), TextWrapping = TextWrapping.Wrap });
            integrationPanel.Children.Add(defaultResult);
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
            chooseFavorites.Children.Add(favoriteList); chooseFavorites.Children.Add(applyFavorites);
            favoritesPanel.Children.Add(exportFavorites); favoritesPanel.Children.Add(chooseFavorites); favoritesPanel.Children.Add(exportResult);
            integrationPanel.Children.Add(new TextBlock { Text = UiText.Get("ExternalFolderHelp"), TextWrapping = TextWrapping.Wrap });
            var pages = new[] { generalPanel, displayPanel, operationPanel, searchPanel, historyPanel, menuPanel, terminalPanel, folderAppPanel, integrationPanel, favoritesPanel, diagnosticsPanel, toolsPanel };
            var labels = new[] { "起動", "表示", "ファイル操作", "検索", "履歴", "右クリックメニュー", "ターミナル", "外部アプリ", "Windows連携", "お気に入り", "診断", "外部ツール" };
            var category = new ListView { SelectionMode = ListViewSelectionMode.Single };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(category, UiText.Get("SettingsCategories"));
            var displayLabels = labels.Select(label => UiText.Get(label switch { "起動" => "Startup", "表示" => "View", "ファイル操作" => "FileOperations", "検索" => "Search", "履歴" => "History", "右クリックメニュー" => "ContextMenu", "ターミナル" => "Terminal", "外部アプリ" => "ExternalApps", "Windows連携" => "WindowsIntegration", "お気に入り" => "Favorites", "診断" => "Diagnostics", "外部ツール" => "ExternalTools", _ => throw new InvalidOperationException("Unknown settings category") })).ToArray();
            foreach (string label in displayLabels)
                category.Items.Add(new ListViewItem { Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap },
                    HorizontalContentAlignment = HorizontalAlignment.Stretch });
            var heading = new TextBlock { Text = displayLabels[0], FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 16), TextWrapping = TextWrapping.Wrap };
            var pageHost = new ScrollViewer { Content = generalPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Enabled };
            var rightContent = new Grid();
            rightContent.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rightContent.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            rightContent.Children.Add(heading);
            Grid.SetRow(pageHost, 1); rightContent.Children.Add(pageHost);
            category.SelectionChanged += (_, _) =>
            {
                if (category.SelectedIndex < 0) return;
                if (pages[category.SelectedIndex] == integrationPanel) RefreshIntegration();
                heading.Text = displayLabels[category.SelectedIndex];
                var page = pages[category.SelectedIndex];
                pageHost.HorizontalScrollMode = page == searchPanel ? ScrollMode.Disabled : ScrollMode.Enabled;
                pageHost.HorizontalScrollBarVisibility = page == searchPanel ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
                pageHost.Content = page;
                pageHost.ChangeView(0, 0, null);
            };
            category.SelectedIndex = Math.Max(0, Array.IndexOf(labels, initialCategory));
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
            var hint = new TextBlock { Text = UiText.Get("SettingsAutoSave"), TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(hint, 1); layout.Children.Add(hint);
            Grid.SetRow(error, 2); layout.Children.Add(error);
            var dialog = new ContentDialog { XamlRoot = WindowRoot.XamlRoot, Title = UiText.Get("Settings"),
                Content = layout,
                CloseButtonText = UiText.Get("Close") };

            // XamlRoot sizes are logical pixels, so this also fits 150% displays.
            void FitSettings()
            {
                double width = Math.Max(1, Math.Min(880, WindowRoot.XamlRoot.Size.Width - 96));
                layout.Width = width;
                layout.Height = Math.Max(1, Math.Min(520, WindowRoot.XamlRoot.Size.Height - 240));
                navigationWidth.Width = new GridLength(width < 600 ? 140 : 180);
                dialog.Resources["ContentDialogMaxWidth"] = width + 48;
            }
            FitSettings();
            void SettingsRootChanged(XamlRoot root, XamlRootChangedEventArgs args) => FitSettings();
            var discardInvalid = new Button { Content = UiText.Get("DiscardSettings"), Visibility = Visibility.Collapsed };
            Grid.SetRow(discardInvalid, 3); layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); layout.Children.Add(discardInvalid);
            bool saving = false;
            async Task<bool> SaveSettingsAsync()
            {
                if (!_settingsWritable) { error.Text = UiText.Get("SettingsReadFailed"); discardInvalid.Visibility = Visibility.Visible; return false; }
                if (saving) return false;
                saving = true;
                try
                {
                    string NormalizeStart(string value)
                    {
                        value = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
                        if (value.Length == 0) return "";
                        if (!Path.IsPathFullyQualified(value)) throw new ArgumentException(UiText.Get("StartPathInvalid"));
                        return Path.GetFullPath(value);
                    }
                    string rg = executable.Text.Trim().Trim('"');
                    string office = officePath.Text.Trim().Trim('"');
                    if (office.Length > 0 && !Path.IsPathFullyQualified(office))
                        throw new ArgumentException(UiText.Get("SearchPathInvalid"));
                    if (!double.IsFinite(searchTimeout.Value))
                        throw new ArgumentException(UiText.Get("SearchNumbersInvalid"));
                    string zo = zoxidePath.Text.Trim().Trim('"');
                    if (zo.Length > 0 && !Path.IsPathFullyQualified(zo))
                        throw new ArgumentException(UiText.Get("ZoxidePathInvalid"));
                    if (rg.Length > 0 && !Path.IsPathFullyQualified(rg))
                        throw new ArgumentException(UiText.Get("RgPathInvalid"));
                    string ps = powershellPath.Text.Trim().Trim('"');
                    if (ps.Length > 0 && !Path.IsPathFullyQualified(ps)) throw new ArgumentException(UiText.Get("PowerShellPathInvalid"));
                    foreach (var excluded in excludedHistory.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        if (!Path.IsPathFullyQualified(excluded)) throw new ArgumentException(UiText.Get("HistoryPathInvalid"));
                    if (!double.IsFinite(historyLimit.Value) || !double.IsFinite(completedLimit.Value) || !double.IsFinite(logDays.Value)) throw new ArgumentException(UiText.Get("RetentionInvalid"));
                    FolderAppLauncher.ExpandArguments(folderAppArguments.Text, @"C:\");
                    if (!string.IsNullOrWhiteSpace(folderAppPath.Text))
                        FolderAppLauncher.CreateStartInfo(folderAppPath.Text, folderAppArguments.Text, @"C:\");
                    FileSearch.ParseExtensions(contentExclusions.Text);
                    var next = _preferences with {
                        UiLanguage = language.SelectedIndex == 1 ? "ja" : language.SelectedIndex == 2 ? "en" : "",
                        HomeFolders = homeOptions.Where(option => option.IsChecked == true).Sum(option => (int)option.Tag),
                        LogRetentionDays = (int)Math.Clamp(logDays.Value, 1, 90), DetailedLogging = detailedLogs.IsChecked == true,
                        RecordHistory = recordHistory.IsChecked == true, HistoryLimit = (int)Math.Clamp(historyLimit.Value, 100, 10000), HistoryExcludedPaths = excludedHistory.Text.Trim(),
                        RememberFolderViews = rememberViews.IsChecked == true, ShowFileExtensions = extensions.IsChecked == true,
                        CompletedOperationLimit = (int)Math.Clamp(completedLimit.Value, 5, 100), PowerShellPath = ps,
                        FolderAppName = folderAppName.Text.Trim(), FolderAppPath = folderAppPath.Text.Trim().Trim('"'), FolderAppArguments = folderAppArguments.Text,
                        LeaveAppRunning = leaveRunning.IsChecked == true, RestoreWindow = restoreWindow.IsChecked == true, RestoreSession = restore.IsChecked == true,
                        LeftStart = NormalizeStart(left.Text), RightStart = NormalizeStart(right.Text),
                        ContentSearchExcludedExtensions = contentExclusions.Text.Trim(),
                        RipgrepPath = rg,
                        OfficeOxidePath = office,
                        LocalFolderDiscoveryParallelism = double.IsFinite(localEnumeration.Value) ? (int)Math.Clamp(localEnumeration.Value, 1, SearchOptions.MaxEnumerationParallelism) : SearchOptions.MaxEnumerationParallelism,
                        NetworkFolderDiscoveryParallelism = double.IsFinite(networkEnumeration.Value) ? (int)Math.Clamp(networkEnumeration.Value, 1, SearchOptions.MaxEnumerationParallelism) : SearchOptions.MaxEnumerationParallelism,
                        NetworkSearchPreferRipgrep = networkSearchAllocation.SelectedIndex == 1,
                        SearchTimeoutSeconds = (int)Math.Clamp(searchTimeout.Value, 1, 3600),
                        ZoxideEnabled = zoxide.IsChecked == true, ZoxideRecordVisits = record.IsChecked == true, ZoxidePath = zo };
                    next = next with { ShowLegacyShellMenu = legacy.IsChecked == true, ShowModernShellMenu = modern.IsChecked == true,
                        ContextMenuCommands = string.Join(",", menuRows.Children.OfType<StackPanel>()
                            .Where(row => ((CheckBox)row.Children[0]).IsChecked == true).Select(row => (string)row.Tag)) };
                    var newItemOrder = newItemRows.Children.OfType<StackPanel>().Select(row => (string)row.Tag);
                    next = next with { NewItemOrder = newItemOrder.SequenceEqual(NewItemMenuLayout.Parse(null)) ? "" : string.Join(",", newItemOrder) };
                    var shownIds = modernRows.Children.OfType<StackPanel>().Select(row => (string)row.Tag).ToArray();
                    foreach (var row in modernRows.Children.OfType<StackPanel>())
                        if (((CheckBox)row.Children[0]).IsChecked == true) hiddenModern.Remove((string)row.Tag); else hiddenModern.Add((string)row.Tag);
                    next = next with { PinnedLegacyVerbs = legacyRows.Children.OfType<CheckBox>()
                        .Where(row => row.IsChecked == true).Select(row => (string)row.Tag).ToArray() };
                    next = next with { HiddenModernCommands = string.Join(",", hiddenModern.OrderBy(x => x)),
                        ModernCommandOrder = string.Join(",", shownIds.Concat(modernOrder.Where(id => !shownIds.Contains(id)))) };
                    bool changed = System.Text.Json.JsonSerializer.Serialize(next) != System.Text.Json.JsonSerializer.Serialize(_preferences);
                    if (changed)
                    {
                        var previous = _preferences;
                        _preferences = next;
                        try { _lastSave = _preferencesStore.SaveAsync(next); await _lastSave; }
                        catch { _preferences = previous; throw; }
                        AppLog.Write("menu-settings", "saved pinnedLegacy=" + string.Join(",", next.PinnedLegacyVerbs));
                        SharedTree.ConfigureHome(next.HomeFolders);
                        ApplyMenuSettings();
                        UpdateCommands();
                        if (previous.HistoryLimit != next.HistoryLimit) await SharedTree.ConfigureHistoryAsync(next.HistoryLimit);
                        if (previous.ZoxideEnabled != next.ZoxideEnabled || previous.ZoxidePath != next.ZoxidePath) _ = RefreshZoxideHistoryAsync();
                    }
                    if (ActivePane.ShowHidden != (hidden.IsChecked == true) || ActivePane.ShowSystem != (system.IsChecked == true))
                        ActivePane.SetHiddenVisibility(hidden.IsChecked == true, system.IsChecked == true);
                    error.Text = ""; discardInvalid.Visibility = Visibility.Collapsed;
                    return true;
                }
                catch (Exception ex) { error.Text = UiText.ErrorMessage(ex.Message); discardInvalid.Visibility = Visibility.Visible; return false; }
                finally { saving = false; }
            }
            var saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            bool settingsVisible = false;
            var watched = new System.Collections.Generic.HashSet<UIElement>();
            void WatchSettings(UIElement element)
            {
                if (watched.Add(element))
                {
                    if (element is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase button) button.Click += (_, _) => QueueSave();
                    if (element is TextBox text) text.LostFocus += (_, _) => QueueSave();
                    if (element is NumberBox number) number.ValueChanged += (_, _) => QueueSave();
                }
                if (element is Panel children) foreach (var child in children.Children) WatchSettings(child);
                else if (element is ContentControl control && control.Content is UIElement child) WatchSettings(child);
            }
            void QueueSave()
            {
                foreach (var page in pages) WatchSettings(page);
                if (!settingsVisible) return;
                saveTimer.Stop(); saveTimer.Start();
            }
            language.SelectionChanged += (_, _) => QueueSave();
            refreshSettingsHooks = QueueSave;
            foreach (var page in pages) WatchSettings(page);
            saveTimer.Tick += async (_, _) => {
                saveTimer.Stop();
                if (!settingsVisible) return;
                // Do not commit text or NumberBox drafts while the user is typing.
                if (Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(dialog.XamlRoot) is TextBox) return;
                await SaveSettingsAsync();
            };
            bool allowSettingsClose = false;
            dialog.Closing += async (_, args) => {
                if (allowSettingsClose) return;
                var deferral = args.GetDeferral();
                try {
                    while (saving) await Task.Delay(20);
                    args.Cancel = !await SaveSettingsAsync();
                    if (args.Cancel) openLogsAfterClose = false;
                } finally { deferral.Complete(); }
            };
            discardInvalid.Click += (_, _) => { if (saving) return; allowSettingsClose = true; openLogsAfterClose = false; dialog.Hide(); };
            openLogs.Click += async (_, _) => { while (saving) await Task.Delay(20); if (await SaveSettingsAsync()) { openLogsAfterClose = true; allowSettingsClose = true; dialog.Hide(); } };
            var settingsRoot = WindowRoot.XamlRoot;
            settingsRoot.Changed += SettingsRootChanged;
            dialog.Opened += (_, _) => { settingsVisible = true; if (!_settingsWritable) { error.Text = UiText.Get("SettingsReadFailed"); discardInvalid.Visibility = Visibility.Visible; } };
            try { await dialog.ShowAsync(); }
            finally { settingsVisible = false; saveTimer.Stop(); settingsRoot.Changed -= SettingsRootChanged; }
        }
        finally { _dialogOpen = false; }
        if (openLogsAfterClose)
        {
            try
            {
                await Task.Run(() => Directory.CreateDirectory(AppLog.DirectoryPath));
                var folder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(AppLog.DirectoryPath);
                if (!await Windows.System.Launcher.LaunchFolderAsync(folder))
                    throw new InvalidOperationException(UiText.Get("LogsOpenFailed"));
            }
            catch (Exception ex) { ReportError(UiText.Get("LogsOpenError"), ex); }
        }
    }
}
