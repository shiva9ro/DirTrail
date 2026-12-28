using DirTrail.Services;
using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace DirTrail;
public sealed partial class MainWindow
{
    private bool _previewVisible;
    private double _previewWidth = PaneWidthPolicy.DefaultPreviewWidth;
    private string? _previewKey;
    private int _previewVersion;
    private void Preview_Click(object sender, RoutedEventArgs e) => SetPreviewVisible(PreviewCommand.IsChecked == true);
    private void PreviewClose_Click(object sender, RoutedEventArgs e) => SetPreviewVisible(false);
    private void SetPreviewVisible(bool visible)
    {
        _previewVisible = visible;
        ApplyPreviewLayout();
        SavePreviewPreferences();
    }
    private double PreviewWidthLimit() => PaneWidthPolicy.PreviewLimit(PaneLayout.ActualWidth,
        PaneLayout.ColumnDefinitions[0].Width.Value, _dualPane);

    private void ApplyPreviewLayout()
    {
        if (SharedPreview is null) return;
        double width = _previewVisible ? Math.Min(_previewWidth, PreviewWidthLimit()) : 0;
        bool shown = width >= PaneWidthPolicy.MinimumPreviewWidth;
        PaneLayout.ColumnDefinitions[5].Width = new GridLength(shown ? 12 : 0);
        PaneLayout.ColumnDefinitions[6].Width = new GridLength(shown ? width : 0);
        PreviewPanel.Visibility = PreviewSplitter.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        PreviewCommand.IsChecked = _previewVisible;
        if (!shown) { ++_previewVersion; _previewKey = null; SharedPreview.Clear(); }
        else UpdatePreview();
    }
    private void SavePreviewPreferences()
    {
        if (!_sessionReady || !_settingsWritable || _closing) return;
        _preferences = _preferences with { PreviewVisible = _previewVisible, PreviewWidth = _previewWidth };
        _lastSave = PersistPreferencesAsync(_preferences);
    }
    private void PreviewWidth_Delta(object sender, DragDeltaEventArgs e)
    {
        _previewWidth = PaneWidthPolicy.ResizePreview(PaneLayout.ColumnDefinitions[6].ActualWidth, e.HorizontalChange, PreviewWidthLimit());
        ApplyPreviewLayout();
    }
    private void PreviewWidth_Completed(object sender, DragCompletedEventArgs e) => SavePreviewPreferences();
    private async void UpdatePreview()
    {
        if (_background || _closing || !_previewVisible || PreviewPanel.Visibility != Visibility.Visible) return;
        var pane = ActivePane;
        var selected = pane.PreviewSelection;
        string key = (_leftActive ? "L" : "R") + pane.CurrentPath + "|" + string.Join("|", selected.Select(x => x.FullPath + ":" + x.Modified.Ticks + ":" + x.Size));
        if (key == _previewKey) return;
        _previewKey = key;
        int version = ++_previewVersion;
        SharedPreview.ShowInformation(UiText.Get("Loading"));
        bool portable = selected.Length == 1 && selected[0].IsPortable;
        await Task.Delay(portable ? 60 : 100);
        if (version != _previewVersion || _background || _closing) return;
        if (selected.Length != 1)
        {
            SharedPreview.ShowInformation(selected.Length > 1 ? UiText.Format("SelectedCount", selected.Length) : pane.CurrentPath);
            return;
        }
        var thumbnail = portable ? pane.VisibleThumbnail(selected[0]) : null;
        try { await SharedPreview.ShowAsync(selected[0], () => pane.OpenPreviewItemAsync(selected[0]), thumbnail); }
        catch (Exception ex)
        {
            Services.AppLog.Write("preview-pane", "load failed", ex);
            if (version == _previewVersion) SharedPreview.ShowInformation(UiText.Get("PreviewFailed"));
        }
    }
}
