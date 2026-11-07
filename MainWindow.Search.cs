using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using DirTrail.Services;

namespace DirTrail;

public sealed partial class MainWindow
{
    private Action? _cancelSearch;
    private Window? _searchWindow;
    private Action? _updateSearchLocation;
    // In-memory only: closing a search or locating a file must not discard its results.
    private sealed record SearchSnapshot(string Root, string Query, int Mode, bool Recursive,
        bool IgnoreCase, string Status, SearchResult[] Results, string[] Selected, double Offset, bool Regex, string Extensions, int MaxResults, string ResultQuery, string ResultConditions, string ResultOutcome);
    private SearchSnapshot? _searchSnapshot;

    private static ScrollViewer? SearchScroller(DependencyObject parent)
    {
        for (int i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is ScrollViewer scroll) return scroll;
            if (SearchScroller(child) is { } nested) return nested;
        }
        return null;
    }
    private void Filter_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    { ActivePane.FocusFilter(); args.Handled = true; }
    private void Search_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    { Search_Click(this, new RoutedEventArgs()); args.Handled = true; }
    private void Location_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    { SharedTree.FocusHistorySearch(); _ = RefreshZoxideHistoryAsync(); args.Handled = true; }

    private async Task ShowLocationAsync(Views.FilePane pane, string initialQuery = "", bool zoxideOnly = false)
    {
        if (_dialogOpen || !_sessionReady) return;
        _dialogOpen = true;
        using var locationCancellation = CancellationTokenSource.CreateLinkedTokenSource(_zoxideShutdown.Token);
        Task loading = Task.CompletedTask;
        bool openToolSettings = false;
        try
        {
            string[] paths = zoxideOnly ? Array.Empty<string>() : await SharedTree.GetLocationCandidatesAsync();
            var query = new TextBox { PlaceholderText = zoxideOnly ? "zoxideの候補を絞り込み" : "履歴・お気に入りをあいまい検索", Text = initialQuery };
            var list = new ListView { Height = 320, SelectionMode = ListViewSelectionMode.Single };
            var status = new TextBlock { Text = zoxideOnly || _preferences.ZoxideEnabled ? "zoxideの候補を読み込み中…" : "お気に入り・訪問履歴", TextWrapping = TextWrapping.Wrap };
            var panel = new StackPanel { Spacing = 10, MinWidth = 440 };
            panel.Children.Add(query); panel.Children.Add(status); panel.Children.Add(list);
            var dialog = new ContentDialog { XamlRoot = WindowRoot.XamlRoot, Title = zoxideOnly ? "zi — フォルダーを選択" : "履歴からフォルダーを開く", Content = panel,
                PrimaryButtonText = "開く", CloseButtonText = "閉じる", IsPrimaryButtonEnabled = false };
            var configure = new Button { Content = "外部ツールを設定", Visibility = Visibility.Collapsed };
            configure.Click += (_, _) => { openToolSettings = true; dialog.Hide(); };
            panel.Children.Add(configure);
            void Filter()
            {
                var selected = list.SelectedItem as string;
                list.ItemsSource = paths.Where(p => FileSearch.MatchesLocation(p, query.Text)).Take(100).ToArray();
                if (selected is not null && list.Items.Contains(selected)) list.SelectedItem = selected;
                else list.SelectedIndex = list.Items.Count > 0 ? 0 : -1;
            }
            async Task LoadZoxideAsync()
            {
                if (!zoxideOnly && !_preferences.ZoxideEnabled) return;
                if (SearchTools.Resolve("zoxide", _preferences.ZoxidePath) is null)
                {
                    status.Text = "zoxideが見つかりません。外部ツールで設定してください。通常の履歴・お気に入りは利用できます。";
                    configure.Visibility = Visibility.Visible;
                    return;
                }
                try
                {
                    var extra = await new ZoxideService(ZoxideExecutable()).QueryAsync(locationCancellation.Token);
                    if (locationCancellation.IsCancellationRequested) return;
                    paths = paths.Concat(extra).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    status.Text = zoxideOnly ? $"zoxideの履歴 {extra.Length:N0}件" : $"お気に入り・訪問履歴・zoxide（{extra.Length:N0}件）";
                    Filter();
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    if (!locationCancellation.IsCancellationRequested) status.Text = (zoxideOnly
                        ? "zoxideを読み込めませんでした。\n" : "zoxideを読み込めませんでした。既存の候補は利用できます。\n") + ex.Message;
                }
            }
            query.TextChanged += (_, _) => Filter();
            list.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = list.SelectedItem is string;
            Filter();
            dialog.Opened += (_, _) => { query.Focus(FocusState.Programmatic); loading = LoadZoxideAsync(); };
            dialog.Closing += (_, _) => locationCancellation.Cancel();
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && list.SelectedItem is string path)
                pane.NavigateTo(path);
        }
        catch (Exception ex) { ReportError("場所の候補を読み込めませんでした", ex); }
        finally { locationCancellation.Cancel(); await loading; _dialogOpen = false; }
        if (openToolSettings) await ShowSettingsAsync("外部ツール");
    }

    private async void Search_Click(object sender, RoutedEventArgs e)
    {
        if (ActivePane.IsPortableLocation) { ActivePane.FocusFilter(); return; }
        if (_searchWindow is { } existing)
        {
            if (existing.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter &&
                presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized) presenter.Restore();
            _updateSearchLocation?.Invoke();
            existing.Activate();
            return;
        }
        if (_dialogOpen || !_sessionReady || string.IsNullOrEmpty(ActivePane.CurrentPath)) return;
        var pane = ActivePane;
        var retained = _searchSnapshot;
        string root = pane.CurrentPath;
        bool restoreResults = retained is not null && string.Equals(retained.Root.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        CancellationTokenSource? running = null;
        bool closed = false;
        var window = new Window { Title = "検索 — DirTrail" };
        _searchWindow = window;
        var windowClosed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _cancelSearch = () => window.Close();
        try
        {
            var query = new TextBox { PlaceholderText = "検索文字列（部分一致）", Text = retained?.Query ?? "", MaxLength = 4096 };
            bool network = FileSearch.IsNetworkLocation(root);
            SearchConditions SavedConditions() => (network ? _preferences.NetworkSearchConditions : _preferences.LocalSearchConditions)
                ?? new SearchConditions { Contents = network ? (_preferences.NetworkSearchMode >= 0 ? _preferences.NetworkSearchMode != 0 : _preferences.NetworkSearchContents)
                    : (_preferences.LocalSearchMode >= 0 ? _preferences.LocalSearchMode != 0 : _preferences.LocalSearchContents),
                    Recursive = network ? _preferences.NetworkSearchRecursive : _preferences.LocalSearchRecursive };
            var saved = SavedConditions();
            var contents = new CheckBox { Content = "ファイルの内容も検索", IsChecked = saved.Contents };
            ToolTipService.SetToolTip(contents, "名前の検索に加え、Office・PDF・テキストの内容を検索します。");
            int SelectedMode() => contents.IsChecked == true ? (int)SearchMode.Both : (int)SearchMode.Names;
            var recursive = new CheckBox { Content = "サブフォルダーを含む", IsChecked = saved.Recursive };
            var ignoreCase = new CheckBox { Content = "大文字・小文字を区別しない", IsChecked = saved.IgnoreCase };
            if (restoreResults && retained is not null)
            {
                contents.IsChecked = retained.Mode != (int)SearchMode.Names;
                recursive.IsChecked = retained.Recursive;
                ignoreCase.IsChecked = retained.IgnoreCase;
            }
            var regex = new CheckBox { Content = "正規表現（本文は1行単位）", IsChecked = restoreResults ? retained!.Regex : saved.Regex };
            ToolTipService.SetToolTip(regex, "名前・Office・PDFは.NET、テキストはripgrepの正規表現。例：請求.*2026。本文は行単位です。");
            var extensions = new TextBox { Header = "拡張子（空欄ですべて）", PlaceholderText = "pdf;docx;xlsx", Text = restoreResults ? retained!.Extensions : saved.Extensions };
            var types = new ComboBox { Header = "ファイル種類", HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (string label in new[] { "すべて", "PDF", "Office", "テキスト・CSV", "指定" }) types.Items.Add(label);
            types.SelectedIndex = extensions.Text.Length == 0 ? 0 : 4;
            bool preset = false;
            types.SelectionChanged += (_, _) =>
            {
                if (types.SelectedIndex == 4) return;
                preset = true;
                extensions.Text = types.SelectedIndex switch { 1 => "pdf", 2 => "doc;docx;xls;xlsx;xlsm;ppt;pptx", 3 => "txt;csv;tsv;log;md;json;xml;yml;yaml;ini", _ => "" };
                preset = false;
            };
            extensions.TextChanged += (_, _) => { if (!preset) types.SelectedIndex = extensions.Text.Length == 0 ? 0 : 4; };
            var limit = new NumberBox { Header = "検索上限（件）", Minimum = 1, Maximum = 100000, Value = restoreResults ? retained!.MaxResults : saved.MaxResults,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
            var advanced = new StackPanel { Spacing = 8 };
            foreach (var control in new UIElement[] { regex, types, extensions, limit }) advanced.Children.Add(control);
            var advancedOptions = new Expander { Header = "検索オプション", Content = advanced, HorizontalAlignment = HorizontalAlignment.Stretch };
            string resultQuery = restoreResults ? retained!.ResultQuery : "";
            string resultConditions = restoreResults ? retained!.ResultConditions : "";
            string resultOutcome = restoreResults ? retained!.ResultOutcome : "未検索";
            var export = new Button { Content = "CSVに書き出す" };
            var fresh = new Button { Content = "検索対象を現在のフォルダーに変更" };
            var start = new Button { Content = "検索" };
            var stop = new Button { Content = "中止", IsEnabled = false };
            var status = new TextBlock { Text = "Office・PDF・テキストを検索できます。種類・正規表現・上限は「検索オプション」で指定。", TextWrapping = TextWrapping.Wrap };
            var scope = new TextBlock { Text = (network ? "ネットワーク：" : "ローカル：") + root, TextWrapping = TextWrapping.Wrap };
            var rows = new System.Collections.ObjectModel.ObservableCollection<SearchResult>();
            if (restoreResults && retained is not null)
            {
                foreach (var result in retained.Results) rows.Add(result);
                status.Text = retained.Status;
            }
            var rowIndices = rows.Select((row, index) => (row.Path, index)).ToDictionary(x => x.Path, x => x.index, StringComparer.OrdinalIgnoreCase);
            var list = new ListView { SelectionMode = ListViewSelectionMode.Extended, ItemsSource = rows };
            list.ItemTemplate = (DataTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load("""
                <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                  <StackPanel Spacing="3" Padding="0,6">
                    <TextBlock Text="{Binding Item.Name}" FontWeight="SemiBold" TextTrimming="CharacterEllipsis"/>
                    <TextBlock Text="{Binding Path}" FontSize="12" TextTrimming="CharacterEllipsis"/>
                    <StackPanel Orientation="Horizontal" Spacing="14">
                      <TextBlock Text="{Binding Item.Type}" FontSize="12"/>
                      <TextBlock Text="{Binding SizeText}" FontSize="12"/>
                      <TextBlock Text="{Binding Item.ModifiedText}" FontSize="12"/>
                      <TextBlock Text="{Binding MatchText}" FontSize="12"/>
                    </StackPanel>
                  </StackPanel>
                </DataTemplate>
                """);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            buttons.Children.Add(start); buttons.Children.Add(stop); buttons.Children.Add(fresh);
            var toolNotice = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            var toolSettings = new Button { Content = "外部ツールを設定", Visibility = Visibility.Collapsed };
            toolSettings.Click += async (_, _) => { Activate(); await ShowSettingsAsync("外部ツール"); if (!closed) { window.Activate(); UpdateToolNotice(); } };
            void UpdateToolNotice()
            {
                var missing = new System.Collections.Generic.List<string>();
                try
                {
                    var required = FileSearch.RequiredTools(new SearchOptions { Mode = (SearchMode)SelectedMode(), Extensions = extensions.Text,
                        ContentExcludedExtensions = _preferences.ContentSearchExcludedExtensions });
                    foreach (string tool in required)
                    {
                        string path = tool == "rg" ? _preferences.RipgrepPath : tool == "office-oxide" ? _preferences.OfficeOxidePath : _preferences.PdfToTextPath;
                        if (SearchTools.Resolve(tool, path) is null)
                            missing.Add(tool == "rg" ? "テキスト（rg）" : tool == "office-oxide" ? "Office（office-oxide）" : "PDF（pdftotext）");
                    }
                }
                catch (ArgumentException) { } // Invalid extensions are explained when Search is pressed.
                toolNotice.Text = missing.Count == 0 ? "" : "内容検索にはツールの設定が必要です：" + string.Join("、", missing) + "。未設定の形式は内容検索できません。名前検索は利用できます。";
                toolNotice.Visibility = toolSettings.Visibility = missing.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            types.SelectionChanged += (_, _) => UpdateToolNotice();
            extensions.LostFocus += (_, _) => UpdateToolNotice();
            contents.Checked += (_, _) => UpdateToolNotice();
            contents.Unchecked += (_, _) => UpdateToolNotice();
            UpdateToolNotice();
            var controls = new StackPanel { Spacing = 8 };
            foreach (var child in new UIElement[] { scope, query, contents, recursive, ignoreCase, advancedOptions, toolNotice, toolSettings }) controls.Children.Add(child);
            var panel = new Grid { RowSpacing = 12 };
            panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var optionsScroll = new ScrollViewer { Content = controls };
            panel.Children.Add(optionsScroll);
            panel.RowDefinitions.Insert(1, new RowDefinition { Height = GridLength.Auto });
            var actions = new StackPanel { Spacing = 8 };
            var searchProgressBar = new ProgressBar { IsIndeterminate = true, Visibility = Visibility.Collapsed };
            actions.Children.Add(buttons); actions.Children.Add(searchProgressBar); actions.Children.Add(status);
            Grid.SetRow(actions, 1); panel.Children.Add(actions);
            Grid.SetRow(list, 2); panel.Children.Add(list);
            var locate = new Button { Content = "保存場所を開く", IsEnabled = false };
            panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            footer.Children.Add(locate); footer.Children.Add(export);
            Grid.SetRow(footer, 3); panel.Children.Add(footer);
            export.Click += async (_, _) =>
            {
                if (running is not null) return;
                var snapshot = rows.ToArray();
                string exportRoot = root, exportQuery = resultQuery, exportConditions = resultConditions, outcome = resultOutcome;
                export.IsEnabled = false;
                export.Content = "CSVに書き出す";
                try
                {
                    var picker = new Windows.Storage.Pickers.FileSavePicker { SuggestedFileName = "DirTrail-search-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") };
                    picker.FileTypeChoices.Add("CSV", new[] { ".csv" });
                    WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
                    var file = await picker.PickSaveFileAsync();
                    if (file is not null) await Task.Run(() => FileSearch.ExportCsvAsync(file.Path, snapshot, exportRoot, exportQuery, exportConditions, outcome));
                }
                catch (Exception ex) { if (!closed) { export.Content = "書き出し失敗（再試行）"; ToolTipService.SetToolTip(export, ex.Message); } }
                finally { if (!closed) export.IsEnabled = running is null; }
            };
            panel.Padding = new Thickness(16);
            panel.RequestedTheme = ElementTheme.Dark;
            panel.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Black);
            var windowRoot = new Grid { RequestedTheme = ElementTheme.Dark, Background = panel.Background };
            windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            windowRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var titleBar = new Grid { Height = 32, Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            titleBar.Children.Add(new Image
            {
                Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri("ms-appx:///Assets/DirTrail.png")),
                Width = 20, Height = 20, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(12, 0, 0, 0)
            });
            titleBar.Children.Add(new TextBlock
            {
                Text = "検索 — DirTrail", FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(40, 0, 160, 0), TextTrimming = TextTrimming.CharacterEllipsis
            });
            windowRoot.Children.Add(titleBar);
            Grid.SetRow(panel, 1); windowRoot.Children.Add(panel);
            window.Content = windowRoot;
            window.ExtendsContentIntoTitleBar = true;
            window.SetTitleBar(titleBar);
            window.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "DirTrail.ico"));
            var caption = window.AppWindow.TitleBar;
            caption.PreferredHeightOption = Microsoft.UI.Windowing.TitleBarHeightOption.Standard;
            caption.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
            caption.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
            caption.ButtonForegroundColor = Microsoft.UI.Colors.White;
            caption.ButtonInactiveForegroundColor = Microsoft.UI.Colors.Gray;
            caption.ButtonHoverBackgroundColor = Microsoft.UI.ColorHelper.FromArgb(255, 55, 55, 55);
            caption.ButtonHoverForegroundColor = Microsoft.UI.Colors.White;
            caption.ButtonPressedBackgroundColor = Microsoft.UI.ColorHelper.FromArgb(255, 70, 70, 70);
            caption.ButtonPressedForegroundColor = Microsoft.UI.Colors.White;
            void ResizeOptions() => optionsScroll.MaxHeight = Math.Max(40, panel.ActualHeight - actions.ActualHeight - footer.ActualHeight - 116);
            panel.SizeChanged += (_, _) => ResizeOptions();
            actions.SizeChanged += (_, _) => ResizeOptions();
            footer.SizeChanged += (_, _) => ResizeOptions();
            // AppWindow coordinates are physical pixels; clamp to the current monitor's work area.
            var work = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id,
                Microsoft.UI.Windowing.DisplayAreaFallback.Primary).WorkArea;
            double scale = WindowRoot.XamlRoot?.RasterizationScale ?? 1;
            int width = (int)Math.Min(work.Width, Math.Max(560 * scale, AppWindow.Size.Width / 2.0));
            int height = (int)Math.Min(work.Height, Math.Max(420 * scale, AppWindow.Size.Height / 2.0));
            int x = Math.Clamp(AppWindow.Position.X + (AppWindow.Size.Width - width) / 2, work.X, work.X + work.Width - width);
            int y = Math.Clamp(AppWindow.Position.Y + (AppWindow.Size.Height - height) / 2, work.Y, work.Y + work.Height - height);
            window.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(x, y, width, height));

            void RememberConditions()
            {
                var conditions = new SearchConditions { Contents = contents.IsChecked == true, Recursive = recursive.IsChecked == true,
                    IgnoreCase = ignoreCase.IsChecked == true, Regex = regex.IsChecked == true, Extensions = extensions.Text,
                    MaxResults = double.IsFinite(limit.Value) && limit.Value >= 1 && limit.Value <= 100000 && limit.Value == Math.Truncate(limit.Value) ? (int)limit.Value : 1000 };
                _preferences = network ? _preferences with { NetworkSearchConditions = conditions } : _preferences with { LocalSearchConditions = conditions };
                if (_settingsWritable) _lastSave = PersistPreferencesAsync(_preferences);
            }
            void ChangeLocation()
            {
                if (running is not null) return;
                RememberConditions();
                root = ActivePane.CurrentPath;
                network = FileSearch.IsNetworkLocation(root);
                scope.Text = (network ? "ネットワーク：" : "ローカル：") + root;
                saved = SavedConditions();
                contents.IsChecked = saved.Contents;
                recursive.IsChecked = saved.Recursive;
                ignoreCase.IsChecked = saved.IgnoreCase;
                regex.IsChecked = saved.Regex;
                extensions.Text = saved.Extensions;
                limit.Value = saved.MaxResults;
                UpdateToolNotice();
                rows.Clear(); rowIndices.Clear();
                resultQuery = resultConditions = ""; resultOutcome = "未検索";
                status.Text = "Office・PDF・テキストを検索できます。種類・正規表現・上限は「検索オプション」で指定。";
                SearchScroller(list)?.ChangeView(null, 0, null, true);
                query.Focus(FocusState.Programmatic);
            }
            fresh.Click += (_, _) => ChangeLocation();
            _updateSearchLocation = () =>
            {
                if (!string.Equals(root.TrimEnd('\\'), ActivePane.CurrentPath.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) ChangeLocation();
            };
            list.SelectionChanged += (_, _) => locate.IsEnabled = list.SelectedItems.Count == 1;
            async void Execute(Func<Task> action)
            {
                if (_dialogOpen) { status.Text = "メイン画面のダイアログを閉じてから操作してください。"; return; }
                try { Activate(); await action(); }
                catch (Exception ex) { if (!closed) status.Text = "操作できませんでした：" + ex.Message; }
            }
            locate.Click += (_, _) =>
            {
                if (list.SelectedItem is SearchResult result)
                    Execute(() => ActivePane.OpenSearchResultAsync(result.Path, result.IsDirectory));
            };
            list.DoubleTapped += (_, args) =>
            {
                DependencyObject? node = args.OriginalSource as DependencyObject;
                while (node is not null && node != list && node is not ListViewItem)
                    node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node);
                if (node is not ListViewItem container || container.Content is not SearchResult result) return;
                args.Handled = true;
                Execute(() => ActivePane.ExecuteSearchOperationAsync("Open", new[] { result.Item }));
            };
            list.RightTapped += (_, args) =>
            {
                DependencyObject? node = args.OriginalSource as DependencyObject;
                while (node is not null && node != list && node is not ListViewItem)
                    node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node);
                if (node is not ListViewItem container || container.Content is not SearchResult clicked) return;
                if (!list.SelectedItems.Contains(clicked)) { list.SelectedItems.Clear(); list.SelectedItem = clicked; }
                var selected = list.SelectedItems.Cast<SearchResult>().Select(x => x.Item).ToArray();
                var menu = new MenuFlyout();
                void Add(string label, string command, bool enabled = true)
                {
                    var item = new MenuFlyoutItem { Text = label, IsEnabled = enabled };
                    item.Click += (_, _) => Execute(() => ActivePane.ExecuteSearchOperationAsync(command, selected));
                    menu.Items.Add(item);
                }
                Add("開く", "Open"); Add("保存場所を開く", "Locate", selected.Length == 1);
                Add("コピー", "Copy"); Add("切り取り", "Cut"); Add("パスをコピー", "CopyPath");
                Add("名前の変更", "Rename", selected.Length == 1); Add("削除", "Delete"); Add("プロパティ", "Properties");
                ActivePane.AddSearchExtensions(menu, selected);
                menu.ShowAt(container, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = args.GetPosition(container) });
                args.Handled = true;
            };
            async Task RunAsync()
            {
                if (running is not null || string.IsNullOrWhiteSpace(query.Text)) return;
                if (!double.IsFinite(limit.Value) || limit.Value < 1 || limit.Value > 100000 || limit.Value != Math.Truncate(limit.Value))
                { status.Text = "検索上限は1～100,000の整数で指定してください。"; return; }
                try
                {
                    FileSearch.ParseExtensions(extensions.Text);
                    if (regex.IsChecked == true) FileSearch.CreatePattern(query.Text, ignoreCase.IsChecked == true);
                }
                catch (ArgumentException ex) { status.Text = "検索条件を確認してください：" + ex.Message; return; }
                UpdateToolNotice();
                using var cancellation = new CancellationTokenSource();
                running = cancellation;
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                toolSettings.IsEnabled = advancedOptions.IsEnabled = export.IsEnabled = fresh.IsEnabled = start.IsEnabled = contents.IsEnabled = recursive.IsEnabled = ignoreCase.IsEnabled = query.IsEnabled = false;
                stop.IsEnabled = true;
                rows.Clear(); rowIndices.Clear();
                resultQuery = query.Text;
                resultConditions = $"{(regex.IsChecked == true ? "正規表現（行単位）" : "部分一致")}; 内容={contents.IsChecked == true}; 配下={recursive.IsChecked == true}; 大小文字無視={ignoreCase.IsChecked == true}; 拡張子={extensions.Text}; 上限={limit.Value}";
                status.Text = "検索中…"; resultOutcome = "検索中";
                RememberConditions();
                bool accepting = true;
                SearchProgress? latestProgress = null;
                var progressTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                progressTimer.Tick += (_, _) =>
                {
                    if (closed || !accepting) { progressTimer.Stop(); return; }
                    var progress = System.Threading.Volatile.Read(ref latestProgress);
                    string detail = progress is null ? "準備中" : $"{progress.Directories:N0}フォルダー調査済み・{progress.Files:N0}ファイル発見";
                    if (progress is not null && SelectedMode() != 0)
                        detail += progress.EnumerationComplete
                            ? $"\nOffice・PDF {progress.ContentCompleted:N0} / {progress.ContentTotal:N0}件（未検索・失敗を含む）"
                            : $"\nOffice・PDF {progress.ContentCompleted:N0}件・対象を調査中";
                    if (progress is not null && SelectedMode() != 0) detail += $"\nテキスト：{progress.TextStatus}";
                    status.Text = $"検索中… {rows.Count:N0}件ヒット・経過 {(int)elapsed.Elapsed.TotalSeconds:N0}秒\n" + detail;
                    if (progress?.FailedFiles > 0) status.Text += $"・確認できない項目 {progress.FailedFiles:N0}件";
                };
                searchProgressBar.Visibility = Visibility.Visible;
                progressTimer.Start();
                void Apply(System.Collections.Generic.IReadOnlyList<SearchResult> batch)
                {
                    foreach (var result in batch)
                    {
                        if (rowIndices.TryGetValue(result.Path, out int index)) rows[index] = result;
                        else { rowIndices[result.Path] = rows.Count; rows.Add(result); }
                    }
                }
                try
                {
                    var options = new SearchOptions { UseRegex = regex.IsChecked == true, Extensions = extensions.Text, MaxResults = (int)limit.Value, Mode = (SearchMode)SelectedMode(), Recursive = recursive.IsChecked == true,
                        IgnoreCase = ignoreCase.IsChecked == true, Ripgrep = _preferences.RipgrepPath, Office = _preferences.OfficeOxidePath, Pdf = _preferences.PdfToTextPath,
                        ContentExcludedExtensions = _preferences.ContentSearchExcludedExtensions,
                        EnumerationParallelism = network ? _preferences.NetworkEnumerationParallelism : _preferences.LocalEnumerationParallelism,
                        Parallelism = network ? _preferences.NetworkSearchParallelism : _preferences.LocalSearchParallelism,
                        TimeoutSeconds = _preferences.SearchTimeoutSeconds };
                    var report = await FileSearch.SearchAsync(root, query.Text, options, batch => DispatcherQueue.TryEnqueue(() =>
                    {
                        if (!closed && accepting && !cancellation.IsCancellationRequested)
                        { Apply(batch); }
                    }), cancellation.Token, progress => System.Threading.Volatile.Write(ref latestProgress, progress));
                    accepting = false;
                    if (closed) return;
                    Apply(report.Results);
                    status.Text = $"検索完了：{rows.Count:N0}件・{elapsed.Elapsed.TotalSeconds:F1}秒"
                        + (report.Limited ? $"（{options.MaxResults:N0}件の上限で停止・結果は一部）" : "")
                        + (report.FailedFiles > 0 ? $"・検索できないファイル {report.FailedFiles:N0}件" : "")
                        + (report.SkippedDirectories > 0 ? $"・読めないフォルダー {report.SkippedDirectories:N0}件" : "")
                        + (report.Warning.Length > 0 ? "\n" + report.Warning : "");
                    resultOutcome = status.Text;
                }
                catch (OperationCanceledException) { if (!closed) resultOutcome = status.Text = $"中止：{rows.Count:N0}件・{elapsed.Elapsed.TotalSeconds:F1}秒"; }
                catch (Exception ex) { if (!closed) resultOutcome = status.Text = "検索エラー：" + ex.Message; }
                finally
                {
                    accepting = false; running = null;
                    progressTimer.Stop(); searchProgressBar.Visibility = Visibility.Collapsed;
                    if (!closed) { toolSettings.IsEnabled = advancedOptions.IsEnabled = export.IsEnabled = fresh.IsEnabled = start.IsEnabled = contents.IsEnabled = recursive.IsEnabled = ignoreCase.IsEnabled = query.IsEnabled = true; stop.IsEnabled = false; }
                }
            }
            start.Click += async (_, _) => await RunAsync();
            query.KeyDown += async (_, args) => { if (args.Key == Windows.System.VirtualKey.Enter) { args.Handled = true; await RunAsync(); } };
            stop.Click += (_, _) => running?.Cancel();
            void SaveAndCancel()
            {
                if (closed) return;
                RememberConditions();
                closed = true;
                string summary = running is null ? status.Text : $"中止：{rows.Count:N0}件（画面を閉じるまでの結果）";
                if (running is not null) resultOutcome = summary;
                _searchSnapshot = new SearchSnapshot(root, query.Text, SelectedMode(),
                    recursive.IsChecked == true, ignoreCase.IsChecked == true, summary, rows.ToArray(),
                    list.SelectedItems.Cast<SearchResult>().Select(x => x.Path).ToArray(),
                    SearchScroller(list)?.VerticalOffset ?? 0, regex.IsChecked == true, extensions.Text,
                    double.IsFinite(limit.Value) ? (int)Math.Clamp(limit.Value, 1, 100000) : 1000, resultQuery, resultConditions, resultOutcome);
                running?.Cancel();
            }
            window.AppWindow.Closing += (_, _) => SaveAndCancel();
            _cancelSearch = () => { SaveAndCancel(); window.Close(); };
            bool restored = false;
            panel.Loaded += (_, _) =>
            {
                if (restored) return;
                restored = true;
                if (restoreResults && retained is not null)
                {
                    foreach (var row in rows)
                        if (retained.Selected.Contains(row.Path, StringComparer.OrdinalIgnoreCase)) list.SelectedItems.Add(row);
                    list.UpdateLayout();
                    SearchScroller(list)?.ChangeView(null, retained.Offset, null, true);
                }
                query.Focus(FocusState.Programmatic);
            };
            window.Closed += (_, _) =>
            {
                SaveAndCancel();
                if (ReferenceEquals(_searchWindow, window)) { _searchWindow = null; _cancelSearch = null; _updateSearchLocation = null; }
                windowClosed.TrySetResult(true);
            };
            window.Activate();
            await windowClosed.Task;
        }
        catch (Exception ex)
        {
            AppLog.Write("search", "window failed", ex);
            window.Close();
            ReportError("検索画面を開けませんでした", ex);
        }
        finally
        {
            closed = true; running?.Cancel();
            if (ReferenceEquals(_searchWindow, window)) { _searchWindow = null; _cancelSearch = null; _updateSearchLocation = null; }
        }
    }
}
