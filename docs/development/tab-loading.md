# Per-tab folder loading

English | [日本語](tab-loading.ja.md)

Tabs hold separate paths, history, entries and read requests. Switching tabs does not cancel a read. Navigating within a tab or closing it cancels obsolete requests and prevents stale results from reaching the UI. Inactive tabs can keep completed data without rendering or loading thumbnails. Restored inactive tabs load when selected. Returning to a loaded tab presents its data and checks for changes. Moving to the tray stops reads and releases the list cache.

UNC enumeration has four slots separate from local enumeration. A timed-out native call holds its slot until it returns. Mapped drive letters are outside this UNC-path classification.

Test switching away from an unreachable UNC tab, returning without restarting the read, F5 retry, closing and reopening while loading, Home tree expansion, and inline create/rename behavior. `TabDirectoryReadTests` covers request ownership and lifecycle, while `Test-DirectoryWork.ps1` covers isolation, cancellation, and native slot retention.
