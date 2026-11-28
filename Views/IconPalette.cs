using System.Collections.Generic;
using Microsoft.UI.Xaml.Media;

namespace DirTrail.Views;

// Accessed only on the UI thread. Share a small palette instead of allocating
// a new brush for every realized file row and every scroll operation.
internal static class IconPalette
{
    private static readonly Dictionary<uint, SolidColorBrush> Brushes = new();
    public static SolidColorBrush Brush(uint rgb)
    {
        if (!Brushes.TryGetValue(rgb, out var brush))
        {
            brush = new SolidColorBrush(Windows.UI.Color.FromArgb(255,
                (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
            Brushes.Add(rgb, brush);
        }
        return brush;
    }
}
