# Per-tab folder loading

English | [日本語](tab-loading.ja.md)

Tabs hold separate paths, history, entries and read requests. Switching tabs does not cancel a read. Navigating within a tab or closing it cancels obsolete requests and prevents stale results from reaching the UI. Inactive tabs can keep completed data without rendering or loading thumbnails. Restored inactive tabs load when selected. Returning to a loaded tab presents its data and checks for changes. Moving to the tray stops reads and releases the list cache.

UNC enumeration has four slots separate from local enumeration. A timed-out native call holds its slot until it returns. Mapped drive letters are outside this UNC-path classification.

Test switching away from an unreachable UNC tab, returning without restarting the read, F5 retry, closing and reopening while loading, Home tree expansion, and inline create/rename behavior. `TabDirectoryReadTests` covers request ownership and lifecycle, while `Test-DirectoryWork.ps1` covers isolation, cancellation, and native slot retention.

## Reset tabs and scroll positions

The tab context-menu Reset tabs action creates one Home tab (the same user profile directory as Add tab), selects it, then retires all previous tabs in that pane without navigating through them. The most recently active retired tab is reopened first with Ctrl+Shift+T. Existing closed-tab history and the other pane remain intact. The final tab set is saved through the existing session mechanism.

Each tab keeps in-memory vertical offsets per folder and view mode. A first visit starts at the top; returning by Back, Forward, Up, breadcrumb or address restores the saved offset, clamped to the new scrollable range after layout. Tab transfers copy the offsets; tab reopen, recycle-bin return and tray resume reuse them. Placeholders and partial reads must not overwrite another folder's saved offset. Restart persistence, sort/filter semantics and changing view modes are unchanged. Delayed restoration is guarded by the active tab, navigation version, folder and view; user input takes priority. Detailed logging records `scroll-detail` restore attempts, not every scroll.

Run `pwsh -File tests/Invoke-Tests.ps1 -GuiTest TabScroll` after installing the new build on an unlocked desktop. The test uses a private fixture, checks UIA vertical scroll percent and visible row in Details, List and Medium icons, tests Back/Forward/Up/Refresh, tab switch and reopen, and verifies one Home tab plus the other pane's unchanged address/count. Verify the actual WinUI menu and scroll pattern exposure on the first live run. Also manually check breadcrumb/address revisits, tray resume, recycle-bin return, one/two panes, large/extra-large icons, grouped lists, UNC/MTP and cross-pane tab transfers; those directions/environments are not covered by this automated scenario.
