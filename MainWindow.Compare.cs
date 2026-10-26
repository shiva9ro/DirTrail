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
                Title = "左右の表示項目を比較",
                Content = $"差分：左 {result.Left.Length} 件 / 右 {result.Right.Length} 件\n" +
                    $"サイズ・更新日時が一致するファイル：{result.MatchingFiles} 件\n" +
                    $"同名フォルダー（内容は未比較）：{result.UncheckedFolders} 件\n\n" +
                    "現在表示中の項目だけを比較します。隠し項目や絞り込みで見えない項目、配下は対象外です。\n" +
                    "更新日時の差は2秒まで許容します。ファイル内容の一致を保証するものではありません。",
                PrimaryButtonText = "左右の差分を選択", CloseButtonText = "閉じる"
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && Unchanged())
            {
                LeftPane.SelectComparisonPaths(result.Left);
                RightPane.SelectComparisonPaths(result.Right);
            }
        }
        catch (Exception ex)
        {
            AppStatus.Title = "比較できませんでした";
            AppStatus.Message = ex.Message;
            AppStatus.IsOpen = true;
        }
        finally { _comparing = false; }
    }
}
