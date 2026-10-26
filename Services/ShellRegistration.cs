using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace DirTrail.Services;

internal static partial class ShellRegistration
{
    private const string ShellKey = @"Software\Classes\Directory\shell";
    private const string Verb = "OpenInDirTrail";
    private const string Owner = "DirTrail.ManagedVerb";
    private static string Backup => Path.Combine(AppLog.DirectoryPath, "..", "shell-registration.json");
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

    internal sealed record RegistrationStatus(string Menu, string Default, bool Managed);
    internal static RegistrationStatus ReadStatus()
    {
        using var root = Registry.CurrentUser.OpenSubKey(ShellKey);
        using var verb = root?.OpenSubKey(Verb);
        using var command = verb?.OpenSubKey("command");
        bool managed = (string?)verb?.GetValue("DirTrailOwner") == Owner;
        string? registered = command?.GetValue("") as string;
        string expected;
        try { expected = "\"" + Executable() + "\" --open \"%1\""; }
        catch { expected = ""; }
        bool valid = managed && expected.Length > 0 && string.Equals(registered, expected, StringComparison.OrdinalIgnoreCase);
        string menu = verb is null ? "未登録" : valid ? "登録済み" : "登録先に問題あり、または手動登録";
        using var effective = Registry.ClassesRoot.OpenSubKey(@"Directory\shell");
        string? defaultVerb = effective?.GetValue("") as string;
        if (string.IsNullOrEmpty(defaultVerb)) defaultVerb = "open";
        using var defaultCommand = effective?.OpenSubKey(defaultVerb + @"\command");
        string? actualCommand = defaultCommand?.GetValue("") as string;
        bool ours = string.IsNullOrEmpty(defaultCommand?.GetValue("DelegateExecute") as string) &&
            ((expected.Length > 0 && string.Equals(actualCommand, expected, StringComparison.OrdinalIgnoreCase)) ||
             (File.Exists(OpenBackup) && ReadOpenState().AppliedCommands.Contains(actualCommand, StringComparer.OrdinalIgnoreCase)));
        return new(menu, ours ? "DirTrail" : "その他（Windows側の設定）", managed);
    }

    private static void SaveDefault(RegistryKey root)
    {
        if (File.Exists(Backup)) return;
        bool present = root.GetValueNames().Contains("");
        if (present && root.GetValueKind("") is not (RegistryValueKind.String or RegistryValueKind.ExpandString))
            throw new InvalidOperationException("既存の既定設定を安全に保存できません。");
        var old = new DefaultBackup(present, (string?)root.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames),
            present ? root.GetValueKind("") : RegistryValueKind.String);
        Directory.CreateDirectory(Path.GetDirectoryName(Backup)!);
        using var stream = new FileStream(Backup, FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(stream, old);
    }

    public static void SetMenuEnabled(bool enabled)
    {
        using var root = Registry.CurrentUser.CreateSubKey(ShellKey);
        using (var existing = root.OpenSubKey(Verb))
            if (existing is not null && (string?)existing.GetValue("DirTrailOwner") != Owner)
                throw new InvalidOperationException("同名の手動登録は変更しません。");
        if (enabled)
        {
            string exe = Executable();
            using var verb = root.CreateSubKey(Verb);
            verb.SetValue("DirTrailOwner", Owner);
            verb.SetValue("", "DirTrailで開く");
            verb.SetValue("Icon", "\"" + exe + "\",0");
            using var command = verb.CreateSubKey("command");
            command.SetValue("", "\"" + exe + "\" --open \"%1\"");
        }
        else
        {
            // Older versions used the visible menu verb as the default. Migrate
            // that routing before removing the menu, preserving its original backup.
            if (string.Equals(root.GetValue("") as string, Verb, StringComparison.OrdinalIgnoreCase))
            {
                if (!File.Exists(Backup)) throw new InvalidOperationException("復元用バックアップがないため、登録を保持しました。");
                RegisterOpenCommands(Executable());
                root.SetValue("", "open");
            }
            root.DeleteSubKeyTree(Verb, false);
        }
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
        AppLog.Write("shell-registration", $"menu enabled={enabled}");
    }

    public static void SetDefaultEnabled(bool enabled)
    {
        using var root = Registry.CurrentUser.CreateSubKey(ShellKey);
        if (enabled)
        {
            string exe = Executable();
            SaveDefault(root);
            RegisterOpenCommands(exe);
            // The standard open verb is independent of our optional context menu.
            root.SetValue("", "open");
        }
        else
        {
            string? current = root.GetValue("") as string;
            bool ours = ReadStatus().Default == "DirTrail";
            bool restore = ours && (current == "open" || current == Verb);
            DefaultBackup? old = null;
            if (restore)
            {
                if (!File.Exists(Backup)) throw new InvalidOperationException("復元用バックアップがないため、既定の登録を保持しました。");
                old = JsonSerializer.Deserialize<DefaultBackup>(File.ReadAllText(Backup))
                    ?? throw new InvalidDataException("復元用バックアップを読み取れません。");
            }
            RestoreOpenCommands();
            if (old is not null)
            {
                if (old.Present && old.Value != Verb) root.SetValue("", old.Value ?? "", old.Kind);
                else root.DeleteValue("", false);
            }
            if (File.Exists(Backup)) File.Delete(Backup);
        }
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
        AppLog.Write("shell-registration", $"default enabled={enabled}");
    }

    public static void Register(bool makeDefault)
    {
        SetMenuEnabled(true);
        if (makeDefault) SetDefaultEnabled(true);
    }
    public static void Unregister()
    {
        SetDefaultEnabled(false);
        SetMenuEnabled(false);
    }
    [DllImport("shell32.dll")] private static extern void SHChangeNotify(uint id, uint flags, IntPtr item1, IntPtr item2);
}
