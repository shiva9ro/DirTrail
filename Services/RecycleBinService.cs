using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace DirTrail.Services;

public sealed record RecycleEntry(string Name, string OriginalLocation, string DeletedAt, string ShellPath);
internal static class RecycleBinService
{
    // Only value data crosses the STA boundary. Do not treat $Recycle.Bin paths as ordinary files.
    internal static Task<RecycleEntry[]> ReadAsync() => ShellWorkLimits.SubmenuQueryAsync(() =>
    {
        object? shell = null, folder = null, items = null;
        var result = new List<RecycleEntry>();
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!);
            folder = ((dynamic)shell!).NameSpace(10);
            if (folder is null) throw new InvalidOperationException("ごみ箱を開けませんでした。");
            items = ((dynamic)folder).Items();
            int count = ((dynamic)items).Count;
            for (int i = 0; i < count; i++)
            {
                object? item = null;
                IntPtr pidl = IntPtr.Zero, parsing = IntPtr.Zero;
                try
                {
                    item = ((dynamic)items).Item(i);
                    Marshal.ThrowExceptionForHR(SHGetIDListFromObject(item!, out pidl));
                    Marshal.ThrowExceptionForHR(SHGetNameFromIDList(pidl, 0x80028000, out parsing));
                    string path = Marshal.PtrToStringUni(parsing) ?? throw new InvalidOperationException("ごみ箱の項目を識別できませんでした。");
                    string name = ((dynamic)item!).Name;
                    object? original = ((dynamic)item).ExtendedProperty("System.Recycle.DeletedFrom");
                    object? deleted = ((dynamic)item).ExtendedProperty("System.Recycle.DateDeleted");
                    result.Add(new(name, Convert.ToString(original) ?? "", deleted is DateTime date ? date.ToString("yyyy/MM/dd HH:mm") : Convert.ToString(deleted) ?? "", path));
                }
                finally
                {
                    if (parsing != IntPtr.Zero) Marshal.FreeCoTaskMem(parsing);
                    if (pidl != IntPtr.Zero) Marshal.FreeCoTaskMem(pidl);
                    Release(item);
                }
            }
            return result.ToArray();
        }
        finally { Release(items); Release(folder); Release(shell); }
    });
    internal static Task InvokeAsync(string[] paths, bool restore, IntPtr owner)
        => LegacyContextMenu.ShowAsync(paths, restore ? "undelete" : "delete", validateVerb: true, applicationOwner: owner);
    internal static Task EmptyAsync(IntPtr owner) => ShellWorkLimits.CommandAsync(() =>
    {
        int hr = SHEmptyRecycleBin(owner, null, 0); // Windows owns the irreversible-operation confirmation.
        if (hr != unchecked((int)0x800704C7)) Marshal.ThrowExceptionForHR(hr);
        return true;
    });
    private static void Release(object? value) { if (value is not null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value); }
    [DllImport("shell32.dll")] private static extern int SHGetIDListFromObject([MarshalAs(UnmanagedType.IUnknown)] object value, out IntPtr pidl);
    [DllImport("shell32.dll")] private static extern int SHGetNameFromIDList(IntPtr pidl, uint kind, out IntPtr name);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHEmptyRecycleBin(IntPtr owner, string? root, uint flags);
}
