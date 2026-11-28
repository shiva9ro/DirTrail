$ErrorActionPreference = 'Stop'
# Execute production model/reconciliation/grouping code without starting or building WinUI.
function As-NamespaceBlock([string]$source) {
    $match = [regex]::Match($source, 'namespace ([^;]+);')
    if (-not $match.Success) { throw 'File-scoped namespace missing' }
    return 'namespace ' + $match.Groups[1].Value + " {`n" + $source.Remove($match.Index, $match.Length) + "`n}"
}
$code = "#nullable enable`n"
foreach ($file in @('Models/FileItem.cs','Models/BulkObservableCollection.cs','Services/CollectionReconciler.cs','Services/DownloadDateGroups.cs','Views/FilePane.Grouping.cs')) {
    $code += (As-NamespaceBlock (Get-Content (Join-Path $PSScriptRoot "../$file") -Raw)) + "`n"
}
$code += @'
namespace Microsoft.UI.Xaml.Data {
    public sealed class CollectionViewSource {
        public bool IsSourceGrouped { get; set; }
        public object? Source { get; set; }
        public object? View => Source;
    }
}
namespace DirTrail.Services {
    internal static class UiText {
        internal static string DateGroupTitle(int bucket) => DownloadDateGroups.Title(bucket);
    }
}
namespace DirTrail.Views {
    using System;
    using System.Collections.ObjectModel;
    using System.Collections.Specialized;
    using System.Collections.Generic;
    using System.Linq;
    using DirTrail.Models;
    public sealed partial class FilePane {
        private readonly ObservableCollection<FileItem> _items = new();
        private string _sortColumn = "Name";
        private readonly FakeList FileList = new();
        private sealed class FakeList { public object? ItemsSource { get; set; } }
        private void ApplySort() => UpdateDateGroups();
        private void SaveFolderViewSettings() { }
        public static void RunChecks() {
            var today = DateTime.Today;
            var a = new FileItem { Name="a.zip", FullPath=@"C:\a.zip", Created=today, Modified=today, Size=1 };
            var b = new FileItem { Name="b.txt", FullPath=@"C:\b.txt", Created=today, Modified=today, Size=2 };
            var notifications = new List<string?>();
            a.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);
            if(a.UpdateFrom(new FileItem { Name=a.Name, FullPath=a.FullPath, Created=today, Modified=today, Size=1 }))
                throw new Exception("Unchanged metadata invalidated preview");
            if(notifications.Count!=0) throw new Exception("Unchanged metadata notified");
            var pane = new FilePane { GroupByCreated=true };
            pane._items.Add(a); pane._items.Add(b); pane.UpdateDateGroups();
            var view = pane.FileList.ItemsSource;
            var group = pane._dateGroups.Single();
            int resets=0, rowChanges=0;
            pane._dateGroups.CollectionChanged += (_,e) => { if(e.Action==NotifyCollectionChangedAction.Reset) resets++; };
            group.CollectionChanged += (_,e) => { rowChanges++; if(e.Action==NotifyCollectionChangedAction.Reset) resets++; };
            a.UpdateFrom(new FileItem { Name=a.Name, FullPath=a.FullPath, Created=today, Modified=today, Size=2000 });
            pane.UpdateDateGroups();
            if(!ReferenceEquals(view,pane.FileList.ItemsSource) || !ReferenceEquals(group,pane._dateGroups.Single()) || rowChanges!=0)
                throw new Exception("Metadata change replaced the view/group/row");
            if(!notifications.SequenceEqual(new[]{"SizeText","FolderSizeState"})) throw new Exception("Unexpected cell notifications");
            var c = new FileItem { Name="c.txt", FullPath=@"C:\c.txt", Created=today };
            pane._items.Add(c); pane.UpdateDateGroups();
            if(group.Count!=3 || !ReferenceEquals(group[0],a)) throw new Exception("Incremental addition failed");
            a.UpdateFrom(new FileItem { Name=a.Name, FullPath=a.FullPath, Created=today.AddDays(-1), Modified=today, Size=2000 });
            pane.UpdateDateGroups();
            if(group.Contains(a) || pane._dateGroups.Single(g=>g.Key==2).Single()!=a) throw new Exception("Date bucket move failed");
            pane._sortColumn="Modified"; pane.UpdateDateGroups();
            if(!pane._dateGroups.Single(g=>g.Key==1).Contains(a)) throw new Exception("Switching group date basis failed");
            pane._items.Remove(a); pane.UpdateDateGroups();
            if(pane._dateGroups.Any(g=>g.Contains(a)) || resets!=0 || !ReferenceEquals(view,pane.FileList.ItemsSource))
                throw new Exception("Deletion reset groups/view");
            var recycled = new FileItem { Name="recycled.txt", Created=today.AddDays(-1),
                RecycleEntry=new("recycled.txt", @"C:\", today, Array.Empty<byte>(), "", "Text", 0, false, today.AddDays(-1), default) };
            pane._items.Add(recycled);
            pane._sortColumn="Deleted"; pane.UpdateDateGroups();
            if(pane._dateGroups.Single(g=>g.Key==1).Single()!=recycled ||
                !pane._dateGroups.Single(g=>g.Key==9999).Contains(b))
                throw new Exception("Recycle date grouping failed");
            pane._sortColumn="Created"; pane.UpdateDateGroups();
            if(pane._dateGroups.Single(g=>g.Key==2).Single()!=recycled)
                throw new Exception("Recycle creation date grouping failed");
            var unchangedGroup = pane._dateGroups.Single(g=>g.Key==2);
            int unchangedNotices = 0;
            unchangedGroup.CollectionChanged += (_,_) => unchangedNotices++;
            pane._items.Move(pane._items.IndexOf(c), pane._items.IndexOf(b));
            int beforeSort = rowChanges;
            pane.UpdateDateGroups(replaceSortedGroupRows: true);
            if (!group.SequenceEqual(new[]{c,b}) || rowChanges != beforeSort + 1 || resets != 1 ||
                unchangedNotices != 0 || !ReferenceEquals(group,pane._dateGroups.Single(g=>g.Key==1)) ||
                !ReferenceEquals(view,pane.FileList.ItemsSource))
                throw new Exception("Explicit sort must reset only the changed group's rows.");
            pane.UpdateDateGroups(replaceSortedGroupRows: true);
            if (rowChanges != beforeSort + 1 || resets != 1 || unchangedNotices != 0)
                throw new Exception("Unchanged sort must not notify groups.");
            Console.WriteLine("PASS: incremental metadata and row changes, stable groups/view, and one reset per explicitly reordered group.");
        }
    }
}
'@
Add-Type -TypeDefinition $code
[DirTrail.Views.FilePane]::RunChecks()
