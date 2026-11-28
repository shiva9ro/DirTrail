param(
    [string]$OutputRoot = (Join-Path $env:USERPROFILE 'Downloads'),
    [ValidateRange(1,100000)][int[]]$Counts = @(1000,10000),
    [ValidateSet('DirTrail','Files','EdenExplorer','Waydir','FilePilot','Explorer')][string[]]$Apps = @('DirTrail','Files'),
    [ValidateRange(2,30)][int]$Trials = 6
)
$ErrorActionPreference = 'Stop'
# Always create a fresh directory. Existing user data is never replaced.
$root = Join-Path $OutputRoot ('FileManagerBench-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root) | Out-Null
$cases = foreach ($count in ($Counts | Select-Object -Unique)) {
    $path = Join-Path $root "details-$count"
    [IO.Directory]::CreateDirectory($path) | Out-Null
    for ($i = 0; $i -lt $count; $i++) {
        $name = '項目_{0:D6}' -f $i
        if ($i % 10 -eq 0) { [IO.Directory]::CreateDirectory((Join-Path $path $name)) | Out-Null }
        else {
            $file = Join-Path $path ($name + '.txt')
            [IO.File]::WriteAllText($file, ('benchmark ' * (1 + ($i % 32))))
            [IO.File]::SetLastWriteTimeUtc($file, [datetime]::new(2025,1,1,0,0,0,[DateTimeKind]::Utc).AddSeconds($i))
        }
    }
    [pscustomobject]@{ Case = "details-$count"; Path = $path; Entries = $count }
}
[IO.Directory]::CreateDirectory((Join-Path $root 'empty')) | Out-Null
$cases | Export-Csv (Join-Path $root 'cases.csv') -NoTypeInformation -Encoding utf8
$rows = foreach ($app in ($Apps | Select-Object -Unique)) {
    foreach ($case in $cases) {
        foreach ($trial in 1..$Trials) {
            [pscustomobject]@{
                App=$app; Version=''; Case=$case.Case; Path=$case.Path; Storage='local';
                Trial=$trial; Cache= $(if($trial -eq 1){'first-uncontrolled'}else{'warm'});
                Metric='navigation-ready'; Milliseconds=''; Method='video-frames';
                FPS=''; StartFrame=''; EndFrame=''; Notes=''
            }
        }
    }
}
$rows | Export-Csv (Join-Path $root 'results.csv') -NoTypeInformation -Encoding utf8
[pscustomobject]@{ OS=[Environment]::OSVersion.VersionString; Architecture=[Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString(); CreatedUtc=[datetime]::UtcNow.ToString('o') } |
    ConvertTo-Json | Set-Content (Join-Path $root 'environment.json') -Encoding utf8
Write-Output "Created: $root"
Write-Output '生成直後はキャッシュ済みです。初回をコールド測定とは扱いません。手順: docs/development/speed-comparison.md'
