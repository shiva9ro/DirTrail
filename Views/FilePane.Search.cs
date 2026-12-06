using DirTrail.Services;
using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using DirTrail.Models;

namespace DirTrail.Views;

public sealed partial class FilePane
{
    internal Task ExecuteSearchOperationAsync(string command, FileItem[] entries) => command switch
    {
        "Open" => OpenEntriesAsync(entries),
        "OpenWith" => OpenWithAsync(entries),
        "Locate" when entries.Length == 1 => OpenSearchResultAsync(entries[0].FullPath, entries[0].IsDirectory),
        "Copy" => SetClipboardAsync(false, entries),
        "Cut" => SetClipboardAsync(true, entries),
        "CopyPath" => CopyPathsAsync(false, entries),
        "Rename" => RenameSelectedAsync(entries, fromSearchResults: true),
        "Delete" => DeleteSelectedAsync(entries),
        "Properties" => ShowPropertiesAsync(entries, _currentPath),
        _ => Task.CompletedTask
    };

    internal bool ShowSearchOpenWith(FileItem[] entries) =>
        CanOpenWith(entries) && ContextMenuLayout.Parse(ContextMenuCommands).Contains("open-with");

    internal void AddSearchExtensions(MenuFlyout menu, FileItem[] entries, bool sidebar = false)
    {
        bool open = true;
        menu.Closed += (_, _) => open = false;
        if (ShowModernShellMenu)
        {
            var sub = new MenuFlyoutSubItem { Text = UiText.Get("MenuModern") };
            var loading = new MenuFlyoutItem { Text = UiText.Get("Loading"), IsEnabled = false };
            sub.Items.Add(loading); menu.Items.Add(sub);
            _ = PopulateModernMenuAsync(entries, sub, loading, () => open);
        }
        if (AddLegacyMenuItems(menu, entries, () => open, sidebar) is { } loadPins)
            menu.Opened += async (_, _) => await loadPins();
    }
}
