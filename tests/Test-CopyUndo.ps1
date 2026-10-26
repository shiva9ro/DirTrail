$ErrorActionPreference = 'Stop'
$sources = @('ShellCopyService.cs','ShellCopyService.History.cs','OperationCenter.cs') | ForEach-Object {
    $text = Get-Content (Join-Path $PSScriptRoot "../Services/$_") -Raw
    "namespace DirTrail.Services {`n" + $text.Replace('namespace DirTrail.Services;','') + "`n}"
}
$checks = @'
public static class UndoChecks {
    public static void Run(string root) {
        string source = Path.Combine(root, "source"), target = Path.Combine(root, "target");
        Directory.CreateDirectory(source); Directory.CreateDirectory(target);
        string file = Path.Combine(source, "sample.txt"); File.WriteAllText(file,"test");
        string copied = Path.Combine(target,"sample.txt");
        string folder = Path.Combine(source,"folder"); Directory.CreateDirectory(folder); File.WriteAllText(Path.Combine(folder,"child.txt"),"child");
        ShellCopyService.CopyAsync(new[]{file,folder},target,IntPtr.Zero).GetAwaiter().GetResult();
        ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
        if (File.Exists(copied) || !File.Exists(file)) throw new Exception("Undo damaged source or left target");
        if(Directory.Exists(Path.Combine(target,"folder")) || !Directory.Exists(folder)) throw new Exception("Folder undo failed");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero,true).GetAwaiter().GetResult();
        if (File.ReadAllText(copied)!="test") throw new Exception("Redo failed");
        if(File.ReadAllText(Path.Combine(target,"folder","child.txt"))!="child") throw new Exception("Folder redo failed");
        File.AppendAllText(copied,"changed");
        bool refused=false;
        try { ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult(); } catch(IOException) { refused=true; }
        if(!refused || !File.Exists(copied)) throw new Exception("Changed copy must be preserved");
        ShellCopyService.CopyAsync(new[]{file},source,IntPtr.Zero).GetAwaiter().GetResult();
        ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
        if(Directory.GetFiles(source).Length!=1 || !File.Exists(file)) throw new Exception("Duplicate undo failed");
        string movedTo = Path.Combine(root,"moved"); Directory.CreateDirectory(movedTo);
        ShellCopyService.MoveAsync(new[]{file,folder},movedTo,IntPtr.Zero).GetAwaiter().GetResult();
        if(ShellCopyService.HistoryAction(false)!="移動") throw new Exception("Move history missing");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
        if(!File.Exists(file) || !Directory.Exists(folder) || File.Exists(Path.Combine(movedTo,"sample.txt"))) throw new Exception("Move undo failed");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero,true).GetAwaiter().GetResult();
        if(File.Exists(file) || !File.Exists(Path.Combine(movedTo,"sample.txt"))) throw new Exception("Move redo failed");
        File.WriteAllText(file,"new occupant");
        refused=false;
        try { ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult(); } catch(IOException) { refused=true; }
        if(!refused || File.ReadAllText(file)!="new occupant") throw new Exception("Move undo overwrote new file");
        if(ShellCopyService.HistoryAction(false)!=null) throw new Exception("Unavailable history must not prompt");
        string stackSource = Path.Combine(root,"stack-source"), stackTarget = Path.Combine(root,"stack-target");
        Directory.CreateDirectory(stackSource); Directory.CreateDirectory(stackTarget);
        for(int i=0;i<21;i++) {
            string path=Path.Combine(stackSource,i+".txt"); File.WriteAllText(path,"batch"+i);
            ShellCopyService.CopyAsync(new[]{path},stackTarget,IntPtr.Zero).GetAwaiter().GetResult();
        }
        for(int i=20;i>=1;i--) {
            ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
            if(File.Exists(Path.Combine(stackTarget,i+".txt"))) throw new Exception("Undo stack order failed");
        }
        if(ShellCopyService.HistoryAction(false)!=null || !File.Exists(Path.Combine(stackTarget,"0.txt"))) throw new Exception("20-operation limit failed");
        for(int i=1;i<=20;i++) {
            ShellCopyService.UndoCopyAsync(IntPtr.Zero,true).GetAwaiter().GetResult();
            if(!File.Exists(Path.Combine(stackTarget,i+".txt"))) throw new Exception("Redo stack order failed");
        }
        if(ShellCopyService.HistoryAction(true)!=null) throw new Exception("Redo not exhausted");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
        string branch=Path.Combine(stackSource,"branch.txt"); File.WriteAllText(branch,"branch");
        ShellCopyService.CopyAsync(new[]{branch},stackTarget,IntPtr.Zero).GetAwaiter().GetResult();
        if(ShellCopyService.HistoryAction(true)!=null) throw new Exception("New operation must clear redo");
        string branchCopy=Path.Combine(stackTarget,"branch.txt");
        ShellCopyService.MoveAsync(new[]{branchCopy},movedTo,IntPtr.Zero).GetAwaiter().GetResult();
        ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
        ShellCopyService.UndoCopyAsync(IntPtr.Zero).GetAwaiter().GetResult();
        if(File.Exists(branchCopy) || !File.Exists(branch)) throw new Exception("Copy/move chain undo failed");
        ShellCopyService.UndoCopyAsync(IntPtr.Zero,true).GetAwaiter().GetResult();
        ShellCopyService.UndoCopyAsync(IntPtr.Zero,true).GetAwaiter().GetResult();
        if(!File.Exists(Path.Combine(movedTo,"branch.txt")) || File.Exists(branchCopy)) throw new Exception("Copy/move chain redo failed");
        Console.WriteLine("PASS: 20-level cap, LIFO undo/redo, redo branch invalidation, copy/move chain.");
        Console.WriteLine("PASS: file/folder move undo/redo, occupied-origin protection, history availability.");
        Console.WriteLine("PASS: copy undo, redo, changed-target refusal, collision-renamed duplicate undo.");
    }
}
'@
Add-Type -TypeDefinition ("#nullable enable`n" + ($sources -join "`n") + "`nnamespace DirTrail.Services { using System; using System.IO; internal static class AppLog { public static void Write(string category, string message, Exception? error = null) {} }" + $checks + '}')
$testRoot = Join-Path $env:USERPROFILE ('Downloads/DirTrail-UndoTest-' + [guid]::NewGuid().ToString('N'))
[DirTrail.Services.UndoChecks]::Run($testRoot)
Write-Output $testRoot
