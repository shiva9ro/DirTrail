using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace DirTrail.Services;

internal static class ExplorerFavorites
{
    // Frequent Places excludes recent files; IsPinned excludes automatic suggestions.
    public static Task<string[]> ReadAsync() => OleStaWork.RunAsync(ReadPinned);
    private static string[] ReadPinned()
    {
        object? shell = null, folder = null, items = null;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!);
            folder = ((dynamic)shell!).NameSpace("shell:::{3936e9e4-d92c-4eee-a85a-bc16d5ea0819}");
            if (folder is null) throw new InvalidOperationException("Explorerのお気に入りを取得できませんでした。");
            items = ((dynamic)folder).Items();
            int count = ((dynamic)items).Count;
            for (int i = 0; i < count; i++)
            {
                object? item = null;
                try
                {
                    item = ((dynamic)items).Item(i);
                    object pinned = ((dynamic)item!).ExtendedProperty("System.Home.IsPinned");
                    if (pinned is not bool flag || !flag || !(bool)((dynamic)item).IsFolder) continue;
                    string path = ((dynamic)item).Path;
                    if (!string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) && !path.StartsWith("::"))
                        paths.Add(Path.TrimEndingDirectorySeparator(path));
                }
                finally { Release(item); }
            }
            return new List<string>(paths).ToArray();
        }
        finally { Release(items); Release(folder); Release(shell); }
    }

    internal sealed record AddResult(int Added, int Existing, string[] Failed);
    private static readonly SemaphoreSlim AddGate = new(1);
    public static async Task<AddResult> AddAsync(string[] paths)
    {
        await AddGate.WaitAsync();
        try { return await OleStaWork.RunAsync(() => AddPinned(paths)); }
        finally { AddGate.Release(); }
    }
    private static AddResult AddPinned(string[] paths) => AddCore(paths, ReadPinned, PinFolder);

    internal static AddResult AddCore(string[] paths, Func<string[]> readPinned, Action<string> pin)
    {
        var failed = new List<string>();
        int added = 0, existing = 0;
        foreach (string path in paths.Select(Path.TrimEndingDirectorySeparator).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                // Never blindly repeat pintohome: on some Shell versions it toggles.
                if (readPinned().Contains(path, StringComparer.OrdinalIgnoreCase)) { existing++; continue; }
                pin(path);
                bool confirmed = false;
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    if (readPinned().Contains(path, StringComparer.OrdinalIgnoreCase)) { confirmed = true; break; }
                    Thread.Sleep(100);
                }
                if (confirmed) added++;
                else { failed.Add(path); AppLog.Write("favorites-export", $"pin not confirmed path={path}"); }
            }
            catch (Exception ex) { failed.Add(path); AppLog.Write("favorites-export", $"pin failed path={path}", ex); }
        }
        return new(added, existing, failed.ToArray());
    }
    private static void PinFolder(string path)
    {
        object? shell = null, folder = null, item = null;
        try
        {
            if (!Path.IsPathFullyQualified(path) || !Directory.Exists(path)) throw new DirectoryNotFoundException(path);
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!);
            folder = ((dynamic)shell!).NameSpace(path);
            if (folder is null) throw new IOException("フォルダーを開けませんでした。");
            item = ((dynamic)folder).Self;
            ((dynamic)item!).InvokeVerb("pintohome");
        }
        finally { Release(item); Release(folder); Release(shell); }
    }
    private static void Release(object? value)
    { if (value is not null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value); }
}
