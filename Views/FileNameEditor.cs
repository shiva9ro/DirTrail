using DirTrail.Services;
using System;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using DirTrail.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace DirTrail.Views;

// Reused by details, list and tile templates. Ordinary names remain lightweight TextBlocks.
public sealed class FileNameEditor : Grid
{
    private readonly TextBlock _label = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private TextBox? _editor;
    private TextBox Editor => _editor ??= CreateEditor();
    private FileItem? _item;
    private Func<string, Task<bool>>? _commit;
    private Action? _finished;
    private bool _committing;
    private bool _focusEstablished;
    private int _editVersion;
    internal bool IsEditing => _commit is not null;
    private void TraceEdit(string action)
    {
        if (!Services.AppLog.DetailedLogging) return;
        var focus = XamlRoot is null ? null : FocusManager.GetFocusedElement(XamlRoot);
        Services.AppLog.Write("focus-detail", $"editor={System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this)} action={action} path={_item?.FullPath} editing={IsEditing} committing={_committing} loaded={IsLoaded} focus={focus?.GetType().Name}:{(focus as FrameworkElement)?.Name}");
    }
    public bool IsTile
    {
        get => _label.TextWrapping == TextWrapping.Wrap;
        set
        {
            _label.TextWrapping = value ? TextWrapping.Wrap : TextWrapping.NoWrap;
            _label.MaxLines = value ? 2 : 1;
            _label.TextAlignment = value ? TextAlignment.Center : TextAlignment.Left;
            _label.VerticalAlignment = value ? VerticalAlignment.Top : VerticalAlignment.Center;
        }
    }

    public FileNameEditor()
    {
        Children.Add(_label);
        DataContextChanged += (_, _) => AttachItem();
        Loaded += (_, _) => AttachItem();
        Unloaded += (_, _) => { TraceEdit("unloaded"); CancelEdit(); if (_item is not null) _item.PropertyChanged -= ItemChanged; _item = null; };
    }
    private TextBox CreateEditor()
    {
        var editor = new TextBox { Visibility = Visibility.Collapsed, MinWidth = 0, MinHeight = 30, FontSize = 14, Padding = new Thickness(3, 4, 3, 4) };
        editor.KeyDown += Editor_KeyDown;
        editor.GotFocus += (_, _) => { if (IsEditing) _focusEstablished = true; };
        editor.LostFocus += async (_, _) =>
        {
            if (IsEditing && _focusEstablished)
            {
                Services.AppLog.Write("rename", $"focus-lost path={_item?.FullPath}");
                TraceEdit("commit-from-lost-focus");
                await CommitAsync();
            }
        };
        Children.Add(editor);
        return editor;
    }
    private void AttachItem()
    {
        if (ReferenceEquals(_item, DataContext)) return;
        CancelEdit();
        if (_item is not null) _item.PropertyChanged -= ItemChanged;
        _item = DataContext as FileItem;
        if (_item is not null) _item.PropertyChanged += ItemChanged;
        _label.Text = _item?.DisplayName ?? "";
    }
    private void ItemChanged(object? sender, PropertyChangedEventArgs e)
    { if (e.PropertyName is nameof(FileItem.Name) or nameof(FileItem.DisplayName)) _label.Text = _item?.DisplayName ?? ""; }

    internal void BeginEdit(FileItem item, Func<string, Task<bool>> commit, Action finished)
    {
        AttachItem();
        _commit = commit; _finished = finished; _committing = false; _focusEstablished = false;
        int version = ++_editVersion;
        Editor.Text = item.Name; Editor.IsEnabled = true; Editor.IsReadOnly = false;
        Editor.Visibility = Visibility.Visible; _label.Visibility = Visibility.Collapsed;
        Editor.Description = null;
        AutomationProperties.SetName(Editor, UiText.Get("ItemName"));
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!IsEditing || version != _editVersion) return;
            bool focused = Editor.Focus(FocusState.Programmatic);
            Services.AppLog.Write("rename", $"focus-result success={focused} path={item.FullPath}");
            Editor.Select(0, item.IsDirectory ? item.Name.Length : Path.GetFileNameWithoutExtension(item.Name).Length);
        });
    }
    private async void Editor_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is VirtualKey.Enter or VirtualKey.Escape) TraceEdit($"key={e.Key} handled={e.Handled}");
        if (_committing && e.Key is VirtualKey.Escape or VirtualKey.Enter) { e.Handled = true; return; }
        if (e.Key == VirtualKey.Escape) { e.Handled = true; CancelEdit(); }
        else if (e.Key == VirtualKey.Enter) { e.Handled = true; await CommitAsync(); }
    }
    private async Task CommitAsync()
    {
        TraceEdit("commit-enter");
        if (_committing || _commit is null) return;
        var commit = _commit;
        int version = _editVersion;
        _committing = true;
        Editor.IsReadOnly = true;
        try
        {
            Services.ShellCopyService.ValidateName(Editor.Text);
            if (await commit(Editor.Text) && version == _editVersion) CancelEdit();
        }
        catch (Exception ex)
        {
            if (version == _editVersion)
            {
                Editor.Description = UiText.ErrorMessage(ex.Message);
                Services.OperationCenter.ReviewPresentedError(ex);
            }
        }
        finally
        {
            if (version == _editVersion)
            {
                _committing = false;
                Editor.IsReadOnly = false;
                if (IsEditing) Editor.Focus(FocusState.Programmatic);
            }
        }
    }
    internal void CancelEdit()
    {
        if (!IsEditing) return;
        Services.AppLog.Write("rename", $"end-edit focused={_focusEstablished} path={_item?.FullPath}");
        _editVersion++;
        _commit = null; _committing = false;
        var finished = _finished; _finished = null;
        Editor.IsReadOnly = false;
        FilePane.PreserveListFocus(this);
        TraceEdit("before-hide-editor");
        Editor.Visibility = Visibility.Collapsed; _label.Visibility = Visibility.Visible;
        TraceEdit("after-hide-editor");
        finished?.Invoke();
    }
}
