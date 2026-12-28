# Installation and basic operations

English | [日本語](getting-started.ja.md)

## Installation

### Microsoft Store

Install DirTrail from Microsoft Store. Then search for **DirTrail** in the Windows Start menu and open it.

### Installer files from your distributor

1. Open the folder containing the distribution files and find `Install-DirTrail.cmd`. Windows may display it as **Install-DirTrail** when extensions are hidden.
2. For an update, wait for active copies and moves to finish, then close the DirTrail window. Double-click `Install-DirTrail.cmd` without choosing **Run as administrator**.
3. If the publisher's certificate is missing, Windows prompts you. If you trust the distributor, follow the prompt to allow certificate registration. The installer registers the certificate and installs the app.
4. DirTrail opens when installation completes. If it does not, search for **DirTrail** in the Start menu.

## Basic operations

A pane is a list of files and folders. In dual-pane mode, each pane can display a different folder.

| Task | How to do it |
|---|---|
| Open the manual | Press **F1** or use the user manual link under app information in Settings. |
| Identify the active pane | The border marks the active pane. Toolbar actions apply to that pane. |
| Switch pane modes | Use the toolbar to switch between one and two panes. |
| Open home in a new tab | Press **Ctrl+T** to open your Windows user folder (for example, `C:\Users\name`) in the active pane, or select **+** in the pane where you want the new tab. |
| Open the same folder in another tab | Right-click the tab header and select **Duplicate tab**. |
| Reopen a closed tab | Press **Ctrl+Shift+T** in the original pane or use the reopen command in the tab context menu. |
| Enter a path | Select the edit button in the address bar. |
| Filter the current list | Press **Ctrl+F** to filter displayed items by name. |
| Search a folder | Press **Ctrl+Shift+F**. See [Search](search.md). |
| Open the preview pane | Use the preview button on the toolbar. The pane follows the selection. Drag its divider to resize it. |
| View thumbnails | Select medium, large, or extra-large icons. Items without thumbnails show their file type icons. |

Preview is hidden on first use. DirTrail saves its visibility and width. In a narrow window, DirTrail temporarily hides the preview to leave room for the list.

## File operations

| Action | Shortcut or control | Details |
|---|---|---|
| Copy, cut, paste | **Ctrl+C**, **Ctrl+X**, **Ctrl+V** | Applies to the selection. |
| Undo and redo | **Ctrl+Z**, **Ctrl+Y** | Reverses or repeats supported file operations. |
| Rename | **F2** | Select multiple items to use bulk rename. |
| Delete | **Delete** / **Ctrl+D** | Delete selected items. DirTrail prompts when an item cannot be recycled. |
| Permanent delete | **Shift+Delete** | Confirm deletion without using the Recycle Bin. Permanently deleted items cannot be restored from the Recycle Bin. |
| Focus region | **F6** / **Shift+F6** | Cycle forward or backward through the file list, places, history, address and toolbar without changing the active pane. |
| Sidebar | **Ctrl+B** / sidebar toolbar button | Show or hide the sidebar. Visibility and the saved width are retained across restarts. |
| Full screen | **F11** / View menu | Show or hide full screen. The prior window position, size and maximized state are restored when leaving full screen or restarting. |
| Create an item | **New** on the toolbar | Create folders, shortcuts, text files, or Excel, Word, and PowerPoint files. Change the order in the context menu settings. |
| Check progress and results | Open the operation status panel from the toolbar | View pending operations, progress, results, and errors. A cancel button appears for operations that can be stopped. Items already processed may remain. |
| Resolve copy or move name conflicts | Choose replace, skip, or cancel in the prompt | Some conflicts appear in the operation results. |

### Compare the two panes

Open the folders in dual-pane mode and use the toolbar command to compare the displayed items. DirTrail compares names and, for files, sizes and modification times, allowing a two-second difference in timestamps. Use the toolbar command to select differences in both panes. This selects items present on only one side and same-named items with different metadata. Comparison covers the displayed folder level. To compare file contents, check them separately.

## Favorites and history

Open favorites and visit history on the left. You can also use `z` and `zi` in the address bar. See [Search and history navigation](search.md).

### Exchange favorites with File Explorer

In the Favorites settings, import folders from File Explorer Quick Access. Use the option to add favorites to File Explorer to select which DirTrail favorites to add.

## Context menu and Windows integration

### Customize the DirTrail context menu

Open the context menu settings to configure the following.

- **Windows 11 app extensions.** Select the extensions you want to show and change their order. To discover more, select relevant files or folders in a pane and use the option to add modern menu candidates from the current selection.
- **Pinned Windows actions.** Select relevant files or folders and use the option to add actions from the selection. Pinned actions appear in the context menu. You can rename, reorder, or unpin them in Settings.

Enable the classic Windows menu option to open the Windows menu directly from the top level of DirTrail's context menu.

### Open folders in DirTrail from File Explorer

In the Windows integration settings, enable the option to show **Open in DirTrail** in the context menu. Right-click a folder in File Explorer and choose that command. Enable **Open folders in DirTrail** on the same page to register folders and the Recycle Bin and enable early and window takeover while DirTrail is running. Turning it off restores the previous registration and stops takeover.

### Open DirTrail with Win+E (PowerToys)

To open DirTrail with Win+E, enable Keyboard Manager in Microsoft PowerToys, open **Remap a shortcut**, add Win+E, select **Run Program**, and save the program path `%LOCALAPPDATA%\Microsoft\WindowsApps\DirTrail.exe` (expand LocalAppData to the current user's path). Enable the DirTrail.exe app execution alias in Windows settings. The shortcut works while PowerToys is running; delete the mapping in PowerToys to restore the Windows behavior.

## Close or exit

By default, closing the window with **×** leaves DirTrail running in the background. To exit, right-click the DirTrail icon in the taskbar notification area and select **Exit**. If the icon is hidden, expand the hidden icons area. You can change this behavior in the startup settings.

## Network shares and smartphones

To open a network share, select the address bar edit button, enter a path such as `\\server\share`, and press **Enter**. Windows must be able to connect to the share and your account must have access.

After connecting a smartphone over USB, unlock it and allow file transfer. Detected devices appear under **PC** in the sidebar. DirTrail may open a temporary copy if it cannot open a file directly. Changes to that copy do not sync back to the device automatically.

## Logs

When reporting an issue, open the diagnostics settings and use the option to close Settings and open the log folder. Review the log before sharing it, as it may contain folder paths and file names.

See [Current limitations](limitations.md) for supported operations and known limitations.

## Open the current folder in an external app

The toolbar can open the active pane's folder in one configured external app. The default is **VS Code**, detected automatically when installed normally. Select **Open in VS Code** to open the active folder.

To use another app, set its display name and executable path (.exe) in the external app settings. The toolbar button uses that display name. For portable VS Code, enter the full path to `Code.exe`.

The display name, executable and launch arguments save together when you leave their section or close Settings. Selecting an executable also saves the group after validation.

Usually you can leave launch arguments blank. If you need extra options, enter arguments such as `--new-window {folder}`. DirTrail replaces `{folder}` with the current folder path.
