using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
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

    private static void ApplyRegistryChanges(IReadOnlyList<RegistryChange> changes)
    {
        using var identity = WindowsIdentity.GetCurrent();
        string sid = identity.User?.Value ?? throw new InvalidOperationException("現在のユーザーを確認できません。");
        string path = Path.Combine(IntegrationDirectory, "registration-" + Guid.NewGuid().ToString("N") + ".reg");
        Directory.CreateDirectory(IntegrationDirectory);
        try
        {
            // Use the initiating user's SID even if UAC uses another account's credentials.
            File.WriteAllText(path, RenderRegistryChanges(sid, changes), Encoding.Unicode);
            RunRegistryImport(path);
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
        string regedit = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "regedit.exe");
        using var process = Process.Start(new ProcessStartInfo(regedit, $"/s \"{path}\"")
        {
            UseShellExecute = true,
            Verb = "runas"
        }) ?? throw new InvalidOperationException("レジストリエディターを起動できません。");
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException($"レジストリの適用に失敗しました ({process.ExitCode})。");
    }

    private static void VerifyRegistryChanges(IReadOnlyList<RegistryChange> changes)
    {
        foreach (var change in changes)
        {
            using var key = Registry.CurrentUser.OpenSubKey(change.Path);
            var actual = ReadValue(key, change.Name);
            bool applied = change.DeleteKey ? key is null : actual.Present == change.Value.Present &&
                (!actual.Present || actual == change.Value);
            if (!applied)
                throw new InvalidOperationException($"レジストリの適用結果を確認できませんでした ({change.Path})。");
        }
    }
}
