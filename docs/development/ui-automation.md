# UI automation and accessibility

English | [日本語](ui-automation.ja.md)

## Contract

- Treat AutomationId as a GUI automation contract. Use English PascalCase for new fixed IDs and periods for hierarchy. Keep IDs language-independent and check existing tests before changing them.
- Use a SHA-256 path digest or an existing model identifier for dynamic IDs. Refresh identity and Name when an item is renamed or its container is recycled.
- Use human-readable, localized display or action names for AutomationProperties.Name. Locate controls by ID and test accessible labels through Name.
- Verify that IDs are exposed in the actual UIA tree. Fixed coordinates and WinApp CLI-generated selectors must never serve as persistent identifiers.

## Identifiers

| Component | ID or suffix |
| --- | --- |
| Window and shared commands | `SharedCommands`, `NewCommand`, `CutCommand`, `CopyCommand`, `PasteCommand`, `RenameCommand`, `DeleteCommand`, `CopyPathCommand`, `FolderPathCommand`, `CompareCommand`, `FolderAppCommand`, `SidebarCommand`, `PaneModeCommand`, `PreviewCommand`, `ViewCommand` |
| Sidebar layout | `SidebarSplitter` |
| View menu | `View.FullScreen` |
| Pane roots | `Pane.Left`, `Pane.Right` |
| Pane controls | `FileList`, `AddressCrumbs`, `EditAddress`, `AddressEditor`, `PaneTabs`, `BackButton`, `ForwardButton`, `ParentButton`, `RefreshButton`, `ToggleFilterButton`, `FilterBox`, `PaneStatus`, `SelectionStatus`, `LoadingIndicator`, `LocationWarning`, `LocationRetry` (shown while the location is unavailable or automatic refresh is paused), `ClosePaneButton`, `ResetTabs` (tab context menu, assigned when opened) |
| File rows | `Pane.Left.FileItem.{SHA256}`, `Pane.Right.FileItem.{SHA256}` |
| Places trees | `Sidebar.Places.Left`, `Sidebar.Places.Right`, `Sidebar.Places.Heading`, `Sidebar.Places.ToggleBranches` |
| Place items | `Sidebar.Places.Item.Home`, `Sidebar.Places.Item.PC`, `Sidebar.Places.Item.Favorites`, `Sidebar.Places.Item.Network`, `Sidebar.Places.Item.RecycleBin`, `Sidebar.Places.Item.{Kind}.{SHA256}` |
| History | `Sidebar.History.Tree`, `Sidebar.History.Heading`, `Sidebar.History.ToggleBranches`, `Sidebar.History.Menu`, `Sidebar.History.Search`, `Sidebar.History.Item.{SHA256}`, `Sidebar.History.Cleanup`, `Sidebar.History.CleanupDialog.{Status,Message,Confirm,Cancel}` |
| Status center | `StatusCenterButton`, `StatusCenter.Flyout`, `StatusCenter.Operations`, `StatusCenter.ClearCompleted` |
| Operation cards | `StatusCenter.Operation.{id:N}` |
| Operation card children | `Title`, `State`, `Summary`, `Progress`, `Details`, `ToggleDetails`, `Cancel`, `Dismiss` |

Prefix pane-control suffixes with `Pane.Left.` or `Pane.Right.`. Prefix operation-child suffixes with the operation's `StatusCenter.Operation.{id:N}.`. Shared command identifiers come from existing XAML names and are subject to live GUI verification. Independent UIA nodes for pane roots, TreeViews, the flyout StackPanel and card Borders remain unverified.

Encode the model path string as UTF-8, compute SHA-256, and format it as 64 uppercase hexadecimal characters. Different casing, UNC versus mapped drives, and ordinary versus extended-length path spellings produce different IDs when the input strings differ. Showing or hiding extensions can change Name and leaves the ID stable for an unchanged path. Calculate the expected ID independently of the production converter.

- The left row for `C:\Trial\日本語.txt` has ID `Pane.Left.FileItem.FF22111373BA3898FD54D99A8CAF3E6831998861A3B0EF18E266269943C4A03A`. The right row uses the same digest with `Pane.Right.FileItem.`.
- A favorite for that path uses `Sidebar.Places.Item.favorite.FF22111373BA3898FD54D99A8CAF3E6831998861A3B0EF18E266269943C4A03A` and history uses `Sidebar.History.Item.FF22111373BA3898FD54D99A8CAF3E6831998861A3B0EF18E266269943C4A03A`. The places `{Kind}` comes from the existing model. Built-in pathless sections use the fixed IDs in the table. Other sections use `Sidebar.Places.Item.Section.{SHA256}`, hashing the original section name. If multiple branches or panes contain the same kind and path, narrow the query by tree, branch and visibility and require a unique match.
- The State ID for GUID `00112233-4455-6677-8899-aabbccddeeff` is `StatusCenter.Operation.00112233445566778899aabbccddeeff.State`. The same operation keeps its GUID from active to completed.

## Settings autosave IDs

- `Settings.ExternalApp.`: `DisplayName`, `ExecutablePath`, `Arguments`, `Browse`, `CheckExecutable`, `Error`
- `Settings.History.`: `Limit`, `LimitError`, `TrimConfirmation`
- `Settings.UnsavedChanges`, `Settings.ResetConfirmation`

- `Settings.WindowsIntegration.FileDialogAutoShow`: automatic folder picker toggle; Ctrl+G works regardless of this setting.
- `FileDialogPicker.Root`, `FileDialogPicker.Query`, `FileDialogPicker.Results`, `FileDialogPicker.History`, `FileDialogPicker.Close`, `FileDialogPicker.Status`: unified picker; the Results list shows tabs until a query is entered, then all matching folders, including favorites. History is a separate list while the query is empty.

For each confirmation dialog, append `.Confirm` or `.Cancel` to its ID to locate the primary or close button. See [SET-001–020](settings-autosave-tests.ja.md).

## GUI operation and contract verification

On a host authorized to build, run the non-GUI contract suite with `dotnet test tests/DirTrail.Tests/DirTrail.Tests.csproj --filter FullyQualifiedName~AutomationContractTests`. It checks a fixed expected digest and path change notifications, and inspects the source contract for GUID formatting and stable pane IDs. This command builds the project.

The primary environment is Windows Home ARM64 with .NET 11, PowerShell 7.6.10 and WinApp CLI 0.8.0 ARM64. Use a dedicated interactive Windows profile and ensure launch does not redirect to another instance. Record the candidate executable, PID, HWND and CLI version. Check `winapp ui --help` and the relevant subcommand help for supported options, then save the window tree as JSON. Check app-owned popup windows as needed when inspecting flyouts.

Verify the target window and focus before acting. Record UIA Invoke and actual mouse or keyboard input as distinct action paths. Generated selectors are valid for the immediate operation. Reacquire them after expansion, redraw or navigation. Hidden and virtualized items may be absent. Scroll items into view before querying them.

Verify file operations independently using actual source and destination paths, types and content hashes. Store fixture data and evidence in separate directories. Closing the status center removes reviewed results through `OperationCenter.DismissDisplayed(_reviewedResults)` and clears the review set. Collect details, screenshots and UIA JSON before closing.

| Cases | Actions and pass criteria |
| --- | --- |
| UIA-001–003 | In dual-pane mode uniquely resolve both lists, tabs and primary buttons. Open each address editor with its EditAddress button and verify the matching AddressEditor receives focus. |
| UIA-004–008 | Use a Japanese filename with an extension and another file with the same name in a different directory. Compare Names and independently computed IDs, including both panes and before and after renaming. Change view and extension visibility. Scroll a long list down and back and verify realized rows have the correct IDs and Names with no stale values. |
| UIA-009–010 | Use the same folder in favorites, the regular branch, both places trees and history. Check IDs, Names and uniqueness within the intended scope after expanding, collapsing and scrolling. If only the internal ListControl appears, record exposed nodes and ancestry. |
| UIA-011–016 | Run two fixture operations. Open the flyout and inspect the list, Title, State and Summary. Expand Details, record its content, then collapse it. Record Progress and Cancel while their visibility conditions hold. Verify distinct GUIDs for different operations and one stable GUID across an active-to-completed transition. Record whether flyout and card parents appear. Mark conditions missed during capture as unverified. |
| UIA-017–020 | Switch pane modes with each side active, restart, and switch between Japanese and English. Verify stable IDs for visible controls, translated Names and continued access to existing shared commands. |

Record preconditions, target, actions, expected and actual results, evidence and Pass / Fail / Blocked / NotRun per case. If parent nodes are missing, try unique child IDs directly. Where a parent or tree ID is needed, investigate the peer, internal ListView and Control View before proposing a separate change. Choose the permanent home for GUI contract cases alongside the shared test infrastructure.

## Performance comparison

Reuse the [existing measurement procedure](speed-comparison.md) and `tests/New-SpeedComparison.ps1`. Use the same isolated profile conditions, ARM64 configuration, local fixtures of 1,000 and 10,000 entries, view, sort, grouping and window size. Compare the revision before UIA instrumentation to the candidate. Include the revision immediately before these additions to isolate their incremental cost when needed.

Exclude one warm-up. Alternate baseline-first and candidate-first for six measured runs per build. Report warm runs separately from genuinely matched cold runs. Fixture creation warms the cache. Measure normal use without a connected UIA client. If measuring an attached client separately, run the same actions on both builds.

Time initial navigation to first list display, a fixed scroll down and back with container reuse, navigation between the same folders, and refresh after the same change. Separate enumeration, list population and icon rendering. Record process working set, GC heap, allocations and per-generation collections over matched intervals. Record unavailable counters and why. Retain medians, individual runs, order, cache conditions and diagnostic settings. Defer optimizations such as digest caching until a regression is measured.

- `Settings.Page.WindowsIntegration.FirstControl`: combined folder registration and Explorer takeover toggle; for profiles without Windows registration, the same ID controls local-only takeover.
