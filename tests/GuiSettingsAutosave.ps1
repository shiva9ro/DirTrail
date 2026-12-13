using namespace System.Windows.Automation

function Find-SettingsElement([AutomationElement]$Root, [scriptblock]$Match) {
    $matches = @($Root.FindAll([TreeScope]::Descendants, [Condition]::TrueCondition) |
        Where-Object { !$_.Current.IsOffscreen -and (& $Match $_) })
    if ($matches.Count -eq 1) { $matches[0] }
}

function Select-SettingsCategory([AutomationElement]$Root, [string[]]$Names) {
    $row = Wait-Step "Settings category $($Names[0])" {
        foreach ($name in $Names) {
            $rows = @(Get-Rows $name $Root)
            if ($rows.Count -eq 1) { return $rows[0] }
        }
    }
    $label = $row.Current.Name
    if (!$label) {
        foreach ($name in $Names) { if (@(Get-Rows $name $Root).Count -eq 1) { $label = $name; break } }
    }
    [void](Invoke-WinAppWindow @('invoke', $label, '--type', 'ListItem', '--action', 'select') $Root)
}

function Read-SettingsFile([string]$Path) {
    try {
        if (Test-Path -LiteralPath $Path -PathType Leaf) {
            Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json -ErrorAction Stop
        }
    } catch [IO.IOException] {
        # The application may be replacing the file. The caller polls for the final value.
    }
}

function Confirm-SettingsPages([AutomationElement]$Root) {
    $pageIds = 'Startup', 'View', 'Search', 'History', 'ContextMenu', 'Terminal',
        'ExternalApps', 'WindowsIntegration', 'Favorites', 'Diagnostics', 'About'
    $headingCondition = [PropertyCondition]::new([AutomationElement]::AutomationIdProperty, 'Settings.PageHeading')
    $checked = [Collections.Generic.List[object]]::new()
    try {
        foreach ($page in $pageIds) {
            $selector = "Settings.Category.$page"
            $categoryCondition = [PropertyCondition]::new([AutomationElement]::AutomationIdProperty, $selector)
            $row = Wait-Step "Settings category $page present" {
                $Root.FindFirst([TreeScope]::Descendants, $categoryCondition)
            }
            if ($row.Current.IsOffscreen) {
                ([ScrollItemPattern]$row.GetCurrentPattern([ScrollItemPattern]::Pattern)).ScrollIntoView()
            }
            $label = $row.Current.Name
            if ([string]::IsNullOrWhiteSpace($label)) {
                $text = [PropertyCondition]::new([AutomationElement]::ControlTypeProperty, [ControlType]::Text)
                $label = $row.FindFirst([TreeScope]::Descendants, $text).Current.Name
            }
            if ([string]::IsNullOrWhiteSpace($label)) { throw "Settings category '$page' has no visible label." }
            [void](Invoke-WinAppWindow @('invoke', $selector, '--action', 'select') $Root)
            $controlId = if ($page -eq 'ExternalApps') { 'Settings.ExternalApp.DisplayName' }
                else { "Settings.Page.$page.FirstControl" }
            $controlCondition = [PropertyCondition]::new([AutomationElement]::AutomationIdProperty, $controlId)
            [void](Wait-Step "Settings $page heading and control visible" {
                $heading = $Root.FindFirst([TreeScope]::Descendants, $headingCondition)
                $control = $Root.FindFirst([TreeScope]::Descendants, $controlCondition)
                $heading -and !$heading.Current.IsOffscreen -and $heading.Current.Name -ceq $label -and
                    $control -and !$control.Current.IsOffscreen -and !$control.Current.BoundingRectangle.IsEmpty
            })
            $checked.Add(@{ Page=$page; Heading=$label; ControlId=$controlId })
        }
    } finally {
        Write-TestEvidence (Join-Path $workspace.Evidence 'settings-pages.json') @{ Verified=$checked.ToArray() }
    }
}

function Confirm-SettingsAutosave {
    $settingsCondition = [OrCondition]::new(
        [PropertyCondition]::new([AutomationElement]::NameProperty, 'Settings'),
        [PropertyCondition]::new([AutomationElement]::NameProperty, '設定'))
    $settingsCondition = [AndCondition]::new($settingsCondition,
        [PropertyCondition]::new([AutomationElement]::ControlTypeProperty, [ControlType]::Button),
        [PropertyCondition]::new([AutomationElement]::IsOffscreenProperty, $false))
    $overflowCondition = [AndCondition]::new(
        [PropertyCondition]::new([AutomationElement]::AutomationIdProperty, 'MoreButton'),
        [PropertyCondition]::new([AutomationElement]::IsOffscreenProperty, $false))
    try {
        $toolbarButton = Wait-Step 'Settings command or toolbar overflow visible' {
            $direct = $window.FindFirst([TreeScope]::Descendants, $settingsCondition)
            if ($direct) { return $direct }
            $window.FindFirst([TreeScope]::Descendants, $overflowCondition)
        }
        $inOverflow = $toolbarButton.Current.AutomationId -eq 'MoreButton'
        if ($inOverflow) {
            Invoke-GuiButton 'MoreButton'
            $toolbarButton = Wait-Step 'Settings command visible in toolbar overflow' {
                $owner = [PropertyCondition]::new([AutomationElement]::ProcessIdProperty, $appProcessId)
                foreach ($root in [AutomationElement]::RootElement.FindAll([TreeScope]::Children, $owner)) {
                    $button = $root.FindFirst([TreeScope]::Descendants, $settingsCondition)
                    if ($button) { return $button }
                }
            }
        }
        if ($inOverflow) {
            # WinApp 0.8.0 sees duplicate selectors, and the overflow button has no clickable point.
            Write-Step 'Invoking the Settings overflow item through its UI Automation element.'
            ([InvokePattern]$toolbarButton.GetCurrentPattern([InvokePattern]::Pattern)).Invoke()
        } else {
            Invoke-GuiButton $toolbarButton.Current.Name
        }
    } catch {
        $owner = [PropertyCondition]::new([AutomationElement]::ProcessIdProperty, $appProcessId)
        $controls = foreach ($root in [AutomationElement]::RootElement.FindAll([TreeScope]::Children, $owner)) {
            foreach ($element in $root.FindAll([TreeScope]::Descendants, [Condition]::TrueCondition)) {
                $current = $element.Current
                if ($current.ControlType -ne [ControlType]::Button) { continue }
                @{ Name=$current.Name; AutomationId=$current.AutomationId; Class=$current.ClassName; Offscreen=$current.IsOffscreen }
            }
        }
        Write-TestEvidence (Join-Path $workspace.Evidence 'settings-entry-uia.json') @($controls)
        throw
    }
    $settingsWindow = Wait-Step 'Settings window opened' {
        $owner = [PropertyCondition]::new([AutomationElement]::ProcessIdProperty, $appProcessId)
        [AutomationElement]::RootElement.FindAll([TreeScope]::Children, $owner) |
            Where-Object { $_.Current.Name -in 'DirTrail — Settings','DirTrail — 設定' }
    }
    Confirm-SettingsPages $settingsWindow
    Select-SettingsCategory $settingsWindow @('Context menu','右クリックメニュー')
    $legacy = Wait-Step 'Classic context menu toggle visible' {
        Find-SettingsElement $settingsWindow {
            param($e)
            $labels = @('Show “Open classic Windows menu…”','「従来の Windows メニューを開く…」を表示')
            if ($e.Current.ClassName -ne 'ToggleSwitch') { return $false }
            if ($e.Current.Name -in $labels) { return $true }
            foreach ($label in $labels) {
                $header = [PropertyCondition]::new([AutomationElement]::NameProperty, $label)
                if ($e.FindFirst([TreeScope]::Descendants, $header)) { return $true }
            }
            $false
        }
    }
    $toggle = [TogglePattern]$legacy.GetCurrentPattern([TogglePattern]::Pattern)
    $expectedLegacy = $toggle.Current.ToggleState -eq [ToggleState]::Off
    $savedPath = Join-Path $profileDirectory 'settings.json'
    $before = if (Test-Path -LiteralPath $savedPath -PathType Leaf) { (Get-FileHash -LiteralPath $savedPath).Hash }
    $label = $legacy.Current.Name
    if (!$label) {
        $label = if ($settingsWindow.Current.Name -eq 'DirTrail — 設定') { '「従来の Windows メニューを開く…」を表示' }
        else { 'Show “Open classic Windows menu…”' }
    }
    [void](Invoke-WinAppWindow @('invoke', $label, '--class-name', 'ToggleSwitch', '--action', 'toggle') $settingsWindow)
    [void](Wait-Step 'Context menu change saved while settings remain open' {
        $saved = Read-SettingsFile $savedPath
        $null -ne $saved.ShowLegacyShellMenu -and $saved.ShowLegacyShellMenu -eq $expectedLegacy -and
            (Get-FileHash -LiteralPath $savedPath).Hash -ne $before
    })
    Write-TestEvidence (Join-Path $workspace.Evidence 'context-menu-autosave.json') @{
        ShowLegacyShellMenu = $expectedLegacy
    }

    Select-SettingsCategory $settingsWindow @('External apps','外部アプリ')
    $pathCondition = [PropertyCondition]::new([AutomationElement]::AutomationIdProperty, 'Settings.ExternalApp.ExecutablePath')
    $pathInput = Wait-Step 'External app executable path available' {
        $settingsWindow.FindFirst([TreeScope]::Descendants, $pathCondition)
    }
    if (!$pathInput.Current.IsEnabled) {
        $specified = Wait-Step 'Specified path option visible' {
            Find-SettingsElement $settingsWindow {
                param($e)
                $e.Current.ControlType -eq [ControlType]::RadioButton -and
                    $e.Current.Name -in 'Specified path','指定したパス'
            }
        }
        [void](Invoke-WinAppWindow @('invoke', $specified.Current.Name, '--type', 'RadioButton', '--action', 'select') $settingsWindow)
        [void](Wait-Step 'External app executable path enabled' {
            $input = $settingsWindow.FindFirst([TreeScope]::Descendants, $pathCondition)
            $input -and $input.Current.IsEnabled
        })
    }
    $baseline = Read-SettingsFile $savedPath
    $expected = [ordered]@{
        FolderAppName = "DirTrail test $($workspace.Id)"
        FolderAppPath = (Join-Path $env:WINDIR 'explorer.exe')
        FolderAppArguments = '"{folder}" dirtrail-test-' + $workspace.Id
    }
    $controls = @('DisplayName','ExecutablePath','Arguments')
    $properties = @($expected.Keys)
    for ($i = 0; $i -lt $controls.Count; $i++) {
        $id = "Settings.ExternalApp.$($controls[$i])"
        $inputBox = Wait-Step "External app input $id" {
            Find-SettingsElement $settingsWindow { param($e) $e.Current.AutomationId -ceq $id }
        }
        [void](Invoke-WinAppWindow @('focus', $id) $settingsWindow)
        [void](Wait-Step "External app input $id focused" {
            $focused = [AutomationElement]::FocusedElement
            $focused -and $focused.Current.ProcessId -eq $appProcessId -and $focused.Current.AutomationId -ceq $id
        })
        $value = [ValuePattern]$inputBox.GetCurrentPattern([ValuePattern]::Pattern)
        [void](Invoke-WinAppWindow @('set-value', $id, $expected[$properties[$i]]) $settingsWindow)
        if ($value.Current.Value -cne $expected[$properties[$i]]) { throw "Fail: could not set $id." }
        $watch = [Diagnostics.Stopwatch]::StartNew()
        do {
            $saved = Read-SettingsFile $savedPath
            if ($saved) {
                foreach ($property in $properties) {
                    if ($saved.$property -cne $baseline.$property) {
                        throw "Fail: $property was saved while focus was still in the external-app group."
                    }
                }
            }
            Start-Sleep -Milliseconds 100
        } while ($watch.ElapsedMilliseconds -lt 750)
    }
    Select-SettingsCategory $settingsWindow @('Context menu','右クリックメニュー')
    [void](Wait-Step 'All three external-app values saved after leaving the group' {
        $saved = Read-SettingsFile $savedPath
        if (!$saved) { return $false }
        foreach ($property in $properties) {
            if ($saved.$property -cne $expected[$property]) { return $false }
        }
        $saved.ShowLegacyShellMenu -eq $expectedLegacy
    })
    Write-TestEvidence (Join-Path $workspace.Evidence 'external-app-autosave.json') @{
        InGroup = 'Unchanged'; AfterLeaving = $expected
    }
}
