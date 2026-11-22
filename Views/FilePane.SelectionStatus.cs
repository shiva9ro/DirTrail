using DirTrail.Services;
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
            int count = IsRecycleBinOpen ? FileList.SelectedItems.Count : SelectionCount;
            SelectionStatus.Text = count > 0 ? UiText.Format("SelectedCount", count) : "";
            SelectionStatus.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        });
    }
}
