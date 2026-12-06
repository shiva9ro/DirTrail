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
    private sealed record SearchSnapshot(string Root, string Query, bool Contents, SearchTarget Target, bool Recursive,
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
        try
        {
            string[] paths = zoxideOnly ? Array.Empty<string>() : await SharedTree.GetLocationCandidatesAsync();
            var query = new TextBox { PlaceholderText = zoxideOnly ? UiText.Get("ZoxideFilter") : UiText.Get("LocationFilter"), Text = initialQuery };
            var list = new ListView { Height = 320, SelectionMode = ListViewSelectionMode.Single };
            var status = new TextBlock { Text = zoxideOnly || _preferences.ZoxideEnabled ? UiText.Get("ZoxideLoading") : UiText.Get("FavoriteHistory"), TextWrapping = TextWrapping.Wrap };
            var black = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DirTrailCanvasBackground"];
            var panel = new Grid { RowSpacing = 10, Background = black };
            panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            panel.Children.Add(query);
            Grid.SetRow(status, 1); panel.Children.Add(status);
            Grid.SetRow(list, 2); panel.Children.Add(list);
            if (zoxideOnly)
            {
                list.ItemTemplate = (DataTemplate)Application.Current.Resources["ZoxideResultTemplate"];
                list.ItemContainerStyle = new Style(typeof(ListViewItem));
                list.ItemContainerStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            }
            ZoxideCandidate[] scored = Array.Empty<ZoxideCandidate>();
            bool scoredLoaded = false;
            string? confirmedPath = null;
            string? SelectedPath() => list.SelectedItem is ZoxideCandidate candidate ? candidate.Path : list.SelectedItem as string;
            var dialog = new ContentDialog { XamlRoot = WindowRoot.XamlRoot, Title = zoxideOnly ? UiText.Get("ZiTitle") : UiText.Get("OpenHistory"), Content = panel,
                PrimaryButtonText = UiText.Get("Open"), CloseButtonText = UiText.Get("Close"), IsPrimaryButtonEnabled = false,
                RequestedTheme = ElementTheme.Dark, Background = black };
            dialog.Resources["ContentDialogTopOverlay"] = black;
            var root = WindowRoot.XamlRoot;
            void FitPicker()
            {
                panel.Width = Math.Max(1, Math.Min(1100, root.Size.Width - 96));
                panel.Height = Math.Max(1, Math.Min(620, root.Size.Height - 200));
                list.Height = double.NaN;
                dialog.Resources["ContentDialogMaxWidth"] = panel.Width + 48;
            }
            FitPicker();
            void RootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => FitPicker();
            void Filter()
            {
                if (zoxideOnly)
                {
                    string? selectedPath = SelectedPath();
                    string[] terms = query.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    var matches = scored.Where(candidate => terms.All(term => candidate.Path.Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray();
                    list.ItemsSource = matches;
                    int index = Array.FindIndex(matches, item => item.Path.Equals(selectedPath, StringComparison.OrdinalIgnoreCase));
                    list.SelectedIndex = index >= 0 ? index : matches.Length > 0 ? 0 : -1;
                    if (list.SelectedItem is { } selectedMatch) list.ScrollIntoView(selectedMatch);
                    if (scoredLoaded) status.Text = $"{matches.Length} / {scored.Length}";
                    return;
                }
                var selected = list.SelectedItem as string;
                list.ItemsSource = paths.Where(p => FileSearch.MatchesLocation(p, query.Text)).Take(100).ToArray();
                if (selected is not null && list.Items.Contains(selected)) list.SelectedItem = selected;
                else list.SelectedIndex = list.Items.Count > 0 ? 0 : -1;
            }
            async Task LoadZoxideAsync()
            {
                if (!zoxideOnly && !_preferences.ZoxideEnabled) return;
                if (SearchTools.ResolveBundled("zoxide", _preferences.ZoxidePath) is null)
                {
                    status.Text = UiText.Get("ZoxideMissing");
                    return;
                }
                try
                {
                    var service = new ZoxideService(ZoxideExecutable(), PowerShellZoxideProfile.DataDirectory);
                    if (zoxideOnly)
                    {
                        scored = await service.QueryScoredAsync(locationCancellation.Token);
                        if (locationCancellation.IsCancellationRequested) return;
                        scoredLoaded = true;
                        Filter();
                        return;
                    }
                    var extra = await service.QueryAsync(locationCancellation.Token);
                    if (locationCancellation.IsCancellationRequested) return;
                    paths = paths.Concat(extra).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    status.Text = UiText.Format("LocationCount", extra.Length);
                    Filter();
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    if (!locationCancellation.IsCancellationRequested) status.Text = (zoxideOnly
                        ? UiText.Get("ZoxideFailed") : UiText.Get("ZoxideFailedFallback")) + UiText.ErrorMessage(ex.Message);
                }
            }
            query.TextChanged += (_, _) => Filter();
            list.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = SelectedPath() is not null;
            void Confirm()
            {
                if (SelectedPath() is not { } path) return;
                confirmedPath = path;
                dialog.Hide();
            }
            query.PreviewKeyDown += (_, args) =>
            {
                if (list.Items.Count == 0) return;
                switch (args.Key)
                {
                    case Windows.System.VirtualKey.Down:
                    case Windows.System.VirtualKey.Up:
                        int step = args.Key == Windows.System.VirtualKey.Down ? 1 : -1;
                        list.SelectedIndex = (list.SelectedIndex + step + list.Items.Count) % list.Items.Count;
                        list.ScrollIntoView(list.SelectedItem);
                        args.Handled = true;
                        break;
                    case Windows.System.VirtualKey.Enter:
                        args.Handled = true;
                        Confirm();
                        break;
                }
            };
            list.DoubleTapped += (_, _) => Confirm();
            Filter();
            dialog.Opened += (_, _) => { query.Focus(FocusState.Programmatic); loading = LoadZoxideAsync(); };
            dialog.Closing += (_, _) => locationCancellation.Cancel();
            root.Changed += RootChanged;
            try
            {
                var result = await dialog.ShowAsync();
                if ((confirmedPath ?? (result == ContentDialogResult.Primary ? SelectedPath() : null)) is { } path)
                    pane.NavigateTo(path);
            }
            finally { root.Changed -= RootChanged; }
        }
        catch (Exception ex) { ReportError(UiText.Get("LocationLoadFailed"), ex); }
        finally { locationCancellation.Cancel(); await loading; _dialogOpen = false; }
    }

    private async void Search_Click(object sender, RoutedEventArgs e)
    {
        if (ActivePane.IsPortableLocation || ActivePane.IsRecycleBinOpen) { ActivePane.FocusFilter(); return; }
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
        var window = new Window { Title = UiText.Get("SearchTitle") };
        _searchWindow = window;
        var windowClosed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _cancelSearch = () => window.Close();
        try
        {
            var query = new TextBox { PlaceholderText = UiText.Get("SearchQuery"), Text = retained?.Query ?? "", MaxLength = 4096 };
            bool network = NetworkLocation.IsNetwork(root);
            SearchConditions SavedConditions() => (network ? _preferences.NetworkSearchConditions : _preferences.LocalSearchConditions)
                ?? new SearchConditions { Contents = network ? (_preferences.NetworkSearchMode >= 0 ? _preferences.NetworkSearchMode != 0 : _preferences.NetworkSearchContents)
                    : (_preferences.LocalSearchMode >= 0 ? _preferences.LocalSearchMode != 0 : _preferences.LocalSearchContents),
                    Recursive = network ? _preferences.NetworkSearchRecursive : _preferences.LocalSearchRecursive };
            var saved = SavedConditions();
            var contents = new CheckBox { Content = UiText.Get("SearchContents"), IsChecked = saved.Contents };
            ToolTipService.SetToolTip(contents, UiText.Get("SearchContentsTip"));
            var target = new RadioButtons { Header = UiText.Get("SearchTarget"), MaxColumns = 3 };
            foreach (string key in new[] { "All", "SearchTargetFiles", "SearchTargetFolders" })
                target.Items.Add(UiText.Get(key));
            void RestoreTarget(SearchTarget value) => target.SelectedIndex = Enum.IsDefined(value) ? (int)value : 0;
            RestoreTarget(restoreResults ? retained!.Target : saved.Target);
            SearchTarget SelectedTarget() => (SearchTarget)target.SelectedIndex;
            bool FoldersOnly() => SelectedTarget() == SearchTarget.Folders;
            SearchMode SelectedMode() => !FoldersOnly() && contents.IsChecked == true ? SearchMode.Both : SearchMode.Names;
            var recursive = new CheckBox { Content = UiText.Get("SearchRecursive"), IsChecked = saved.Recursive };
            var ignoreCase = new CheckBox { Content = UiText.Get("SearchIgnoreCase"), IsChecked = saved.IgnoreCase };
            if (restoreResults && retained is not null)
            {
                contents.IsChecked = retained.Contents;
                recursive.IsChecked = retained.Recursive;
                ignoreCase.IsChecked = retained.IgnoreCase;
            }
            var regex = new CheckBox { Content = UiText.Get("SearchRegex"), IsChecked = restoreResults ? retained!.Regex : saved.Regex };
            ToolTipService.SetToolTip(regex, UiText.Get("SearchRegexTip"));
            var extensions = new TextBox { Header = UiText.Get("SearchExtensions"), Text = restoreResults ? retained!.Extensions : saved.Extensions };
            string EffectiveExtensions() => FoldersOnly() ? "" : extensions.Text;
            var types = new ComboBox { Header = UiText.Get("SearchTypes"), HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (string label in new[] { UiText.Get("All"), "PDF", "Office", UiText.Get("TextCsv"), UiText.Get("Custom") }) types.Items.Add(label);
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
            var limit = new NumberBox { Header = UiText.Get("SearchLimit"), Minimum = 1, Maximum = 100000, Value = restoreResults ? retained!.MaxResults : saved.MaxResults,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
            var fields = new Grid();
            for (int i = 0; i < 3; i++)
            {
                fields.ColumnDefinitions.Add(new ColumnDefinition());
                fields.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }
            FrameworkElement[] searchFields = [types, extensions, limit];
            foreach (var field in searchFields)
            {
                field.HorizontalAlignment = HorizontalAlignment.Stretch;
                fields.Children.Add(field);
            }
            void ArrangeSearchFields(bool wide)
            {
                fields.ColumnSpacing = wide ? 12 : 0;
                fields.RowSpacing = wide ? 0 : 8;
                fields.ColumnDefinitions[0].Width = wide ? new GridLength(168) : new GridLength(1, GridUnitType.Star);
                fields.ColumnDefinitions[1].Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
                fields.ColumnDefinitions[2].Width = new GridLength(wide ? 160 : 0);
                for (int i = 0; i < searchFields.Length; i++)
                {
                    Grid.SetColumn(searchFields[i], wide ? i : 0);
                    Grid.SetRow(searchFields[i], wide ? 0 : i);
                }
            }
            ArrangeSearchFields(false);
            fields.SizeChanged += (_, args) =>
            {
                const double horizontalMinWidth = 600;
                if ((args.PreviousSize.Width >= horizontalMinWidth) != (args.NewSize.Width >= horizontalMinWidth))
                    ArrangeSearchFields(args.NewSize.Width >= horizontalMinWidth);
            };
            regex.HorizontalAlignment = HorizontalAlignment.Left;
            var advanced = new StackPanel { Spacing = 8 };
            advanced.Children.Add(regex);
            advanced.Children.Add(fields);
            string resultQuery = restoreResults ? retained!.ResultQuery : "";
            string resultConditions = restoreResults ? retained!.ResultConditions : "";
            string resultOutcome = restoreResults ? retained!.ResultOutcome : UiText.Get("NotSearched");
            var export = new Button { Content = UiText.Get("ExportCsv") };
            var fresh = new Button { Content = UiText.Get("ChangeSearchFolder") };
            var start = new Button { Content = UiText.Get("Search") };
            var stop = new Button { Content = UiText.Get("Cancel"), IsEnabled = false };
            var status = new TextBlock { Text = UiText.Get("SearchHelp"), TextWrapping = TextWrapping.Wrap };
            var scope = new TextBlock { Text = (network ? UiText.Get("NetworkPrefix") : UiText.Get("LocalPrefix")) + root, TextWrapping = TextWrapping.Wrap };
            var rows = new System.Collections.ObjectModel.ObservableCollection<SearchResult>();
            if (restoreResults && retained is not null)
            {
                foreach (var result in retained.Results) rows.Add(result);
                status.Text = retained.Status;
            }
            var rowIndices = rows.Select((row, index) => (row.Path, index)).ToDictionary(x => x.Path, x => x.index, StringComparer.OrdinalIgnoreCase);
            var list = new ListView { SelectionMode = ListViewSelectionMode.Extended, ItemsSource = rows };
            list.ItemTemplate = (DataTemplate)Application.Current.Resources["SearchResultTemplate"];
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            buttons.Children.Add(start); buttons.Children.Add(stop); buttons.Children.Add(fresh);
            var toolNotice = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            void UpdateToolNotice()
            {
                var missing = new System.Collections.Generic.List<string>();
                try
                {
                    var required = FileSearch.RequiredTools(new SearchOptions { Mode = SelectedMode(), Target = SelectedTarget(), Extensions = EffectiveExtensions(),
                        ContentExcludedExtensions = _preferences.ContentSearchExcludedExtensions });
                    if (required.Length > 0 && SearchTools.ResolveBundled("rg", _preferences.RipgrepPath) is null)
                        missing.Add(UiText.Get("TextRg"));
                }
                catch (ArgumentException) { } // Invalid extensions are explained when Search is pressed.
                toolNotice.Text = missing.Count == 0 ? "" : UiText.Get("MissingSearchTools") + string.Join("、", missing) + UiText.Get("MissingSearchToolsSuffix");
                toolNotice.Visibility = missing.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            types.SelectionChanged += (_, _) => UpdateToolNotice();
            extensions.LostFocus += (_, _) => UpdateToolNotice();
            contents.Checked += (_, _) => UpdateToolNotice();
            contents.Unchecked += (_, _) => UpdateToolNotice();
            void UpdateTargetControls()
            {
                contents.IsEnabled = types.IsEnabled = extensions.IsEnabled = running is null && !FoldersOnly();
                UpdateToolNotice();
            }
            target.SelectionChanged += (_, _) => UpdateTargetControls();
            UpdateTargetControls();
            var controls = new StackPanel { Spacing = 8, Padding = new Thickness(0, 0, 20, 0) };
            foreach (var child in new UIElement[] { scope, query, target, contents, recursive, ignoreCase, advanced, toolNotice }) controls.Children.Add(child);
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
            var locate = new Button { Content = UiText.Get("OpenLocation"), IsEnabled = false };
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
                export.Content = UiText.Get("ExportCsv");
                try
                {
                    var picker = new Windows.Storage.Pickers.FileSavePicker { SuggestedFileName = "DirTrail-search-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") };
                    picker.FileTypeChoices.Add("CSV", new[] { ".csv" });
                    WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
                    var file = await picker.PickSaveFileAsync();
                    if (file is not null) await Task.Run(() => FileSearch.ExportCsvAsync(file.Path, snapshot, exportRoot, exportQuery, exportConditions, outcome, UiText.Get("SearchCsvHeader"), UiText.SearchMatchLabel));
                }
                catch (Exception ex) { if (!closed) { export.Content = UiText.Get("ExportRetry"); ToolTipService.SetToolTip(export, UiText.ErrorMessage(ex.Message)); } }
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
                Text = UiText.Get("SearchTitle"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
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
                var conditions = new SearchConditions { Target = SelectedTarget(), Contents = contents.IsChecked == true, Recursive = recursive.IsChecked == true,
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
                network = NetworkLocation.IsNetwork(root);
                scope.Text = (network ? UiText.Get("NetworkPrefix") : UiText.Get("LocalPrefix")) + root;
                saved = SavedConditions();
                contents.IsChecked = saved.Contents;
                recursive.IsChecked = saved.Recursive;
                ignoreCase.IsChecked = saved.IgnoreCase;
                regex.IsChecked = saved.Regex;
                extensions.Text = saved.Extensions;
                limit.Value = saved.MaxResults;
                RestoreTarget(saved.Target);
                UpdateTargetControls();
                rows.Clear(); rowIndices.Clear();
                resultQuery = resultConditions = ""; resultOutcome = UiText.Get("NotSearched");
                status.Text = UiText.Get("SearchHelp");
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
                if (_dialogOpen) { status.Text = UiText.Get("CloseMainDialog"); return; }
                try { Activate(); await action(); }
                catch (Exception ex) { if (!closed) status.Text = UiText.Get("OperationFailedPrefix") + UiText.ErrorMessage(ex.Message); }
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
                Add(UiText.Get("Open"), "Open");
                if (ActivePane.ShowSearchOpenWith(selected)) Add(UiText.Get("MenuOpenWith"), "OpenWith");
                Add(UiText.Get("OpenLocation"), "Locate", selected.Length == 1);
                Add(UiText.Get("Copy"), "Copy"); Add(UiText.Get("Cut"), "Cut"); Add(UiText.Get("CopyPathSearch"), "CopyPath");
                Add(UiText.Get("Rename"), "Rename", selected.Length == 1); Add(UiText.Get("Delete"), "Delete"); Add(UiText.Get("Properties"), "Properties");
                ActivePane.AddSearchExtensions(menu, selected);
                menu.ShowAt(container, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = args.GetPosition(container) });
                args.Handled = true;
            };
            async Task RunAsync()
            {
                if (running is not null || string.IsNullOrWhiteSpace(query.Text)) return;
                if (!double.IsFinite(limit.Value) || limit.Value < 1 || limit.Value > 100000 || limit.Value != Math.Truncate(limit.Value))
                { status.Text = UiText.Get("SearchLimitInvalid"); return; }
                try
                {
                    FileSearch.ParseExtensions(EffectiveExtensions());
                    if (regex.IsChecked == true) FileSearch.CreatePattern(query.Text, ignoreCase.IsChecked == true);
                }
                catch (ArgumentException ex) { status.Text = UiText.Get("SearchConditionsInvalid") + UiText.ErrorMessage(ex.Message); return; }
                UpdateToolNotice();
                using var cancellation = new CancellationTokenSource();
                running = cancellation;
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                export.IsEnabled = fresh.IsEnabled = start.IsEnabled = target.IsEnabled = recursive.IsEnabled = ignoreCase.IsEnabled = query.IsEnabled = false;
                regex.IsEnabled = limit.IsEnabled = contents.IsEnabled = types.IsEnabled = extensions.IsEnabled = false;
                stop.IsEnabled = true;
                rows.Clear(); rowIndices.Clear();
                resultQuery = query.Text;
                resultConditions = UiText.Format("SearchConditionsSummary", regex.IsChecked == true ? UiText.Get("RegexLine") : UiText.Get("Contains"), SelectedMode() == SearchMode.Both, recursive.IsChecked == true, ignoreCase.IsChecked == true, EffectiveExtensions(), limit.Value, (string)target.SelectedItem);
                status.Text = UiText.Get("SearchingEllipsis"); resultOutcome = UiText.Get("Searching");
                RememberConditions();
                bool accepting = true;
                SearchProgress? latestProgress = null;
                var progressTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                progressTimer.Tick += (_, _) =>
                {
                    if (closed || !accepting) { progressTimer.Stop(); return; }
                    var progress = System.Threading.Volatile.Read(ref latestProgress);
                    string detail = progress is null ? UiText.Get("Preparing") : UiText.Format("SearchEnumerated", progress.Directories, progress.Files);
                    if (progress is not null && SelectedMode() != SearchMode.Names)
                        detail += progress.EnumerationComplete
                            ? UiText.Format("SearchContentProgress", progress.ContentCompleted, progress.ContentTotal)
                            : UiText.Format("SearchContentDiscovering", progress.ContentCompleted);
                    if (progress is not null && SelectedMode() != SearchMode.Names)
                    {
                        detail += UiText.Format("SearchTextProgress", UiText.StateLabel(progress.TextStatus));
                        if (progress.TextStatus == "完了" && progress.TextSearched >= 0)
                            detail += UiText.Format("SearchTextCountFinal", progress.TextSearched);
                        else if (progress.TextCandidates > 0 || progress.TextCompleted > 0)
                            detail += progress.EnumerationComplete
                                ? UiText.Format("SearchTextCount", progress.TextCompleted, progress.TextCandidates)
                                : UiText.Format("SearchTextCountDiscovering", progress.TextCompleted);
                    }
                    status.Text = UiText.Format("SearchElapsed", rows.Count, (int)elapsed.Elapsed.TotalSeconds) + detail;
                    if (progress?.FailedFiles > 0) status.Text += UiText.Format("SearchUnchecked", progress.FailedFiles);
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
                    int parallelism = SearchOptions.NormalizeSearchParallelism(network ? _preferences.NetworkSearchParallelism : _preferences.LocalSearchParallelism);
                    bool preferRipgrep = network ? _preferences.NetworkSearchPreferRipgrep : _preferences.LocalSearchPreferRipgrep;
                    var options = new SearchOptions { UseRegex = regex.IsChecked == true, Extensions = EffectiveExtensions(), MaxResults = (int)limit.Value, Mode = SelectedMode(), Target = SelectedTarget(), Recursive = recursive.IsChecked == true,
                        IgnoreCase = ignoreCase.IsChecked == true, Ripgrep = SearchTools.ResolveBundled("rg", _preferences.RipgrepPath) ?? "",
                        ContentExcludedExtensions = _preferences.ContentSearchExcludedExtensions,
                        Parallelism = parallelism,
                        RipgrepThreads = SearchOptions.GetRipgrepThreads(parallelism, preferRipgrep),
                        TimeoutSeconds = _preferences.SearchTimeoutSeconds };
                    var report = await FileSearch.SearchAsync(root, query.Text, options, batch => DispatcherQueue.TryEnqueue(() =>
                    {
                        if (!closed && accepting && !cancellation.IsCancellationRequested)
                        { Apply(batch); }
                    }), cancellation.Token, progress => System.Threading.Volatile.Write(ref latestProgress, progress));
                    accepting = false;
                    if (closed) return;
                    Apply(report.Results);
                    status.Text = UiText.Format("SearchCompleted", rows.Count, elapsed.Elapsed.TotalSeconds)
                        + (report.Limited ? UiText.Format("SearchLimited", options.MaxResults) : "")
                        + "\n" + (options.Mode == SearchMode.Names
                            ? UiText.Format("SearchSummaryFiles", report.FilesFound)
                            : UiText.Format("SearchSummaryCounts", report.FilesFound, report.TextCandidates,
                                report.DocumentCandidates, report.ExcludedContentFiles, report.UnsupportedContentFiles))
                        + (report.FailedFiles > 0 ? "\n" + UiText.Format("SearchFailedFiles", report.FailedFiles) : "")
                        + (report.SkippedDirectories > 0 ? UiText.Format("SearchSkippedFolders", report.SkippedDirectories) : "")
                        + (report.MissingTools.Length > 0 ? "\n" + UiText.Format("MissingSearchToolsList", string.Join(", ", report.MissingTools)) : "");
                    resultOutcome = status.Text;
                }
                catch (OperationCanceledException) { if (!closed) resultOutcome = status.Text = UiText.Format("SearchCanceled", rows.Count, elapsed.Elapsed.TotalSeconds); }
                catch (Exception ex) { if (!closed) resultOutcome = status.Text = UiText.Get("SearchError") + UiText.ErrorMessage(ex.Message); }
                finally
                {
                    accepting = false; running = null;
                    progressTimer.Stop(); searchProgressBar.Visibility = Visibility.Collapsed;
                    if (!closed)
                    {
                        export.IsEnabled = fresh.IsEnabled = start.IsEnabled = target.IsEnabled = recursive.IsEnabled = ignoreCase.IsEnabled = query.IsEnabled = true;
                        regex.IsEnabled = limit.IsEnabled = true;
                        stop.IsEnabled = false;
                        UpdateTargetControls();
                    }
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
                string summary = running is null ? status.Text : UiText.Format("SearchClosed", rows.Count);
                if (running is not null) resultOutcome = summary;
                _searchSnapshot = new SearchSnapshot(root, query.Text, contents.IsChecked == true, SelectedTarget(),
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
            ReportError(UiText.Get("SearchWindowFailed"), ex);
        }
        finally
        {
            closed = true; running?.Cancel();
            if (ReferenceEquals(_searchWindow, window)) { _searchWindow = null; _cancelSearch = null; _updateSearchLocation = null; }
        }
    }
}
