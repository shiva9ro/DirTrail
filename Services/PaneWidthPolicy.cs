using System;

namespace DirTrail.Services;

internal static class PaneWidthPolicy
{
    internal const double MinimumPreviewWidth = 180;
    internal const double DefaultPreviewWidth = 320;
    internal const double ListLeftPadding = 8;
    internal const double MinimumListRightPadding = 64;

    internal static double PreviewLimit(double layoutWidth, double sidebarWidth, bool dualPane) =>
        Math.Max(0, layoutWidth - sidebarWidth - (sidebarWidth > 0 ? 28 : 16) - (dualPane ? 480 : 280));

    internal static double RestorePreviewWidth(double saved) =>
        double.IsFinite(saved) ? Math.Max(MinimumPreviewWidth, saved) : DefaultPreviewWidth;

    internal static double ResizePreview(double actualWidth, double horizontalChange, double limit) =>
        Math.Clamp(actualWidth - horizontalChange, MinimumPreviewWidth, Math.Max(MinimumPreviewWidth, limit));

    internal static double ListRightPadding(double paneWidth, double desiredColumnWidth, bool details) =>
        details ? Math.Max(MinimumListRightPadding, paneWidth - ListLeftPadding - desiredColumnWidth)
            : MinimumListRightPadding;
}
