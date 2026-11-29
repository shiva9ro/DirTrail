# Third-party notices

English | [日本語](THIRD-PARTY-NOTICES.ja.md)

DirTrail's code and documentation are licensed under the [MIT License](LICENSE) unless marked otherwise. Dependencies retain their own licenses.

## Windows and .NET

DirTrail uses WinUI 3 and the Windows App SDK. Distribution packages include the original redistribution terms and third-party notices for Microsoft.WindowsAppSDK 2.5.1.

- [Microsoft Windows App SDK license](licenses/windows-app-sdk-2.5.1/license.txt)
- [Microsoft Windows App SDK third-party notices](licenses/windows-app-sdk-2.5.1/NOTICE.txt)
- WebView2 SDK 1.0.3719.77 [license](licenses/webview2-1.0.3719.77/LICENSE.txt) and [notices](licenses/webview2-1.0.3719.77/NOTICE.txt)
- System.Numerics.Tensors 9.0.0 [license](licenses/system-numerics-tensors-9.0.0/LICENSE.TXT) and [notices](licenses/system-numerics-tensors-9.0.0/THIRD-PARTY-NOTICES.TXT)

Distributions that bundle the .NET runtime include `LICENSE.TXT` and `THIRD-PARTY-NOTICES.TXT` from the bundled runtime pack under `licenses/dotnet-runtime/`.

The SDK repository's source license and the NuGet package's terms apply to their respective artifacts. Retain the license and notices for each component actually shipped, including the .NET runtime and dependency DLLs.

## Reference implementations

The following projects informed the UI, Windows integration, and interaction design. Source reuse is identified separately.

| Project | License reviewed | Notes |
|---|---|---|
| Files | MIT / MPL-2.0 (per file) | MainPage.xaml is MIT. ShellPanesPage.xaml is MPL-2.0. |
| EdenExplorer | MIT, 2026 Matthew Tucciarone | MIT license reviewed. |
| Waydir | MIT, 2026 Mikołaj Badyl | MIT license reviewed. |

The Files fork marks three drag-and-drop files shared with DirTrail as 2026 shiva9ro / MIT. Shared instrumentation was added to both projects for comparison.

### Original reference licenses

- [Waydir MIT / Copyright (c) 2026 Mikołaj Badyl](licenses/waydir/LICENSE)
- [EdenExplorer MIT / Copyright (c) 2026 Matthew Tucciarone](licenses/edenexplorer/LICENSE)
- [Files MIT / Copyright (c) 2018 - present Files Community](licenses/files-mit/LICENSE)

The token syntax and expansion in `Services/MultiRenamePlan.cs` draw on `_applyFindReplace` and `_expandTokens` in Waydir's `multi_rename_dialog.dart`. DirTrail adds its own timeout and collision validation. Files files covered by MPL remain under MPL.

## Office and PDF search libraries

| NuGet package | Bundled native DLL | Licenses and notices |
|---|---|---|
| [OfficeOxide 0.1.15](https://www.nuget.org/packages/OfficeOxide/0.1.15) | `office_oxide.dll` | [MIT](licenses/office-oxide/LICENSE-MIT) / [Apache-2.0](licenses/office-oxide/LICENSE-APACHE) / [NOTICE](licenses/office-oxide/NOTICE) |
| [PdfOxide 0.3.78](https://www.nuget.org/packages/PdfOxide/0.3.78) | `pdf_oxide.dll` | [MIT](licenses/pdf-oxide/LICENSE-MIT) / [Apache-2.0](licenses/pdf-oxide/LICENSE-APACHE) / [NOTICE](licenses/pdf-oxide/NOTICE) |

The licenses and notices come from official crates corresponding to the NuGet repository commits. See each upstream project's dependencies for third-party components in the native DLLs. The NuGet packages do not include a per-DLL software bill of materials.

The distribution also includes the [license for DejaVu Sans and DejaVu Sans Bold](licenses/pdf-oxide/LICENSE-DejaVu), which are embedded in the PdfOxide Windows x64 and ARM64 DLLs.

## File copy libraries

- [RoboSharp 1.6.3](https://www.nuget.org/packages/RoboSharp/1.6.3) [MIT license](licenses/robosharp/LICENSE-MIT)
- Transitive dependency [Microsoft.Management.Infrastructure 3.0.0](https://www.nuget.org/packages/Microsoft.Management.Infrastructure/3.0.0) [license](licenses/robosharp/LICENSE-Microsoft.Management.Infrastructure)

## External tools

The Store distribution bundles ripgrep and zoxide as executables that run in separate processes. Their redistribution terms still apply.

- [ripgrep](https://github.com/BurntSushi/ripgrep) is licensed under MIT OR Unlicense. `Tools/<CPU>/ripgrep/` includes `COPYING`, `LICENSE-MIT`, and `UNLICENSE`.
- [zoxide](https://github.com/ajeetdsouza/zoxide/blob/main/LICENSE) is licensed under MIT. The bundled Windows ARM64 and x64 binaries are from [v0.10.0-pr1277](https://github.com/shiva9ro/zoxide/releases/tag/v0.10.0-pr1277), which includes shiva9ro's UNC support changes. `Tools/<CPU>/zoxide/` includes `LICENSE` and `SOURCE.txt`.

## App icon

The blue folder icon was generated with AI during development and is covered by MIT to the extent the project can license it. The terms of the generation service and its inputs were not independently verified.
