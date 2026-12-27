# DirTrail - Codex Project Instructions

## Project overview

DirTrail is a Windows file manager developed in C#,
.NET 11 and WinUI 3.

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

- C# and .NET 11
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

See [the drag-and-drop investigation](docs/development/drag-drop-uac.md)
for the history of Explorer interoperability with UAC disabled.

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
2. Record the expected and observed behavior, reproduction conditions, and
   existing evidence. Trace the affected path from the user action to its result.
3. Review relevant reference code and prior incident notes in `docs/issues` and
   `docs/development`.
4. Choose a small, testable change based on the evidence. If the failing stage
   or bottleneck is unclear, reproduce it first or propose targeted diagnostics.
5. Present the exact changes for approval before editing any project file.
   List the proposed changes to behavior, appearance, settings and diagnostics.
   State which existing behavior the change will preserve when it is relevant to
   the request.
6. Wait for explicit approval of that list. Implement only the approved changes.
   If another change is needed, explain its purpose and user-visible effect and
   get separate approval before editing it.
7. Run applicable automated checks. Builds are not required by default because
   they repeatedly fail in this agent environment. Run a build only when the
   user explicitly requests it; approval to implement changes does not authorize
   a build. This also applies to builds triggered by test scripts or test runners.
   Prefer checks that do not build, and report any build-dependent checks as not
   run. Do not request build approval or retry a build unless the user asks.
8. Compare your actual diff with the approved list before reporting completion.
   Remove any unapproved changes you introduced and preserve all existing user
   changes.
9. Report results and any remaining physical test requirements.

Investigation and design requests are read-only. Approval of an outcome or
design covers the specific changes described to the user. Changes to control
layout, alignment, labels, defaults, settings, or existing workflows require
explicit approval when they fall outside that description.

Do not delete or reset existing work.
Do not overwrite user changes.
Do not make git commits unless explicitly requested.

Use PowerShell 7 for Windows commands.
Prefer rg for source searching.

Keep temporary investigation files and logs under Downloads.
Keep durable project documentation under the project repository.

Do not use Jupyter notebooks for project workflows.

### Agent limitations and user-assisted diagnostics

- Disclose environment, permission, UI automation, or reproduction limitations as
  soon as they affect the task. Do not imply that an unavailable or unverified
  operation was completed.
- If a short user action (opening a window, focusing a control, running a command,
  or supplying a log) can resolve a blocker more efficiently than agent-side
  attempts, ask the user immediately. Specify exactly what to do, what will be
  checked, and when they should perform the action. Observe the result before
  asking them to repeat it.
- After a failed attempt, use the evidence to identify the cause. If the cause
  cannot be established in the agent environment, stop speculative edits and
  repeated build/test cycles. Request the smallest necessary user-assisted
  observation instead of designing an elaborate diagnostic workflow by default.
- Minimize both the user's time and agent/tool cost. Distinguish product defects
  from test-harness and environment failures. User assistance during diagnosis
  must not replace or weaken the fully automated regression test itself.

### GUI automation and accessibility

- Treat testability as part of product quality. Consider GUI automation and
  accessibility when adding controls or workflows.
- Follow the [UI automation contract](docs/development/ui-automation.md) and
  check existing tests when changing an AutomationId.
- Add regression coverage for fixes where practical.
- Verify actual results independently of test or application success flags.
  Report unrun and blocked checks separately from passed checks.
- Exercise normal production paths. Avoid bypasses added solely for tests.

### Diagnostics and performance

- Reuse existing logs when they identify the failing stage. Add targeted logs
  when needed to distinguish request, acceptance, progress, and actual outcome.
  Include a correlation ID where events overlap, the stage, elapsed time, and
  any error or HRESULT. Keep high-volume tracing opt-in or sampled, especially
  on hot paths.
- For performance changes, measure the current behavior before choosing the
  fix. Start with a short run, then test a representative size and environment.
  Compare old and new with the same input and success criteria, record cache
  conditions and execution order, and distinguish end-to-end from stage times.
  Keep partial results when a run stops. Use
  [speed-comparison.md](docs/development/speed-comparison.md) for existing
  comparison procedures.
- Before changing a fixed delay, timeout, or concurrency limit, establish what
  it protects and measure its impact. If the target environment is unavailable,
  report the gap and label any expected improvement as unverified.

## Reporting

Respond in Japanese.

Keep responses technical, concise and precise.

Distinguish:
- Confirmed implementation facts
- Hypotheses
- Changes made
- Build/test results
- Remaining risks

Report build, automated tests, and real-environment checks separately. Claim
GUI success only after validation in the actual Windows environment. For
file operations, verify the resulting files or state at the destination, as
applicable. An accepted drop or a finished worker alone does not establish
transfer success. Record untested directions and environments explicitly.
See [release-testing.md](docs/development/release-testing.md).

Proceed with read-only investigation and work within the approved scope.
Follow the approval steps above for any project edits. Ask for approval
before security-sensitive system modifications.
