using System;
using System.Linq;
using System.Threading.Tasks;
using DirTrail.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;

namespace DirTrail;

public sealed partial class MainWindow
{
    private bool _recycleBinOpen;
    private async void RecycleBin_Requested(object? sender, EventArgs args)
    {
        if (_recycleBinOpen) return;
        _recycleBinOpen = true;
        bool closed = false, busy = false;
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var list = new ListView { SelectionMode = ListViewSelectionMode.Extended, Height = Math.Max(120, Math.Min(450, WindowRoot.XamlRoot.Size.Height - 260)),
            ItemTemplate = (DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                <StackPanel Spacing="3" Margin="0,4">
                    <TextBlock Text="{Binding Name}" TextTrimming="CharacterEllipsis"/>
                    <TextBlock Text="{Binding OriginalLocation}" FontSize="12" TextTrimming="CharacterEllipsis"/>
                    <TextBlock Text="{Binding DeletedAt}" FontSize="12"/>
                </StackPanel>
            </DataTemplate>
            """) };
        var restore = new Button { Content = "元に戻す" };
        var delete = new Button { Content = "完全削除" };
        var empty = new Button { Content = "空にする" };
        var refresh = new Button { Content = "更新" };
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        toolbar.Children.Add(restore); toolbar.Children.Add(delete); toolbar.Children.Add(empty); toolbar.Children.Add(refresh);
        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(toolbar); content.Children.Add(new TextBlock { Text = "名前 / 元の場所 / 削除日時", FontSize = 12 });
        content.Children.Add(list); content.Children.Add(status);
        var dialog = new ContentDialog { XamlRoot = WindowRoot.XamlRoot, Title = "ごみ箱", CloseButtonText = "閉じる", Content = content };
        void Update()
        {
            restore.IsEnabled = delete.IsEnabled = !busy && list.SelectedItems.Count > 0;
            empty.IsEnabled = !busy && list.Items.Count > 0;
            refresh.IsEnabled = list.IsEnabled = !busy;
        }
        async Task Reload()
        {
            var entries = await RecycleBinService.ReadAsync();
            if (closed) return;
            list.ItemsSource = entries;
            status.Text = $"{entries.Length}項目";
        }
        async Task Run(Func<Task> action)
        {
            if (closed || busy) return;
            busy = true; Update(); status.Text = "処理中…";
            try { await action(); }
            catch (Exception ex)
            {
                AppLog.Write("recycle-bin", "operation failed", ex);
                if (!closed) status.Text = "処理できませんでした。更新して状態を確認してください。\n" + ex.Message;
            }
            finally { busy = false; if (!closed) Update(); }
        }
        async Task Operate(bool restoreItems)
        {
            var paths = list.SelectedItems.Cast<RecycleEntry>().Select(item => item.ShellPath).ToArray();
            if (paths.Length == 0) return;
            await Run(async () => { await RecycleBinService.InvokeAsync(paths, restoreItems, WinRT.Interop.WindowNative.GetWindowHandle(this)); if (!closed) await Reload(); });
        }
        restore.Click += async (_, _) => await Operate(true);
        delete.Click += async (_, _) => await Operate(false);
        empty.Click += async (_, _) => await Run(async () => { await RecycleBinService.EmptyAsync(WinRT.Interop.WindowNative.GetWindowHandle(this)); if (!closed) await Reload(); });
        refresh.Click += async (_, _) => await Run(Reload);
        list.SelectionChanged += (_, _) => Update();
        dialog.Opened += async (_, _) => await Run(Reload);
        dialog.Closed += (_, _) => closed = true;
        Update();
        try { await dialog.ShowAsync(); }
        catch (Exception ex) { AppLog.Write("recycle-bin", "show failed", ex); }
        finally { closed = true; _recycleBinOpen = false; }
    }
}
