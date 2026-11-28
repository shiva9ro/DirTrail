using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Microsoft.UI.Xaml.Data;
using DirTrail.Models;
using DirTrail.Services;

namespace DirTrail.Views;

public sealed partial class FilePane
{
    internal bool GroupByCreated { get; private set; }
    private CollectionViewSource? _dateView;
    private readonly ObservableCollection<DateGroup> _dateGroups = new();
    private DateTime GroupDate(FileItem item) => _sortColumn switch { "Modified" => item.Modified, "Deleted" => item.Deleted, _ => item.Created };

    public sealed class DateGroup : BulkObservableCollection<FileItem>
    {
        public int Key { get; }
        public string Title { get; }
        public DateGroup(int key, string title, IEnumerable<FileItem> items) : base(items)
        { Key = key; Title = title; }
    }

    internal void SetDateGrouping(bool enabled)
    {
        GroupByCreated = enabled;
        ApplySort();
        SaveFolderViewSettings();
    }

    private void UpdateDateGroups(bool replaceSortedGroupRows = false)
    {
        if (!GroupByCreated)
        {
            if (_dateView is not null) FileList.ItemsSource = _items;
            _dateView = null;
            _dateGroups.Clear();
            return;
        }
        var today = DateTime.Today;
        var previous = _dateGroups.ToDictionary(group => group.Key);
        var groups = _items.GroupBy(item => DownloadDateGroups.Bucket(GroupDate(item), today))
            .Select(group =>
            {
                if (!previous.TryGetValue(group.Key, out var existing))
                    return new DateGroup(group.Key, UiText.DateGroupTitle(group.Key), group);
                if (replaceSortedGroupRows)
                {
                    if (!existing.SequenceEqual(group)) existing.ReplaceAll(group);
                }
                else CollectionReconciler.Apply(existing, group.ToArray());
                return existing;
            }).ToArray();
        CollectionReconciler.Apply(_dateGroups, groups);
        if (_dateView is null)
        {
            _dateView = new CollectionViewSource { IsSourceGrouped = true, Source = _dateGroups };
            FileList.ItemsSource = _dateView.View;
        }
    }
}
