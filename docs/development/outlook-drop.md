# Drag and drop from Outlook

English | [日本語](outlook-drop.ja.md)

The November 9, 2026 investigation confirmed a single EML drop from new Outlook. The subsequent COM cleanup hardening was awaiting validation at the time. Classic Outlook, attachments, multiple messages, UNC, conflicts, and cancellation also required physical checks.

Regular CF_HDROP uses the existing file copy/move path. Asynchronous virtual-file support is checked with QueryInterface and GetAsyncMode. After StartOperation, the data object is marshaled to a separate STA, which reads FileGroupDescriptor and indexed FileContents, saves the materialized data, and finishes with EndOperation. Native-drop logs identify the result, effect, and HRESULT. IStorage preserves its structure; IStream and HGLOBAL are written in chunks.

Virtual files use copy semantics. Existing conflict and UNC handling applies. Failed extraction cleans up the staging folder before destination copy. Cancellation during copy can leave completed files. Redo can be unavailable after the virtual source is removed. The source's COM GetData call cannot be forcibly cancelled by this path.

```powershell
dotnet test ./tests/DirTrail.Tests/DirTrail.Tests.csproj -c Release --filter FullyQualifiedName~VirtualFileDropTests
```

The tests cover descriptors, names, indexed contents, size validation, failure propagation and IStorage. Check actual Outlook COM lifetimes on a physical desktop. Verify saved contents as well as normal Explorer drag and drop and internal pane transfers.
