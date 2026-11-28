using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace DirTrail.Services;

internal static class CollectionReconciler
{
    // Preserve existing row/group instances and never emit a Reset notification.
    internal static void Apply<T>(ObservableCollection<T> target, IReadOnlyList<T> desired) where T : class
    {
        var retained = new HashSet<T>(desired);
        for (int i = target.Count - 1; i >= 0; i--)
            if (!retained.Contains(target[i])) target.RemoveAt(i);
        for (int i = 0; i < desired.Count; i++)
        {
            if (i < target.Count && ReferenceEquals(target[i], desired[i])) continue;
            int existing = target.IndexOf(desired[i]);
            if (existing >= 0) target.Move(existing, i);
            else target.Insert(i, desired[i]);
        }
    }
}
