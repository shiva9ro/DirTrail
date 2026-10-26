using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DirTrail.Models;
using DirTrail.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Storage.Streams;
using Windows.System;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace DirTrail.Views;

public sealed partial class FilePane
{
    private async void FileList_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Space || _inlineEditor is not null) return;
        foreach (var key in new[] { VirtualKey.Control, VirtualKey.Shift, VirtualKey.Menu })
            if ((Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0) return;
        // Space in an editor or a row button must retain that control's native behavior.
        for (var node = e.OriginalSource as DependencyObject; node is not null && node != FileList; node = VisualTreeHelper.GetParent(node))
            if (node is TextBox or Button) return;
        if (SelectedEntries().Length != 1) return;
        e.Handled = true;
        AppLog.Write("quick-look", $"space selected={SelectedEntries().Length} pane={Name}");
        try { await ShowQuickLookAsync(); }
        catch (Exception ex)
        {
            AppLog.Write("quick-look", "open failed", ex);
            SetCopyStatus("プレビューを開けませんでした", ex.Message, InfoBarSeverity.Warning);
        }
    }

    internal string OfficePreviewToolPath { get; set; } = "";
    private static async Task<(byte[] Bytes, bool Truncated)> ReadPortableTextAsync(string path, int limit, CancellationToken token)
    {
        var file = await PortableDeviceService.GetFileAsync(path, token);
        using var native = await file.OpenReadAsync();
        token.ThrowIfCancellationRequested();
        using var stream = native.AsStreamForRead();
        return await PortableDeviceService.ReadPreviewBytesAsync(stream, limit, token);
    }
    private bool _quickLookOpen;
    private async Task ShowQuickLookAsync()
    {
        if (_quickLookOpen || SelectedEntries() is not { Length: 1 } selection) return;
        var entry = selection[0];
        var browse = _items.Where(item => item.Name != "..").ToArray();
        int fileIndex = Array.FindIndex(browse, item => item.FullPath == entry.FullPath);
        if (fileIndex < 0) { browse = new[] { entry }; fileIndex = 0; }
        _quickLookOpen = true;
        bool closed = false;
        using var cancellation = new CancellationTokenSource();
        var status = new TextBlock { Text = "読み込み中…", TextWrapping = TextWrapping.Wrap };
        var image = new Image { Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed };
        var text = new TextBlock { IsTextSelectionEnabled = true, TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Consolas"), FontSize = 13 };
        var textScroll = new ScrollViewer { Content = text, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed };
        var body = new Grid { Height = Math.Max(120, Math.Min(480, XamlRoot.Size.Height - 250)),
            Width = Math.Max(180, Math.Min(440, XamlRoot.Size.Width - 100)) };
        body.Children.Add(image); body.Children.Add(textScroll);
        var media = new MediaPlayerElement { AreTransportControlsEnabled = true, Visibility = Visibility.Collapsed };
        body.Children.Add(media);
        MediaPlayer? mediaPlayer = null;
        MediaSource? mediaSource = null;
        void ReleaseMedia()
        {
            media.SetMediaPlayer(null);
            if (mediaPlayer is not null) { mediaPlayer.Source = null; mediaPlayer.Dispose(); mediaPlayer = null; }
            mediaSource?.Dispose(); mediaSource = null;
            media.Visibility = Visibility.Collapsed;
        }
        var previous = new Button { Content = "前のページ", IsEnabled = false };
        var next = new Button { Content = "次のページ", IsEnabled = false };
        var pageLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var pages = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Visibility = Visibility.Collapsed };
        pages.Children.Add(previous); pages.Children.Add(pageLabel); pages.Children.Add(next);
        var panel = new StackPanel { Spacing = 10 };
        var previousFile = new Button { Content = "前のファイル" };
        var nextFile = new Button { Content = "次のファイル" };
        var filePosition = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var navigation = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        navigation.Children.Add(previousFile); navigation.Children.Add(filePosition); navigation.Children.Add(nextFile);
        panel.Children.Add(navigation);
        panel.Children.Add(status); panel.Children.Add(body); panel.Children.Add(pages);
        var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = entry.Name, Content = panel,
            CloseButtonText = "閉じる", PrimaryButtonText = "既定のアプリで開く" };
        panel.KeyDown += (_, e) => { if (e.Key == VirtualKey.Escape) { e.Handled = true; dialog.Hide(); } };
        byte[]? data = null;
        uint currentPage = 0, pageCount = 0;
        bool rendering = false;
        bool pdf = false, picture = false, textual = false, loading = false;
        void UpdateNavigation()
        {
            previousFile.IsEnabled = !loading && !rendering && fileIndex > 0;
            nextFile.IsEnabled = !loading && !rendering && fileIndex + 1 < browse.Length;
            filePosition.Text = $"{fileIndex + 1} / {browse.Length}";
        }
        async Task<IRandomAccessStream> OpenRenderInputAsync()
        {
            if (entry.IsPortable)
            {
                var file = await PortableDeviceService.GetFileAsync(entry.FullPath, cancellation.Token);
                // Do not abandon an acquired native stream on cancellation; RenderAsync owns/disposes it.
                var stream = await file.OpenReadAsync();
                AppLog.Write("portable-preview", $"stream opened path={entry.FullPath}");
                return stream;
            }
            var memory = new InMemoryRandomAccessStream();
            try
            {
                using var writer = new DataWriter(memory.GetOutputStreamAt(0));
                writer.WriteBytes(data!); await writer.StoreAsync();
                return memory;
            }
            catch { memory.Dispose(); throw; }
        }
        async Task RenderAsync()
        {
            if (closed || (!entry.IsPortable && data is null) || rendering) return;
            rendering = true; UpdateNavigation(); previous.IsEnabled = next.IsEnabled = false;
            try
            {
                // Each render retains its stream until decoding finishes, even if the dialog closes.
                using var input = await OpenRenderInputAsync();
                if (closed) return;
                ulong limit = pdf ? 128UL * 1024 * 1024 : 32UL * 1024 * 1024;
                if (input.Size > limit) throw new IOException("プレビューのサイズ上限を超えています。既定のアプリで開いてください。");
                input.Seek(0);
                var bitmap = new BitmapImage { DecodePixelWidth = 1600 };
                if (pdf)
                {
                    var document = await PdfDocument.LoadFromStreamAsync(input);
                    if (closed) return;
                    pageCount = document.PageCount;
                    if (pageCount == 0) throw new IOException("PDFにページがありません。");
                    using var page = document.GetPage(currentPage);
                    using var output = new InMemoryRandomAccessStream();
                    double scale = Math.Min(1, 1600 / Math.Max(page.Size.Width, page.Size.Height));
                    await page.RenderToStreamAsync(output, new PdfPageRenderOptions {
                        DestinationWidth = (uint)Math.Max(1, page.Size.Width * scale),
                        DestinationHeight = (uint)Math.Max(1, page.Size.Height * scale) });
                    output.Seek(0);
                    if (closed) return;
                    await bitmap.SetSourceAsync(output);
                }
                else await bitmap.SetSourceAsync(input);
                if (closed) return;
                image.Source = bitmap; image.Visibility = Visibility.Visible;
                status.Text = entry.FullPath;
                if (pdf) { pages.Visibility = Visibility.Visible; pageLabel.Text = $"{currentPage + 1} / {pageCount}"; }
            }
            catch (Exception ex)
            {
                AppLog.Write("quick-look", $"render failed path={entry.FullPath}", ex);
                if (!closed) status.Text = "プレビューできませんでした。既定のアプリで開いてください。\n" + ex.Message;
            }
            finally
            {
                rendering = false;
                if (!closed) UpdateNavigation();
                if (!closed) { previous.IsEnabled = currentPage > 0; next.IsEnabled = currentPage + 1 < pageCount; }
            }
        }
        previous.Click += async (_, _) => { if (rendering || currentPage == 0) return; currentPage--; await RenderAsync(); };
        next.Click += async (_, _) => { if (rendering || currentPage + 1 >= pageCount) return; currentPage++; await RenderAsync(); };
        async Task LoadAsync()
        {
            loading = true;
            ReleaseMedia();
            UpdateNavigation();
            dialog.Title = entry.Name;
            data = null; currentPage = pageCount = 0;
            image.Source = null; image.Visibility = textScroll.Visibility = pages.Visibility = Visibility.Collapsed;
            text.Text = ""; status.Text = "読み込み中…";
            body.Height = Math.Max(120, Math.Min(440, XamlRoot.Size.Height - 300));
        string extension = Path.GetExtension(entry.Name).ToLowerInvariant();
        pdf = extension == ".pdf";
        picture = new[] { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".ico", ".heic", ".heif", ".avif" }.Contains(extension);
        textual = new[] { ".txt", ".log", ".csv", ".tsv", ".md", ".markdown", ".json", ".xml", ".yaml", ".yml", ".ini", ".toml", ".cs", ".py", ".rs", ".js", ".ts", ".css", ".html", ".ps1", ".cmd", ".sql" }.Contains(extension);
            try
            {
                bool video = entry.IsPortable && !entry.IsDirectory && new[] { ".mp4", ".mov", ".mkv", ".avi", ".webm", ".wmv", ".mp3", ".m4a", ".wav", ".flac" }.Contains(extension);
                if (video)
                {
                    var file = await PortableDeviceService.GetFileAsync(entry.FullPath, cancellation.Token);
                    if (closed) return;
                    mediaSource = MediaSource.CreateFromStorageFile(file);
                    var player = new MediaPlayer { AutoPlay = false };
                    mediaPlayer = player;
                    player.MediaFailed += (_, failure) => DispatcherQueue.TryEnqueue(() =>
                    {
                        if (closed || mediaPlayer != player) return;
                        AppLog.Write("portable-preview", $"media failed path={entry.FullPath} error={failure.Error} message={failure.ErrorMessage}");
                        status.Text = "この動画・音声をプレビューできませんでした。既定のアプリで開いてください。";
                    });
                    player.Source = mediaSource;
                    media.SetMediaPlayer(player); media.Visibility = Visibility.Visible;
                    status.Text = "端末から再生します。再生ボタンを押してください。";
                    return;
                }
                if (entry.IsPortable && !entry.IsDirectory && (pdf || picture))
                {
                    await RenderAsync();
                    return;
                }
                bool office = !entry.IsDirectory && new[] { ".doc", ".docx", ".xls", ".xlsx", ".xlsm", ".ppt", ".pptx" }.Contains(extension);
                if (office)
                {
                    status.Text = "文書から文字を抽出中…";
                    string path = entry.FullPath, tool = OfficePreviewToolPath;
                    var officeToken = cancellation.Token;
                    if (entry.IsPortable)
                    {
                        status.Text = "文字抽出用の一時コピーを取得中…";
                        path = await PortableDeviceService.PrepareOpenAsync(path, officeToken);
                        if (closed) return;
                    }
                    var extracted = await Task.Run(() => OfficeTextPreview.ExtractAsync(path, tool, officeToken), officeToken);
                    if (closed) return;
                    text.Text = extracted.Text;
                    textScroll.Visibility = Visibility.Visible;
                    status.Text = extracted.Text.Length == 0 ? "抽出できる文字がありませんでした。画像内の文字は対象外です。"
                        : "文字プレビュー（書式・画像は再現しません）" + (extracted.Truncated ? " · 先頭20万文字まで表示" : "");
                    return;
                }
                if (entry.IsDirectory || (!pdf && !picture && !textual))
                {
                    body.Height = 120; textScroll.Visibility = Visibility.Visible;
                    status.Text = "この形式はファイル情報を表示します。";
                    text.Text = $"{entry.FullPath}\n種類: {entry.Type}\n更新日時: {entry.ModifiedText}";
                    return;
                }
                int limit = textual ? 1024 * 1024 : pdf ? 128 * 1024 * 1024 : 32 * 1024 * 1024;
                var token = cancellation.Token;
                var loaded = entry.IsPortable
                    ? await ReadPortableTextAsync(entry.FullPath, limit, token)
                    : await DirectoryWork.RunAsync(() =>
                {
                    using var file = new FileStream(entry.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    if (!textual && file.Length > limit) throw new IOException("プレビューのサイズ上限を超えています。既定のアプリで開いてください。");
                    using var buffer = new MemoryStream();
                    var block = new byte[65536];
                    while (buffer.Length < limit)
                    {
                        token.ThrowIfCancellationRequested();
                        int read = file.Read(block, 0, (int)Math.Min(block.Length, limit - buffer.Length));
                        if (read == 0) break;
                        buffer.Write(block, 0, read);
                    }
                    return (Bytes: buffer.ToArray(), Truncated: file.Length > limit);
                }, token);
                if (closed) return;
                data = loaded.Bytes;
                if (textual)
                {
                    using var reader = new StreamReader(new MemoryStream(data), new System.Text.UTF8Encoding(false, true), true);
                    text.Text = await reader.ReadToEndAsync();
                    if (closed) return;
                    textScroll.Visibility = Visibility.Visible;
                    status.Text = loaded.Truncated ? "先頭1MBを表示しています。" : entry.FullPath;
                }
                else await RenderAsync();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                AppLog.Write("quick-look", $"load failed path={entry.FullPath}", ex);
                if (!closed) status.Text = "プレビューできませんでした。\n" + ex.Message;
            }
            finally { loading = false; if (!closed) UpdateNavigation(); }
        }
        async Task MoveFileAsync(int delta)
        {
            int target = fileIndex + delta;
            if (closed || loading || rendering || target < 0 || target >= browse.Length) return;
            fileIndex = target; entry = browse[target];
            await LoadAsync();
        }
        previousFile.Click += async (_, _) => await MoveFileAsync(-1);
        nextFile.Click += async (_, _) => await MoveFileAsync(1);
        dialog.Opened += async (_, _) => await LoadAsync();
        dialog.Closed += (_, _) => { closed = true; cancellation.Cancel(); ReleaseMedia(); };
        ContentDialogResult result;
        try { result = await dialog.ShowAsync(); }
        finally { closed = true; cancellation.Cancel(); ReleaseMedia(); _quickLookOpen = false; }
        if (result == ContentDialogResult.Primary) await OpenEntriesAsync(new[] { entry });
    }
}
