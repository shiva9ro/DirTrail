# Search and history navigation

English | [日本語](search.ja.md)

## Filter the list or search a folder

| Operation | How to open it | Scope |
|---|---|---|
| Filter | Use the filter next to the address bar or press **Ctrl+F**. | Names in the current list. |
| Search | Use the toolbar search button or press **Ctrl+Shift+F**. | The chosen folder. Search matches names by default. Enable file content search to match names or contents. |

| Search target | What matches |
|---|---|
| All | Files and folders. Content, file type, and extension criteria apply to files. |
| Files only | File names or contents. |
| Folders only | Folder names. |

Including subfolders is a separate option. Only matching items of the chosen target count toward the result limit.

### Run a search

1. Open the folder to search and press **Ctrl+Shift+F**.
2. Check the folder displayed in the search window and enter a name or text. Enable the subfolders option to search deeper.
3. Enable content search to look inside files. Use search options to filter by type or extension.
4. Start the search. Results appear as matches are found, and you can export them to CSV.

Use the option to set the scope to the active folder, then start the search again. Local and network search options are saved separately. Closing the search window preserves its state while DirTrail is running.

## Formats supported by content search

| What to find | How to search |
|---|---|
| File and folder names | Enter a query and search by name. |
| Text, CSV, Office, and PDF contents | Enable content search. The required tools are bundled. |
| Image-only PDFs | OCR is unavailable. |

Searching contents on a network share increases network traffic. Narrow the folder or file types to reduce the scope.

## Search progress and parallelism

In Search settings, choose parallelism for local folders and network shares separately, along with the initial allocation for text search.

| Parallelism | Favor documents (default) | Favor text |
|---|---|---|
| 4 | Text 1 + enumeration, Office, and PDF 3 | Text 2 + enumeration, Office, and PDF 2 |
| 8 | Text 3 + enumeration, Office, and PDF 5 | Text 5 + enumeration, Office, and PDF 3 |
| 12 (default) | Text 4 + enumeration, Office, and PDF 8 | Text 8 + enumeration, Office, and PDF 4 |

Name-only searches use the configured slots for enumeration. Office- and PDF-only content searches share the slots between enumeration and document processing. Once text search finishes, remaining work can use its slots. Results appear as matches are found, and searches run one at a time.

During a search, DirTrail shows elapsed time, folders and files checked, Office and PDF files processed, and text search status. Document counts include files that failed to load. You can stop the search in the search window and adjust the Office and PDF read timeout in Search settings.

Regular expressions for content searches match one line at a time. Text search and Office/PDF search support somewhat different syntax. Check the expression if an error occurs.

## Content exclusions and encoding

The excluded extensions setting skips specified files such as images, audio, video, executables, and archives without opening them. Restore the defaults or clear the setting to disable exclusions by extension. This setting leaves name search unaffected and applies independently of the extension filter in the search window.

Files with no extension, custom extensions, and `dat`, `log`, `tmp`, `bak`, and `svg` are included by default. DirTrail detects UTF-16 text when the file starts with a byte order mark (BOM). There is no option to specify an encoding for UTF-16 without a BOM.

Check the failure count in the search results for files that could not be read. For details, open the diagnostics settings and use the option to close Settings and open the log folder.

## Navigate with z and zi

Enter these commands in the DirTrail address bar. Distribution packages include a version of zoxide with UNC support.

| Example | Action |
|---|---|
| `z data` | Finds a matching folder in history and opens it in the active pane. |
| `zi` | Lists folders from zoxide history. |
| `zi data` | Opens the list with `data` already applied as a filter. |

`zi` matches case-insensitively anywhere in the path. For example, `data` also matches an `AppData` parent folder. Use **↑ / ↓** to select a result and **Enter** to open it, or double-click it. Press **Esc** to close the list.

- **`23 / 275`** means 23 of 275 unique entries loaded from zoxide match the current filter. The sidebar also includes DirTrail's own history, so its count may differ.
- **`0.5` or `4.0`** at the left of a result is its zoxide score, which reflects visit frequency and recency. Filtering preserves zoxide's score order.

In Settings → History, the retention limit saves when the entry is committed. If lowering the limit would remove stored entries, DirTrail shows the number before deleting them. Cancel to keep the previous limit and history.

### Share history with PowerShell

In History settings, enable the option to navigate with z and share history with PowerShell. Eligible current folders and folders you subsequently visit in DirTrail are recorded in zoxide. DirTrail also shows zoxide entries in its history panel. Duplicate paths are merged, using DirTrail's own timestamps and visit counts.

`z` and `zi` run inside DirTrail without launching PowerShell. With the setting enabled, **open PowerShell from DirTrail** to initialize zoxide in that session and use the shared history. PowerShell's `zi` requires `fzf`. DirTrail's `zi` displays its own list.
