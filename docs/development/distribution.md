# Distribution builds

English | [日本語](distribution.ja.md)

## Signed development MSIXBundle

Open `DirTrail.slnx` in Visual Studio and use the project's **Package and Publish → Create App Packages** command. Choose sideloading, Release, x64 and ARM64, and always generate a bundle. The signed bundle is written to `AppPackages`. The certificate subject must match the Publisher in `Package.appxmanifest`. Keep private keys and passwords outside Git. A self-signed certificate must be trusted on the target PC under its applicable policy.

The Visual Studio build requires .NET 11 and Windows App Runtime on the target. The runtime architecture must match the package.

## Scripted ZIP and MSIXBundle

Run from the repository root with PowerShell 7, the .NET SDK, and Windows SDK packaging tools.

```powershell
./scripts/package.ps1 -Version 1.0.0.0 -CertificateThumbprint '<certificate thumbprint>'
```

Find the output under `artifacts/DirTrail-*/release`. Use `-Format Zip` or `-Format Msix` to select one format. Extract the full ZIP before launching the app. Scripted sideload builds bundle both runtimes, and architecture-specific ripgrep and [UNC-enabled zoxide](https://github.com/shiva9ro/zoxide/releases/tag/v0.10.0-pr1277) are downloaded at pinned versions and verified with SHA-256. An unsigned sideload bundle cannot be installed normally.

## Microsoft Store submission

```powershell
./scripts/Build-StorePackage.ps1 -Version 1.0.0.0
```

The script sets the Partner Center identity and creates `DirTrail-Store-<version>-unsigned.msixbundle` under `artifacts/DirTrail-Store-*/release`. Upload that ARM64/x64 bundle on the **Packages** page. Microsoft Store signs the approved package during publishing. The bundle includes .NET 11 and the Store resolves Windows App Runtime. Use a four-part version ending in `.0` and increase it for updates. See the [certification notes](store-certification-notes.md).

## Release checks

Use the [release checklist](release-testing.md) to verify install and startup on both architectures, retention of settings and history across updates, Explorer drag and drop and context menus, network access, and offline startup.

## Workplace x64 ZIP

```powershell
./scripts/New-DirTrailWorkplaceZip.ps1 -BundlePath '<signed bundle>' -RuntimeDirectory '<runtime installer folder>'
```

Supply `WindowsAppRuntimeInstall-x64.exe` (2.5 series) and `dotnet-runtime-11.0.0-win-x64.exe`. The script checks the signature, versions, and x64 support before writing the ZIP to `artifacts`. Users extract the archive, finish pending DirTrail operations, and double-click `Install-DirTrail.cmd`. The installer installs missing runtimes and uses `Add-AppxPackage` with the architecture-appropriate dependencies. It may require administrator approval under local policy and keeps the console open on errors. Update the certificate thumbprint in the project and installer when changing the signer.

### Open in DirTrail in Explorer

MSIX registers the `Native/ShellCommand` IExplorerCommand extension for a single selected folder. Builds need the Visual Studio C++ v143 tools and Windows SDK for the target architecture. Unpackaged development builds omit the extension. Disabling the menu creates `LocalState/shell-menu.disabled`. Windows removes the packaged extension on uninstall.

Test Japanese names, spaces, UNC paths, active/minimized/exited app states, and that the menu disappears after uninstall. The default folder handler is a separate integration. See [folder launcher and recovery](folder-launcher.md).
