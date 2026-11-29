# Drag and drop with UAC disabled

English | [日本語](drag-drop-uac.ja.md)

During development, a disabled-UAC environment produced a prohibited cursor when dragging from Explorer to DirTrail. Files also showed an issue in that environment, while EdenExplorer and Waydir were reported to work. These observations describe the tested versions. Elevated launch, administrator group membership, and UAC disabled through `EnableLUA=0` describe different conditions.

DirTrail switched inbound drag and drop to native OLE `IDropTarget`. A separate outbound issue required an extra click after releasing the drag button. A dedicated STA experiment stalled on a physical machine and was withdrawn. The later implementation separated pane-to-pane dragging from outbound OLE and moved physical button-state monitoring to another thread.

- `Services/OleFileReceiver.cs` registers the inbound window target.
- `Views/FilePane.NativeDrop.cs` resolves the target within a pane.
- `MainWindow.LocalDrag.cs` handles internal dragging and transition to outbound OLE.
- `Services/OleFileSender.cs` implements the outbound OLE operation.
- `Services/OleDragInputBridge.cs` bridges physical input during outbound drag.
- `Services/DropOperationPolicy.cs` determines copy or move.

Record the application and Windows versions, UAC setting, and process privilege when retesting. Test Explorer-to-DirTrail, DirTrail-to-Explorer, and pane-to-pane separately. The original investigation also records where the Files fork work diverged.
