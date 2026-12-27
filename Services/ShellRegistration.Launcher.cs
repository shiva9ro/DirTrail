using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace DirTrail.Services;

internal static partial class ShellRegistration
{
    private static string IntegrationDirectory => Path.Combine(Path.GetDirectoryName(SearchTools.UserToolsDirectory)!, "ShellIntegration");
    private static string BackupPath(string name)
    {
        string path = Path.Combine(IntegrationDirectory, name);
        string legacy = Path.GetFullPath(Path.Combine(AppLog.DirectoryPath, "..", name));
        if (!File.Exists(path) && File.Exists(legacy))
        {
            Directory.CreateDirectory(IntegrationDirectory);
            File.Move(legacy, path);
        }
        return path;
    }
    private static void RemoveLauncherState()
    {
        // Registration has already been restored. A running helper may keep its EXE locked.
        foreach (string name in new[] { "recovery.bin", "DirTrail.FolderLauncher.exe", "Cleanup-FolderLauncher.ps1" })
        {
            try { File.Delete(Path.Combine(IntegrationDirectory, name)); }
            catch (IOException ex) { AppLog.Write("shell-registration", "helper cleanup deferred: " + ex.Message); }
            catch (UnauthorizedAccessException ex) { AppLog.Write("shell-registration", "helper cleanup deferred: " + ex.Message); }
        }
    }
    private static string PrepareLauncher()
    {
        if (!SupportsMenu) throw new InvalidOperationException("既定のフォルダー登録はインストール版で利用できます。");
        string source = Path.Combine(AppContext.BaseDirectory, "DirTrail.FolderLauncher.exe");
        if (!File.Exists(source)) throw new FileNotFoundException("フォルダー起動用プログラムがありません。パッケージを再ビルドしてください。", source);
        Directory.CreateDirectory(IntegrationDirectory);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Cleanup-FolderLauncher.ps1"),
            Path.Combine(IntegrationDirectory, "Cleanup-FolderLauncher.ps1"), true);
        string target = Path.Combine(IntegrationDirectory, "DirTrail.FolderLauncher.exe");
        // A running helper must not be truncated by an update.
        string temporary = target + ".tmp";
        File.Copy(source, temporary, true);
        File.Move(temporary, target, true);
        return target;
    }
    private static void WriteRecoveryState(OpenState state, string exe)
    {
        var package = Windows.ApplicationModel.Package.Current;
        var previous = JsonSerializer.Deserialize<DefaultBackup>(File.ReadAllText(Backup))
            ?? throw new InvalidDataException("既定設定のバックアップを読み取れません。");
        string target = Path.Combine(IntegrationDirectory, "recovery.bin");
        using (var stream = new FileStream(target + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
        using (var writer = new BinaryWriter(stream, Encoding.Unicode))
        {
            writer.Write(0x34525444u); // DTR4: four folder commands and the Recycle Bin command.
            void Text(string value) { writer.Write((uint)value.Length); writer.Write(Encoding.Unicode.GetBytes(value)); }
            void Value(SavedValue value)
            {
                writer.Write(value.Present ? (uint)value.Kind : 0u);
                Text(value.Text ?? "");
            }
            Text(package.Id.FamilyName);
            Text(package.Id.FamilyName + "!App");
            Text(exe);
            Value(new SavedValue(previous.Present, previous.Value, previous.Kind));
            foreach (string key in OpenKeys)
            {
                var entry = System.Linq.Enumerable.SingleOrDefault(state.Entries, entry => entry.Key == key);
                writer.Write(entry is null ? 0u : 1u);
                if (entry is null) continue;
                writer.Write(entry.KeyExisted ? 1u : 0u);
                Value(entry.Command);
                Value(entry.Delegate);
            }
            writer.Flush();
            stream.Flush(true);
        }
        File.Move(target + ".tmp", target, true);
    }
}

