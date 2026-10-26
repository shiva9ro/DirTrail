param([Parameter(Mandatory)][string]$Csv)
$ErrorActionPreference = 'Stop'
$culture = [Globalization.CultureInfo]::InvariantCulture
$measured = foreach ($row in (Import-Csv -LiteralPath $Csv)) {
    $ms = 0.0
    if ($row.StartFrame -ne '' -and $row.EndFrame -ne '' -and $row.FPS -ne '') {
        $fps = [double]::Parse($row.FPS,$culture)
        $start = [double]::Parse($row.StartFrame,$culture)
        $end = [double]::Parse($row.EndFrame,$culture)
        if ($fps -le 0 -or $end -lt $start) { throw 'Invalid frame range/FPS.' }
        $ms = ($end - $start) * 1000 / $fps
    } elseif ($row.Milliseconds -ne '') { $ms = [double]::Parse($row.Milliseconds,$culture) }
    else { continue }
    if (![double]::IsFinite($ms) -or $ms -lt 0) { throw 'Invalid measurement.' }
    $row.Milliseconds = $ms
    $row
}
$measured | Group-Object App,Version,Case,Path,Storage,Cache,Metric,Method | ForEach-Object {
    $values = @($_.Group.Milliseconds | Sort-Object)
    $n = $values.Count
    $median = if ($n % 2) { $values[[int][math]::Floor($n/2)] } else { ($values[$n/2-1]+$values[$n/2])/2 }
    $sample = $_.Group[0]
    [pscustomobject]@{App=$sample.App; Version=$sample.Version; Case=$sample.Case; Path=$sample.Path; Storage=$sample.Storage;
        Cache=$sample.Cache; Metric=$sample.Metric; Method=$sample.Method; Samples=$n;
        MedianMs=[math]::Round($median,2); MinMs=[math]::Round($values[0],2); MaxMs=[math]::Round($values[-1],2)}
}
