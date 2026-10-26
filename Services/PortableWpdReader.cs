using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using DirTrail.Models;
using static DirTrail.Services.PortableWpdNative;

namespace DirTrail.Services;

// All COM objects are created, used, closed and released on this worker thread.
// Object IDs are scoped to this read, never persisted across USB reconnections.
internal static class PortableWpdReader
{
    private const string ObjectFormat = "EF6B490D-5CD8-437A-AFFC-DA8B60EE4A3C";
    private static readonly Key Name = new(ObjectFormat, 4), OriginalName = new(ObjectFormat, 12), ContentType = new(ObjectFormat, 7);
    private static readonly Key Category = new("8F052D93-ABCA-4FC5-A5AC-B01DF4DBE598", 2);
    private static readonly Key StorageDescription = new("01A3057A-74D6-4E80-BEA7-DC4C212CE50A", 7);
    private static readonly Guid FolderType = new("27E2E392-A111-48E0-AB0C-E17705A05F85");
    private static readonly Guid FunctionalType = new("99ED0160-17FF-4C44-9D98-1D7A6F941921");
    private static readonly Guid StorageCategory = new("23F05BBC-15DE-4C2A-A55B-A9AF5CE412EF");

    internal static (FileItem[] Items, int Skipped) Read(string path, CancellationToken token,
        IProgress<PortableReadProgress>? progress, Action heartbeat)
    {
        token.ThrowIfCancellationRequested();
        int initialized = CoInitializeEx(IntPtr.Zero, 0); // COINIT_MULTITHREADED
        Marshal.ThrowExceptionForHR(initialized);
        Device? device = null;
        Content? content = null;
        Properties? properties = null;
        Keys? keys = null;
        Values? client = null;
        bool opened = false;
        try
        {
            var parts = PortableLocation.Parts(path);
            if (parts.Length == 0) throw new ArgumentException("端末を選択してください。");
            device = Create<Device>("F7C0039A-4762-488A-B4B3-760EF9A1BA9B"); // PortableDeviceFTM
            client = Create<Values>("0C15D503-D017-47CE-9016-7B3F978721CC");
            var access = new Key("204D9F0C-2292-4080-9F42-40664E70F859", 9);
            client.SetUnsignedIntegerValue(in access, 0x80000000); // GENERIC_READ; browsing never writes.
            Stage("Open");
            device.Open(parts[0], client);
            opened = true;
            heartbeat();
            Stage("Open-returned");
            token.ThrowIfCancellationRequested();
            device.Content(out content);
            content.Properties(out properties);
            keys = Create<Keys>("DE2D022D-2480-43BE-97F0-D1FA2CF98F4F");
            foreach (var key in new[] { Name, OriginalName, ContentType, Category, StorageDescription }) keys.Add(in key);

            string parent = "DEVICE";
            // Keep existing name-based bookmarks/clipboard paths. Resolve to native IDs only inside this connection.
            for (int depth = 1; depth < parts.Length; depth++)
            {
                token.ThrowIfCancellationRequested();
                Stage($"resolve depth={depth} name={parts[depth]}");
                string? found = null;
                var ids = Enumerate(content, parent);
                try
                {
                    var seen = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
                    while (Next(ids, parent, token, heartbeat) is { } id)
                    {
                        if (!seen.Add(id)) throw new IOException("端末が同じ項目IDを繰り返し返しました。");
                        var entry = ReadEntry(properties, keys, id, token, heartbeat);
                        if (entry.IsDirectory && (string.Equals(entry.Name, parts[depth], StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(entry.Alias, parts[depth], StringComparison.OrdinalIgnoreCase)))
                        { found = id; break; }
                    }
                }
                finally { Release(ids); }
                parent = found ?? throw new DirectoryNotFoundException($"端末内のフォルダーが見つかりません：{parts[depth]}");
            }
            var children = Enumerate(content, parent);
            try
            {
                var result = PortableWpdListing.Read(path, () => Next(children, parent, token, heartbeat),
                    id => ReadEntry(properties, keys, id, token, heartbeat), token, progress, heartbeat);
                AppLog.Write("portable-wpd", $"completed count={result.Items.Length} skipped={result.Skipped}");
                return result;
            }
            finally { Release(children); }
        }
        catch (OperationCanceledException)
        {
            AppLog.Write("portable-wpd", "read canceled");
            throw;
        }
        catch (Exception ex)
        {
            AppLog.Write("portable-wpd", "read failed", ex);
            throw;
        }
        finally
        {
            Release(keys); Release(properties); Release(content); Release(client);
            try
            {
                if (opened)
                {
                    Stage("Close");
                    try { device!.Close(); }
                    catch (Exception ex) { AppLog.Write("portable-wpd", "Close failed", ex); }
                    Stage("Close-returned");
                }
            }
            finally { Release(device); CoUninitialize(); }
        }
    }

    private static ObjectIds Enumerate(Content content, string parent)
    {
        Stage($"EnumObjects parent={parent}");
        content.EnumObjects(0, parent, IntPtr.Zero, out var ids);
        Stage($"EnumObjects-returned parent={parent}");
        return ids;
    }
    private static string? Next(ObjectIds ids, string parent, CancellationToken token, Action heartbeat)
    {
        token.ThrowIfCancellationRequested();
        Stage($"Next parent={parent}", true);
        IntPtr value = IntPtr.Zero;
        try
        {
            int hr = ids.Next(1, out value, out uint fetched);
            Marshal.ThrowExceptionForHR(hr);
            token.ThrowIfCancellationRequested();
            heartbeat();
            Stage($"Next-returned fetched={fetched}", true);
            if (fetched == 0) return null;
            if (fetched != 1 || value == IntPtr.Zero) throw new IOException("端末が不正な項目IDを返しました。");
            return Marshal.PtrToStringUni(value) ?? throw new IOException("端末の項目IDを取得できませんでした。");
        }
        finally { if (value != IntPtr.Zero) Marshal.FreeCoTaskMem(value); }
    }
    private static PortableWpdEntry ReadEntry(Properties properties, Keys keys, string id, CancellationToken token, Action heartbeat)
    {
        token.ThrowIfCancellationRequested();
        Stage($"GetValues id={id}", true);
        Values? values = null;
        try
        {
            properties.GetValues(id, keys, out values);
            token.ThrowIfCancellationRequested();
            heartbeat();
            Stage($"GetValues-returned id={id}", true);
            Marshal.ThrowExceptionForHR(values.GetGuidValue(in ContentType, out Guid type));
            bool storage = type == FunctionalType && values.GetGuidValue(in Category, out Guid category) >= 0 && category == StorageCategory;
            string? name = StringValue(values, OriginalName) ?? StringValue(values, Name);
            string? description = storage ? StringValue(values, StorageDescription) : null;
            // Storage descriptions match the user-visible storage name; retain WPD name as a resolution alias.
            return new(id, description ?? name ?? throw new COMException("項目名を取得できません。", unchecked((int)0x80070490)),
                name, type == FolderType || storage, storage);
        }
        finally { Release(values); }
    }
    private static string? StringValue(Values values, Key key)
    {
        IntPtr value = IntPtr.Zero;
        try
        {
            if (values.GetStringValue(in key, out value) < 0 || value == IntPtr.Zero) return null;
            string? text = Marshal.PtrToStringUni(value);
            return string.IsNullOrEmpty(text) ? null : text;
        }
        finally { if (value != IntPtr.Zero) Marshal.FreeCoTaskMem(value); }
    }
    private static void Stage(string stage, bool detail = false) => PortableDeviceService.MarkStage("wpd-" + stage, detail);
}
