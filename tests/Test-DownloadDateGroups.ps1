$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition (Get-Content (Join-Path $PSScriptRoot '../Services/DownloadDateGroups.cs') -Raw)
$type = [AppDomain]::CurrentDomain.GetAssemblies() | ForEach-Object { $_.GetType('DirTrail.Services.DownloadDateGroups') } | Where-Object { $_ } | Select-Object -First 1
$bucket = $type.GetMethod('Bucket')
$title = $type.GetMethod('Title')
function Check([datetime]$date, [datetime]$today, [int]$expected) {
    $actual = $bucket.Invoke($null, @($date, $today))
    if ($actual -ne $expected) { throw "$date / $today : expected $expected, got $actual" }
}
$original = [Globalization.CultureInfo]::CurrentCulture
try {
    [Globalization.CultureInfo]::CurrentCulture = [Globalization.CultureInfo]::GetCultureInfo('ja-JP')
    $today = [datetime]'2026-10-19'
    Check '2026-10-20' $today 0
    Check '2026-10-19 23:59' $today 1
    Check '2026-10-18' $today 2
    Check '2026-10-12' $today 4
    Check '2026-10-01' $today 5
    Check '2026-09-30' $today 6
    Check '2026-02-01' $today 7
    Check '2025-12-01' $today 8
    Check '2024-12-01' $today 7976
    Check '2026-10-19' '2026-10-21' 3
    Check '2025-12-31' '2026-01-01' 2
    Check '2026-02-28' '2026-03-01' 2
    Check ([datetime]::MinValue) $today 9999
    if ($title.Invoke($null, @(7976)) -ne '2024年') { throw 'Year title' }
    'PASS: date buckets, week/month/year boundaries and unknown dates'
} finally { [Globalization.CultureInfo]::CurrentCulture = $original }
