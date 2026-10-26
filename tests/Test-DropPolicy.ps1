$ErrorActionPreference = 'Stop'
$source = Get-Content (Join-Path $PSScriptRoot '../Services/DropOperationPolicy.cs') -Raw
$checks = @'
public static class DropPolicyChecks
{
    public static void Run()
    {
        uint Pick(string[] sources, string target, uint allowed = 3, bool ctrl = false, bool shift = false, bool alt = false)
            => DropOperationPolicy.Choose(sources, target, allowed, ctrl, shift, alt);
        var local = new[] { @"C:\one\a.txt", @"c:\one\b.txt" };
        if (Pick(local, @"C:\two") != 2) throw new Exception("Same drive must move");
        if (Pick(local, @"D:\two") != 1) throw new Exception("Different drive must copy");
        if (Pick(local, @"\\server\share\two") != 1) throw new Exception("Local to UNC must copy");
        if (Pick(new[] { @"\\server\share\one\a" }, @"\\SERVER\share\two") != 2) throw new Exception("Same UNC share must move");
        if (Pick(new[] { @"\\server\share\a" }, @"\\server\other") != 1) throw new Exception("Different shares must copy");
        if (Pick(local, @"C:\two", ctrl: true) != 1 || Pick(local, @"D:\two", shift: true) != 2) throw new Exception("Modifier override failed");
        if (Pick(local, @"C:\two", allowed: 1) != 1 || Pick(local, @"C:\two", allowed: 1, shift: true) != 0) throw new Exception("Source permissions ignored");
        if (Pick(local, @"C:\two", alt: true) != 0 || Pick(local, @"C:\two", ctrl: true, shift: true) != 0) throw new Exception("Unsupported links must not move");
        if (Pick(new[] { @"C:\a", @"D:\b" }, @"C:\two") != 1) throw new Exception("Mixed sources must copy");
        if (Pick(Array.Empty<string>(), @"C:\two") != 0) throw new Exception("Empty drag accepted");
        Console.WriteLine("PASS: same/different drive, UNC, modifiers, allowed operations, mixed sources, unsupported shortcut gestures.");
    }
}
'@
Add-Type -TypeDefinition ("#nullable enable`n" + $source + $checks)
[DirTrail.Services.DropPolicyChecks]::Run()
