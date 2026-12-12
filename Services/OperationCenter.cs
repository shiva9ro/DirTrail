using System;
using System.Collections.Generic;
using System.Linq;

namespace DirTrail.Services;

internal sealed record OperationSnapshot(Guid Id, string Title, string Source, string Destination,
    string State, double? Percent = null,
    bool CanCancel = false, bool CancellationRequested = false, OperationPrompt? Prompt = null,
    OperationIssue[]? Issues = null, int CompletedItems = 0)
{
    internal bool HasFailureHeadline { get; init; }
    public bool Active => State is "待機中" or "準備中" or "処理中";
    public bool HasProblems => Issues?.Any(issue => issue.Kind != OperationIssueKind.UserSkipped) == true;
    public bool HasUnreviewedProblems => Issues?.Any(issue => !issue.Reviewed && issue.Kind != OperationIssueKind.UserSkipped) == true;
}
internal enum OperationIssueKind { Failed, Unsupported, UserSkipped }
internal sealed record OperationIssue(OperationIssueKind Kind, string Message, int? ErrorCode = null, string? Path = null, bool Reviewed = false)
{
    internal string? ReasonKey => ErrorCode switch
    {
        unchecked((int)0x80070020) or -2144927705 or -2144927704 => "OperationReasonInUse",
        unchecked((int)0x80070005) or -2144927711 or -2144927710 => "OperationReasonAccessDenied",
        unchecked((int)0x80070002) or unchecked((int)0x80070003) => "OperationReasonMissing",
        unchecked((int)0x80070070) or unchecked((int)0x80070027) => "OperationReasonDiskFull",
        unchecked((int)0x800700CE) => "OperationReasonPathTooLong",
        unchecked((int)0x80070050) or unchecked((int)0x800700B7) => "OperationReasonExists",
        _ => null
    };
}
internal enum OperationDecision { Cancel, Skip, Proceed }
internal sealed record OperationPrompt(string Message, string Action, string[] Paths, bool CanSkip = false, bool CanProceed = true, OperationPromptItem[]? Items = null)
{
    internal bool WasShown { get; set; }
}
internal sealed record OperationPromptItem(string Path, string? OtherPath = null, bool? IsFolder = null, string? DisplayName = null, string? Location = null);
internal static class OperationCenter
{
    private static readonly object ReportedFailure = new();
    private static readonly object Gate = new();

    internal static void CompleteFailure(Guid id, Exception error, string? message = null)
    {
        var cause = error.GetBaseException();
        Complete(id, false, message ?? error.Message, cause.HResult, (cause as System.IO.FileNotFoundException)?.FileName);
        error.Data[ReportedFailure] = id;
    }

    internal static void ReviewPresentedError(Exception error)
    {
        if (error.Data[ReportedFailure] is Guid id) Review(id);
    }

    internal static void ReportFailure(string title, string message, Exception? error = null, bool hasFailureHeadline = true)
    {
        if (error?.Data.Contains(ReportedFailure) == true) return;
        lock (Gate)
        {
            Items.Insert(0, new(Guid.NewGuid(), title, "", "", "失敗",
                Issues: [new(OperationIssueKind.Failed, message, error?.GetBaseException().HResult)])
                { HasFailureHeadline = hasFailureHeadline });
            if (error is not null) error.Data[ReportedFailure] = true;
            Trim();
        }
    }

    private static readonly List<OperationSnapshot> Items = new();
    private static readonly Dictionary<Guid, OperationDecision?> Decisions = new();
    internal static OperationDecision Confirm(Guid id, OperationPrompt prompt, IEnumerable<string>? skippedPaths = null)
    {
        var timing = System.Diagnostics.Stopwatch.StartNew();
        AppLog.Write("operation-confirmation", $"id={id:N} phase=request count={prompt.Paths.Length} message={prompt.Message} elapsedMs=0");
        lock (Gate)
        {
            if (IsCancellationRequested(id)) return OperationDecision.Cancel;
            Decisions.Add(id, null);
            Change(id, item => item with { Prompt = prompt });
            try
            {
                while (Decisions[id] is null && !IsCancellationRequested(id))
                    System.Threading.Monitor.Wait(Gate);
                var decision = IsCancellationRequested(id) ? OperationDecision.Cancel : Decisions[id]!.Value;
                AppLog.Write("operation-confirmation", $"id={id:N} phase=wait-ended decision={decision} elapsedMs={timing.ElapsedMilliseconds}");
                if (decision == OperationDecision.Skip)
                    Change(id, item => item with { Issues = (item.Issues ?? Array.Empty<OperationIssue>())
                        .Concat((skippedPaths ?? prompt.Paths).Select(path => new OperationIssue(OperationIssueKind.UserSkipped, path))).ToArray() });
                return decision;
            }
            finally
            {
                Decisions.Remove(id);
                Change(id, item => item with { Prompt = null });
            }
        }
    }
    internal static void Decide(Guid id, OperationDecision decision, OperationPrompt? prompt = null)
    {
        lock (Gate)
        {
            if (!Decisions.TryGetValue(id, out var previous) || previous is not null ||
                (prompt is not null && !Items.Any(item => item.Id == id && ReferenceEquals(item.Prompt, prompt)))) return;
            var current = Items.FirstOrDefault(item => item.Id == id)?.Prompt;
            if (current is null || (decision == OperationDecision.Proceed && !current.CanProceed) ||
                (decision == OperationDecision.Skip && !current.CanSkip)) return;
            Decisions[id] = decision;
            AppLog.Write("operation-confirmation", $"id={id:N} phase=decision-accepted decision={decision}");
            Change(id, item => item with { Prompt = null });
            System.Threading.Monitor.PulseAll(Gate);
        }
    }
    internal static Guid Begin(string title, string[] sources, string? destination, bool canCancel = false)
    {
        lock (Gate)
        {
            var id = Guid.NewGuid();
            string source = string.Join("\n", sources.Take(5));
            if (sources.Length > 5) source += $"\nほか {sources.Length - 5} 項目";
            Items.Insert(0, new(id, title, source, destination ?? "", "待機中", CanCancel: canCancel));
            Trim();
            return id;
        }
    }
    internal static OperationSnapshot[] Snapshot() { lock (Gate) return Items.ToArray(); }
    internal static bool RequestCancellation(Guid id)
    {
        lock (Gate)
        {
            int index = Items.FindIndex(item => item.Id == id && item.Active && item.CanCancel && !item.CancellationRequested);
            if (index < 0) return false;
            Items[index] = Items[index] with { CancellationRequested = true };
            System.Threading.Monitor.PulseAll(Gate);
            return true;
        }
    }
    internal static bool IsCancellationRequested(Guid id)
    {
        lock (Gate) return Items.Exists(item => item.Id == id && item.CancellationRequested);
    }
    internal static void ClearCompleted() { lock (Gate) Items.RemoveAll(item => !item.Active); }
    internal static void Dismiss(Guid id) { lock (Gate) Items.RemoveAll(item => item.Id == id && !item.Active); }
    internal static void DismissDisplayed(ISet<Guid> ids)
    {
        lock (Gate) Items.RemoveAll(item => !item.Active && ids.Contains(item.Id));
    }
    internal static void Review(Guid id) => Change(id, item => item.Active || !item.HasUnreviewedProblems ? item :
        item with { Issues = item.Issues!.Select(issue => issue with { Reviewed = true }).ToArray() });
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
    internal static void ItemCompleted(Guid id) => Change(id, item => item.Active ? item with { CompletedItems = item.CompletedItems + 1 } : item);
    internal static void Issue(Guid id, string error, OperationIssueKind kind = OperationIssueKind.Failed, int? errorCode = null, string? path = null, bool reviewed = false) =>
        Change(id, item => item.Active ? item with { Issues = [.. item.Issues ?? Array.Empty<OperationIssue>(), new(kind, error, errorCode, path, reviewed)] } : item);
    internal static void Complete(Guid id, bool success, string? error = null, int? errorCode = null, string? path = null) => Change(id, item => !item.Active ? item : item with
    {
        State = error is not null || (!success && item.HasProblems && !item.CancellationRequested)
            ? item.CompletedItems > 0 ? "一部失敗" : "失敗"
            : !success ? "中断" : item.HasProblems ? "一部失敗" : "完了",
        Percent = success && error is null && !item.HasProblems ? 100 : item.Percent,
        Issues = error is null ? item.Issues : [.. item.Issues ?? Array.Empty<OperationIssue>(), new(OperationIssueKind.Failed, error, errorCode, path)]
    });
}
