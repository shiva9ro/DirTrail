using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Input;
using System.Threading.Tasks;
using DirTrail.Services;

namespace DirTrail.Views;

public sealed partial class FolderTree : UserControl
{
    private static readonly ItemAutomationIdConverter TreeItemAutomationIds = new(content => content switch
    {
        FolderEntry { Path: { Length: > 0 } path } entry => ItemAutomationIdConverter.ForPath($"Sidebar.Places.Item.{entry.Kind}", path),
        FolderEntry { Kind: "recycle" } => "Sidebar.Places.Item.RecycleBin",
        FolderEntry { Kind: "section" } entry => "Sidebar.Places.Item." + (entry.Name switch
        {
            "ホーム" => "Home",
            "お気に入り" => "Favorites",
            "ネットワーク" => "Network",
            "PC" => "PC",
            _ => ItemAutomationIdConverter.ForPath("Section", entry.Name)
        }),
        HistoryBranch branch => ItemAutomationIdConverter.ForPath("Sidebar.History.Item", branch.Path),
        _ => ""
    });

    private void TreeItemContent_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TreeViewNode node } content) return;
        DependencyObject? parent = VisualTreeHelper.GetParent(content);
        while (parent is not null && parent is not TreeViewItem)
            parent = VisualTreeHelper.GetParent(parent);
        if (parent is not TreeViewItem container) return;

        string name = node.Content is HistoryBranch ? nameof(HistoryBranch.Name) : nameof(FolderEntry.DisplayName);
        container.SetBinding(AutomationProperties.NameProperty, new Binding
        {
            Source = content,
            Path = new PropertyPath($"DataContext.Content.{name}")
        });
        container.SetBinding(AutomationProperties.AutomationIdProperty, new Binding
        {
            Source = content,
            Path = new PropertyPath("DataContext.Content"),
            Converter = TreeItemAutomationIds
        });
    }

    private sealed class FolderEntry
    {
        public FolderEntry(string name, string? path = null, string kind = "folder")
        {
            Name = name;
            Path = path;
            Kind = kind;
        }
        public string DisplayName => Kind == "recycle" ? UiText.Get("RecycleBin") : Kind == "section" ? Name switch
        {
            "ホーム" => UiText.Get("Home"), "お気に入り" => UiText.Get("Favorites"), "ネットワーク" => UiText.Get("Network"), _ => Name
        } : Name;
        public string Name { get; }
        public string? Path { get; }
        public string Kind { get; }
        public Visibility AddVisibility => Kind == "section" && (Name is "お気に入り" or "ネットワーク") ? Visibility.Visible : Visibility.Collapsed;
        public string AddLabel => Name == "お気に入り" ? UiText.Get("AddFavorite") : UiText.Get("AddNetwork");
        public Microsoft.UI.Xaml.Media.SolidColorBrush IconBrush => IconPalette.Brush(Kind switch
        {
            "favorite" => Path?.StartsWith(@"\\", StringComparison.Ordinal) == true ? 0x65D5D0u : 0x80B7FFu, "network" => 0x65D5D0u,
            "home" => 0x80B7FFu, "drive" => 0x93B8E8u,
            "section" => Name switch { "ホーム" => 0x80B7FFu, "ネットワーク" => 0x65D5D0u, "PC" => 0x93B8E8u, _ => 0xF4C45Eu },
            _ => 0xF4C45Eu
        });
        public string IconGlyph => ((Kind is "home" or "favorite") ? HomeFolders.IconFor(Path) : null) ?? Kind switch
        {
            "favorite" => "\uE734", "network" => "\uE968", "home" => "\uE80F",
            "portable" => "\uE8EA", "recycle" => "\uE74D", "drive" => "\uEDA2", "section" => "\uE8B7", _ => "\uE8B7"
        };
    }

    private sealed class TreeState
    {
        public required TreeView View { get; init; }
        public required TreeViewNode Pc { get; init; }
        public required TreeViewNode Home { get; init; }
        public required TreeViewNode Favorites { get; init; }
        public required TreeViewNode Network { get; init; }
    }

    private readonly HashSet<TreeViewNode> _loaded = new();
    private readonly Dictionary<TreeViewNode, Task> _loading = new();
    private int _followVersion;
    private readonly List<string> _favorites = new();
    private bool _manualFavoriteOrder;
    private readonly List<string> _networkShares = new();
    private readonly TreeState _left;
    private readonly TreeState _right;
    private bool _leftActive = true;
    private bool _suppressSelection;
    private bool _initialized;
    private bool _refreshingDrives;
    private readonly DispatcherTimer _driveTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private string _activePath = string.Empty;

    private static readonly string SettingsDirectory = AppDataPaths.DirectoryPath;
    private static readonly string FavoritesFile = System.IO.Path.Combine(SettingsDirectory, "favorites.json");
    private static readonly string FavoriteOrderFile = System.IO.Path.Combine(SettingsDirectory, "favorite-order.json");
    private static readonly string NetworkFile = System.IO.Path.Combine(SettingsDirectory, "network.json");

    private static long _eventSequence;

    private static string NodeLabel(TreeViewNode? node)
    {
        if (node?.Content is FolderEntry entry)
            return $"{entry.Kind}:{entry.Name} [{entry.Path ?? "(section)"}] expanded={node.IsExpanded}";
        return "(null)";
    }

    private void Trace(string eventName, string extra = "")
    {
        try
        {
            var sequence = System.Threading.Interlocked.Increment(ref _eventSequence);
            var line = $"{sequence:D5} {DateTime.Now:HH:mm:ss.fff} [{(_leftActive ? "L" : "R")}] {eventName} {extra}{Environment.NewLine}";
            DirTrail.Services.AppLog.Write("tree", line);
        }
        catch (Exception) { /* Diagnostics must never affect normal use. */ }
    }

    public event EventHandler<string>? NavigateRequested;
    internal Action<MenuFlyout, string>? AddLocationCommands { get; set; }
    public event EventHandler? RecycleBinRequested;
    internal Func<bool>? IsRecycleBinOpen { get; set; }

    public FolderTree()
    {
        StartupTiming.Mark("window.foldertree.begin");
        InitializeComponent();
        StartupTiming.Mark("window.foldertree.xaml.end");
        _favorites.AddRange(ReadPaths(FavoritesFile));
        _manualFavoriteOrder = ReadPaths(FavoriteOrderFile).Contains("manual");
        if (!_manualFavoriteOrder) _favorites.Sort(FavoritePathComparer.Instance);
        _networkShares.AddRange(ReadPaths(NetworkFile));
        StartupTiming.Mark("window.foldertree.paths.end");
        _left = BuildTree(LeftTree);
        StartupTiming.Mark("window.foldertree.left.end");
        _right = BuildTree(RightTree);
        StartupTiming.Mark("window.foldertree.right.end");
        _initialized = true;
        InitializeHistory();
        StartupTiming.Mark("window.foldertree.history.end");
        InitializeSidebarLayout();
        StartupTiming.Mark("window.foldertree.layout.end");
        Loaded += async (_, _) => { StartPortableWatcher(); _driveTimer.Start(); await RefreshDrivesAsync(); };
        Unloaded += (_, _) => { StopPortableWatcher(); _driveTimer.Stop(); };
        _driveTimer.Tick += async (_, _) => await RefreshDrivesAsync();
        StartupTiming.Mark("window.foldertree.end");
    }

    private int _driveRetries;
    public void NotifyDrivesChanged()
    {
        _driveRetries = 5;
        _driveTimer.Interval = TimeSpan.FromSeconds(1);
        _driveTimer.Start();
        AppLog.Write("drives", "device-change queued");
        _ = RefreshDrivesAsync();
    }

    public async Task RefreshDrivesAsync()
    {
        if (!_initialized || _refreshingDrives) return;
        _refreshingDrives = true;
        try
        {
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            var paths = await AvailableDrives.ReadAsync();
            if (_driveRetries > 0) AppLog.Write("drives", $"refresh elapsedMs={elapsed.ElapsedMilliseconds} paths={string.Join(",", paths)}");
            _suppressSelection = true;
            try
            {
                foreach (var state in new[] { _left, _right })
                {
                    for (int i = state.Pc.Children.Count - 1; i >= 0; --i)
                        if (state.Pc.Children[i].Content is FolderEntry { Kind: "drive" } entry && !paths.Any(p => SamePath(p, entry.Path)))
                        {
                            ForgetLoaded(state.Pc.Children[i]);
                            state.Pc.Children.RemoveAt(i);
                        }
                    foreach (var path in paths)
                        if (!state.Pc.Children.Any(n => n.Content is FolderEntry entry && SamePath(entry.Path, path)))
                            state.Pc.Children.Add(Folder(path, path.TrimEnd('\\'), "drive"));
                }
            }
            finally { _suppressSelection = false; }
            UpdateVisibleSelection();
        }
        catch (Exception ex) { Trace("DriveRefresh ERROR", ex.Message); }
        finally
        {
            _refreshingDrives = false;
            if (_driveRetries > 0 && --_driveRetries == 0) _driveTimer.Interval = TimeSpan.FromSeconds(30);
        }
    }

    private void ForgetLoaded(TreeViewNode node)
    {
        _loaded.Remove(node);
        foreach (var snapshot in _placeExpansion.Values) snapshot.Remove(node);
        foreach (var child in node.Children) ForgetLoaded(child);
    }

    private static IEnumerable<string> ReadPaths(string file)
    {
        try
        {
            if (File.Exists(file))
                return JsonSerializer.Deserialize<List<string>>(File.ReadAllText(file)) ?? new List<string>();
        }
        catch (Exception) { /* Invalid settings should not prevent startup. */ }
        return Array.Empty<string>();
    }

    private bool WritePaths(string file, IEnumerable<string> values)
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, JsonSerializer.Serialize(values.ToArray(),
                    new JsonSerializerOptions { WriteIndented = true }));
                File.Move(temporary, file, overwrite: true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            return true;
        }
        catch (Exception ex)
        {
            OperationCenter.ReportFailure(UiText.Get("SettingsSaveFailed"), UiText.ErrorMessage(ex.Message), ex);
            return false;
        }
    }

    private static TreeViewNode Section(string title, bool expanded = true) => new()
    {
        Content = new FolderEntry(title, kind: "section"),
        IsExpanded = expanded
    };

    private static TreeViewNode Folder(string path, string? title = null, string kind = "folder") => new()
    {
        Content = new FolderEntry(title ?? System.IO.Path.GetFileName(
            System.IO.Path.TrimEndingDirectorySeparator(path)), path, kind),
        HasUnrealizedChildren = kind is not ("home" or "favorite")
    };

    private TreeState BuildTree(TreeView tree)
    {
        var state = new TreeState
        {
            View = tree,
            Pc = Section("PC"),
            Home = Section("ホーム"),
            Favorites = Section("お気に入り"),
            Network = Section("ネットワーク", expanded: false)
        };
        tree.RootNodes.Add(state.Home);
        tree.RootNodes.Add(state.Favorites);
        tree.RootNodes.Add(state.Pc);
        tree.RootNodes.Add(state.Network);
        tree.RootNodes.Add(new TreeViewNode { Content = new FolderEntry("ごみ箱", kind: "recycle") });
        PopulateHome(state);
        foreach (var path in _favorites) state.Favorites.Children.Add(Folder(path, FriendlyName(path), "favorite"));
        foreach (var path in _networkShares) state.Network.Children.Add(Folder(path, path, "network"));
        return state;
    }

    private readonly HomeFolders.Entry[] _homeFolders = HomeFolders.Get();
    private int _homeMask = 127;
    private void PopulateHome(TreeState state)
    {
        foreach (var entry in _homeFolders)
            if ((_homeMask & entry.Flag) != 0 && !string.IsNullOrWhiteSpace(entry.Path))
                state.Home.Children.Add(Folder(entry.Path, entry.Name, "home"));
    }
    internal void ConfigureHome(int mask)
    {
        if (_homeMask == mask) return;
        _homeMask = mask;
        _suppressSelection = true;
        try
        {
            foreach (var state in new[] { _left, _right })
            {
                bool expanded = state.Home.IsExpanded;
                foreach (var node in state.Home.Children.ToArray()) ForgetLoaded(node);
                state.Home.Children.Clear();
                PopulateHome(state);
                if (state.Home.Children.Count == 0) state.View.RootNodes.Remove(state.Home);
                else if (!state.View.RootNodes.Contains(state.Home)) state.View.RootNodes.Insert(0, state.Home);
                state.Home.IsExpanded = expanded;
            }
        }
        finally { _suppressSelection = false; }
        UpdateVisibleSelection();
    }

    private static string DriveLabel(DriveInfo drive)
    {
        var letter = drive.Name.TrimEnd('\\');
        try
        {
            if (drive.IsReady && !string.IsNullOrWhiteSpace(drive.VolumeLabel))
                return $"{drive.VolumeLabel} ({letter})";
        }
        catch (Exception) { }
        return letter;
    }

    private static string FriendlyName(string path) => HomeFolders.FolderName(path);

    private static bool SamePath(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) &&
        string.Equals(System.IO.Path.TrimEndingDirectorySeparator(a),
            System.IO.Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    public void SetActivePane(bool left, string currentPath)
    {
        Trace("SetActivePane", $"next={(left ? "L" : "R")} path={currentPath}");
        if (_leftActive != left)
            (left ? _left : _right).Home.IsExpanded = (_leftActive ? _left : _right).Home.IsExpanded;
        _leftActive = left;
        UpdateExpansionButtons();
        LeftTree.Visibility = left ? Visibility.Visible : Visibility.Collapsed;
        RightTree.Visibility = left ? Visibility.Collapsed : Visibility.Visible;
        FollowPath(currentPath);
    }

    public void FollowPath(string path)
    {
        if (PortableLocation.IsPortable(path)) return;
        ++_followVersion; // Cancel an outstanding explicit reveal, if any.
        _activePath = path;
        UpdateVisibleSelection();
        UpdateHistorySelection();
    }

    private void UpdateVisibleSelection()
    {
        if (!_initialized || _suppressSelection) return;
        var path = _activePath;
        var state = _leftActive ? _left : _right;
        var selected = SidebarSelection.Find(state.View.RootNodes, path,
            node => (node.Content as FolderEntry)?.Path, node => node.IsExpanded,
            node => node.Children, state.View.SelectedNode);
        if (state.View.SelectedNode == selected) return;
        _suppressSelection = true;
        try
        {
            if (state.View.SelectedNode != selected) state.View.SelectedNode = selected;
        }
        finally { _suppressSelection = false; }
        Trace("FollowPath SelectVisible", NodeLabel(selected));
    }

    internal void RevealCurrentPlace() => RevealCurrent_Click(this, new RoutedEventArgs());

    private async void RevealCurrent_Click(object sender, RoutedEventArgs e)
    {
        ExpandPlaces();
        var path = _activePath;
        int version = ++_followVersion;
        Trace("FollowPath ENTER", $"path={path}");
        _activePath = path;
        if (string.IsNullOrWhiteSpace(path)) return;
        var state = _leftActive ? _left : _right;
        try
        {
            var fullPath = System.IO.Path.GetFullPath(path);
            var root = System.IO.Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(root)) return;
            bool unc = fullPath.StartsWith(@"\\", StringComparison.Ordinal);
            var section = unc ? state.Network : state.Pc;
            var current = section.Children.FirstOrDefault(n =>
                n.Content is FolderEntry entry && SamePath(entry.Path, root));
            if (current == null)
            {
                if (!await DirectoryWork.RunAsync(() => Directory.Exists(root), network: NetworkLocation.IsNetwork(root)) || version != _followVersion) return;
                current = Folder(root, unc ? root.TrimEnd('\\') : root, unc ? "network" : "folder");
                section.Children.Add(current);
            }
            Trace("FollowPath ExpandSection", NodeLabel(section));
            section.IsExpanded = true;
            var parts = fullPath.Substring(root.Length)
                .Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var part in parts)
            {
                await LoadChildrenAsync(current);
                if (version != _followVersion) return;
                Trace("FollowPath ExpandNode", NodeLabel(current));
                current.IsExpanded = true;
                var next = current.Children.FirstOrDefault(n =>
                    n.Content is FolderEntry entry &&
                    string.Equals(entry.Name, part, StringComparison.OrdinalIgnoreCase));
                if (next == null) break;
                current = next;
            }
            _suppressSelection = true;
            try
            {
                Trace("FollowPath SelectedNode", NodeLabel(current));
                state.View.SelectedNode = current;
            }
            finally { _suppressSelection = false; }
        }
        catch (Exception) { /* Missing or inaccessible paths must not break file browsing. */ }
    }

    private Task LoadChildrenAsync(TreeViewNode node)
    {
        if (node.Content is not FolderEntry { Path: not null } entry ||
            entry.Kind is "home" or "favorite") return Task.CompletedTask;
        if (_loaded.Contains(node)) return Task.CompletedTask;
        if (_loading.TryGetValue(node, out var pending)) return pending;
        var task = LoadChildrenCoreAsync(node);
        if (!task.IsCompleted) _loading[node] = task;
        return task;
    }

    private async Task LoadChildrenCoreAsync(TreeViewNode node)
    {
        Trace("LoadChildren", NodeLabel(node));
        if (node.Content is not FolderEntry entry || entry.Path == null) return;
        try
        {
            var folders = await DirectoryWork.RunAsync(() => Directory.EnumerateDirectories(entry.Path)
                .OrderBy(System.IO.Path.GetFileName, StringComparer.CurrentCultureIgnoreCase).ToArray(),
                network: NetworkLocation.IsNetwork(entry.Path));
            foreach (var folder in folders)
                node.Children.Add(Folder(folder));
            _loaded.Add(node);
            node.HasUnrealizedChildren = false;
        }
        catch (Exception ex) { Trace("LoadChildren ERROR", ex.Message); }
        finally { _loading.Remove(node); }
    }

    private async void Tree_Expanding(TreeView sender, TreeViewExpandingEventArgs args)
    {
        Trace("Tree.Expanding", NodeLabel(args.Node));
        if (!_restoringPlaceExpansion) await LoadChildrenAsync(args.Node);
        if (sender == (_leftActive ? LeftTree : RightTree)) UpdateVisibleSelection();
    }

    private void Tree_Collapsed(TreeView sender, TreeViewCollapsedEventArgs args)
    {
        Trace("Tree.Collapsed", NodeLabel(args.Node));
        if (sender == (_leftActive ? LeftTree : RightTree))
        {
            ++_followVersion;
            UpdateVisibleSelection();
        }
    }

    private void Tree_SelectionChanged(TreeView sender, TreeViewSelectionChangedEventArgs args)
    {
        Trace("Tree.SelectionChanged", $"suppress={_suppressSelection} source={(sender == LeftTree ? "L" : "R")} selected={NodeLabel(sender.SelectedNode)}");
    }

    private void Tree_ItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (_suppressSelection || sender != (_leftActive ? LeftTree : RightTree)) return;
        var entry = args.InvokedItem is TreeViewNode node ? node.Content as FolderEntry : args.InvokedItem as FolderEntry;
        if (entry?.Kind == "recycle") { RecycleBinRequested?.Invoke(this, EventArgs.Empty); return; }
        if (entry is { Path: { } path })
        {
            // Invoke also works when the visible ancestor is already selected.
            // Automatic selection and arrow-key expansion must not navigate.
            if (IsRecycleBinOpen?.Invoke() != true && SamePath(path, _activePath))
            {
                Trace("NavigateSkippedSamePath", path);
                return;
            }

            Trace("NavigateRequested", path);
            NavigateRequested?.Invoke(this, path);
        }
    }

    private void AddFavorite_Click(object sender, RoutedEventArgs e)
    {
        AddFavorite(_activePath);
    }

    internal string? DropDestination(Windows.Foundation.Point point)
    {
        var tree = _leftActive ? LeftTree : RightTree;
        if (tree.XamlRoot is null) return null;
        var origin = tree.TransformToVisual(tree.XamlRoot.Content).TransformPoint(new Windows.Foundation.Point());
        if (point.X < origin.X || point.Y < origin.Y || point.X >= origin.X + tree.ActualWidth || point.Y >= origin.Y + tree.ActualHeight) return null;
        foreach (var hit in Microsoft.UI.Xaml.Media.VisualTreeHelper.FindElementsInHostCoordinates(point, tree))
            for (DependencyObject? node = hit; node is not null && node != tree; node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node))
                if (node is FrameworkElement { DataContext: TreeViewNode { Content: FolderEntry entry } } &&
                    entry.Path is { Length: > 0 } path && entry.Kind is not ("section" or "recycle" or "portable") &&
                    !NetworkShares.IsServer(path)) return path;
        return null;
    }

    internal void AddFavoritePath(string path) => AddFavorite(path);

    private void AddFavorite(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || _favorites.Any(p => SamePath(p, path))) return;
        SaveFavorites(_favorites.Append(path).ToList());
    }

    private void SaveFavorites(List<string> paths)
    {
        if (!_manualFavoriteOrder) paths.Sort(FavoritePathComparer.Instance);
        if (!WritePaths(FavoritesFile, paths)) return;
        _favorites.Clear();
        _favorites.AddRange(paths);
        _suppressSelection = true;
        try
        {
            foreach (var state in new[] { _left, _right })
            {
                var children = state.Favorites.Children;
                for (int i = children.Count - 1; i >= 0; i--)
                    if (children[i].Content is FolderEntry old && !paths.Any(p => SamePath(p, old.Path)))
                    { ForgetLoaded(children[i]); children.RemoveAt(i); }
                for (int i = 0; i < paths.Count; i++)
                {
                    var node = children.FirstOrDefault(n => n.Content is FolderEntry entry && SamePath(entry.Path, paths[i]));
                    if (node is null) children.Insert(i, Folder(paths[i], FriendlyName(paths[i]), "favorite"));
                    else if (children.IndexOf(node) != i) { children.Remove(node); children.Insert(i, node); }
                }
            }
        }
        finally { _suppressSelection = false; }
        UpdateVisibleSelection();
    }

    private void MoveFavorite(string path, int offset)
    {
        var paths = _favorites.ToList();
        int index = paths.FindIndex(p => SamePath(p, path));
        int destination = index + offset;
        if (index < 0 || destination < 0 || destination >= paths.Count) return;
        if (!WritePaths(FavoriteOrderFile, new[] { "manual" })) return;
        _manualFavoriteOrder = true;
        (paths[index], paths[destination]) = (paths[destination], paths[index]);
        SaveFavorites(paths);
    }

    private void SectionAdd_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TreeViewNode { Content: FolderEntry entry } }) return;
        if (entry.Kind != "section") return;
        if (entry.Name is "お気に入り" or "ネットワーク")
            CreatePlaceAddMenu(entry.Name == "ネットワーク").ShowAt((FrameworkElement)sender);
    }

    private void SidebarItem_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TreeViewNode { Content: FolderEntry entry } } element) return;
        var menu = new MenuFlyout();
        void Add(string title, Action action, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = title, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        if (entry.Path is not { } path)
        {
            if (entry.Name == "お気に入り")
            {
                Add(UiText.Get("AddEllipsis"), () => CreatePlaceAddMenu(false).ShowAt(element));
            }
            else if (entry.Name == "ネットワーク")
                Add(UiText.Get("AddEllipsis"), () => CreatePlaceAddMenu(true).ShowAt(element));
            if (menu.Items.Count > 0) menu.ShowAt(element, e.GetPosition(element));
            e.Handled = true;
            return;
        }
        Add(UiText.Get("Open"), () => NavigateRequested?.Invoke(this, path));
        AddLocationCommands?.Invoke(menu, path);
        menu.Items.Add(new MenuFlyoutSeparator());
        if (entry.Kind == "favorite")
        {
            Add(UiText.Get("RemoveFavorite"), () => SaveFavorites(_favorites.Where(p => !SamePath(p, path)).ToList()));
            int index = _favorites.FindIndex(p => SamePath(p, path));
            Add(UiText.Get("MoveUp"), () => MoveFavorite(path, -1), index > 0);
            Add(UiText.Get("MoveDown"), () => MoveFavorite(path, 1), index >= 0 && index < _favorites.Count - 1);
            Add(UiText.Get("ResetFavoriteOrder"), () =>
            {
                if (!WritePaths(FavoriteOrderFile, new[] { "path" })) return;
                _manualFavoriteOrder = false;
                SaveFavorites(_favorites.ToList());
            });
        }
        else Add(UiText.Get("AddFavorite"), () => AddFavorite(path), !_favorites.Any(p => SamePath(p, path)));
        if (entry.Kind == "network" && _networkShares.Any(p => SamePath(p, path)))
            Add(UiText.Get("RemoveNetwork"), () => RemoveNetwork(path));
        menu.ShowAt(element, e.GetPosition(element));
        e.Handled = true;
    }

    private void RemoveNetwork(string path)
    {
        var paths = _networkShares.Where(p => !SamePath(p, path)).ToList();
        if (!WritePaths(NetworkFile, paths)) return;
        _networkShares.Clear();
        _networkShares.AddRange(paths);
        ++_followVersion;
        _suppressSelection = true;
        try
        {
            foreach (var state in new[] { _left, _right })
                for (int i = state.Network.Children.Count - 1; i >= 0; --i)
                    if (state.Network.Children[i].Content is FolderEntry entry && SamePath(entry.Path, path))
                        state.Network.Children.RemoveAt(i);
        }
        finally { _suppressSelection = false; }
        UpdateVisibleSelection();
    }

    private void CollapseAll_Click(object sender, RoutedEventArgs e)
    {
        var tree = (_leftActive ? _left : _right).View;
        var nodes = ExpansionNodes(tree.RootNodes).ToArray();
        bool restore = _placeExpansion.Remove(tree, out var saved);
        if (!restore)
        {
            saved = nodes.Where(n => n.IsExpanded).ToHashSet();
            if (saved.Count > 0) _placeExpansion[tree] = saved;
        }
        ++_followVersion;
        _suppressSelection = true;
        _restoringPlaceExpansion = restore;
        try
        {
            // Only existing nodes are restored; never enumerate unvisited folders.
            foreach (var node in nodes.Reverse()) node.IsExpanded = restore && saved!.Contains(node);
        }
        finally { _suppressSelection = false; _restoringPlaceExpansion = false; }
        UpdateExpansionButtons();
        UpdateVisibleSelection();
    }

}
