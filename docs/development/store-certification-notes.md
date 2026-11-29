# Microsoft Store certification notes

English | [日本語](store-certification-notes.ja.md)

After uploading the package, explain the use of `runFullTrust` and `unvirtualizedResources` under Submission options in Partner Center. Provide the verification steps in the certification notes. [Microsoft Learn](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/app-capability-declarations#restricted-capability-approval-process)

## `runFullTrust` usage

DirTrail is a packaged WinUI 3 desktop file manager. `runFullTrust` lets it run as a desktop process with the signed-in user's permissions. It uses Windows file and Shell APIs to browse and manage files on local drives and network shares, access portable devices, exchange files with File Explorer through drag and drop, and integrate with the Explorer context menu. It also launches bundled helper processes for local content search. These operations use the current user's Windows permissions.

## `unvirtualizedResources` usage

DirTrail offers an optional setting named **Open folders in DirTrail**. When the user turns it on, Windows folder-open actions covered by the registration can open the requested folder in DirTrail. Windows Explorer runs outside the MSIX package, so it needs to see the per-user folder commands in the Windows registry.

The manifest excludes `HKEY_CURRENT_USER\Software\Classes\Directory\shell` from registry write virtualization. The feature saves the previous settings and writes the default verb and the default and `DelegateExecute` values under `open\command` and `explore\command`. It uses the current user's registry and requires no elevation. Turning the setting off restores the saved values that DirTrail still owns.

When the user enables the setting, DirTrail places a launcher and recovery data under `%LOCALAPPDATA%\DirTrail\ShellIntegration`. If the user uninstalls DirTrail while the setting is enabled, the next folder-open action that invokes the launcher triggers recovery. The launcher checks that the package is absent, restores the applicable folder registration values and opens the requested folder in Windows Explorer. After successful recovery, a bundled PowerShell script attempts to remove the launcher and recovery files from that directory.

## Certification steps

1. On Windows 11, install DirTrail and open **Settings → Windows integration**. Turn on **Open folders in DirTrail**. Open a folder outside DirTrail and verify that it opens in a DirTrail tab.
2. Turn the setting off and open another folder the same way. Verify that the previous folder-opening behavior has been restored.
3. Turn the setting on again, then uninstall DirTrail. Open a folder through the same Windows folder action and verify that it opens in Windows Explorer. Open it again to confirm that folder opening continues to work after recovery.
