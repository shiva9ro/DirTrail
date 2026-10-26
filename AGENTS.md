# DirTrail - Codex Project Instructions

## Project overview

DirTrail is a Windows file manager developed in C#,
.NET 8 and WinUI 3.

This is an existing project. Continue development from its current
implementation. Do not recreate the application from scratch.

The objective is a fast, modern, native Windows file manager with
reliable Explorer interoperability.

## Workspace

Main project:
このリポジトリのルート（DirTrail.slnx / DirTrail.csprojがある場所）

Reference repositories (read-only):
- ..\EdenExplorer
- ..\Waydir-source
- ..\Files

Verify the actual directory names before using these paths.

Reference repositories must not be modified, committed into this
project, or added as project dependencies without explicit approval.

## Technical requirements

- C# and .NET 10
- WinUI 3 / Windows App SDK
- Windows ARM64 compatibility
- Modern, responsive dark-themed UI
- Independent dual-pane navigation
- Local and UNC network paths
- Reliable Windows Explorer interoperability
- Native Windows file operations when appropriate
- Asynchronous operations to avoid blocking the UI

## Functional goals

- Independent left and right file panes
- Address bar and navigation history
- Back, forward, up and mouse side-button navigation
- Multiple selection and keyboard shortcuts
- Copy, move, rename, delete and related file operations
- Tabs, bookmarks and recent locations
- Explorer-compatible bidirectional drag and drop
- Windows 11 context menu and Shell integration
- Fast file search and fuzzy directory-history search
- Robust UNC error handling and network timeouts

Do not assume these features are already implemented.
Inspect the source and distinguish completed, partial and missing work.

## Drag and drop

Drag and drop is the highest-priority technical issue.

Previously, the WinUI 3 implementation failed to receive drops
from Windows Explorer in some configurations, including systems
where EnableLUA=0.

RegisterDragDrop reportedly succeeded in prior experiments, but
DragEnter and Drop were not delivered as expected.

EdenExplorer and Waydir have demonstrated working bidirectional
Explorer drag and drop in the relevant environment.

Before changing the current implementation:

1. Inspect the existing DirTrail drag/drop code.
2. Inspect the actual implementations in EdenExplorer, Waydir
   and Files.
3. Trace both drag source and drop target implementations.
4. Check OLE/COM, HWND ownership, STA, IDataObject,
   IDropTarget, IDropSource and data formats as applicable.
5. Investigate possible conflicts with WinUI 3 drag/drop.
6. Separate verified facts from hypotheses.
7. Propose the smallest testable solution.

A successful build is not proof of working drag and drop.
Physical Explorer interoperability requires user validation.

Do not modify UAC, EnableLUA, registry policies or security
settings during investigation or testing.

## Windows Shell integration

Support ordinary Windows file operations and the modern Windows 11
Shell context menu where technically feasible.

Pay particular attention to IExplorerCommand and packaged
Shell extensions, including Sparse Package registrations.

Do not assume traditional IContextMenu integration provides
complete Windows 11 context menu compatibility.

OfficePDFBinder and Ssb2FileTransfer are existing applications.
Prefer their existing supported integration interfaces.
Do not modify these external applications without explicit approval.

## Reference source policy

The three reference repositories are research material, not
drop-in dependencies.

Search relevant implementations using rg before reading
large directories or files.

When recommending an approach, identify concrete file paths,
symbols and call chains from the reference source.

Check the applicable license before copying or adapting code.
Prefer implementing the required behavior with the existing
DirTrail architecture.

Avoid introducing additional executables, native DLLs or
helper projects unless a clear technical need is demonstrated.

## Development workflow

1. Inspect git status and the existing implementation.
2. Identify the actual problem and its reproducible conditions.
3. Review relevant reference code.
4. Choose a small, testable change.
5. Implement the change without unrelated refactoring.
6. Build and run applicable automated checks.
7. Review the diff for unintended modifications.
8. Report results and any remaining physical test requirements.

Do not delete or reset existing work.
Do not overwrite user changes.
Do not make git commits unless explicitly requested.

Use PowerShell 7 for Windows commands.
Prefer rg for source searching.

Keep temporary investigation files and logs under Downloads.
Keep durable project documentation under the project repository.

Do not use Jupyter notebooks for project workflows.

## Reporting

Respond in Japanese.

Keep responses technical, concise and precise.

Distinguish:
- Confirmed implementation facts
- Hypotheses
- Changes made
- Build/test results
- Remaining risks

Do not claim success for GUI functionality that has not been
validated in the actual Windows environment.

When the next technical step is clear, proceed without unnecessary
clarification. Ask for approval before substantial architectural
changes or security-sensitive system modifications.