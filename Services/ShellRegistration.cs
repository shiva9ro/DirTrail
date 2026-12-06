using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace DirTrail.Services;

internal static partial class ShellRegistration
{
    private const string ShellKey = @"Software\Classes\Directory\shell";
    private const string Verb = "OpenInDirTrail";
    private static string Backup => BackupPath("shell-registration.json");
    private sealed record DefaultBackup(bool Present, string? Value, RegistryValueKind Kind);

    public static string? StartupPath()
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 1; i < args.Length; i++)
        {
            string path = args[i];
            if (path == "--open" && i + 1 < args.Length) path = args[++i];
            if (Path.IsPathFullyQualified(path) && !path.StartsWith("::")) return path;
        }
        return null;
    }

    internal static bool SupportsMenu
    {
        get { try { _ = Windows.ApplicationModel.Package.Current.Id; return true; } catch { return false; } }
    }
    private static string MenuDisabledFlag => Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "shell-menu.disabled");

    private static string Executable()
    {
        bool packaged;
        try { _ = Windows.ApplicationModel.Package.Current.Id; packaged = true; }
        catch { packaged = false; }
        if (packaged)
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
                throw new InvalidOperationException("MSIX版のExplorer登録はWindows 11以降に対応しています。");
            // Stable across MSIX versioned install directories.
            string alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "WindowsApps", "DirTrail.exe");
            if (!File.Exists(alias)) throw new InvalidOperationException("Windowsの「アプリ実行エイリアス」でDirTrail.exeを有効にしてください。");
            return alias;
        }
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("実行ファイルが取得できません。");
        if (!Path.GetFileName(exe).Equals("DirTrail.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("DirTrail.exeから起動して登録してください。");
        return exe;
    }

    internal sealed record RegistrationStatus(string Menu, string Default);
    internal static RegistrationStatus ReadStatus()
    {
        string expected;
        try { expected = "\"" + Executable() + "\" --open \"%1\""; }
        catch { expected = ""; }
        string menu = !SupportsMenu ? "インストール版で利用できます" :
            File.Exists(MenuDisabledFlag) ? "未登録" : "登録済み";
        using var effective = Registry.ClassesRoot.OpenSubKey(@"Directory\shell");
        string? defaultVerb = effective?.GetValue("") as string;
        if (string.IsNullOrEmpty(defaultVerb)) defaultVerb = "open";
        using var defaultCommand = effective?.OpenSubKey(defaultVerb + @"\command");
        string? actualCommand = defaultCommand?.GetValue("") as string;
        bool ours = string.IsNullOrEmpty(defaultCommand?.GetValue("DelegateExecute") as string) &&
            ((expected.Length > 0 && string.Equals(actualCommand, expected, StringComparison.OrdinalIgnoreCase)) ||
             (File.Exists(OpenBackup) && ReadOpenState().AppliedCommands.Contains(actualCommand, StringComparer.OrdinalIgnoreCase)));
        return new(menu, ours ? "DirTrail" : "その他（Windows側の設定）");
    }

    private static void SaveDefault(RegistryKey? root)
    {
        if (File.Exists(Backup)) return;
        bool present = root?.GetValueNames().Contains("") == true;
        if (present && root!.GetValueKind("") is not (RegistryValueKind.String or RegistryValueKind.ExpandString))
            throw new InvalidOperationException("既存の既定設定を安全に保存できません。");
        var old = new DefaultBackup(present, (string?)root?.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames),
            present ? root!.GetValueKind("") : RegistryValueKind.String);
        Directory.CreateDirectory(Path.GetDirectoryName(Backup)!);
        using var stream = new FileStream(Backup, FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(stream, old);
    }

    public static void SetMenuEnabled(bool enabled)
    {
        if (!SupportsMenu) throw new InvalidOperationException("インストール版で利用できます");
        if (enabled) File.Delete(MenuDisabledFlag);
        else File.WriteAllText(MenuDisabledFlag, "disabled");
        AppLog.Write("shell-registration", $"packaged menu enabled={enabled}");
    }

    public static void SetDefaultEnabled(bool enabled)
    {
        using var root = Registry.CurrentUser.OpenSubKey(ShellKey);
        var changes = new List<RegistryChange>();
        if (enabled)
        {
            string exe = PrepareLauncher();
            bool hadBackup = File.Exists(Backup);
            bool hadOpenBackup = File.Exists(OpenBackup);
            SaveDefault(root);
            RegisterOpenCommands(exe, changes);
            changes.Add(new(ShellKey, "", new(true, "open", RegistryValueKind.String)));
            try
            {
                ApplyRegistryChanges(changes);
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                if (!hadBackup && !hadOpenBackup)
                {
                    File.Delete(Backup);
                    File.Delete(OpenBackup);
                    RemoveLauncherState();
                }
                throw;
            }
            VerifyRegistryChanges(changes);
        }
        else
        {
            string? current = root?.GetValue("") as string;
            bool restore = ReadStatus().Default == "DirTrail" && (current == "open" || current == Verb);
            if (restore)
            {
                if (!File.Exists(Backup)) throw new InvalidOperationException("復元用バックアップがないため、既定の登録を保持しました。");
                var old = JsonSerializer.Deserialize<DefaultBackup>(File.ReadAllText(Backup))
                    ?? throw new InvalidDataException("復元用バックアップを読み取れません。");
                changes.Add(new(ShellKey, "", new(old.Present && old.Value != Verb, old.Value, old.Kind)));
            }
            PlanOpenCommandRestore(changes);
            if (changes.Count > 0)
            {
                ApplyRegistryChanges(changes);
                VerifyRegistryChanges(changes);
            }
            File.Delete(OpenBackup);
            File.Delete(Backup);
            RemoveLauncherState();
        }
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
        AppLog.Write("shell-registration", $"default enabled={enabled}");
    }

    [DllImport("shell32.dll")] private static extern void SHChangeNotify(uint id, uint flags, IntPtr item1, IntPtr item2);
}
