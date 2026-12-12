using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DirTrail.Models;
using DirTrail.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DirTrail.Views;

public sealed partial class FilePane
{
    private FileNameEditor? _inlineEditor;
    private void CancelInlineEdit()
    {
        var editor = _inlineEditor;
        _inlineEditor = null;
        editor?.CancelEdit();
    }

    private async Task CreateAfterMenuClosedAsync(MenuFlyout owner, bool folder, string parent, string extension = ".txt", string? nameKey = null)
    {
        var closed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnClosed(object? sender, object args) => closed.TrySetResult(true);
        owner.Closed += OnClosed;
        try { owner.Hide(); await closed.Task; }
        finally { owner.Closed -= OnClosed; }
        await CreateItemAsync(folder, parent, extension, nameKey);
    }

    private async Task<string?> GetShortcutTargetAsync()
    {
        var input = new TextBox { Header = UiText.Get("ShortcutTarget"), MinWidth = 300 };
        var browseFile = new Button { Content = UiText.Get("ShortcutBrowseFile") };
        var browseFolder = new Button { Content = UiText.Get("ShortcutBrowseFolder") };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(browseFile);
        buttons.Children.Add(browseFolder);
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(input);
        body.Children.Add(buttons);
        body.Children.Add(error);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = UiText.Get("NewShellShortcut"),
            Content = body,
            PrimaryButtonText = UiText.Get("CreateShortcut"),
            CloseButtonText = UiText.Get("Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        string Target() => Environment.ExpandEnvironmentVariables(input.Text.Trim().Trim('"'));
        input.TextChanged += (_, _) =>
        {
            dialog.IsPrimaryButtonEnabled = Path.IsPathFullyQualified(Target());
            error.Text = "";
        };
        dialog.IsPrimaryButtonEnabled = false;
        async Task BrowseAsync(bool folder)
        {
            browseFolder.IsEnabled = browseFile.IsEnabled = false;
            try
            {
                string? path;
                var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(OwnerWindowHandle);
                if (folder)
                {
                    var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(windowId);
                    path = (await picker.PickSingleFolderAsync())?.Path;
                }
                else
                {
                    var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(windowId);
                    picker.FileTypeFilter.Add("*");
                    path = (await picker.PickSingleFileAsync())?.Path;
                }
                if (!string.IsNullOrEmpty(path)) input.Text = path;
            }
            catch (Exception ex) { error.Text = UiText.ErrorMessage(ex.Message); }
            finally { browseFolder.IsEnabled = browseFile.IsEnabled = true; }
        }
        browseFile.Click += async (_, _) => await BrowseAsync(false);
        browseFolder.Click += async (_, _) => await BrowseAsync(true);
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? Target() : null;
    }

    private async Task<FileNameEditor?> WaitForCreatedEditorAsync(FileItem item, int version)
    {
        var ready = new TaskCompletionSource<FileNameEditor?>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check(object? sender, object args)
        {
            if (version != _navigationVersion) { ready.TrySetResult(null); return; }
            if (FileList.ContainerFromItem(item) is ListViewItem container &&
                VisualChild<FileNameEditor>(container) is { IsLoaded: true } editor)
                ready.TrySetResult(editor);
        }
        FileList.LayoutUpdated += Check;
        try
        {
            FileList.ScrollIntoView(item);
            FileList.UpdateLayout();
            Check(null, EventArgs.Empty);
            return await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (TimeoutException) { return null; }
        finally { FileList.LayoutUpdated -= Check; }
    }

    private async Task BeginCreatedItemEditAsync(string path, bool clearFilterOnSuccess = false)
    {
        var item = _items.FirstOrDefault(value => string.Equals(value.FullPath, path, StringComparison.OrdinalIgnoreCase));
        if (item is null) return;
        FileList.SelectedItems.Clear();
        FileList.SelectedItem = item;
        int version = _navigationVersion;
        var editor = await WaitForCreatedEditorAsync(item, version);
        if (version != _navigationVersion) return;
        if (editor is not null)
        {
            CancelInlineEdit();
            _inlineEditor = editor;
            AppLog.Write("rename", $"begin-edit path={path}");
            editor.BeginEdit(item, name => RenameCreatedItemAsync(item, name, clearFilterOnSuccess), () =>
            {
                if (_inlineEditor == editor) _inlineEditor = null;
                CommandStateChanged?.Invoke(this, EventArgs.Empty);
            });
            CommandStateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        AppLog.Write("rename", $"editor-not-ready path={path}");
        OperationCenter.ReportFailure(UiText.Get("InlineEditFailed"), path);
    }

    private async Task<bool> RenameCreatedItemAsync(FileItem item, string name, bool clearFilterOnSuccess)
    {
        if (name == item.Name) return true;
        if (_copyInProgress) return false;
        string parent = item.IsPortable ? PortableLocation.Parent(item.FullPath)! : Path.GetDirectoryName(item.FullPath)!;
        if (!string.Equals(parent, _currentPath, StringComparison.OrdinalIgnoreCase)) return true;
        int version = _navigationVersion;
        _copyInProgress = true;
        bool completed = false;
        try
        {
            if (item.IsPortable) { await PortableDeviceService.RenameAsync(item.FullPath, name, System.Threading.CancellationToken.None); completed = true; }
            else completed = await ShellCopyService.RenameAsync(item.FullPath, name, OwnerWindowHandle);
            if (!completed) return false;
            if (version == _navigationVersion)
            {
                string renamedPath = item.IsPortable ? PortableLocation.Child(parent, name) : Path.Combine(parent, name);
                bool reveal = clearFilterOnSuccess && FilterBox.Text.Length > 0;
                CancelInlineEdit();
                if (reveal) FilterBox.Text = "";
                else _selectionAfterRefresh = new[] { renamedPath };
                var refresh = LoadDirectoryAsync(parent, NavigationKind.Refresh, background: true);
                int refreshVersion = _navigationVersion;
                bool refreshed = await refresh;
                if (reveal && refreshed && refreshVersion == _navigationVersion &&
                    string.Equals(parent, _currentPath, StringComparison.OrdinalIgnoreCase))
                {
                    // Sort or filter changes can rebuild the list while the refresh is running.
                    var renamed = _items.FirstOrDefault(entry => string.Equals(entry.FullPath, renamedPath, StringComparison.OrdinalIgnoreCase));
                    if (renamed is not null)
                    {
                        FileList.SelectedItems.Clear();
                        FileList.SelectedItem = renamed;
                        FileList.ScrollIntoView(renamed);
                    }
                }
                if (refreshed && refreshVersion == _navigationVersion &&
                    FileList.SelectedItem is FileItem selected &&
                    string.Equals(selected.FullPath, renamedPath, StringComparison.OrdinalIgnoreCase))
                {
                    RestoreListFocusAfterLayout(ParkListFocus(FileList), renamedPath);
                }
            }
            if (OtherPane is { } other) _ = other.RefreshAfterCopyAsync(parent);
            return true;
        }
        finally { _copyInProgress = false; }
    }
}
