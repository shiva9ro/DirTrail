#requires -Version 7.0
param([string]$OutputPath = (Join-Path $PSScriptRoot '../Assets/DirTrail-Manual.html'))

$ErrorActionPreference = 'Stop'
$pandoc = (Get-Command pandoc -CommandType Application).Source
$manualDirectory = Join-Path $PSScriptRoot '../docs/user'
$chapters = 'getting-started', 'search', 'limitations'

$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
[void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($output))
$OutputEncoding = [Text.UTF8Encoding]::new($false)
$arguments = @(
    '--from=markdown+pipe_tables', '--to=html5', '--standalone', '--toc', '--toc-depth=3', '--number-sections',
    '--embed-resources', '--template', (Join-Path $PSScriptRoot 'Manual.html')
)

function Convert-ManualLanguage($language, $suffix, $title, $tocTitle, $idPrefix) {
    $sections = foreach ($chapter in $chapters) {
        $fileName = "$chapter$suffix.md"
        $source = Get-Content -LiteralPath (Join-Path $manualDirectory $fileName) -Raw
        # The HTML has a single language switch, so omit the Markdown page links.
        $source = $source -replace '(?m)^(?:English \| \[日本語\]|\[English\]).*\r?\n', ''
        $source = $source -replace '\A(# [^\r\n]+)', ('${1} {#' + $chapter + '}')
        foreach ($target in $chapters) {
            $source = $source.Replace("]($target$suffix.md)", "](#$target)")
            $source = $source.Replace("]($target$suffix.md#", "](#")
        }
        $source.Trim()
    }

    $html = ($sections -join "`n`n") | & $pandoc @arguments "--metadata=lang:$language" `
        "--metadata=title:$title" "--metadata=toc-title:$tocTitle" "--id-prefix=$idPrefix"
    if ($LASTEXITCODE -ne 0) { throw "Pandoc failed for $language (exit code $LASTEXITCODE)." }
    $html -join "`n"
}

$english = Convert-ManualLanguage 'en' '' 'DirTrail 1.0.0 User Manual' 'Contents' 'en-'
$japanese = Convert-ManualLanguage 'ja' '.ja' 'DirTrail 1.0.0 利用者マニュアル' '目次' ''
$layoutPattern = '(?sm)^  <!-- manual-layout-start -->\n(.*?)^  <!-- manual-layout-end -->'
$japaneseLayout = [regex]::Match($japanese, $layoutPattern)
$englishLayout = [regex]::Match($english, $layoutPattern)
if (!$japaneseLayout.Success -or !$englishLayout.Success) { throw 'A manual layout was not generated.' }
$layouts = $englishLayout.Groups[1].Value + $japaneseLayout.Groups[1].Value.TrimEnd()
$html = $english.Replace($englishLayout.Value, $layouts)
[IO.File]::WriteAllText($output, $html + "`n", $OutputEncoding)
Write-Output $output
