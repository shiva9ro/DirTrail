# Build and test

English | [日本語](getting-started.ja.md)

Run the commands from the repository root.

## Development environment

Use Windows with the .NET 11 SDK, Windows SDK, WinUI 3 build tools, and PowerShell 7. The first dependency restore needs network access. In Visual Studio, open `DirTrail.slnx` using a version that supports solution XML and has the WinUI development components installed. See [DirTrail.csproj](../../DirTrail.csproj) for the pinned dependencies.

## Development builds

Use the unpackaged build for quick UI and workflow checks. The script detects the CPU architecture and defaults to Debug when launching the app.

```powershell
./build.ps1 -Run
./build.ps1 -Run -NoRestore
./build.ps1 -Run -NoBuild
```

Omit `-NoRestore` on the first build or after changing dependencies. `-NoBuild` runs an existing build for the same configuration and architecture. Use `-Run` to rebuild after source changes. Close an existing DirTrail instance if it receives activation instead. Use an installed MSIX to test Explorer registration and packaged behavior.

```powershell
./build.ps1 -Configuration Release -Platform x64
./build.ps1 -Configuration Release -Platform ARM64
```

## Packaging

Visual Studio uses MSIX by default. Configure a signing certificate for your development environment and keep its private key outside Git. See [Distribution builds](distribution.md) for ZIP, sideloaded MSIXBundle, bundled tools, and Store submission.

## Testing

```powershell
dotnet test ./tests/DirTrail.Tests/DirTrail.Tests.csproj -c Release
./tests/Invoke-Tests.ps1 -Release
```

See [Release testing](release-testing.md) for CI, package validation, and physical-device checks. Shell, registry, and tool-dependent tests have separate procedures. See [Performance measurements](speed-comparison.md) for comparisons with Files, EdenExplorer, and Waydir. List population and completion of icon rendering are separate measurements.

## Repository layout

- `Models/` contains data models, including list entries.
- `Services/` contains file operations, search, and Windows integration.
- `Views/` contains panes, trees, and other UI.
- `Assets/` contains app assets and the generated manual.
- `scripts/` and `tests/` contain development, distribution, and test tooling.
- `docs/user/` and `docs/development/` contain user and developer documentation.
