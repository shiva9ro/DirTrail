param(
    [Parameter(Mandatory)][string]$Root,
    [ValidateSet('Files','EdenExplorer','Waydir')][string[]]$CompareApps = @('Files')
)
$ErrorActionPreference = 'Stop'
$culture = [Globalization.CultureInfo]::InvariantCulture
$files = @(Get-ChildItem -LiteralPath $Root -Filter 'timings-*.csv' -File)
if (!$files.Count) { throw '計測ログがありません。計測コードを含む両アプリで empty → details フォルダーを開いてください。' }
$rows = @($files | ForEach-Object { Import-Csv -LiteralPath $_.FullName })
foreach ($row in $rows) {
    $ms = [double]::Parse($row.Milliseconds, $culture)
    if (![double]::IsFinite($ms) -or $ms -lt 0 -or $row.Metric -ne 'directory-data-ready') { throw 'Invalid timing record.' }
    $row.Milliseconds = $ms
    if ($row.Outcome -eq 'success' -and [int]$row.Count -ne [int]$row.Expected) { throw 'Invalid item count.' }
}
$failed = @($rows | Where-Object Outcome -ne 'success')
if ($failed.Count) { Write-Warning "$($failed.Count) 件の中断・失敗・件数不一致を除外しました。raw CSV の Outcome を確認してください。" }
$summary = @($rows | Group-Object App,Version,Configuration,Architecture,Session,Path,Metric | ForEach-Object {
    $attempts = @($_.Group | Sort-Object StartedUtc)
    # First attempt is always excluded from repeat measurements, including a failed attempt.
    foreach ($phase in @('first-uncontrolled','repeat')) {
        $selected = if ($phase -eq 'first-uncontrolled') { @($attempts[0]) } else { @($attempts | Select-Object -Skip 1) }
        $valid = @($selected | Where-Object Outcome -eq 'success')
        if (!$valid.Count) { continue }
        $values = @($valid.Milliseconds | Sort-Object)
        $n = $values.Count
        $median = if ($n % 2) { $values[[int][math]::Floor($n/2)] } else { ($values[$n/2-1]+$values[$n/2])/2 }
        $s = $valid[0]
        [pscustomobject]@{ App=$s.App; Version=$s.Version; Configuration=$s.Configuration; Architecture=$s.Architecture;
            Session=$s.Session; Path=$s.Path; Phase=$phase; Samples=$n;
            MedianMs=[math]::Round($median,3); MinMs=$values[0]; MaxMs=$values[-1] }
    }
})
$summary | Export-Csv -LiteralPath (Join-Path $Root 'summary.csv') -NoTypeInformation -Encoding utf8
$comparison = @($summary | Where-Object Phase -eq 'repeat' | Group-Object Path,Configuration,Architecture | ForEach-Object {
    $d = @($_.Group | Where-Object App -eq 'DirTrail')
    $group = $_
    foreach ($app in ($CompareApps | Select-Object -Unique)) {
        $other = @($group.Group | Where-Object App -eq $app)
        if ($d.Count -ne 1 -or $other.Count -ne 1 -or $d[0].Samples -lt 5 -or $other[0].Samples -lt 5) {
            Write-Warning "比較保留: $($group.Name), $app（各アプリの単一セッション・反復5回以上が必要）"
            continue
        }
        $result = [ordered]@{ Path=$d[0].Path; Configuration=$d[0].Configuration; Architecture=$d[0].Architecture;
            DirTrailMedianMs=$d[0].MedianMs }
        $result[$app + 'MedianMs'] = $other[0].MedianMs
        $result['DirTrailSamples'] = $d[0].Samples
        $result[$app + 'Samples'] = $other[0].Samples
        [pscustomobject]$result
    }
})
if (@($CompareApps | Select-Object -Unique).Count -gt 1) {
    $columns = @('Path','Configuration','Architecture','DirTrailMedianMs','DirTrailSamples')
    foreach ($app in ($CompareApps | Select-Object -Unique)) { $columns += ($app + 'MedianMs'); $columns += ($app + 'Samples') }
    $comparison = @($comparison | Select-Object -Property $columns)
}
$comparison | Export-Csv -LiteralPath (Join-Path $Root 'comparison.csv') -NoTypeInformation -Encoding utf8
$summary | Format-Table App,Configuration,Architecture,Phase,Samples,MedianMs,Path -AutoSize
$comparison | Format-Table -AutoSize
Write-Output "保存先: $Root\summary.csv / comparison.csv"
