# Release testing

English | [日本語](release-testing.ja.md)

## Before submitting

Run the release suite on Windows with PowerShell 7, the .NET 11 SDK, Python, and ripgrep. The first restore requires NuGet access.

```powershell
./tests/Invoke-Tests.ps1 -Release
./tests/Invoke-Tests.ps1 -Release -StoreBundle '<path to submission msixbundle>'
```

The second command also checks the submitted bundle's identity, ARM64/x64 contents, .NET 11, architecture-specific binaries, bundled notices, and SHA-256. The suite runs xUnit, full-text search, network-copy branching, conflicts and cancellation, and move/undo/redo checks. Logs and TRX results are written under `Downloads/DirTrail-TestResults/DirTrail-TestRun-Release-*` by default. Independent checks continue after a failure. Use `-ResultsRoot` for another location.

## xUnit and CI

```powershell
dotnet test ./tests/DirTrail.Tests/DirTrail.Tests.csproj -c Release
dotnet test ./tests/DirTrail.Tests/DirTrail.Tests.csproj -c Release --filter 'Category=Safe'
dotnet test ./tests/DirTrail.Tests/DirTrail.Tests.csproj -c Release --filter 'DisplayName~DirectoryWork'
dotnet test ./tests/DirTrail.Tests/DirTrail.Tests.csproj -c Release --logger 'trx;LogFileName=tests.trx' --results-directory TestResults
```

Safe and Fixture tests run sequentially to avoid interference. Some compile production source directly while others run PowerShell scripts in separate processes with a 60-second timeout. Fixtures use dedicated directories in Downloads. Tests outside this suite are classified in `tests/test-manifest.json`. If VSTest cannot communicate with testhost, run `./tests/Invoke-Tests.ps1 -IncludeFixtures -WithoutVSTest` for the PowerShell checks. Run xUnit-only cases separately.

`.github/workflows/tests.yml` runs Windows xUnit checks and records TRX/diagnostic logs. The integration job covers generated text, Office, and PDF fixtures and local data that exercise copy routing, conflicts, cancellation, and cleanup. These checks exercise logic under controlled conditions. Real UNC, MTP, drag and drop, update installation, and Explorer behavior require device tests.

```powershell
./tests/Test-CopyUndo.ps1 -NonInteractiveUndo
```

Running without that option can show Windows deletion prompts. Use `-TestRecycle` to include Recycle Bin recovery in a test desktop.

## Installed MSIX smoke test

Install the candidate on the test system, exit any running or tray-resident instance, and unlock the desktop.

```powershell
pwsh -NoProfile -STA -File ./tests/Test-InstalledAppSmoke.ps1 -RunInteractive
```

GUI tests use WinApp CLI. Use `-PackageName` for an identity name or family name when autodetection is ambiguous, and `-ExpectedVersion` to pin the version. The test controls the keyboard and clipboard, copies a fixture through the UI, checks the destination and SHA-256, and verifies undo on disk and in the list. It records a timeout if a deletion prompt blocks it. The run directory defaults to `Downloads/DirTrail-TestResults/DirTrail-TestRun-InstalledSmoke-WinApp-<GUID>`. The log is stored at `evidence/smoke.log` within it. The test forcibly terminates the DirTrail process it launched and waits for it to exit. Run both architecture packages on matching systems.

### Read-only folders

Run both cases on an unlocked test desktop with DirTrail closed. The test replaces the clipboard. Use an existing writable UNC test folder. The runner creates a unique subfolder there and retains it on failure.

```powershell
pwsh -NoProfile -File ./tests/Invoke-Tests.ps1 -GuiTest ReadOnlyCopy
pwsh -NoProfile -File ./tests/Invoke-Tests.ps1 -GuiTest ReadOnlyCopy -UncTestRoot '\\server\share\DirTrailTests'
```

Both runs check two-file pastes from ordinary and read-only directories, including a 19,969,148-byte payload. Check the operation cards, visible rows, SHA-256 hashes, source attributes and absence of staging residue. Only the UNC run exercises permanent deletion of empty and nested read-only folders and protection of a read-only file. Require `PermanentDelete=Pass` in the UNC run.json. Local Delete normally uses the Recycle Bin.

### Sidebar toggle

```powershell
pwsh -NoProfile -File ./tests/Invoke-Tests.ps1 -GuiTest SidebarToggle
```

Checks keyboard and toolbar toggling, pane widths, focus return, F6 skipping the hidden sidebar, one/two-pane and preview compatibility, saved sidebar width/visibility after restart, collapsed history preservation and the existing reveal-in-tree command.

### Full screen

```powershell
pwsh -NoProfile -File ./tests/Invoke-Tests.ps1 -GuiTest FullScreen
```

Checks F11 and the View menu against physical monitor bounds, preservation of both file panes and the sidebar, restoration of normal and maximized window bounds, and restoration of the prior maximized and normal bounds after closing in full screen.

### Focus regions

```powershell
pwsh -NoProfile -File ./tests/Invoke-Tests.ps1 -GuiTest FocusRegions
```

Checks F6 and Shift+F6 in both panes, skipping collapsed places/history, preserving selection and tab counts, and preserving an unselected focused row. The native Tab route is recorded in `evidence/tab-focus-route.json` to verify reachability of the major regions without changing Tab order.

### Delete shortcuts

```powershell
pwsh -NoProfile -File ./tests/Invoke-Tests.ps1 -GuiTest DeleteShortcuts
```

The isolated GUI test checks that Ctrl+D recycles a selected fixture and Undo restores it with its original hash. Shift+Delete must ask for confirmation, preserve the fixture on cancellation, and delete it without recycling on confirmation. Both keys must preserve a focused but unselected item and files during address text editing. No existing Recycle Bin items are changed.

### Windows Explorer interoperability

```powershell
pwsh -NoProfile -File ./tests/Invoke-Tests.ps1 -GuiTest ExplorerInterop
```

The test exercises clipboard copy, clipboard cut and Ctrl+drag copy in both directions between DirTrail and Windows Explorer. It uses dedicated test folders, checks the exact file sets and SHA-256 hashes after each operation, and checks that a move removes the source. Run on an unlocked desktop and leave the keyboard, mouse, and clipboard alone while the test runs. On failure, the runner retains the logs and fixture data.

WinApp CLI 0.8.0 accepts screen coordinates for `ui drag`. The test uses UI Automation to check the drag endpoints and Win32 to arrange the two windows and hold Ctrl during the drag.

### File dialog navigation

```powershell
pwsh -NoProfile -File ./tests/Invoke-Tests.ps1 -GuiTest FileDialogNavigation
```

Install the candidate, exit DirTrail (including tray), and keep the desktop unlocked and untouched during the run. The test launches an isolated DirTrail profile and Windows Notepad with uniquely named test documents, then opens Notepad's standard Open/Save As dialogs. No Office or browser installation, manual dialog opening or input is required. It checks Ctrl+G with automatic display off, automatic picker display without activation, actual clicks in the tabs and history lists, reuse of the same picker by Ctrl+G, destination and marker, unchanged filename, cancellation, release on switching away, re-registration on returning, and availability of Ctrl+G in normal Notepad. It does not invoke the dialog's Open/Save confirmation or modify a user document. It attempts to close only the verified test tab, never terminates Notepad, and preserves unrelated tabs. Evidence includes per-case reports, UIA control dumps and Notepad window identities. The non-GUI `-Release` suite remains separate.

### History cleanup

```powershell
pwsh -NoProfile -File ./tests/Invoke-Tests.ps1 -GuiTest HistoryCleanup
```

The test seeds existing and missing folder visits in an isolated profile, opens cleanup using both the history heading's right-click menu and its ellipsis button, then verifies cancellation, local-only removal of the missing visit, preservation of the real folder, history tree updates, and the no-candidates state. It does not change the user's history or zoxide data.

### Location recovery and pane layout

```powershell
pwsh -NoProfile -File ./tests/Invoke-Tests.ps1 -GuiTest LocationRecovery
pwsh -NoProfile -File ./tests/Invoke-Tests.ps1 -GuiTest PaneLayout
```

Run separately with the candidate installed and all DirTrail instances closed. LocationRecovery opens and persists two disposable folders, closes the app normally, removes only those folders, then verifies active and inactive restored tabs, warnings, an empty status center, recovery via Retry and F5, and a genuine error for deliberate invalid navigation. Physical USB removal notification remains a separate device check. PaneLayout measures real column and row bounds at normal, maximized and restored sizes, verifies paste into the horizontal background using file hashes, drags the preview past 800 DIP, and verifies its visible width and persisted preference after restart. A desktop lacking sufficient display width is recorded as blocked. Both tests use isolated profiles and do not change the user's settings or history.

## Device checks

Record results in a copy of [release-cases.csv](../../tests/release-cases.csv). Record version, source, local changes, OS, CPU, package format, scale, tool versions, and evidence. Use disposable test data. Cover ARM64/x64, MSIX/unpackaged, and local/UNC; verify USB/MTP, Explorer integration and uninstall recovery in the environments you support. Keep organizational and UAC settings intact. Pass P0 cases and assess outstanding P1 cases before release.

Test updates both with an open window and with the app resident in the tray after closing the window. Behavior during an upgrade depends on the old version still running at the time. Use the separate [performance procedure](speed-comparison.md) for benchmarks.

New Explorer window takeover GUI regression (installed app, isolated profile, real Explorer windows; do not open unrelated Explorer windows during the test):
```powershell
pwsh -NoProfile -File ./tests/Invoke-Tests.ps1 -GuiTest ExplorerTakeover
```
Verifies both watcher states, actual folder and selection transfer via early or late takeover, no remaining source window, preservation of existing windows, and no capture when disabled. The isolated profile never modifies the real folder registration; verify the installed combined setting and partial registration separately.

ExplorerTakeover-specific waits: settings and watcher changes up to 5 seconds, transfer proof and row display up to 8 seconds each. The 5.5-second non-capture observation remains longer than the application's 5-second capture deadline; the shared GUI wait remains unchanged.

### Installed shell registration cycle

```powershell
pwsh -NoProfile -STA -File ./tests/Test-ShellIntegration.ps1 -RunInteractive -ToggleRegistration
```

Run this explicit mode directly, not through a runner with a forced timeout. It uses the installed app's normal profile and real current-user registry, changes the folder integration setting through the actual settings UI, checks the five folder/Recycle Bin command and delegate values and the default verb, verifies direct folder and Recycle Bin activation and explicit Explorer takeover, checks OFF restoration and non-capture, then enables again and restores the initial setting in `finally`. Registry snapshots and logs are saved under `Downloads/DirTrail-TestResults/DirTrail-ShellIntegration-*/evidence`. Require both a passing result and `Restoration=Pass` in `run.json`.

Close DirTrail settings and disable other file managers' takeover before starting; leave the unlocked desktop untouched. Partial or foreign registrations block the test. The test does not empty or restore the Recycle Bin or change the context menu setting. Normal-profile test tabs and history remain. Do not forcibly stop the script: restoration cannot be guaranteed after process termination. UAC prompts are not automated. The standard `-GuiTest ShellIntegration` remains registration-read-only.
