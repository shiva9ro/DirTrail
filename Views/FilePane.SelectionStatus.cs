using Microsoft.UI.Xaml;

namespace DirTrail.Views;

public sealed partial class FilePane
{
    private bool _selectionStatusQueued;
    private void QueueSelectionStatus()
    {
        if (_selectionStatusQueued) return;
        _selectionStatusQueued = DispatcherQueue.TryEnqueue(() =>
        {
            _selectionStatusQueued = false;
            int count = SelectionCount;
            SelectionStatus.Text = count > 0 ? $"{count:N0} 項目を選択" : "";
            SelectionStatus.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        });
    }
}
