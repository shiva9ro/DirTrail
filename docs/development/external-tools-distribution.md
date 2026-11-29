# External tool distribution study

English | [日本語](external-tools-distribution.ja.md)

This November 1, 2026 study considered unpacking tools into a per-user directory outside WindowsApps. See the current [distribution procedure](distribution.md) and [search guide](../user/search.md).

Preserve the notices for ripgrep (MIT or Unlicense), Office Oxide (MIT or Apache-2.0), and zoxide (MIT). The Poppler study considered keeping the executable, DLLs, and data together and running it in a separate process. Its distribution-specific source and DLL audit was still pending. Pin the source URL, version, and checksum for automated downloads.

For the UNC-enabled zoxide fork, the study recommended tracking upstream and [PR #1277](https://github.com/ajeetdsouza/zoxide/pull/1277) commits, documenting reproducible builds, and publishing x64 and ARM64 binaries with notices and SHA-256. See the current distribution guide for what actually ships.
