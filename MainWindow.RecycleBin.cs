using System;

namespace DirTrail;

public sealed partial class MainWindow
{
    private async void RecycleBin_Requested(object? sender, EventArgs args)
        => await ActivePane.OpenRecycleBinAsync();
}
