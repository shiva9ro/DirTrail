$ErrorActionPreference = 'Stop'
$source = Get-Content (Join-Path $PSScriptRoot '../Models/BulkObservableCollection.cs') -Raw
$checks = @'
public static class BulkChecks {
    public static void Run() {
        var items = new DirTrail.Models.BulkObservableCollection<int>();
        int resets = 0, adds = 0;
        items.CollectionChanged += (_, e) => {
            if(e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) resets++;
            if(e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add) adds++;
        };
        items.ReplaceAll(System.Linq.Enumerable.Range(0, 10000));
        if(resets != 1 || adds != 0 || items.Count != 10000 || items[9999] != 9999)
            throw new System.Exception("Bulk replacement did not produce one complete Reset");
        items.ReplaceAll(items);
        if(items.Count != 10000 || resets != 2) throw new System.Exception("Self replacement failed");
        items.ReplaceAll(System.Array.Empty<int>());
        if(items.Count != 0 || resets != 3) throw new System.Exception("Empty replacement failed");
        items.Add(42);
        if(adds != 1 || resets != 3) throw new System.Exception("Incremental notification broken");
        try { items.ReplaceAll(Fail()); } catch(System.InvalidOperationException) { }
        if(items.Count != 1 || items[0] != 42 || resets != 3)
            throw new System.Exception("Failed enumeration damaged existing collection");
        System.Console.WriteLine("PASS: 10,000 rows / one Reset; self/empty replacement; incremental Add; failed enumeration preserves data.");
    }
    static System.Collections.Generic.IEnumerable<int> Fail() {
        yield return 1;
        throw new System.InvalidOperationException();
    }
}
'@
Add-Type -TypeDefinition ($source.Replace('namespace DirTrail.Models;', 'namespace DirTrail.Models {') + "`n}`n" + $checks)
[BulkChecks]::Run()
