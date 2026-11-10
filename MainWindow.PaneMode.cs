using DirTrail.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace DirTrail;

public sealed partial class MainWindow
{
    private bool _dualPane = true;
    private void PaneMode_Click(object sender, RoutedEventArgs e) => TogglePaneMode();
    private void PaneMode_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    { args.Handled = true; TogglePaneMode(); }
    private void TogglePaneMode()
    {
        if (!_sessionReady || _dialogOpen || _nativeDropRunning || _localDragSource is not null ||
            LeftPane.IsOperationBusy || RightPane.IsOperationBusy) return;
        Services.AppLog.Write("pane-mode", $"begin dual={_dualPane} leftActive={_leftActive}");
        _dualPane = !_dualPane;
        ApplyPaneMode();
        Services.AppLog.Write("pane-mode", "layout-applied");
        SaveSession();
        Services.AppLog.Write("pane-mode", "session-save-queued");
        ActivePane.FocusFileList();
        DispatcherQueue.TryEnqueue(() => Services.AppLog.Write("pane-mode", "UI-responsive"));
    }
    private void ApplyPaneMode()
    {
        LeftBorder.Visibility = _dualPane || _leftActive ? Visibility.Visible : Visibility.Collapsed;
        RightBorder.Visibility = _dualPane || !_leftActive ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumn(RightBorder, _dualPane ? 4 : 2);
        Grid.SetColumnSpan(LeftBorder, _dualPane ? 1 : 3);
        Grid.SetColumnSpan(RightBorder, _dualPane ? 1 : 3);
        PaneLayout.ColumnDefinitions[3].Width = new GridLength(_dualPane ? 8 : 0);
        LeftPane.OtherPane = _dualPane ? RightPane : null;
        RightPane.OtherPane = _dualPane ? LeftPane : null;
        PaneModeCommand.Label = _dualPane ? DirTrail.Services.UiText.Get("OnePane") : DirTrail.Services.UiText.Get("TwoPanes");
        ToolTipService.SetToolTip(PaneModeCommand, PaneModeCommand.Label + " (Ctrl+Shift+S)");

        CompareCommand.IsEnabled = _dualPane;
        ApplySidebarWidth();
    }
}
