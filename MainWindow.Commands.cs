using DirTrail.Services;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace DirTrail;

public sealed partial class MainWindow
{
    private Views.FilePane? _menuPane;
    private readonly Dictionary<string, Func<Task>> _menuActions = new();
    private static string[]? _viewNames;
    private static string[] ViewNames => _viewNames ??= new[] { Services.UiText.Get("Details"), Services.UiText.Get("List"), Services.UiText.Get("MediumIcons"), Services.UiText.Get("LargeIcons"), Services.UiText.Get("ExtraLargeIcons") };
    private bool _commandUpdateQueued;
    private bool _clipboardHasFiles;
    private async void Manual_Invoked(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender, Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (_dialogOpen || WindowRoot.XamlRoot is null) return;
        _dialogOpen = true;
        try
        {
            if (!await TryOpenManualAsync())
                await new ContentDialog
                {
                    XamlRoot = WindowRoot.XamlRoot,
                    Title = UiText.Get("UserManual"),
                    Content = UiText.Get("UserManualOpenFailed"),
                    CloseButtonText = UiText.Get("Close")
                }.ShowAsync();
        }
        finally { _dialogOpen = false; }
    }

    private static async Task<bool> TryOpenManualAsync()
    {
        try
        {
            var path = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "DirTrail-Manual.html");
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
            return await Windows.System.Launcher.LaunchFileAsync(file);
        }
        catch (Exception ex)
        {
            AppLog.Write("manual", "Could not open user manual", ex);
            return false;
        }
    }

    private async void NewTab_Invoked(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender, Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    { args.Handled = true; await ActivePane.AddHomeTabAsync(); }
    private async void CloseTab_Invoked(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender, Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    { args.Handled = true; await ActivePane.CloseActiveTabAsync(); }
    private async void ReopenTab_Invoked(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender, Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (_sessionReady && !_dialogOpen) await ActivePane.ReopenClosedTabAsync();
    }

    private void Clipboard_Changed(object? sender, object args) => DispatcherQueue.TryEnqueue(() => { RefreshClipboardState(); UpdateCommands(); });

    private void QueueCommandUpdate()
    {
        // Selection restoration can raise thousands of events during a refresh.
        if (_commandUpdateQueued) return;
        _commandUpdateQueued = DispatcherQueue.TryEnqueue(() => { _commandUpdateQueued = false; UpdateCommands(); });
    }

    private void RefreshCutAppearance()
    {
        LeftPane.RefreshCutAppearance();
        RightPane.RefreshCutAppearance();
    }

    private void RefreshClipboardState()
    {
        Services.CutSelection.Invalidate(Services.FileClipboard.GetClipboardSequenceNumber());
        _clipboardHasFiles = Services.FileClipboard.HasFiles();
    }

    private void UpdateCommands()
    {
        if (LeftPane is null || RightPane is null) return;
        var pane = ActivePane;
        bool ready = !pane.IsOperationBusy;
        bool location = !string.IsNullOrEmpty(pane.CurrentPath);
        int count = pane.SelectionCount;
        NewCommand.IsEnabled = FolderPathCommand.IsEnabled = ready && location;
        CutCommand.IsEnabled = CopyCommand.IsEnabled = DeleteCommand.IsEnabled = CopyPathCommand.IsEnabled = ready && count > 0;
        RenameCommand.IsEnabled = ready && count > 0;
        PasteCommand.IsEnabled = Services.FileClipboard.CanPaste(pane.CurrentPath, pane.IsOperationBusy, _clipboardHasFiles);
        if (pane.IsRecycleBinOpen || Services.NetworkShares.IsServer(pane.CurrentPath))
            NewCommand.IsEnabled = CutCommand.IsEnabled = CopyCommand.IsEnabled = DeleteCommand.IsEnabled = RenameCommand.IsEnabled = PasteCommand.IsEnabled = false;
        if (pane.IsRecycleBinOpen) FolderPathCommand.IsEnabled = false;
        if (pane.IsPortableLocation && !pane.IsRecycleBinOpen)
        {
            NewCommand.IsEnabled = CutCommand.IsEnabled = false;
            DeleteCommand.IsEnabled = ready && pane.CanModifyPortableSelection;
            RenameCommand.IsEnabled = DeleteCommand.IsEnabled && count == 1;
            CopyCommand.IsEnabled = ready && pane.CanCopySelection;
        }
        FolderAppCommand.IsEnabled = location && !pane.IsRecycleBinOpen && !pane.IsPortableLocation && !Services.NetworkShares.IsServer(pane.CurrentPath);
        string appName = string.IsNullOrWhiteSpace(_preferences.FolderAppName) ? UiText.Get("ExternalAppFallback") : _preferences.FolderAppName;
        FolderAppCommand.Label = Services.UiText.Format("OpenWithApp", appName);
        ToolTipService.SetToolTip(FolderAppCommand, Services.UiText.Format("OpenFolderWithApp", appName));
        UpdatePreview();
        AutomationProperties.SetName(ViewCommand, Services.UiText.Format("ViewLabel", ViewNames[pane.ViewMode]));
    }

    private void Commands_OverflowChanged(CommandBar sender, DynamicOverflowItemsChangingEventArgs args)
    {
        // The event is raised before the overflow flags are updated.
        DispatcherQueue.TryEnqueue(() =>
        {
            bool overflow = false;
            foreach (var command in sender.PrimaryCommands)
                if (command is AppBarButton { IsInOverflow: true } || command is AppBarToggleButton { IsInOverflow: true })
                { overflow = true; break; }
            sender.OverflowButtonVisibility = overflow ? CommandBarOverflowButtonVisibility.Visible : CommandBarOverflowButtonVisibility.Collapsed;
        });
    }

    private void Commands_Opening(object sender, object e)
    {
        _menuPane = ActivePane;
        _menuActions.Clear();
        foreach (string command in new[] { "Cut", "Copy", "Paste", "Rename", "Delete", "CopyPath", "FolderPath" })
            _menuActions[command] = _menuPane.CaptureOperation(command);
    }

    private void Commands_Closed(object sender, object e)
    {
        // Clear after the menu item's Click has consumed its captured target.
        DispatcherQueue.TryEnqueue(() => { if (!SharedCommands.IsOpen) { _menuPane = null; _menuActions.Clear(); } });
    }

    private async void Operation_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not AppBarButton { Tag: string command }) return;
        var action = _menuActions.TryGetValue(command, out var captured) ? captured : ActivePane.CaptureOperation(command);
        await action();
        UpdateCommands();
    }

    private void New_Click(object sender, RoutedEventArgs e) => (_menuPane ?? ActivePane).ShowNewMenu((FrameworkElement)sender);

    private void ViewMenu_Click(object sender, RoutedEventArgs e)
    {
        var pane = _menuPane ?? ActivePane;
        var menu = new MenuFlyout();
        for (int i = 0; i < ViewNames.Length; i++)
        {
            int mode = i;
            var option = new ToggleMenuFlyoutItem { Text = ViewNames[i], IsChecked = pane.ViewMode == i };
            option.Click += (_, _) => pane.SetViewMode(mode);
            menu.Items.Add(option);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(pane.CreateColumnMenu());
        var filesOnly = new ToggleMenuFlyoutItem { Text = UiText.Get("FilesOnly"), IsChecked = pane.FilesOnly };
        filesOnly.Click += (_, _) => pane.SetFilesOnly(filesOnly.IsChecked);
        menu.Items.Add(filesOnly);
        var hidden = new ToggleMenuFlyoutItem { Text = UiText.Get("ShowHidden"), IsChecked = pane.ShowHidden };
        hidden.Click += (_, _) => pane.SetHiddenVisibility(hidden.IsChecked, pane.ShowSystem);
        menu.Items.Add(hidden);
        var system = new ToggleMenuFlyoutItem { Text = UiText.Get("ShowSystem"), IsChecked = pane.ShowSystem };
        system.Click += (_, _) => pane.SetHiddenVisibility(pane.ShowHidden, system.IsChecked);
        menu.Items.Add(system);
        menu.Items.Add(new MenuFlyoutSeparator());
        var fullScreen = new ToggleMenuFlyoutItem
        {
            Text = UiText.Get("FullScreen"), IsChecked = IsFullScreen, KeyboardAcceleratorTextOverride = "F11"
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(fullScreen, "View.FullScreen");
        fullScreen.Click += (_, _) => ToggleFullScreen();
        menu.Items.Add(fullScreen);
        menu.ShowAt((FrameworkElement)sender);
    }

    private void SortMenu_Click(object sender, RoutedEventArgs e)
    {
        var pane = _menuPane ?? ActivePane;
        var menu = new MenuFlyout();
        string column = pane.SortColumn;
        bool descending = pane.SortDescending;
        foreach (var entry in pane.AvailableDetailColumns)
        {
            var option = new ToggleMenuFlyoutItem { Text = entry.Item2, IsChecked = column == entry.Item1 };
            option.Click += (_, _) => pane.SetSort(entry.Item1, descending);
            menu.Items.Add(option);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        foreach (bool reverse in new[] { false, true })
        {
            var option = new ToggleMenuFlyoutItem { Text = reverse ? UiText.Get("Descending") : UiText.Get("Ascending"), IsChecked = descending == reverse };
            option.Click += (_, _) => pane.SetSort(column, reverse);
            menu.Items.Add(option);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        var groupDates = new ToggleMenuFlyoutItem { Text = column switch
        {
            "Modified" => UiText.Get("GroupModified"),
            "Deleted" => UiText.Get("GroupDeleted"),
            _ => UiText.Get("GroupCreated")
        }, IsChecked = pane.GroupByCreated };
        groupDates.Click += (_, _) => pane.SetDateGrouping(groupDates.IsChecked);
        menu.Items.Add(groupDates);
        menu.ShowAt((FrameworkElement)sender);
    }
}
