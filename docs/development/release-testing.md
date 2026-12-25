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

### Windows Explorer interoperability

```powershell
pwsh -NoProfile -File ./tests/Invoke-Tests.ps1 -GuiTest ExplorerInterop
```

The test exercises clipboard copy, clipboard cut and Ctrl+drag copy in both directions between DirTrail and Windows Explorer. It uses dedicated test folders, checks the exact file sets and SHA-256 hashes after each operation, and checks that a move removes the source. Run on an unlocked desktop and leave the keyboard, mouse, and clipboard alone while the test runs. On failure, the runner retains the logs and fixture data.

WinApp CLI 0.8.0 accepts screen coordinates for `ui drag`. The test uses UI Automation to check the drag endpoints and Win32 to arrange the two windows and hold Ctrl during the drag.

## Device checks

Record results in a copy of [release-cases.csv](../../tests/release-cases.csv). Record version, source, local changes, OS, CPU, package format, scale, tool versions, and evidence. Use disposable test data. Cover ARM64/x64, MSIX/unpackaged, and local/UNC; verify USB/MTP, Explorer integration and uninstall recovery in the environments you support. Keep organizational and UAC settings intact. Pass P0 cases and assess outstanding P1 cases before release.

Test updates both with an open window and with the app resident in the tray after closing the window. Behavior during an upgrade depends on the old version still running at the time. Use the separate [performance procedure](speed-comparison.md) for benchmarks.
