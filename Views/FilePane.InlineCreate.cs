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

    private async Task CreateAfterMenuClosedAsync(MenuFlyout owner, bool folder, string parent)
    {
        var closed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnClosed(object? sender, object args) => closed.TrySetResult(true);
        owner.Closed += OnClosed;
        try { owner.Hide(); await closed.Task; }
        finally { owner.Closed -= OnClosed; }
        await CreateItemAsync(folder, parent);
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

    private async Task BeginCreatedItemEditAsync(string path)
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
            editor.BeginEdit(item, name => RenameCreatedItemAsync(item, name), () =>
            {
                if (_inlineEditor == editor) _inlineEditor = null;
                CommandStateChanged?.Invoke(this, EventArgs.Empty);
            });
            CommandStateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        AppLog.Write("rename", $"editor-not-ready path={path}");
        PaneStatus.Text = UiText.Get("InlineEditFailed");
    }

    private async Task<bool> RenameCreatedItemAsync(FileItem item, string name)
    {
        if (name == item.Name) return true;
        if (_copyInProgress) return false;
        string parent = item.IsPortable ? PortableLocation.Parent(item.FullPath)! : Path.GetDirectoryName(item.FullPath)!;
        if (!string.Equals(parent, _currentPath, StringComparison.OrdinalIgnoreCase)) return true;
        _copyInProgress = true;
        bool completed = false;
        try
        {
            if (item.IsPortable) { await PortableDeviceService.RenameAsync(item.FullPath, name, System.Threading.CancellationToken.None); completed = true; }
            else completed = await ShellCopyService.RenameAsync(item.FullPath, name, OwnerWindowHandle);
            if (!completed) return false;
            _selectionAfterRefresh = new[] { item.IsPortable ? PortableLocation.Child(parent, name) : Path.Combine(parent, name) };
            CancelInlineEdit();
            await LoadDirectoryAsync(parent, NavigationKind.Refresh, background: true);
            if (OtherPane is { } other) _ = other.RefreshAfterCopyAsync(parent);
            return true;
        }
        finally { _copyInProgress = false; }
    }
}
