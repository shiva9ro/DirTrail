# Release testing

English | [日本語](release-testing.ja.md)

## Before submitting

Run the release suite on Windows with PowerShell 7, the .NET 11 SDK, Python, and ripgrep. The first restore requires NuGet access.

```powershell
./tests/Invoke-Tests.ps1 -Release
./tests/Invoke-Tests.ps1 -Release -StoreBundle '<path to submission msixbundle>'
```

The second command also checks the submitted bundle's identity, ARM64/x64 contents, .NET 11, architecture-specific binaries, bundled notices, and SHA-256. The suite runs xUnit, full-text search, network-copy branching, conflicts and cancellation, and move/undo/redo checks. Logs and TRX results are written under `Downloads/DirTrail-TestRun-*` by default. Independent checks continue after a failure. Use `-ResultsRoot` for another location.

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

Use `-PackageName` for an identity name or family name when autodetection is ambiguous, and `-ExpectedVersion` to pin the version. The test controls the keyboard and clipboard, copies a fixture through the UI, checks the destination and SHA-256, and verifies undo on disk and in the list. It records a timeout if a deletion prompt blocks it. The fixture and `smoke.log` remain in Downloads. Exit the test instance afterwards. Run both architecture packages on matching systems.

## Device checks

Record results in a copy of [release-cases.csv](../../tests/release-cases.csv). Record version, source, local changes, OS, CPU, package format, scale, tool versions, and evidence. Use disposable test data. Cover ARM64/x64, MSIX/unpackaged, and local/UNC; verify USB/MTP, Explorer integration and uninstall recovery in the environments you support. Keep organizational and UAC settings intact. Pass P0 cases and assess outstanding P1 cases before release.

Test updates both with an open window and with the app resident in the tray after closing the window. Behavior during an upgrade depends on the old version still running at the time. Use the separate [performance procedure](speed-comparison.md) for benchmarks.
