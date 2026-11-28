#requires -Version 7.0
param([string]$OutputPath = (Join-Path $PSScriptRoot '../Assets/DirTrail-Manual.html'))

$ErrorActionPreference = 'Stop'
$pandoc = (Get-Command pandoc -CommandType Application).Source
$manualDirectory = Join-Path $PSScriptRoot '../docs/user'
$chapters = [ordered]@{
    'getting-started.md' = 'getting-started'
    'search.md' = 'search'
    'limitations.md' = 'limitations'
}

$sections = foreach ($chapter in $chapters.GetEnumerator()) {
    $source = Get-Content -LiteralPath (Join-Path $manualDirectory $chapter.Key) -Raw
    $source = $source -replace '\A(# [^\r\n]+)', ('${1} {#' + $chapter.Value + '}')
    foreach ($target in $chapters.GetEnumerator()) {
        $source = $source.Replace("]($($target.Key))", "](#$($target.Value))")
        $source = $source.Replace("]($($target.Key)#", "](#")
    }
    $source.Trim()
}

$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
[void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($output))
$OutputEncoding = [Text.UTF8Encoding]::new($false)
$arguments = @(
    '--from=markdown+pipe_tables', '--to=html5', '--standalone', '--toc', '--toc-depth=3', '--number-sections',
    '--embed-resources', '--template', (Join-Path $PSScriptRoot 'Manual.html'),
    '--metadata=title:DirTrail 1.0.0 利用者マニュアル',
    '--metadata=lang:ja', '--metadata=toc-title:目次', '--output', $output
)
($sections -join "`n`n") | & $pandoc @arguments
if ($LASTEXITCODE -ne 0) { throw "Pandoc failed (exit code $LASTEXITCODE)." }
Write-Output $output
