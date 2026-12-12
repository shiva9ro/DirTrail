param([string]$OutputDirectory = (Join-Path $env:USERPROFILE 'Downloads'))

$ErrorActionPreference = 'Stop'
$source = (@('ShellCopyService.cs', 'ShellCopyService.History.cs', 'NewItemService.cs', 'BlankOfficeDocument.cs', 'OperationCenter.cs') | ForEach-Object {
    "namespace DirTrail.Services {`n" + (Get-Content -LiteralPath (Join-Path $PSScriptRoot "../Services/$_") -Raw).Replace('namespace DirTrail.Services;', '') + "`n}"
}) -join "`n"
$checks = @'
internal static class UiText
{
    internal static string Get(string key) => key;
}
public static class ShellCopyChecks
{
    public static void Run(string root)
    {
        string source = Path.Combine(root, "source");
        string destination = Path.Combine(root, "destination");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(destination);
        string file = Path.Combine(source, "日本語.txt");
        File.WriteAllText(file, "native Shell copy test");
        string folder = Path.Combine(source, "folder");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "nested.txt"), "nested contents");
        if (!ShellCopyService.CopyAsync(new[] { file, folder }, destination, IntPtr.Zero).GetAwaiter().GetResult())
            throw new Exception("Shell copy was aborted.");
        if (File.ReadAllText(Path.Combine(destination, "日本語.txt")) != File.ReadAllText(file) ||
            File.ReadAllText(Path.Combine(destination, "folder", "nested.txt")) != "nested contents")
            throw new Exception("Copied contents differ.");
        if (!File.Exists(file) || !Directory.Exists(folder)) throw new Exception("Source was removed.");
        string deepFolder = Path.Combine(source, new string('a', 110), new string('b', 110));
        Directory.CreateDirectory(deepFolder);
        string longFile = Path.Combine(deepFolder, "long-path.txt");
        File.WriteAllText(longFile, "long path copy test");
        if (!ShellCopyService.CopyAsync(new[] { longFile }, destination, IntPtr.Zero).GetAwaiter().GetResult() ||
            File.ReadAllText(Path.Combine(destination, "long-path.txt")) != "long path copy test" ||
            !File.Exists(longFile))
            throw new Exception("Long path copy failed.");
        if (!ShellCopyService.CopyAsync(new[] { file }, source, IntPtr.Zero).GetAwaiter().GetResult() ||
            Directory.GetFiles(source).Length != 2 || File.ReadAllText(file) != "native Shell copy test")
            throw new Exception("Same-folder copy did not create a separate duplicate.");
        if (!ShellCopyService.IsSameOrChild(folder, folder) ||
            !ShellCopyService.IsSameOrChild(Path.Combine(folder, "child"), folder) ||
            ShellCopyService.IsSameOrChild(folder + "-other", folder)) throw new Exception("Ancestry validation failed.");
        bool rejected = false;
        try { ShellCopyService.CopyAsync(new[] { folder }, folder, IntPtr.Zero).GetAwaiter().GetResult(); }
        catch (InvalidOperationException) { rejected = true; }
        if (!rejected) throw new Exception("Self-copy was accepted.");
        string empty = Path.Combine(root, "preflight");
        Directory.CreateDirectory(empty);
        rejected = false;
        try { ShellCopyService.CopyAsync(new[] { file, Path.Combine(source, "missing") }, empty, IntPtr.Zero).GetAwaiter().GetResult(); }
        catch (FileNotFoundException) { rejected = true; }
        if (!rejected || Directory.GetFileSystemEntries(empty).Length != 0)
            throw new Exception("Invalid batch was partially executed.");

        string moved = Path.Combine(root, "moved");
        Directory.CreateDirectory(moved);
        if (!ShellCopyService.MoveAsync(new[] { file, folder }, moved, IntPtr.Zero).GetAwaiter().GetResult())
            throw new Exception("Shell move was aborted.");
        string movedFile = Path.Combine(moved, "日本語.txt");
        string movedFolder = Path.Combine(moved, "folder");
        if (File.Exists(file) || Directory.Exists(folder) || File.ReadAllText(movedFile) != "native Shell copy test" ||
            File.ReadAllText(Path.Combine(movedFolder, "nested.txt")) != "nested contents")
            throw new Exception("Move did not preserve content/remove sources.");
        if (!ShellCopyService.MoveAsync(new[] { movedFile }, moved, IntPtr.Zero).GetAwaiter().GetResult() ||
            Directory.GetFiles(moved).Length != 1) throw new Exception("Same-folder move must be a no-op.");
        if (!ShellCopyService.RenameAsync(movedFile, "変更後.txt", IntPtr.Zero).GetAwaiter().GetResult() ||
            File.Exists(movedFile) || File.ReadAllText(Path.Combine(moved, "変更後.txt")) != "native Shell copy test")
            throw new Exception("Rename failed.");
        foreach (string invalid in new[] { "..", "a/b", "a\\b", "a:", "a.", "a ", "CON", "nul.txt", "COM1.log" })
        {
            rejected = false;
            try { ShellCopyService.ValidateName(invalid); } catch (ArgumentException) { rejected = true; }
            if (!rejected) throw new Exception("Invalid name accepted: " + invalid);
        }
        ShellCopyService.ValidateName("変更後の名前.txt");
        rejected = false;
        try { ShellCopyService.MoveAsync(new[] { movedFolder }, movedFolder, IntPtr.Zero).GetAwaiter().GetResult(); }
        catch (InvalidOperationException) { rejected = true; }
        if (!rejected) throw new Exception("Self-move was accepted.");
        // Preflight failures must occur before Shell receives any delete operation.
        rejected = false;
        try { ShellCopyService.DeleteAsync(new[] { movedFolder, Path.Combine(root, "missing") }, IntPtr.Zero).GetAwaiter().GetResult(); }
        catch (FileNotFoundException) { rejected = true; }
        if (!rejected || !Directory.Exists(movedFolder)) throw new Exception("Delete preflight partially executed.");
    }
}
'@
Add-Type -TypeDefinition ("#nullable enable`n" + $source + "`nnamespace DirTrail.Services { using System; using System.IO; internal static class AppLog { public static string DirectoryPath => Path.GetTempPath(); public static bool DetailedLogging => false; public static void Write(string category, string message, Exception? error = null) {} }" + $checks + '}')
$testRoot = Join-Path $OutputDirectory ('DirTrail-ShellCopyTest-' + [Guid]::NewGuid().ToString('N'))
[DirTrail.Services.ShellCopyChecks]::Run($testRoot)
Write-Output "PASS: native Shell copy/move/rename, Unicode, folder recursion, same-parent move, invalid names, self-transfer rejection, copy/delete preflight. Files retained at $testRoot"
