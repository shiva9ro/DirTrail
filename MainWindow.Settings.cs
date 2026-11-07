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
        LeftPane.HiddenModernCommands = RightPane.HiddenModernCommands = _preferences.HiddenModernCommands;
        LeftPane.ModernCommandOrder = RightPane.ModernCommandOrder = _preferences.ModernCommandOrder;
        LeftPane.ShowLegacyShellMenu = RightPane.ShowLegacyShellMenu = _preferences.ShowLegacyShellMenu;
        LeftPane.ShowModernShellMenu = RightPane.ShowModernShellMenu = _preferences.ShowModernShellMenu;
    }

    private void ReportError(string title, Exception error)
    {
        AppStatus.Title = title;
        AppStatus.Message = error.Message;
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
        catch (Exception ex) { ReportError("設定を保存できませんでした", ex); }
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
            var restore = new CheckBox { Content = "前回の左右の場所・操作対象を復元", IsChecked = _preferences.RestoreSession };
            var leaveRunning = new CheckBox { Content = "×で閉じても通知領域に常駐する（完全終了は通知領域の右クリック → 終了）", IsChecked = _preferences.LeaveAppRunning };
            var restoreWindow = new CheckBox { Content = "前回のウィンドウ位置・サイズ・最大化状態を復元", IsChecked = _preferences.RestoreWindow };
            var left = new TextBox { Header = "固定の開始フォルダー：左（空欄はホーム）", Text = _preferences.LeftStart };
            var right = new TextBox { Header = "固定の開始フォルダー：右（空欄はホーム）", Text = _preferences.RightStart };
            void UpdateStarts() { left.IsEnabled = right.IsEnabled = restore.IsChecked != true; }
            restore.Checked += (_, _) => UpdateStarts();
            restore.Unchecked += (_, _) => UpdateStarts();
            UpdateStarts();
            var executable = new TextBox { Header = "ripgrep（rg.exe）— テキストの内容検索", Text = _preferences.RipgrepPath };
            var officePath = new TextBox { Header = "Office Oxide（office-oxide.exe）— Officeの内容検索・文字プレビュー", Text = _preferences.OfficeOxidePath };
            var pdfPath = new TextBox { Header = "pdftotext（Poppler等）— PDFの内容検索", Text = _preferences.PdfToTextPath };
            var contentExclusions = new TextBox { Header = "内容検索から除外する拡張子（セミコロン区切り）", Text = _preferences.ContentSearchExcludedExtensions, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
            var resetContentExclusions = new Button { Content = "除外する拡張子を初期値に戻す" };
            resetContentExclusions.Click += (_, _) => contentExclusions.Text = SearchOptions.DefaultContentExcludedExtensions;
            var localEnumeration = new NumberBox { Header = "ローカルのフォルダー調査並列数", Minimum = 1, Maximum = 8, Value = _preferences.LocalEnumerationParallelism };
            var networkEnumeration = new NumberBox { Header = "ネットワークのフォルダー調査並列数", Minimum = 1, Maximum = 8, Value = _preferences.NetworkEnumerationParallelism };
            var localWorkers = new NumberBox { Header = "ローカルの本文検索並列数", Minimum = 1, Maximum = 8, Value = _preferences.LocalSearchParallelism };
            var networkWorkers = new NumberBox { Header = "ネットワークの本文検索並列数", Minimum = 1, Maximum = 8, Value = _preferences.NetworkSearchParallelism };
            var searchTimeout = new NumberBox { Header = "1ファイルの検索制限時間（秒）", Minimum = 1, Maximum = 3600, Value = _preferences.SearchTimeoutSeconds };
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var zoxide = new CheckBox { Content = "zoxideの候補も左側の履歴に表示する（重複はまとめる）", IsChecked = _preferences.ZoxideEnabled };
            var record = new CheckBox { Content = "訪問したフォルダーをzoxideにも記録する", IsChecked = _preferences.ZoxideRecordVisits };
            var zoxidePath = new TextBox { Header = "zoxide（zoxide.exe）— 訪問先の連携", Text = _preferences.ZoxidePath };
            var recordHistory = new CheckBox { Content = "訪問したフォルダーを記録する", IsChecked = _preferences.RecordHistory };
            var historyLimit = new NumberBox { Header = "履歴の保持件数（100～10000）", Minimum = 100, Maximum = 10000, Value = _preferences.HistoryLimit, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
            var excludedHistory = new TextBox { Header = "記録しないフォルダー（配下も対象・1行に1つ）", AcceptsReturn = true, Text = _preferences.HistoryExcludedPaths, MinHeight = 80 };
            var rememberViews = new CheckBox { Content = "フォルダーごとの表示・並び順を記憶する", IsChecked = _preferences.RememberFolderViews };
            var extensions = new CheckBox { Content = "ファイル名に拡張子を表示する", IsChecked = _preferences.ShowFileExtensions };
            var hidden = new CheckBox { Content = "操作中ペインで隠しファイルを表示する", IsChecked = ActivePane.ShowHidden };
            var system = new CheckBox { Content = "操作中ペインでシステムファイルを表示する", IsChecked = ActivePane.ShowSystem };
            var completedLimit = new NumberBox { Header = "処理状況に残す完了結果（5～100件）", Minimum = 5, Maximum = 100, Value = _preferences.CompletedOperationLimit, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
            var powershellPath = new TextBox { Header = "PowerShell — ターミナル起動", Text = _preferences.PowerShellPath };
            var displayPanel = new StackPanel { Spacing = 12 };
            displayPanel.Children.Add(extensions); displayPanel.Children.Add(rememberViews);
            displayPanel.Children.Add(hidden); displayPanel.Children.Add(system);
            displayPanel.Children.Add(new TextBlock { Text = "隠しファイルの設定は操作中ペインのフォルダーに適用します。列幅は保存しません。表示形式・列・並び順はペインの表示メニューから変更できます。", TextWrapping = TextWrapping.Wrap });
            var operationPanel = new StackPanel { Spacing = 12 };
            operationPanel.Children.Add(new TextBlock { Text = "削除：ごみ箱に移せる場合は確認なし。完全削除になる場合はWindowsが確認します。\n同名ファイル：Windowsの確認画面で選択します。自動上書きはしません。", TextWrapping = TextWrapping.Wrap });
            operationPanel.Children.Add(completedLimit);
            operationPanel.Children.Add(new TextBlock { Text = "完了通知は処理状況を開くまで残ります。結果一覧は個別または一括で消去できます。", TextWrapping = TextWrapping.Wrap });
            var terminalPanel = new StackPanel { Spacing = 12 };
            terminalPanel.Children.Add(new TextBlock { Text = "PowerShellを別ウィンドウで開くときの設定です。", TextWrapping = TextWrapping.Wrap });
            terminalPanel.Children.Add(powershellPath);
            void AddToolStatus(StackPanel parent, TextBox input, Func<string?> find, string automatic = "空欄の場合は自動検出します。見つからない場合は実行ファイルのフルパスを指定してください。", bool userTools = false)
            {
                input.PlaceholderText = "実行ファイルのフルパス（省略可）";
                parent.Children.Add(new TextBlock { Text = automatic, TextWrapping = TextWrapping.Wrap });
                var state = new TextBlock { TextWrapping = TextWrapping.Wrap };
                var check = new Button { Content = userTools ? "再検出・確認" : "実行ファイルを確認" };
                int version = 0;
                async Task Update()
                {
                    int current = ++version;
                    string configured = input.Text.Trim().Trim('"');
                    state.Text = "確認中…";
                    try
                    {
                        string? resolved = await Task.Run(() => configured.Length == 0 ? find() : configured);
                        bool exists = resolved is not null && await Task.Run(() => File.Exists(resolved));
                        if (current != version) return;
                        string source = configured.Length == 0 ? "自動検出" : "指定したパス";
                        state.Text = exists ? source + "：" + resolved : source + "：見つかりません。";
                    }
                    catch (Exception ex) { if (current == version) state.Text = "確認できません：" + ex.Message; }
                }
                check.Click += async (_, _) => await Update();
                input.TextChanged += (_, _) => { ++version; state.Text = "パスが変更されました。下のボタンで再確認できます。"; };
                parent.Children.Add(state); parent.Children.Add(check);
                if (userTools)
                {
                    parent.Children.Add(new TextBlock { Text = "配置先：" + SearchTools.UserToolsDirectory +
                        "\n展開したツールをフォルダーごと置いて再検出してください。PopplerのDLL・データも残してください。手動指定がある場合はそのパスを優先します。", TextWrapping = TextWrapping.Wrap });
                    var openTools = new Button { Content = "ツールフォルダーを開く" };
                    openTools.Click += (_, _) =>
                    {
                        try
                        {
                            string path = SearchTools.UserToolsDirectory;
                            Directory.CreateDirectory(path);
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
                        }
                        catch (Exception ex) { state.Text = "開けません：" + ex.Message; }
                    };
                    parent.Children.Add(openTools);
                }
                _ = Update();
            }
            AddToolStatus(terminalPanel, powershellPath, () => ShellLauncher.FindPowerShell());
            var folderAppPanel = new StackPanel { Spacing = 12 };
            var folderAppName = new TextBox { Header = "表示名", Text = _preferences.FolderAppName };
            var folderAppPath = new TextBox { Header = "実行ファイル（.exeのフルパス）", Text = _preferences.FolderAppPath };
            var folderAppArguments = new TextBox { Header = "起動引数（通常は空欄）", Text = _preferences.FolderAppArguments, PlaceholderText = "例：--new-window {folder}" };
            folderAppPanel.Children.Add(new TextBlock { Text = "上部のボタンから、操作中ペインの現在のフォルダーを開きます。使用アプリは1つ設定できます。", TextWrapping = TextWrapping.Wrap });
            folderAppPanel.Children.Add(folderAppName);
            folderAppPanel.Children.Add(folderAppPath);
            AddToolStatus(folderAppPanel, folderAppPath, FolderAppLauncher.FindVSCode, "空欄の場合はVS Codeを自動検出します。別のアプリを使う場合は実行ファイルのフルパスを指定してください。");
            folderAppPanel.Children.Add(folderAppArguments);
            folderAppPanel.Children.Add(new TextBlock { Text = "空欄ならフォルダーパスを1つの引数として渡します。指定する場合は {folder} を含めてください。VS CodeのCode.exe、Visual Studioのdevenv.exeは通常、空欄で使えます。ソリューションの自動検索は行いません。", TextWrapping = TextWrapping.Wrap });
            var panel = new StackPanel { Spacing = 12 };
            var generalPanel = panel;
            var homeOptions = HomeFolders.Get().Select(entry => new CheckBox {
                Content = entry.Name, Tag = entry.Flag, IsChecked = (_preferences.HomeFolders & entry.Flag) != 0 }).ToArray();
            panel.Children.Add(new TextBlock { Text = "ホームに表示するフォルダー", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            foreach (var option in homeOptions) panel.Children.Add(option);
            panel.Children.Add(new TextBlock { Text = "お気に入りの取り込みでは、ここで表示しているフォルダーとの重複を除きます。", TextWrapping = TextWrapping.Wrap });
            var searchPanel = new StackPanel { Spacing = 12 };
            var toolsPanel = new StackPanel { Spacing = 12 };
            var historyPanel = new StackPanel { Spacing = 12 };
            var menuPanel = new StackPanel { Spacing = 12 };
            var extensionPanel = new StackPanel { Spacing = 12 };
            var legacy = new CheckBox { Content = "Windowsの旧右クリックメニュー", IsChecked = _preferences.ShowLegacyShellMenu };
            var modern = new CheckBox { Content = "アプリの拡張を右クリックに表示（Windows 11・試験対応）", IsChecked = _preferences.ShowModernShellMenu };
            panel.Children.Add(leaveRunning);
            panel.Children.Add(restoreWindow);
            panel.Children.Add(new TextBlock { Text = "オフの場合は、画面内に収まる標準サイズで中央に起動します。", TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(restore); panel.Children.Add(left); panel.Children.Add(right);
            toolsPanel.Children.Add(new TextBlock { Text = "必要な機能のツールだけ設定してください。名前検索と通常の履歴には不要です。", TextWrapping = TextWrapping.Wrap });
            toolsPanel.Children.Add(executable);
            AddToolStatus(toolsPanel, executable, () => FileSearch.FindRipgrep(), userTools: true);
            toolsPanel.Children.Add(officePath);
            AddToolStatus(toolsPanel, officePath, () => SearchTools.Resolve("office-oxide", ""), userTools: true);
            toolsPanel.Children.Add(pdfPath);
            AddToolStatus(toolsPanel, pdfPath, () => SearchTools.Resolve("pdftotext", ""), userTools: true);
            searchPanel.Children.Add(new TextBlock { Text = "検索条件は検索ウィンドウで指定します。ローカルとネットワークで別々に記憶します。ここでは負荷と除外対象を調整できます。", TextWrapping = TextWrapping.Wrap });
            searchPanel.Children.Add(contentExclusions);
            searchPanel.Children.Add(resetContentExclusions);
            searchPanel.Children.Add(new TextBlock { Text = "名前検索には影響しません。拡張子なし・未登録の拡張子は内容検索の対象です。空欄で除外なし。", TextWrapping = TextWrapping.Wrap });
            searchPanel.Children.Add(localEnumeration); searchPanel.Children.Add(networkEnumeration);
            searchPanel.Children.Add(new TextBlock { Text = "フォルダー調査と本文検索は別の処理です。本文並列数Nでは、rgがNスレッド、同時にOffice・PDFが最大N−1件を処理します（N=1では順番に処理）。初期値はローカル4・ネットワーク2です。ネットワークの応答が悪化する場合は減らしてください。", TextWrapping = TextWrapping.Wrap });
            searchPanel.Children.Add(localWorkers); searchPanel.Children.Add(networkWorkers); searchPanel.Children.Add(searchTimeout);
            historyPanel.Children.Add(recordHistory); historyPanel.Children.Add(historyLimit); historyPanel.Children.Add(excludedHistory);
            historyPanel.Children.Add(new TextBlock { Text = "保持件数を減らすと古い履歴から削除します。左側は最大100件を表示し、検索は保持している履歴が対象です。記録対象外は今後の訪問記録とzoxideへの送信に適用します。", TextWrapping = TextWrapping.Wrap });
            var clearHistory = new Button { Content = "DirTrailの履歴を消去…" };
            var confirmClear = new Flyout();
            var confirmBody = new StackPanel { Spacing = 8 };
            confirmBody.Children.Add(new TextBlock { Text = "DirTrailの履歴をすべて消去します。zoxideの履歴は消しません。", TextWrapping = TextWrapping.Wrap, MaxWidth = 320 });
            var executeClear = new Button { Content = "履歴を消去する" };
            confirmBody.Children.Add(executeClear); confirmClear.Content = confirmBody; clearHistory.Flyout = confirmClear;
            executeClear.Click += async (_, _) => { executeClear.IsEnabled = false; try { await SharedTree.ClearVisitHistoryAsync(); confirmClear.Hide(); } catch (Exception ex) { error.Text = ex.Message; } finally { executeClear.IsEnabled = true; } };
            historyPanel.Children.Add(clearHistory);
            historyPanel.Children.Add(new TextBlock { Text = "zoxideとの連携", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            historyPanel.Children.Add(record); historyPanel.Children.Add(zoxide);
            toolsPanel.Children.Add(zoxidePath);
            AddToolStatus(toolsPanel, zoxidePath, () => ZoxideService.FindExecutable(), userTools: true);
            historyPanel.Children.Add(new TextBlock { Text = "自前の履歴とzoxideは別々に保持します。同じパスは重複表示しません。過去の履歴や訪問回数の同期は行いません。記録と候補表示は、それぞれ独立して切り替えられます。", TextWrapping = TextWrapping.Wrap });
            panel = menuPanel;
            panel.Children.Add(legacy); panel.Children.Add(modern);
            panel.Children.Add(new TextBlock { Text = "7-ZipはWindowsの旧メニュー、Office PDF BinderなどはWindows 11のメニューに表示されます。", TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(new TextBlock { Text = "右クリックの表示項目と順序", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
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
                    var check = new CheckBox { Content = entry.Label, IsChecked = System.Linq.Enumerable.Contains(selected, id), Width = 310 };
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
            var resetMenu = new Button { Content = "右クリックを既定に戻す" };
            resetMenu.Click += (_, _) => FillMenuRows(ContextMenuLayout.Parse(ContextMenuLayout.DefaultOrder));
            panel.Children.Add(resetMenu);
            panel = extensionPanel;

            await ExplorerCommands.ResolveSavedTitlesAsync(
                _preferences.HiddenModernCommands.Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Concat(_preferences.ModernCommandOrder.Split(',', StringSplitOptions.RemoveEmptyEntries)));
            var knownMenus = await MenuDiscoveryStore.ReadAsync();
            var legacyRows = new StackPanel { Spacing = 4 };
            var legacyChosen = _preferences.PinnedLegacyVerbs.ToList();
            foreach (string verb in legacyChosen.Concat(knownMenus.Legacy.Select(item => item.Id)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string title = knownMenus.Legacy.FirstOrDefault(item => item.Id.Equals(verb, StringComparison.OrdinalIgnoreCase))?.Title ?? "旧メニューの項目（名前未取得）";
                legacyRows.Children.Add(new CheckBox { Content = title, Tag = verb,
                    IsChecked = legacyChosen.Contains(verb, StringComparer.OrdinalIgnoreCase) });
            }
            var loadLegacy = new Button { Content = "選択中のファイルから動的項目を追加" };
            var scanLegacy = new Button { Content = "登録済みの旧メニューを一括取得" };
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
                    dynamicLegacy.Text = $"固定コマンド {result.Commands.Length} 件、動的拡張 {result.DynamicExtensions.Length} 件"
                        + (result.Skipped > 0 ? $"（読み取り不可 {result.Skipped} 件）" : "")
                        + "\n動的拡張: " + string.Join("、", result.DynamicExtensions)
                        + "\n動的拡張の個別コマンドは実際の右クリック時に蓄積されます。必要なら選択中のファイルから追加できます。";
                    AppLog.Write("legacy-discovery", $"commands={result.Commands.Length} handlers={result.DynamicExtensions.Length} skipped={result.Skipped}");
                }
                catch (Exception ex) { dynamicLegacy.Text = "取得できませんでした: " + ex.Message; AppLog.Write("legacy-discovery", "failed", ex); }
                finally { scanLegacy.IsEnabled = true; loadLegacy.IsEnabled = true; refreshSettingsHooks(); }
            };
            var legacyNote = new TextBlock {
                Text = "候補は蓄積され、すべての拡張子に共通で設定できます。チェックした項目は対応するファイルの右クリック1層目に表示します。",
                TextWrapping = TextWrapping.Wrap };
            extensionPanel.Children.Add(new TextBlock { Text = "旧Windowsメニューの固定項目", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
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
                    legacyNote.Text = entries.Length == 0 ? "今回追加できる項目はありません。保存済みの候補は引き続き設定できます。"
                        : "チェックした項目を1層目に表示します。現在の選択に対応する項目だけ表示されます。";
                }
                catch (Exception ex) { legacyNote.Text = "取得できませんでした: " + ex.Message; }
                finally { loadLegacy.IsEnabled = true; refreshSettingsHooks(); }
            };
            panel.Children.Add(new TextBlock { Text = "Windows 11のアプリ拡張", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            panel.Children.Add(new TextBlock { Text = "候補は右クリックや取得操作で蓄積されます。チェックを外すと、その拡張を全ファイル共通で非表示にします。現在の選択で使えない候補も設定できます。", TextWrapping = TextWrapping.Wrap });
            var modernRows = new StackPanel { Spacing = 4 };
            var hiddenModern = _preferences.HiddenModernCommands.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var modernOrder = _preferences.ModernCommandOrder.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
            var modernKnown = MenuDiscoveryStore.Merge(
                hiddenModern.Concat(modernOrder).Select((id, index) => new MenuCandidate(id, $"拡張項目 {index + 1}（名前未取得）")), knownMenus.Modern);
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
            var loadModern = new Button { Content = "現在の選択から新メニュー候補を追加" };
            loadModern.Click += async (_, _) =>
            {
                loadModern.IsEnabled = false;
                try
                {
                    var entries = await ActivePane.GetModernCustomizationEntriesAsync();
                    var candidates = entries.Select(entry => new MenuCandidate(entry.ClassId.ToString("D"), entry.Title)).ToArray();
                    modernKnown = MenuDiscoveryStore.Merge(modernKnown, candidates);
                    AddModernRows(candidates);
                    if (entries.Length == 0) error.Text = "今回追加できる項目はありません。保存済みの候補は引き続き設定できます。";
                }
                catch (Exception ex) { error.Text = ex.Message; }
                finally { loadModern.IsEnabled = true; refreshSettingsHooks(); }
            };
            panel.Children.Add(loadModern); panel.Children.Add(modernRows);
            var resetModern = new Button { Content = "アプリ拡張の表示と順序を既定に戻す" };
            resetModern.Click += (_, _) => {
                hiddenModern.Clear(); modernOrder.Clear(); modernRows.Children.Clear(); AddModernRows(modernKnown);
            };
            panel.Children.Add(resetModern);
            menuPanel.Children.Add(new Expander { Header = "他のアプリの項目・旧Windowsメニュー", Content = extensionPanel, HorizontalAlignment = HorizontalAlignment.Stretch });
            var logDays = new NumberBox { Header = "ログの保持日数（1～90日）", Minimum = 1, Maximum = 90, Value = _preferences.LogRetentionDays, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
            var detailedLogs = new CheckBox { Content = "詳細ログを記録する（ツリー・D&D・アイコン・フォーカス診断）", IsChecked = _preferences.DetailedLogging };
            var diagnosticsPanel = new StackPanel { Spacing = 12 };
            diagnosticsPanel.Children.Add(logDays); diagnosticsPanel.Children.Add(detailedLogs);
            diagnosticsPanel.Children.Add(new TextBlock { Text = "ログは端末内に保存されます。ファイルの内容は記録しませんが、操作したパスとエラー情報を含みます。", TextWrapping = TextWrapping.Wrap });
            diagnosticsPanel.Children.Add(new TextBlock { Text = AppLog.DirectoryPath, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
            var openLogs = new Button { Content = "設定を閉じてログフォルダーを開く" };
            ToolTipService.SetToolTip(openLogs, "設定を保存してからログフォルダーを開きます。");
            diagnosticsPanel.Children.Add(openLogs);
            var integrationPanel = new StackPanel { Spacing = 12 };
            integrationPanel.Children.Add(new TextBlock { Text = "変更はすぐにWindowsへ反映されます。このユーザーだけに適用します。", TextWrapping = TextWrapping.Wrap });
            var registerMenu = new ToggleSwitch { Header = "右クリックに「DirTrailで開く」を表示" };
            var setDefault = new ToggleSwitch { Header = "フォルダーをDirTrailで開く" };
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
                    if (state.Menu != "登録済み" && state.Menu != "未登録") menuResult.Text = state.Menu;
                }
                catch (Exception ex)
                {
                    registerMenu.IsEnabled = setDefault.IsEnabled = false;
                    menuResult.Text = "登録状態を確認できません：" + ex.Message;
                }
                finally { refreshingIntegration = false; }
            }
            async Task ChangeIntegrationAsync(bool menu, bool enabled)
            {
                if (refreshingIntegration || changingIntegration) return;
                changingIntegration = true;
                registerMenu.IsEnabled = setDefault.IsEnabled = false;
                var result = menu ? menuResult : defaultResult;
                result.Text = "変更中…";
                try
                {
                    await Task.Run(() => { if (menu) ShellRegistration.SetMenuEnabled(enabled); else ShellRegistration.SetDefaultEnabled(enabled); });
                    var state = ShellRegistration.ReadStatus();
                    bool actual = menu ? state.Menu == "登録済み" : state.Default == "DirTrail";
                    result.Text = actual == enabled ? "" : "変更を確認できませんでした。Windowsの現在の状態を表示しています。";
                }
                catch (Exception ex) { result.Text = ex.Message; AppLog.Write("shell-registration", "failed", ex); }
                finally { changingIntegration = false; RefreshIntegration(); }
            }
            registerMenu.Toggled += async (_, _) => await ChangeIntegrationAsync(true, registerMenu.IsOn);
            setDefault.Toggled += async (_, _) => await ChangeIntegrationAsync(false, setDefault.IsOn);
            integrationPanel.Children.Add(registerMenu); integrationPanel.Children.Add(menuResult);
            integrationPanel.Children.Add(setDefault);
            integrationPanel.Children.Add(new TextBlock { Text = "オフにすると、DirTrailが変更する前の設定に戻します。右クリックへの表示は別に切り替えられます。", TextWrapping = TextWrapping.Wrap });
            integrationPanel.Children.Add(defaultResult);
            RefreshIntegration();
            var favoritesPanel = new StackPanel { Spacing = 12 };
            favoritesPanel.Children.Add(new TextBlock { Text = "ExplorerとDirTrailの間でフォルダーを追加できます。既存項目は残し、重複は追加しません。削除や並び順は連動しません。", TextWrapping = TextWrapping.Wrap });
            var importFavorites = new Button { Content = "Explorerからお気に入りを取り込む" };
            var importResult = new TextBlock { TextWrapping = TextWrapping.Wrap };
            importFavorites.Click += async (_, _) =>
            {
                importFavorites.IsEnabled = false; importResult.Text = "取り込み中…";
                try { int added = await SharedTree.ImportExplorerFavoritesAsync(); importResult.Text = added == 0 ? "新しく追加するフォルダーはありません。" : $"{added}件を追加しました。"; }
                catch (Exception ex) { importResult.Text = "取り込めませんでした：" + ex.Message; AppLog.Write("favorites-import", "failed", ex); }
                finally { importFavorites.IsEnabled = true; }
            };
            favoritesPanel.Children.Add(importFavorites); favoritesPanel.Children.Add(importResult);
            var exportFavorites = new Button { Content = "Explorerに追加する…" };
            var chooseFavorites = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
            chooseFavorites.Children.Add(new TextBlock { Text = "Explorerのクイックアクセスに追加するフォルダーを選択", TextWrapping = TextWrapping.Wrap });
            var favoriteList = new ListView { SelectionMode = ListViewSelectionMode.Multiple, MaxHeight = 220 };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(favoriteList, "Explorerに追加するお気に入り");
            var applyFavorites = new Button { Content = "選択したフォルダーを追加", IsEnabled = false };
            var exportResult = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            favoriteList.SelectionChanged += (_, _) => applyFavorites.IsEnabled = favoriteList.SelectedItems.Count > 0;
            exportFavorites.Click += (_, _) =>
            {
                favoriteList.ItemsSource = SharedTree.FavoritePaths;
                chooseFavorites.Visibility = Visibility.Visible;
                exportResult.Text = favoriteList.Items.Count == 0 ? "DirTrailのお気に入りはありません。" : "";
            };
            applyFavorites.Click += async (_, _) =>
            {
                var paths = favoriteList.SelectedItems.Cast<string>().ToArray();
                if (paths.Length == 0) return;
                applyFavorites.IsEnabled = exportFavorites.IsEnabled = importFavorites.IsEnabled = favoriteList.IsEnabled = false;
                exportResult.Text = "Explorerに追加中…";
                try
                {
                    var result = await ExplorerFavorites.AddAsync(paths);
                    exportResult.Text = $"追加 {result.Added}件・登録済み {result.Existing}件"
                        + (result.Failed.Length == 0 ? "" : $"\n追加を確認できないフォルダー {result.Failed.Length}件：\n" + string.Join("\n", result.Failed));
                }
                catch (Exception ex) { exportResult.Text = "追加できませんでした：" + ex.Message; AppLog.Write("favorites-export", "failed", ex); }
                finally
                {
                    exportFavorites.IsEnabled = importFavorites.IsEnabled = favoriteList.IsEnabled = true;
                    applyFavorites.IsEnabled = favoriteList.SelectedItems.Count > 0;
                }
            };
            chooseFavorites.Children.Add(favoriteList); chooseFavorites.Children.Add(applyFavorites);
            favoritesPanel.Children.Add(exportFavorites); favoritesPanel.Children.Add(chooseFavorites); favoritesPanel.Children.Add(exportResult);
            integrationPanel.Children.Add(new TextBlock { Text = "外部からのフォルダー指定は、既存ウィンドウの操作中ペインに新しいタブで開きます。Explorerを直接指定する他のアプリには、この登録が適用されない場合があります。", TextWrapping = TextWrapping.Wrap });
            var pages = new[] { generalPanel, displayPanel, operationPanel, searchPanel, historyPanel, menuPanel, terminalPanel, folderAppPanel, integrationPanel, favoritesPanel, diagnosticsPanel, toolsPanel };
            var labels = new[] { "起動", "表示", "ファイル操作", "検索", "履歴", "右クリックメニュー", "ターミナル", "外部アプリ", "Windows連携", "お気に入り", "診断", "外部ツール" };
            var category = new ListView { SelectionMode = ListViewSelectionMode.Single };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(category, "設定カテゴリ");
            foreach (string label in labels)
                category.Items.Add(new ListViewItem { Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap },
                    HorizontalContentAlignment = HorizontalAlignment.Stretch });
            var heading = new TextBlock { Text = labels[0], FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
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
                heading.Text = labels[category.SelectedIndex];
                pageHost.Content = pages[category.SelectedIndex];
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
            var hint = new TextBlock { Text = "変更は自動保存されます。実行ファイルなどの入力は入力欄を離れると確定します。", TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(hint, 1); layout.Children.Add(hint);
            Grid.SetRow(error, 2); layout.Children.Add(error);
            var dialog = new ContentDialog { XamlRoot = WindowRoot.XamlRoot, Title = "設定",
                Content = layout,
                CloseButtonText = "閉じる" };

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
            var discardInvalid = new Button { Content = "未保存の変更を破棄して閉じる", Visibility = Visibility.Collapsed };
            Grid.SetRow(discardInvalid, 3); layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); layout.Children.Add(discardInvalid);
            bool saving = false;
            async Task<bool> SaveSettingsAsync()
            {
                if (!_settingsWritable) { error.Text = "設定を読み込めなかったため、上書きできません。"; discardInvalid.Visibility = Visibility.Visible; return false; }
                if (saving) return false;
                saving = true;
                try
                {
                    string NormalizeStart(string value)
                    {
                        value = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
                        if (value.Length == 0) return "";
                        if (!Path.IsPathFullyQualified(value)) throw new ArgumentException("開始フォルダーは絶対パスで指定してください。");
                        return Path.GetFullPath(value);
                    }
                    string rg = executable.Text.Trim().Trim('"');
                    string office = officePath.Text.Trim().Trim('"'), pdf = pdfPath.Text.Trim().Trim('"');
                    if (office.Length > 0 && !Path.IsPathFullyQualified(office) || pdf.Length > 0 && !Path.IsPathFullyQualified(pdf))
                        throw new ArgumentException("検索ツールは絶対パスで指定してください。");
                    if (!double.IsFinite(localWorkers.Value) || !double.IsFinite(networkWorkers.Value) || !double.IsFinite(searchTimeout.Value))
                        throw new ArgumentException("検索の並列数と制限時間を入力してください。");
                    string zo = zoxidePath.Text.Trim().Trim('"');
                    if (zo.Length > 0 && !Path.IsPathFullyQualified(zo))
                        throw new ArgumentException("zoxide.exeの絶対パスを指定してください。");
                    if (rg.Length > 0 && !Path.IsPathFullyQualified(rg))
                        throw new ArgumentException("rg.exeの絶対パスを指定してください。");
                    string ps = powershellPath.Text.Trim().Trim('"');
                    if (ps.Length > 0 && !Path.IsPathFullyQualified(ps)) throw new ArgumentException("PowerShellは絶対パスで指定してください。");
                    foreach (var excluded in excludedHistory.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        if (!Path.IsPathFullyQualified(excluded)) throw new ArgumentException("記録しないフォルダーは絶対パスで指定してください。");
                    if (!double.IsFinite(historyLimit.Value) || !double.IsFinite(completedLimit.Value) || !double.IsFinite(logDays.Value)) throw new ArgumentException("保持件数を入力してください。");
                    FolderAppLauncher.ExpandArguments(folderAppArguments.Text, @"C:\");
                    if (!string.IsNullOrWhiteSpace(folderAppPath.Text))
                        FolderAppLauncher.CreateStartInfo(folderAppPath.Text, folderAppArguments.Text, @"C:\");
                    FileSearch.ParseExtensions(contentExclusions.Text);
                    var next = _preferences with {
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
                        OfficeOxidePath = office, PdfToTextPath = pdf,
                        LocalEnumerationParallelism = double.IsFinite(localEnumeration.Value) ? (int)Math.Clamp(localEnumeration.Value, 1, 8) : 4,
                        NetworkEnumerationParallelism = double.IsFinite(networkEnumeration.Value) ? (int)Math.Clamp(networkEnumeration.Value, 1, 8) : 2,
                        LocalSearchParallelism = (int)Math.Clamp(localWorkers.Value, 1, 8), NetworkSearchParallelism = (int)Math.Clamp(networkWorkers.Value, 1, 8),
                        SearchTimeoutSeconds = (int)Math.Clamp(searchTimeout.Value, 1, 3600),
                        ZoxideEnabled = zoxide.IsChecked == true, ZoxideRecordVisits = record.IsChecked == true, ZoxidePath = zo };
                    next = next with { ShowLegacyShellMenu = legacy.IsChecked == true, ShowModernShellMenu = modern.IsChecked == true,
                        ContextMenuCommands = string.Join(",", menuRows.Children.OfType<StackPanel>()
                            .Where(row => ((CheckBox)row.Children[0]).IsChecked == true).Select(row => (string)row.Tag)) };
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
                catch (Exception ex) { error.Text = ex.Message; discardInvalid.Visibility = Visibility.Visible; return false; }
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
            dialog.Opened += (_, _) => { settingsVisible = true; if (!_settingsWritable) { error.Text = "設定を読み込めなかったため、上書きできません。"; discardInvalid.Visibility = Visibility.Visible; } };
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
                    throw new InvalidOperationException("ログフォルダーを開けませんでした。");
            }
            catch (Exception ex) { ReportError("ログフォルダーを開けませんでした", ex); }
        }
    }
}
