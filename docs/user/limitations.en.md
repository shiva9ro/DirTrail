# Current limitations

[日本語](limitations.md) · English

| Area | Behavior and limitations |
|---|---|
| Platform | DirTrail targets Windows x64 and ARM64. |
| Content search | Image-only PDFs require OCR, which DirTrail does not provide. Extract ZIP archives before searching their contents. |
| Search state | Search state is retained while the app is running and is cleared when it exits. |
| Office preview | Shows extracted text without reproducing the layout of documents, spreadsheets, or slides. |
| Smartphones | Connect over USB, unlock the phone, and allow file transfer. Supported operations and speed vary by device and driver. |
| Opening phone files | DirTrail may open a temporary copy when direct access is unavailable. Changes to the temporary copy do not sync back to the phone automatically. |
| Deleting phone files | Deleted files bypass the Recycle Bin. Do not rely on undo. |
| Windows Properties | Opens the Windows Properties dialog. The Digital Signatures tab may be missing when launched from DirTrail. Large files on network shares may take longer to open. |
| Windows context menu extensions | Available commands vary by installed apps, selection, and CPU architecture. |
| Undo and redo | Available for supported file operations. Operations performed by external apps or on devices may be outside this scope. |

When reporting an issue, include the DirTrail version, steps to reproduce, and whether it happened on the PC, on a network share, or on a smartphone. See [how to find logs](getting-started.en.md#logs).
