using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using DirTrail.Models;
using static DirTrail.Services.PortableWpdNative;

namespace DirTrail.Services;

// Enumeration and thumbnails share a read-only WPD session on one COM worker.
internal static class PortableWpdReader
{
    private const string ObjectFormat = "EF6B490D-5CD8-437A-AFFC-DA8B60EE4A3C";
    private static readonly Key Name = new(ObjectFormat, 4), OriginalName = new(ObjectFormat, 12), ContentType = new(ObjectFormat, 7);
    private static readonly Key Size = new(ObjectFormat, 11), Created = new(ObjectFormat, 18), Modified = new(ObjectFormat, 19);
    private static readonly Key Category = new("8F052D93-ABCA-4FC5-A5AC-B01DF4DBE598", 2);
    private static readonly Key StorageDescription = new("01A3057A-74D6-4E80-BEA7-DC4C212CE50A", 7);
    private static readonly Guid FolderType = new("27E2E392-A111-48E0-AB0C-E17705A05F85");
    private static readonly Guid FunctionalType = new("99ED0160-17FF-4C44-9D98-1D7A6F941921");
    private static readonly Guid StorageCategory = new("23F05BBC-15DE-4C2A-A55B-A9AF5CE412EF");
    private static readonly Key Thumbnail = new("C7C407BA-98FA-46B5-9960-23FEC124CFDE", 0);
    private const int ThumbnailLimit = 512 * 1024;

    private sealed class Session(long id)
    {
        internal long Id { get; } = id;
        internal Device? Device;
        internal Content? Content;
    }

    private static readonly ConcurrentDictionary<string, Session> Sessions = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lazy<BlockingCollection<Action<int>>> Worker = new(StartWorker);
    private static long _nextSession;

    private static BlockingCollection<Action<int>> StartWorker()
    {
        var work = new BlockingCollection<Action<int>>();
        var thread = new Thread(() =>
        {
            int initialized = CoInitializeEx(IntPtr.Zero, 0); // COINIT_MULTITHREADED
            foreach (var action in work.GetConsumingEnumerable()) action(initialized);
        }) { IsBackground = true, Name = "DirTrail WPD" };
        thread.Start();
        return work;
    }

    private static Task<T> OnWorkerAsync<T>(Func<T> work)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Worker.Value.Add(initialized =>
        {
            try { Marshal.ThrowExceptionForHR(initialized); result.SetResult(work()); }
            catch (OperationCanceledException ex) { result.SetCanceled(ex.CancellationToken); }
            catch (Exception ex) { result.SetException(ex); }
        });
        return result.Task;
    }

    internal static bool IsCurrent(FileItem.PortableObject item) =>
        Sessions.TryGetValue(item.DeviceId, out var session) && session.Id == item.SessionId;

    internal static void ForgetDevice(string deviceId)
    {
        if (Sessions.TryRemove(deviceId, out var session)) _ = OnWorkerAsync(() => { Close(session); return true; });
    }

    private static void Close(Session session)
    {
        try
        {
            try { Release(session.Content); session.Device?.Close(); }
            finally { Release(session.Device); }
        }
        catch (Exception ex) { AppLog.Write("portable-wpd", "Close failed", ex); }
    }

    internal static Task<(FileItem[] Items, int Skipped)> ReadAsync(string path, CancellationToken token,
        IProgress<PortableReadProgress>? progress, Action heartbeat,
        Action<Content, Func<PortableWpdEntry?>>? measure = null) =>
        OnWorkerAsync(() => Read(path, token, progress, heartbeat, measure));

    private static (FileItem[] Items, int Skipped) Read(string path, CancellationToken token,
        IProgress<PortableReadProgress>? progress, Action heartbeat,
        Action<Content, Func<PortableWpdEntry?>>? measure = null)
    {
        token.ThrowIfCancellationRequested();
        Properties? properties = null;
        Keys? keys = null;
        var parts = PortableLocation.Parts(path);
        try
        {
            if (parts.Length == 0) throw new ArgumentException("端末を選択してください。");
            var session = GetSession(parts[0], token);
            heartbeat();
            var content = session.Content!;
            content.Properties(out properties);
            keys = Create<Keys>("DE2D022D-2480-43BE-97F0-D1FA2CF98F4F");
            foreach (var key in new[] { Name, OriginalName, ContentType, Category, StorageDescription }) keys.Add(in key);

            string parent = "DEVICE";
            // Only folder path segments are resolved by name. File rows retain IDs from this session.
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
            foreach (var key in new[] { Size, Created, Modified }) keys.Add(in key);
            var children = Enumerate(content, parent);
            try
            {
                if (measure is not null)
                {
                    measure(content, () => Next(children, parent, token, heartbeat) is { } id
                        ? ReadEntry(properties, keys, id, token, heartbeat, includeMetadata: true) : null);
                    return (Array.Empty<FileItem>(), 0);
                }
                var result = PortableWpdListing.Read(path, () => Next(children, parent, token, heartbeat),
                    id => ReadEntry(properties, keys, id, token, heartbeat, includeMetadata: true), token, progress, heartbeat,
                    parts[0], session.Id);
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
            if (parts.Length > 0 && IsDisconnected(ex)) ForgetDevice(parts[0]);
            AppLog.Write("portable-wpd", "read failed", ex);
            throw;
        }
        finally
        {
            Release(keys); Release(properties);
        }
    }

    private static Session GetSession(string deviceId, CancellationToken token)
    {
        var session = Sessions.GetOrAdd(deviceId, _ => new Session(++_nextSession));
        if (session.Content is not null) return session;
        Values? client = null;
        try
        {
            session.Device = Create<Device>("F7C0039A-4762-488A-B4B3-760EF9A1BA9B"); // PortableDeviceFTM
            client = Create<Values>("0C15D503-D017-47CE-9016-7B3F978721CC");
            var access = new Key("204D9F0C-2292-4080-9F42-40664E70F859", 9);
            client.SetUnsignedIntegerValue(in access, 0x80000000); // GENERIC_READ
            Stage("Open");
            session.Device.Open(deviceId, client);
            Stage("Open-returned");
            token.ThrowIfCancellationRequested();
            session.Device.Content(out session.Content);
            return session;
        }
        catch
        {
            if (Sessions.TryRemove(deviceId, out var failedSession)) Close(failedSession);
            throw;
        }
        finally { Release(client); }
    }

    private static bool IsDisconnected(Exception ex) =>
        ex.HResult is unchecked((int)0x8007048F) or unchecked((int)0x80010108);

    internal static Task<byte[]?> ReadThumbnailAsync(FileItem.PortableObject item) => OnWorkerAsync<byte[]?>(() =>
    {
        if (!Sessions.TryGetValue(item.DeviceId, out var session) || session.Id != item.SessionId) return null;
        Resources? resources = null;
        try
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            Stage("thumbnail-get-stream", true);
            session.Content!.Transfer(out resources);
            var bytes = ReadThumbnail(resources, item.ObjectId, CancellationToken.None, out _);
            if (AppLog.DetailedLogging)
                AppLog.Write("portable-thumbnail", $"source=wpd totalMs={timer.Elapsed.TotalMilliseconds:F1} bytes={bytes?.Length ?? 0}");
            return IsCurrent(item) ? bytes : null;
        }
        catch (COMException ex)
        {
            if (IsDisconnected(ex)) ForgetDevice(item.DeviceId);
            if (AppLog.DetailedLogging) AppLog.Write("portable-thumbnail", "WPD thumbnail unavailable", ex);
            return null;
        }
        finally { Release(resources); }
    });

    internal static byte[]? ReadThumbnail(Resources resources, string objectId, CancellationToken token, out long openMs)
    {
        openMs = -1;
        token.ThrowIfCancellationRequested();
        System.Runtime.InteropServices.ComTypes.IStream? stream = null;
        IntPtr count = Marshal.AllocCoTaskMem(sizeof(int));
        try
        {
            uint optimal = 0;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            resources.GetStream(objectId, in Thumbnail, 0 /* STGM_READ */, ref optimal, out stream);
            openMs = (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            using var output = new MemoryStream();
            var buffer = new byte[Math.Clamp(optimal, 4096u, 256u * 1024)];
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int request = (int)Math.Min(buffer.Length, ThumbnailLimit + 1L - output.Length);
                stream.Read(buffer, request, count);
                int read = Marshal.ReadInt32(count);
                if (read < 0 || read > request) throw new IOException("Invalid WPD stream length.");
                if (read == 0) return output.Length == 0 ? null : output.ToArray();
                output.Write(buffer, 0, read);
                if (output.Length > ThumbnailLimit) return null;
            }
        }
        finally { Marshal.FreeCoTaskMem(count); Release(stream); }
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
    private static PortableWpdEntry ReadEntry(Properties properties, Keys keys, string id, CancellationToken token, Action heartbeat,
        bool includeMetadata = false)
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
            bool folder = type == FolderType || storage;
            long? size = includeMetadata && !folder && values.GetUnsignedLargeIntegerValue(in Size, out ulong bytes) >= 0 &&
                bytes <= long.MaxValue ? (long)bytes : null;
            // Storage descriptions match the user-visible storage name; retain WPD name as a resolution alias.
            return new(id, description ?? name ?? throw new COMException("項目名を取得できません。", unchecked((int)0x80070490)),
                name, folder, storage, size, includeMetadata ? DateValue(values, Created) : default,
                includeMetadata ? DateValue(values, Modified) : default);
        }
        finally { Release(values); }
    }
    private static DateTime DateValue(Values values, Key key)
    {
        PropVariant value = default;
        try
        {
            if (values.GetValue(in key, ref value) < 0 || value.Type != (ushort)VarEnum.VT_DATE) return default;
            try { return DateTime.FromOADate(value.Date); }
            catch (ArgumentException) { return default; }
        }
        finally { _ = PropVariantClear(ref value); }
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
