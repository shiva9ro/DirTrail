# SMB search cancellation

English | [日本語](smb-search-cancellation.ja.md)

This historical investigation identified a code path and did not reproduce its duration on a physical SMB connection.

When an SMB directory enumeration stalls, cancelling can release the UI while the synchronous `MoveNext()` continues. In the recorded implementation it could still hold the shared `SearchGate`, delaying the next local search. See `Services/FileSearch.Coordinator.cs`.

If reproduced, record share connectivity and the delay between cancellation and the next local search starting. Any change should respect the combined maximum of 12 slots and count blocked native work until it ends.
