# DirTrail

English | [日本語](README.ja.md)

DirTrail is a file manager for Windows. Switch between a single pane and two panes with independent tabs to work with files on your PC, network shares, and smartphones.

The source code is available on GitHub. Some operations still need testing across different Windows environments and connected devices.

## Development

DirTrail is built by shiva9ro and OpenAI Codex through requirements work, design, implementation, and testing on real devices.

## Features

- Single or dual panes, independent tabs, back and forward navigation, and a folder tree
- Copy, move, delete, undo and redo, and drag and drop with File Explorer
- Favorites, visit history, folder navigation with `z` and `zi`, and history sharing with PowerShell
- Details and icon views, image thumbnails, and a preview pane that follows the selection
- Search by name or within Office, PDF, and text files, with regular expressions and CSV export
- Bulk rename, Recycle Bin, and Windows context menu extensions
- Browse, transfer, and open files on phones connected over MTP

## Getting started

- [Installation and basic operations](docs/user/getting-started.en.md)
- [Search and history navigation](docs/user/search.en.md)
- [Current limitations](docs/user/limitations.en.md)
- [Privacy policy](PRIVACY.md#dirtrail-privacy-policy)
- [Build and test (Japanese)](docs/development/getting-started.md)
- [Documentation](docs/README.en.md)

The first Microsoft Store submission is in preparation. Until DirTrail is available in the Store, build it from source or use a package supplied by the developer.

## Requirements and limitations

DirTrail is built for Windows with C#, .NET 11, and WinUI 3. Distribution MSIX bundles target x64 and ARM64. The minimum Windows version declared by the project does not guarantee compatibility with every environment.

Distribution packages include OfficeOxide and PdfOxide for Office and PDF content search, and ripgrep for files such as TXT and CSV. Name search enumerates folders using standard .NET APIs without using the Windows Search index.

Unlock your smartphone and allow file transfer before browsing it. MTP differs from a drive-letter file system, so speed and available operations depend on the device and driver. Office previews show extracted text without reproducing the document layout.

## Reporting issues

Include the app and Windows versions, architecture (x64 or ARM64), steps to reproduce, and whether the issue occurred locally, over UNC, or on an MTP device. Check logs for personal information, organization names, and network share paths before posting them.

## License

DirTrail is licensed under the [MIT License](LICENSE). See the [third-party notices](THIRD-PARTY-NOTICES.en.md) for the terms of dependencies and bundled tools.
