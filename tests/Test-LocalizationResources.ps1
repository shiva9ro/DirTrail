# Static checks only: no compilation, installation, or GUI interaction.
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
[xml]$english = Get-Content -LiteralPath (Join-Path $repo 'Localization/Strings.resx') -Raw
[xml]$japanese = Get-Content -LiteralPath (Join-Path $repo 'Localization/Strings.ja.resx') -Raw
$en = @{}
$ja = @{}
foreach ($entry in $english.root.data) {
    if ($en.ContainsKey($entry.name)) { throw "Duplicate English key: $($entry.name)" }
    $en[$entry.name] = [string]$entry.value
}
foreach ($entry in $japanese.root.data) {
    if ($ja.ContainsKey($entry.name)) { throw "Duplicate Japanese key: $($entry.name)" }
    $ja[$entry.name] = [string]$entry.value
}
if (@(Compare-Object @($en.Keys) @($ja.Keys)).Count) { throw 'Language keys differ.' }
foreach ($key in $en.Keys) {
    if ([string]::IsNullOrWhiteSpace($en[$key]) -or [string]::IsNullOrWhiteSpace($ja[$key])) { throw "Empty resource: $key" }
    $a = @([regex]::Matches($en[$key], '\{\d+(?:[^}]*)\}') | ForEach-Object Value | Sort-Object)
    $b = @([regex]::Matches($ja[$key], '\{\d+(?:[^}]*)\}') | ForEach-Object Value | Sort-Object)
    if (($a -join '|') -ne ($b -join '|')) { throw "Format placeholders differ: $key" }
}
$files = @(Get-ChildItem -LiteralPath $repo -File | Where-Object Extension -In '.cs','.xaml')
foreach ($folder in @('Views','Services','Localization')) {
    $files += @(Get-ChildItem -LiteralPath (Join-Path $repo $folder) -File -Recurse | Where-Object Extension -In '.cs','.xaml')
}
foreach ($file in $files) {
    $text = Get-Content -LiteralPath $file.FullName -Raw
    if ($file.Extension -eq '.xaml') { $null = [xml]$text }
    foreach ($match in [regex]::Matches($text, 'UiText\.(?:Get|Format)\("([^"]+)"|\{loc:Text Key=([^}]+)\}')) {
        $key = if ($match.Groups[1].Success) { $match.Groups[1].Value } else { $match.Groups[2].Value }
        if (!$en.ContainsKey($key)) { throw "Missing key $key in $($file.Name)" }
    }
}

# Display labels must not determine registration state or settings navigation.
$settings = Get-Content -LiteralPath (Join-Path $repo 'MainWindow.Settings.cs') -Raw
if ($settings -match 'state\.Menu\s*(?:==|!=)\s*UiText\.Get') { throw 'Registration compares a localized display label.' }
if ($settings -match 'heading\.Text\s*=\s*labels\[') { throw 'Settings heading uses an untranslated category identifier.' }
# Also validate the search DataTemplate loaded at runtime.
$search = Get-Content -LiteralPath (Join-Path $repo 'MainWindow.Search.cs') -Raw
foreach ($template in [regex]::Matches($search, '(?s)<DataTemplate\s.*?</DataTemplate>')) {
    $null = [xml]$template.Value
}

# Runtime XAML must reference the converter registered in compiled application resources.
[xml]$app = Get-Content -LiteralPath (Join-Path $repo 'App.xaml') -Raw
$converter = $app.SelectSingleNode("//*[local-name()='SearchMatchConverter' and @*[local-name()='Key']='SearchMatchConverter']")
if ($null -eq $converter) { throw 'SearchMatchConverter is missing from compiled application resources.' }
if ($search.Contains('<loc:SearchMatchConverter')) { throw 'Search template directly creates an unregistered runtime XAML type.' }
$searchTemplate = $app.SelectSingleNode("//*[local-name()='DataTemplate' and @*[local-name()='Key']='SearchResultTemplate']")
if (!$searchTemplate.OuterXml.Contains('Converter={StaticResource SearchMatchConverter}') -or
    !$search.Contains('Resources["SearchResultTemplate"]')) {
    throw 'The search view must use the compiled template with the registered match converter.'
}

if ($null -eq $app.SelectSingleNode("//*[local-name()='ItemDescriptionConverter' and @*[local-name()='Key']='ItemDescriptionConverter']")) {
    throw 'ItemDescriptionConverter is missing from compiled application resources.'
}

# Exercise error-template matching without compiling or launching the app.
foreach ($key in @($ja.Keys | Where-Object { $_.StartsWith('Error') })) {
    $original = $ja[$key]
    $slots = [regex]::Matches($original, '\{(\d+)\}')
    if ($slots.Count -eq 0) { continue }
    $expression = ''; $offset = 0
    foreach ($slot in $slots) {
        $expression += [regex]::Escape($original.Substring($offset, $slot.Index - $offset))
        $expression += '(?<v' + $slot.Groups[1].Value + '>.*?)'
        $offset = $slot.Index + $slot.Length
    }
    $expression += [regex]::Escape($original.Substring($offset))
    $values = @{}
    foreach ($slot in $slots) { $values[$slot.Groups[1].Value] = 'C:\example\日本語 {folder} $1 ' + $slot.Groups[1].Value }
    $sample = [regex]::Replace($original, '\{(\d+)\}', { param($m) $values[$m.Groups[1].Value] })
    $match = [regex]::Match($sample, '\A' + $expression + '\z', [Text.RegularExpressions.RegexOptions]::Singleline)
    if (!$match.Success) { throw "Error template did not match: $key" }
    foreach ($slot in $slots) {
        if ($match.Groups['v' + $slot.Groups[1].Value].Value -cne $values[$slot.Groups[1].Value]) {
            throw "Error template changed a value: $key"
        }
    }
}
Write-Output "PASS: $($en.Count) language pairs; keys, placeholders, references and XAML XML checked. No build performed."
