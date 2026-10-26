using Microsoft.UI.Xaml.Controls;

namespace DirTrail.Views;

internal static class CloseControls
{
    internal static void Configure(InfoBar bar)
    {
        bar.IsClosable = false;
        var close = new Button { Content = "閉じる" };
        close.Click += (_, _) => bar.IsOpen = false;
        bar.ActionButton = close;
    }
}
