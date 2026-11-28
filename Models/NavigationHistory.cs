using System;
using System.Collections.Generic;

namespace DirTrail.Models;

public class NavigationHistory
{
    private readonly Stack<string> _back = new();
    private readonly Stack<string> _forward = new();
    public string? BackTarget => _back.TryPeek(out var path) ? path : null;
    public string? ForwardTarget => _forward.TryPeek(out var path) ? path : null;

    public void Navigate(string currentPath, string newPath)
    {
        if (string.Equals(currentPath, newPath, StringComparison.OrdinalIgnoreCase)) return;
        if (!string.IsNullOrEmpty(currentPath) &&
            !string.Equals(currentPath, newPath, StringComparison.OrdinalIgnoreCase))
        {
            _back.Push(currentPath);
        }

        _forward.Clear();
    }

    public string? Back(string currentPath)
    {
        if (_back.Count == 0)
            return null;

        _forward.Push(currentPath);
        return _back.Pop();
    }

    public string? Forward(string currentPath)
    {
        if (_forward.Count == 0)
            return null;

        _back.Push(currentPath);
        return _forward.Pop();
    }
}
