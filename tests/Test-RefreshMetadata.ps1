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
    using DirTrail.Services;
    public sealed partial class FilePane {
        private readonly BulkObservableCollection<FileItem> _items = new();
        private string _sortColumn = "Name";
        private readonly FakeList FileList = new();
        private sealed class FakeList { public object? ItemsSource { get; set; } }
        private void ApplySort() => UpdateDateGroups();
        private void SaveFolderViewSettings() { }
        public static void RunChecks() {
            var rows = new BulkObservableCollection<object>();
            var restored = Enumerable.Range(0, 100_000).Select(_ => new object()).ToArray();
            int listNotices = 0, listResets = 0;
            rows.CollectionChanged += (_, e) => { listNotices++; if (e.Action == NotifyCollectionChangedAction.Reset) listResets++; };
            if (CollectionReconciler.ApplyRows(rows, Array.Empty<object>()) || listNotices != 0)
                throw new Exception("Empty refresh emitted notifications");
            if (!CollectionReconciler.ApplyRows(rows, restored) || listNotices != 1 || listResets != 1 || !rows.SequenceEqual(restored))
                throw new Exception("100,000-row restore must populate the empty list in one reset");
            if (CollectionReconciler.ApplyRows(rows, restored) || listNotices != 1)
                throw new Exception("Unchanged nonempty refresh must not notify");
            var first = restored[0];
            restored[restored.Length - 1] = new object();
            if (CollectionReconciler.ApplyRows(rows, restored) || listResets != 1 || listNotices != 3 ||
                !ReferenceEquals(rows[0], first) || !rows.SequenceEqual(restored))
                throw new Exception("Nonempty refresh must preserve existing rows and use incremental notifications");
            Console.WriteLine("PASS: 100,000-row empty restore uses one Reset; nonempty refresh stays incremental.");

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

            // Suspend releases backing rows but can leave old grouped rows.
            pane._items.Clear();
            var restoredRow = new FileItem { Name="restored.txt", FullPath=@"C:\restored.txt", Created=today };
            bool rebuiltEmptyRows = CollectionReconciler.ApplyRows(pane._items, new[]{restoredRow});
            int beforeRestore = rowChanges;
            pane.UpdateDateGroups(replaceSortedGroupRows: rebuiltEmptyRows);
            if (!rebuiltEmptyRows || rowChanges != beforeRestore + 1 ||
                !ReferenceEquals(group,pane._dateGroups.Single()) || !ReferenceEquals(group.Single(),restoredRow) ||
                !ReferenceEquals(view,pane.FileList.ItemsSource))
                throw new Exception("Restored grouped rows must be replaced in bulk without replacing the group or view.");
            Console.WriteLine("PASS: grouped restore bulk-replaces old rows and preserves the group/view.");
        }
    }
}
'@
Add-Type -TypeDefinition $code
[DirTrail.Views.FilePane]::RunChecks()
