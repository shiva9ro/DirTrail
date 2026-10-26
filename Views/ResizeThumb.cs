using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using System.Runtime.CompilerServices;

namespace DirTrail.Views;

internal static class ResizeCursor
{
    internal static void Set(UIElement element, InputSystemCursorShape shape)
        => SetProtectedCursor(element, InputSystemCursor.Create(shape));

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_ProtectedCursor")]
    private static extern void SetProtectedCursor(UIElement element, InputCursor cursor);
}
