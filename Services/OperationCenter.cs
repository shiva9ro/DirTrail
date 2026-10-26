using System;
using System.Collections.Generic;
using System.Linq;

namespace DirTrail.Services;

internal sealed record OperationSnapshot(Guid Id, string Title, string Source, string Destination,
    string State, double? Percent = null, string? Error = null, bool Acknowledged = false)
{
    public bool Active => State is "待機中" or "準備中" or "処理中";
}
internal static class OperationCenter
{
    private static readonly object Gate = new();
    private static readonly List<OperationSnapshot> Items = new();
    internal static Guid Begin(string title, string[] sources, string? destination)
    {
        lock (Gate)
        {
            var id = Guid.NewGuid();
            string source = string.Join("\n", sources.Take(5));
            if (sources.Length > 5) source += $"\nほか {sources.Length - 5} 項目";
            Items.Insert(0, new(id, title, source, destination ?? "", "待機中"));
            Trim();
            return id;
        }
    }
    internal static OperationSnapshot[] Snapshot() { lock (Gate) return Items.ToArray(); }
    internal static void AcknowledgeCompleted() { lock (Gate) { for (int i = 0; i < Items.Count; i++) if (!Items[i].Active && !Items[i].Acknowledged) Items[i] = Items[i] with { Acknowledged = true }; } }
    internal static void ClearCompleted() { lock (Gate) Items.RemoveAll(item => !item.Active); }
    internal static void Dismiss(Guid id) { lock (Gate) Items.RemoveAll(item => item.Id == id && !item.Active); }
    private static void Change(Guid id, Func<OperationSnapshot, OperationSnapshot> change)
    {
        lock (Gate)
        {
            int index = Items.FindIndex(item => item.Id == id);
            if (index >= 0) Items[index] = change(Items[index]);
            Trim();
        }
    }
    internal static int RetentionLimit { get; set; } = 20;
    internal static void ApplyRetention(int limit) { lock (Gate) { RetentionLimit = Math.Clamp(limit, 5, 100); Trim(); } }
    private static void Trim()
    {
        int completed = 0;
        for (int i = 0; i < Items.Count; i++)
            if (!Items[i].Active && ++completed > RetentionLimit) Items.RemoveAt(i--);
    }
    internal static void Start(Guid id) => Change(id, item => item with { State = "準備中" });
    internal static void Progress(Guid id, uint total, uint done) => Change(id, item => !item.Active ? item :
        item with { State = "処理中", Percent = total == 0 ? null : Math.Clamp(100.0 * done / total, 0, 100) });
    internal static void Issue(Guid id, string error) => Change(id, item => item with { Error = error });
    internal static void Complete(Guid id, bool success, string? error = null) => Change(id, item => item with
    {
        State = error is not null ? "失敗" : !success ? "中断" : item.Error is not null ? "一部失敗" : "完了",
        Percent = success && error is null && item.Error is null ? 100 : item.Percent,
        Error = error ?? item.Error
    });
}
