$ErrorActionPreference = 'Stop'
$source = Get-Content (Join-Path $PSScriptRoot '../Services/CollectionReconciler.cs') -Raw
$checks = @'
public static class RefreshChecks {
    public static void Run() {
        var a = new object(); var b = new object(); var c = new object(); var changed = new object();
        var items = new ObservableCollection<object> { a,b,c };
        int resets=0, events=0;
        items.CollectionChanged += (_,e) => { events++; if(e.Action==System.Collections.Specialized.NotifyCollectionChangedAction.Reset) resets++; };
        CollectionReconciler.Apply(items,new[]{a,b,c});
        if(events!=0) throw new System.Exception("Unchanged list emitted updates");
        CollectionReconciler.Apply(items,new[]{a,changed,c});
        if(resets!=0 || !ReferenceEquals(items[0],a) || !ReferenceEquals(items[2],c)) throw new System.Exception("Unchanged rows were lost");
        CollectionReconciler.Apply(items,new[]{c,a,changed,b});
        if(!System.Linq.Enumerable.SequenceEqual(items,new[]{c,a,changed,b})) throw new System.Exception("Reorder/add failed");
        CollectionReconciler.Apply(items,System.Array.Empty<object>());
        if(items.Count!=0 || resets!=0) throw new System.Exception("Removal failed");
        System.Console.WriteLine("PASS: unchanged rows emit no updates; reorder/add/remove without Reset.");
    }
}
'@
Add-Type -TypeDefinition ($source + $checks)
[DirTrail.Services.RefreshChecks]::Run()
