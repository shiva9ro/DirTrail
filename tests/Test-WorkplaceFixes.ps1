$ErrorActionPreference = 'Stop'
$order = Get-Content (Join-Path $PSScriptRoot '../Services/FavoritePathComparer.cs') -Raw
Add-Type -CompilerOptions /nullable:enable -TypeDefinition ($order + @'

public static class FavoriteOrderChecks
{
    public static void Run()
    {
        var paths = new[] { @"\\server\share\B", @"D:\A", @"C:\A10", @"C:\A2\child", @"C:\A2" };
        Array.Sort(paths, FavoritePathComparer.Instance);
        var expected = new[] { @"C:\A2", @"C:\A2\child", @"C:\A10", @"D:\A", @"\\server\share\B" };
        for (int i = 0; i < paths.Length; i++)
            if (paths[i] != expected[i]) throw new Exception("Favorite order: " + paths[i]);
    }
}
'@)
[DirTrail.Services.FavoriteOrderChecks]::Run()
$shortcut = Get-Content (Join-Path $PSScriptRoot '../Services/FolderShortcut.cs') -Raw
Add-Type -CompilerOptions /nullable:enable -TypeDefinition ($shortcut + @'

public static class ShortcutChecks
{
    public static Task<string?> Resolve(string path) => FolderShortcut.GetTargetAsync(path);
}
'@)
$root = Join-Path $env:USERPROFILE ('Downloads/MfmShortcutTest-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $root
$folder = Join-Path $root '日本語 folder'
$null = New-Item -ItemType Directory -Path $folder
$file = Join-Path $root 'sample.txt'
Set-Content -LiteralPath $file -Value 'test'
$shell = New-Object -ComObject WScript.Shell
try {
    foreach ($target in @($folder, $file)) {
        $linkPath = Join-Path $root ([IO.Path]::GetFileName($target) + '.lnk')
        $link = $shell.CreateShortcut($linkPath)
        $link.TargetPath = $target
        $link.Save()
        $null = [Runtime.InteropServices.Marshal]::FinalReleaseComObject($link)
        $resolved = [DirTrail.Services.ShortcutChecks]::Resolve($linkPath).GetAwaiter().GetResult()
        if ($target -eq $folder -and $resolved -ne $folder) { throw 'Folder shortcut not resolved' }
        if ($target -eq $file -and $null -ne $resolved) { throw 'File shortcut intercepted' }
    }
} finally { $null = [Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell) }
Write-Output "PASS: path order, Japanese folder shortcut, file shortcut fallback. Fixtures: $root"

