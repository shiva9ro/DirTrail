using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using DirTrail.Models;

namespace DirTrail.Views;

public sealed partial class FilePane
{
    internal Task ExecuteSearchOperationAsync(string command, FileItem[] entries) => command switch
    {
        "Open" => OpenEntriesAsync(entries),
        "Locate" when entries.Length == 1 => OpenSearchResultAsync(entries[0].FullPath, entries[0].IsDirectory),
        "Copy" => SetClipboardAsync(false, entries),
        "Cut" => SetClipboardAsync(true, entries),
        "CopyPath" => CopyPathsAsync(false, entries),
        "Rename" => RenameSelectedAsync(entries),
        "Delete" => DeleteSelectedAsync(entries),
        "Properties" => ShowPropertiesAsync(entries, _currentPath),
        _ => Task.CompletedTask
    };

    internal void AddSearchExtensions(MenuFlyout menu, FileItem[] entries)
    {
        bool open = true;
        menu.Closed += (_, _) => open = false;
        if (ShowModernShellMenu)
        {
            var sub = new MenuFlyoutSubItem { Text = "Windows 11のアプリ拡張" };
            var loading = new MenuFlyoutItem { Text = "読み込み中…", IsEnabled = false };
            sub.Items.Add(loading); menu.Items.Add(sub);
            _ = PopulateModernMenuAsync(entries, sub, loading, () => open);
        }
        if (ShowLegacyShellMenu || PinnedLegacyVerbs.Length > 0)
        {
            var sub = new MenuFlyoutSubItem { Text = "Windowsの旧メニュー" };
            var loading = new MenuFlyoutItem { Text = "読み込み中…", IsEnabled = false };
            sub.Items.Add(loading); menu.Items.Add(sub);
            _ = PopulatePinnedLegacyAsync(System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(entries, x => x.FullPath)), sub, loading, () => open, menu);
        }
    }
}
