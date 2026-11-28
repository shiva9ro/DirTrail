using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using DirTrail.Models;

namespace DirTrail.Services;
internal sealed record PortableReadProgress(FileItem[] Items, int Skipped);
internal sealed record PortableWpdEntry(string Id, string Name, string? Alias, bool IsDirectory, bool IsStorage,
    long? Size = null, DateTime Created = default, DateTime Modified = default);

// Keeps native calls separate from paging/publication so failure and cancellation can be tested without a phone.
internal static class PortableWpdListing
{
    internal static (FileItem[] Items, int Skipped) Read(string path, Func<string?> next,
        Func<string, PortableWpdEntry> read, CancellationToken token,
        IProgress<PortableReadProgress>? progress, Action heartbeat, string? deviceId = null, long sessionId = 0)
    {
        var items = new List<FileItem>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int skipped = 0, published = 0;
        var clock = Stopwatch.StartNew();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            string? id = next();
            token.ThrowIfCancellationRequested();
            if (id is null) break;
            if (!ids.Add(id)) throw new IOException("端末が同じ項目IDを繰り返し返したため、読み込みを中止しました。");
            heartbeat();
            try
            {
                var entry = read(id);
                token.ThrowIfCancellationRequested();
                // Device roots can expose non-storage functional objects (e.g. contacts).
                if (PortableLocation.Parts(path).Length == 1 && !entry.IsStorage) continue;
                if (string.IsNullOrWhiteSpace(entry.Name) || entry.Name is "." or ".." || entry.Name.IndexOfAny(new[] { '/', '\\', '\0' }) >= 0)
                    throw new IOException("端末が不正な項目名を返しました。");
                if (!names.Add(entry.Name)) throw new IOException("端末が重複した項目名を返しました。誤操作を防ぐため読み込みを中止します。");
                items.Add(new FileItem { Name = entry.Name, FullPath = PortableLocation.Child(path, entry.Name),
                    IsDirectory = entry.IsDirectory, Size = entry.IsDirectory ? 0 : entry.Size ?? -1,
                    Created = entry.Created, Modified = entry.Modified,
                    WpdObject = entry.IsDirectory || deviceId is null ? null : new(deviceId, sessionId, id) });
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException &&
                (ex.HResult == unchecked((int)0x80070490) || ex.HResult == unchecked((int)0x80070002) || ex.HResult == unchecked((int)0x80070005)))
            {
                skipped++;
                AppLog.Write("portable-wpd", $"skipped id={id}", ex);
            }
            heartbeat();
            if (items.Count > published && ((published == 0 && items.Count >= 8) || items.Count - published >= 64 || clock.ElapsedMilliseconds >= 250))
            {
                progress?.Report(new(items.ToArray(), skipped));
                published = items.Count;
                clock.Restart();
            }
        }
        if (items.Count == 0 && skipped > 0) throw new IOException($"端末内の{skipped}件の情報を取得できませんでした。");
        return (items.ToArray(), skipped);
    }
}
