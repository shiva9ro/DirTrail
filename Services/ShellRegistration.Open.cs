using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Win32;

namespace DirTrail.Services;

internal static partial class ShellRegistration
{
    private const string RecycleOpenKey = @"Software\Classes\CLSID\{645FF040-5081-101B-9F08-00AA002F954E}\shell\open\command";
    private static readonly string[] OpenKeys = {
        @"Software\Classes\Directory\shell\open\command",
        @"Software\Classes\Directory\shell\explore\command",
        @"Software\Classes\Folder\shell\open\command",
        @"Software\Classes\Folder\shell\explore\command", RecycleOpenKey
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

    private static OpenState ReadOpenState()
    {
        if (!File.Exists(OpenBackup)) return new([], []);
        var state = JsonSerializer.Deserialize<OpenState>(File.ReadAllText(OpenBackup))
            ?? throw new InvalidDataException("フォルダー起動設定のバックアップが読めません。");
        if (state.Entries is null || state.AppliedCommands is null ||
            state.Entries.Select(e => e.Key).Distinct().Count() != state.Entries.Length ||
            state.Entries.Any(e => !OpenKeys.Contains(e.Key)))
            throw new InvalidDataException("復元対象のキーが一致しません。");
        return state;
    }

    private static string OpenArgument(string path) => path == RecycleOpenKey ? "shell:RecycleBinFolder" : "%1";
    private static string OpenCommand(string exe, string path) => "\"" + exe + "\" --open \"" + OpenArgument(path) + "\"";

    private static bool OwnsCommand(OpenState state, string path, string? command) =>
        command is not null && command.EndsWith(" --open \"" + OpenArgument(path) + "\"", StringComparison.OrdinalIgnoreCase) &&
        state.AppliedCommands.Contains(command, StringComparer.OrdinalIgnoreCase);

    private static bool Owns(OpenState state, string path, bool effective = false, bool requireDelegate = true)
    {
        using var key = effective ? Registry.ClassesRoot.OpenSubKey(path.Substring(@"Software\Classes\".Length)) :
            Registry.CurrentUser.OpenSubKey(path);
        return state.Entries.Any(e => e.Key == path) &&
            OwnsCommand(state, path, key?.GetValue("") as string) &&
            (!requireDelegate || key?.GetValue("DelegateExecute") as string == "");
    }

    private static OpenState RegisterOpenCommands(OpenState state, string exe, List<RegistryChange> changes)
    {
        var entries = state.Entries.ToList();
        var applied = state.AppliedCommands.ToList();
        foreach (string path in OpenKeys)
        {
            if (!entries.Any(e => e.Key == path))
            {
                using var key = Registry.CurrentUser.OpenSubKey(path);
                entries.Add(new(path, key is not null, ReadValue(key, ""), ReadValue(key, "DelegateExecute")));
            }
            string command = OpenCommand(exe, path);
            applied.Add(command);
            changes.Add(new(path, "", new(true, command, RegistryValueKind.String)));
            changes.Add(new(path, "DelegateExecute", new(true, "", RegistryValueKind.String)));
        }
        return new(entries.ToArray(), applied.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static void SaveOpenState(OpenState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(OpenBackup)!);
        string temporary = OpenBackup + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(state));
        File.Move(temporary, OpenBackup, true);
    }

    private static void PlanOpenCommandRestore(OpenState state, List<RegistryChange> changes)
    {
        foreach (var entry in state.Entries)
        {
            using var key = Registry.CurrentUser.OpenSubKey(entry.Key);
            if (!OwnsCommand(state, entry.Key, key?.GetValue("") as string)) continue;
            // Restore our command even after a partial import, preserving a foreign delegate.
            changes.Add(new(entry.Key, "", entry.Command));
            if (key?.GetValue("DelegateExecute") as string == "")
                changes.Add(new(entry.Key, "DelegateExecute", entry.Delegate));
        }
    }
}
