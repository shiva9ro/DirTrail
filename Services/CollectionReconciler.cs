using System.Collections.Generic;
using System.Collections.ObjectModel;
using DirTrail.Models;

namespace DirTrail.Services;

internal static class CollectionReconciler
{
    // There are no row instances to preserve when repopulating an empty list
    // (for example, after releasing its items in the background).
    // Avoid one IndexOf and one collection notification per incoming item.
    internal static bool ApplyRows<T>(BulkObservableCollection<T> target, IReadOnlyList<T> desired) where T : class
    {
        if (target.Count == 0 && desired.Count != 0)
        {
            target.ReplaceAll(desired);
            return true;
        }
        Apply(target, desired);
        return false;
    }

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
