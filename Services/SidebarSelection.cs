using System;
using System.Collections.Generic;
using System.IO;

namespace DirTrail.Services;

internal static class SidebarSelection
{
    // Read only the visible tree. This function must never expand or load a node.
    public static T? Find<T>(IEnumerable<T> roots, string target, Func<T, string?> path,
        Func<T, bool> expanded, Func<T, IEnumerable<T>> children, T? preferred = null) where T : class
    {
        T? best = null;
        int bestLength = -1;
        void Visit(IEnumerable<T> nodes)
        {
            foreach (var node in nodes)
            {
                string? candidate = path(node);
                if (candidate is not null && IsAncestor(candidate, target))
                {
                    int length = Path.TrimEndingDirectorySeparator(candidate).Length;
                    if (length > bestLength || (length == bestLength && ReferenceEquals(node, preferred)))
                    {
                        best = node;
                        bestLength = length;
                    }
                }
                if (expanded(node)) Visit(children(node));
            }
        }
        Visit(roots);
        return best;
    }

    internal static bool IsAncestor(string parent, string target)
    {
        parent = Path.TrimEndingDirectorySeparator(parent.Replace('/', '\\'));
        target = Path.TrimEndingDirectorySeparator(target.Replace('/', '\\'));
        return string.Equals(parent, target, StringComparison.OrdinalIgnoreCase) ||
            target.StartsWith(Path.EndsInDirectorySeparator(parent) ? parent : parent + "\\", StringComparison.OrdinalIgnoreCase);
    }
}
