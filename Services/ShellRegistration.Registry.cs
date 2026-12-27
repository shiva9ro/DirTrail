using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Microsoft.Win32;

namespace DirTrail.Services;

internal static partial class ShellRegistration
{
    private sealed record RegistryChange(string Path, string Name, SavedValue Value, bool DeleteKey = false);

    private static string RenderRegistryChanges(string sid, IReadOnlyList<RegistryChange> changes)
    {
        var script = new StringBuilder("Windows Registry Editor Version 5.00\r\n\r\n");
        foreach (var change in changes)
        {
            script.Append(change.DeleteKey ? "[-HKEY_USERS\\" : "[HKEY_USERS\\")
                .Append(sid).Append('\\').Append(change.Path).Append("]\r\n");
            if (!change.DeleteKey)
            {
                script.Append(change.Name == "" ? "@" : "\"" + change.Name + "\"").Append('=');
                if (!change.Value.Present)
                    script.Append('-');
                else
                {
                    // Use UTF-16 hex to preserve quotes, backslashes, and the original value type.
                    byte[] data = Encoding.Unicode.GetBytes((change.Value.Text ?? "") + '\0');
                    string type = change.Value.Kind == RegistryValueKind.ExpandString ? "2" : "1";
                    script.Append("hex(").Append(type).Append("):")
                        .Append(BitConverter.ToString(data).Replace('-', ','));
                }
                script.Append("\r\n");
            }
            script.Append("\r\n");
        }
        return script.ToString();
    }

    private static void ApplyRegistryChanges(IReadOnlyList<RegistryChange> changes, bool installLauncher = false)
    {
        if (changes.Count == 0) { if (installLauncher) InstallLauncherAndImport(null); return; }
        using var identity = WindowsIdentity.GetCurrent();
        string sid = identity.User?.Value ?? throw new InvalidOperationException("現在のユーザーを確認できません。");
        string path = Path.Combine(IntegrationDirectory, "registration-" + Guid.NewGuid().ToString("N") + ".reg");
        Directory.CreateDirectory(IntegrationDirectory);
        try
        {
            // Target the initiating user's actual hive, outside the package's registry view.
            File.WriteAllText(path, RenderRegistryChanges(sid, changes), Encoding.Unicode);
            if (installLauncher) InstallLauncherAndImport(path);
            else RunRegistryImport(path);
        }
        finally
        {
            try { File.Delete(path); }
            catch (IOException ex) { AppLog.Write("shell-registration", "registry import cleanup deferred: " + ex.Message); }
            catch (UnauthorizedAccessException ex) { AppLog.Write("shell-registration", "registry import cleanup deferred: " + ex.Message); }
        }
    }

    private static void RunRegistryImport(string path)
    {
        var command = new StringBuilder("$ErrorActionPreference = 'Stop'; ");
        AppendRegistryImport(command, PhysicalFilePath(path));
        RunExternalRegistrationCommand(command.ToString(), "restore");
    }

    private static readonly string[] LauncherFiles = [
        "Cleanup-FolderLauncher.ps1", "DirTrail.FolderLauncher.exe", "recovery.bin",
        "shell-registration.json", "shell-open-backup.json"
    ];

    private static void InstallLauncherAndImport(string? path)
    {
        // The package can see redirected writes that the external registry importer cannot.
        // Resolve each source by handle and place it at the path that Explorer will use.
        var command = new StringBuilder("$ErrorActionPreference = 'Stop'; ");
        string directory = PowerShellLiteral(IntegrationDirectory);
        command.Append($"[void][IO.Directory]::CreateDirectory({directory}); ");
        foreach (string name in LauncherFiles)
        {
            string target = Path.Combine(IntegrationDirectory, name);
            string source = PhysicalFilePath(target);
            if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase)) continue;
            string temporary = PowerShellLiteral(target + "." + Guid.NewGuid().ToString("N") + ".tmp");
            string destination = PowerShellLiteral(target);
            command.Append($"try {{ [IO.File]::Copy({PowerShellLiteral(source)}, {temporary}); ")
                .Append($"if ([IO.File]::Exists({destination})) {{ [IO.File]::Replace({temporary}, {destination}, [NullString]::Value) }} ")
                .Append($"else {{ [IO.File]::Move({temporary}, {destination}) }} }} finally {{ [IO.File]::Delete({temporary}) }}; ");
        }
        if (path is not null)
        {
            string importPath = PhysicalFilePath(path);
            AppLog.Write("shell-registration", $"install launcher directory={IntegrationDirectory} import={importPath}");
            AppendRegistryImport(command, importPath);
        }
        else command.Append("exit 0");
        RunExternalRegistrationCommand(command.ToString(), "install");
    }

    private static string PowerShellLiteral(string value) => "'" + value.Replace("'", "''") + "'";

    private static void AppendRegistryImport(StringBuilder command, string path)
    {
        string reg = PowerShellLiteral(Path.Combine(Environment.SystemDirectory, "reg.exe"));
        command.Append($"& {reg} import {PowerShellLiteral(path)}; exit $LASTEXITCODE");
    }

    private static void RemoveEmptyOpenKeys(OpenState state)
    {
        // An empty per-user verb/command can hide Folder's built-in Explorer verb.
        // Check the actual hive in the external process after restoring the values.
        // Never recursively delete a key, including a previously empty legacy leftover.
        var paths = new List<string>();
        using var identity = WindowsIdentity.GetCurrent();
        string sid = identity.User?.Value ?? throw new InvalidOperationException("現在のユーザーを確認できません。");
        foreach (var entry in state.Entries)
        {
            if (entry.Command.Present || entry.Delegate.Present) continue;
            paths.Add(sid + "\\" + entry.Key);
            paths.Add(sid + "\\" + entry.Key[..entry.Key.LastIndexOf('\\')]);
        }
        if (paths.Count == 0) return;

        var command = new StringBuilder("""
            $ErrorActionPreference = 'Stop';
            function Remove-EmptyRegistryKey([string]$path) {
                $split = $path.LastIndexOf('\');
                $parent = [Microsoft.Win32.Registry]::Users.OpenSubKey($path.Substring(0, $split), $true);
                if ($null -eq $parent) { return }
                try {
                    $name = $path.Substring($split + 1);
                    $child = $parent.OpenSubKey($name);
                    if ($null -eq $child) { return }
                    try { $empty = $child.ValueCount -eq 0 -and $child.SubKeyCount -eq 0 }
                    finally { $child.Dispose() }
                    if ($empty) { $parent.DeleteSubKey($name, $false) }
                } finally { $parent.Dispose() }
            }
            """);
        foreach (string path in paths)
            command.Append("; Remove-EmptyRegistryKey ").Append(PowerShellLiteral(path));
        command.Append("; exit 0");
        RunExternalRegistrationCommand(command.ToString(), "prune-empty-verbs");
    }

    private static void RemoveExternalLauncherFiles()
    {
        // Run only after the old registration has been restored and verified.
        var command = new StringBuilder("$ErrorActionPreference = 'Stop'; ");
        foreach (string name in LauncherFiles)
            command.Append($"[IO.File]::Delete({PowerShellLiteral(Path.Combine(IntegrationDirectory, name))}); ");
        try { RunExternalRegistrationCommand(command.ToString(), "cleanup"); }
        catch (Exception ex) { AppLog.Write("shell-registration", "external launcher cleanup deferred: " + ex.Message, ex); }
    }

    private static void RunExternalRegistrationCommand(string command, string stage)
    {
        string shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
        using var process = Process.Start(new ProcessStartInfo(shell, "-NoProfile -NonInteractive -EncodedCommand " + encoded)
        {
            // All writes target the current user's hive and files; no elevation is needed.
            UseShellExecute = true, Verb = "open", WindowStyle = ProcessWindowStyle.Hidden
        }) ?? throw new InvalidOperationException("レジストリ登録用の PowerShell を起動できません。");
        process.WaitForExit();
        AppLog.Write("shell-registration", $"stage={stage} exit={process.ExitCode}");
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"レジストリの適用に失敗しました ({process.ExitCode})。");
    }

    private static string PhysicalFilePath(string path)
    {
        using var stream = File.OpenRead(path);
        var buffer = new StringBuilder(32768);
        uint length = GetFinalPathNameByHandle(stream.SafeFileHandle, buffer, (uint)buffer.Capacity, 0);
        if (length == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        if (length >= buffer.Capacity) throw new PathTooLongException(path);
        string resolved = buffer.ToString();
        if (resolved.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + resolved[8..];
        return resolved.StartsWith(@"\\?\", StringComparison.Ordinal) ? resolved[4..] : resolved;
    }

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint capacity, uint flags);

    private static void VerifyRegistryChanges(IReadOnlyList<RegistryChange> changes)
    {
        foreach (var change in changes)
        {
            using var key = Registry.CurrentUser.OpenSubKey(change.Path);
            var actual = ReadValue(key, change.Name);
            bool applied = change.DeleteKey ? key is null : actual.Present == change.Value.Present &&
                (!actual.Present || actual == change.Value);
            if (!applied)
            {
                string name = change.Name.Length == 0 ? "(Default)" : change.Name;
                AppLog.Write("shell-registration", $"verify failed path={change.Path} value={name} expectedPresent={change.Value.Present} actualPresent={actual.Present}");
                throw new InvalidOperationException($"レジストリの適用結果を確認できませんでした ({change.Path}, {name})。");
            }
        }
    }
}
