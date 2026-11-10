using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using DirTrail.Services;

namespace DirTrail;

public sealed partial class MainWindow
{
    private bool _comparing;
    private async void Compare_Click(object sender, RoutedEventArgs e)
    {
        if (!_dualPane || _comparing || LeftPane.IsOperationBusy || RightPane.IsOperationBusy) return;
        _comparing = true;
        try
        {
            var left = LeftPane.ComparisonSnapshot();
            var right = RightPane.ComparisonSnapshot();
            string leftPath = LeftPane.CurrentPath, rightPath = RightPane.CurrentPath;
            var result = await Task.Run(() => FolderComparison.Compare(left, right));
            bool Unchanged() => leftPath == LeftPane.CurrentPath && rightPath == RightPane.CurrentPath &&
                left.SequenceEqual(LeftPane.ComparisonSnapshot()) && right.SequenceEqual(RightPane.ComparisonSnapshot());
            if (!Unchanged()) return;
            var dialog = new ContentDialog
            {
                XamlRoot = WindowRoot.XamlRoot, RequestedTheme = ElementTheme.Dark,
                Title = UiText.Get("CompareTitle"),
                Content = UiText.Format("CompareCounts", result.Left.Length, result.Right.Length) +
                    UiText.Format("CompareMatches", result.MatchingFiles) +
                    UiText.Format("CompareFolders", result.UncheckedFolders) +
                    UiText.Get("CompareHelp") +
                    UiText.Get("CompareTimeHelp"),
                PrimaryButtonText = UiText.Get("SelectDifferences"), CloseButtonText = UiText.Get("Close")
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && Unchanged())
            {
                LeftPane.SelectComparisonPaths(result.Left);
                RightPane.SelectComparisonPaths(result.Right);
            }
        }
        catch (Exception ex)
        {
            AppStatus.Title = UiText.Get("CompareFailed");
            AppStatus.Message = UiText.ErrorMessage(ex.Message);
            AppStatus.IsOpen = true;
        }
        finally { _comparing = false; }
    }
}
