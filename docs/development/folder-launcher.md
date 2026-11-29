# Folder launcher and uninstall recovery

English | [日本語](folder-launcher.ja.md)

Enabling the default folder handler in the MSIX app installs the native launcher and recovery data in `%LOCALAPPDATA%\DirTrail\ShellIntegration`. Registration changes only the per-user Directory shell default verb and the command and DelegateExecute values for open and explore. Existing backup data is migrated.

The launcher activates a registered package and sends the folder to a new tab. If it verifies that the package is absent, it restores values still owned by DirTrail and opens Explorer. Query or activation failures use Explorer without rewriting registration. Corrupt or failed recovery data is retained. After successful recovery the cleanup script waits up to 60 seconds for the specific launcher process and removes only dedicated files if the package and commands have not reappeared.

The launcher is bundled by `Build-ShellCommand.ps1` for the matching architecture and uses a statically linked CRT. See [Store certification notes](store-certification-notes.md) for the uninstall scenario. Test activation from exited, minimized and background states, disabled execution aliases, uninstall recovery, and reinstall followed by disabling integration. Test temporary-key registration with `Test-ShellRegistrationToggles.ps1` and native recovery logic with `Native/FolderLauncher/SelfTest.vcxproj`.
