using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using DirTrail.Services;

namespace DirTrail.Views;

public sealed partial class FolderTree
{
    private MenuFlyout CreatePlaceAddMenu(bool network)
    {
        var menu = new MenuFlyout();
        string current = _activePath;
        var addCurrent = new MenuFlyoutItem { Text = network ? "現在のネットワークの場所を追加" : "現在の場所を追加",
            IsEnabled = !string.IsNullOrEmpty(current) && (!network || current.StartsWith(@"\\", StringComparison.Ordinal)) };
        addCurrent.Click += async (_, _) => await AddPlaceAsync(network, current);
        var specify = new MenuFlyoutItem { Text = "パスを指定して追加…" };
        specify.Click += async (_, _) => await AddPlaceAsync(network, null);
        menu.Items.Add(addCurrent); menu.Items.Add(specify);
        return menu;
    }
    private async Task AddPlaceAsync(bool network, string? current)
    {
        await Task.Yield();
        var input = new TextBox { Header = network ? "ネットワーク共有のパス" : "フォルダーのパス", Text = current ?? "" };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(input); body.Children.Add(error);
        var dialog = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ElementTheme.Dark,
            Title = network ? "ネットワークに追加" : "お気に入りに追加", Content = body,
            PrimaryButtonText = "追加", CloseButtonText = "キャンセル", DefaultButton = ContentDialogButton.Primary };
        async Task Save(string text)
        {
            string path = Environment.ExpandEnvironmentVariables(text.Trim().Trim('"'));
            if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("フォルダーの絶対パスを指定してください。");
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (network && !path.StartsWith(@"\\", StringComparison.Ordinal)) throw new ArgumentException("ネットワーク共有のパスを指定してください。");
            if (!await DirectoryWork.RunAsync(() => Directory.Exists(path))) throw new IOException("フォルダーにアクセスできません。");
            if (!network) { AddFavorite(path); if (!_favorites.Any(p => SamePath(p, path))) throw new IOException("保存できませんでした。"); return; }
            string root = path;
            if (_networkShares.Any(p => SamePath(p, root))) return;
            if (!WritePaths(NetworkFile, _networkShares.Append(root))) throw new IOException("保存できませんでした。");
            _networkShares.Add(root);
            foreach (var state in new[] { _left, _right })
                if (!state.Network.Children.Any(node => node.Content is FolderEntry entry && SamePath(entry.Path, root)))
                    state.Network.Children.Add(Folder(root, root.TrimEnd('\\'), "network"));
        }
        if (current is not null)
        {
            try { await Save(current); return; }
            catch (Exception ex) { error.Text = ex.Message; }
        }
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            dialog.IsPrimaryButtonEnabled = false;
            try { await Save(input.Text); }
            catch (Exception ex) { args.Cancel = true; error.Text = ex.Message; }
            finally { dialog.IsPrimaryButtonEnabled = true; deferral.Complete(); }
        };
        try { await dialog.ShowAsync(); }
        catch (Exception ex) { AppLog.Write("places", "add dialog failed", ex); }
    }
}
