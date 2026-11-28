using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Win32;

namespace DirTrail.Services;

internal static partial class ShellRegistration
{
    private static readonly string[] OpenKeys = {
        @"Software\Classes\Directory\shell\open\command",
        @"Software\Classes\Directory\shell\explore\command"
    };
    private static string OpenBackup => BackupPath("shell-open-backup.json");
    private sealed record SavedValue(bool Present, string? Text, RegistryValueKind Kind);
    private sealed record SavedOpen(string Key, bool KeyExisted, SavedValue Command, SavedValue Delegate);
    private sealed record OpenState(SavedOpen[] Entries, string[] AppliedCommands);

    private static SavedValue ReadValue(RegistryKey? key, string name)
    {
        if (key is null || !key.GetValueNames().Contains(name)) return new(false, null, RegistryValueKind.String);
        var kind = key.GetValueKind(name);
        if (kind is not (RegistryValueKind.String or RegistryValueKind.ExpandString))
            throw new InvalidOperationException("既存のフォルダー起動設定を安全に保存できません。");
        return new(true, (string?)key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames), kind);
    }
    private static void RestoreValue(RegistryKey key, string name, SavedValue value)
    {
        if (value.Present) key.SetValue(name, value.Text ?? "", value.Kind);
        else key.DeleteValue(name, false);
    }
    private static OpenState ReadOpenState()
    {
        var state = JsonSerializer.Deserialize<OpenState>(File.ReadAllText(OpenBackup))
            ?? throw new InvalidDataException("フォルダー起動設定のバックアップが読めません。");
        if (state.Entries.Length != OpenKeys.Length ||
            !state.Entries.Select(e => e.Key).OrderBy(k => k).SequenceEqual(OpenKeys.OrderBy(k => k)))
            throw new InvalidDataException("復元対象のキーが一致しません。");
        return state;
    }
    private static void RegisterOpenCommands(string exe)
    {
        string command = "\"" + exe + "\" --open \"%1\"";
        OpenState state;
        if (File.Exists(OpenBackup)) state = ReadOpenState();
        else
        {
            var entries = new List<SavedOpen>();
            foreach (var path in OpenKeys)
            {
                using var key = Registry.CurrentUser.OpenSubKey(path);
                entries.Add(new(path, key is not null, ReadValue(key, ""), ReadValue(key, "DelegateExecute")));
            }
            state = new(entries.ToArray(), Array.Empty<string>());
        }
        state = state with { AppliedCommands = state.AppliedCommands.Append(command).Distinct().ToArray() };
        Directory.CreateDirectory(Path.GetDirectoryName(OpenBackup)!);
        string temporary = OpenBackup + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(state));
        File.Move(temporary, OpenBackup, true);
        WriteRecoveryState(state, command);
        foreach (string path in OpenKeys)
        {
            using var key = Registry.CurrentUser.CreateSubKey(path);
            key.SetValue("", command);
            // A nonempty inherited DelegateExecute bypasses the command string.
            key.SetValue("DelegateExecute", "");
            AppLog.Write("shell-registration", $"configured {path}");
        }
    }
    private static void RestoreOpenCommands()
    {
        if (!File.Exists(OpenBackup)) return;
        var state = ReadOpenState();
        foreach (var entry in state.Entries)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(entry.Key, true))
            {
                if (key is null || !state.AppliedCommands.Contains(key.GetValue("") as string) ||
                    key.GetValue("DelegateExecute") as string != "") continue;
                RestoreValue(key, "", entry.Command);
                RestoreValue(key, "DelegateExecute", entry.Delegate);
            }
            if (!entry.KeyExisted)
            {
                using var empty = Registry.CurrentUser.OpenSubKey(entry.Key);
                bool remove = empty is not null && empty.ValueCount == 0 && empty.SubKeyCount == 0;
                empty?.Close();
                if (remove) Registry.CurrentUser.DeleteSubKey(entry.Key, false);
            }
        }
        File.Delete(OpenBackup);
    }
}
