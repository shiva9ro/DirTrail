using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DirTrail.Models;
using DirTrail.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Storage.Streams;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace DirTrail.Views;

public sealed class SelectionPreview : Grid
{
    private Action? _release;
    public void Clear() { _release?.Invoke(); _release = null; Children.Clear(); }
    public void ShowInformation(string message) { Clear(); Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }); }
    internal async Task ShowAsync(FileItem entry, Func<Task> openItem, byte[]? thumbnail = null)
    {
        Clear();
        bool closed = false;
        var cancellation = new CancellationTokenSource();
        var requestToken = cancellation.Token;
        var status = new TextBlock { Text = UiText.Get("Loading"), TextWrapping = TextWrapping.Wrap };
        var image = new Image { Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed };
        var text = new TextBlock { IsTextSelectionEnabled = true, TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Consolas"), FontSize = 13 };
        var textScroll = new ScrollViewer { Content = text, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed };
        var body = new Grid();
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
        var previous = new Button { Content = UiText.Get("PreviousPage"), IsEnabled = false };
        var next = new Button { Content = UiText.Get("NextPage"), IsEnabled = false };
        var pageLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var pages = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Visibility = Visibility.Collapsed };
        pages.Children.Add(previous); pages.Children.Add(pageLabel); pages.Children.Add(next);
        var title = new TextBlock { Text = entry.Name, FontSize = 18, TextWrapping = TextWrapping.Wrap };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(title, "PreviewItemTitle");
        var open = new Button { Content = UiText.Get("OpenDefaultApp") };
        open.Click += async (_, _) => { try { await openItem(); } catch (Exception ex) { if (!closed) status.Text = UiText.ErrorMessage(ex.Message); } };
        var header = new StackPanel { Spacing = 8 };
        header.Children.Add(title); header.Children.Add(status);
        var footer = new StackPanel { Spacing = 8 };
        footer.Children.Add(pages);
        string size = entry.IsDirectory ? "" : entry.SizeText;
        string metadata = entry.Type;
        if (size.Length > 0) metadata += " · " + size;
        if (entry.ModifiedText.Length > 0) metadata += " · " + entry.ModifiedText;
        footer.Children.Add(new TextBlock { Text = metadata, TextWrapping = TextWrapping.Wrap });
        footer.Children.Add(open);
        var panel = new Grid { RowSpacing = 12 };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.Children.Add(header); Grid.SetRow(body, 1); panel.Children.Add(body);
        Grid.SetRow(footer, 2); panel.Children.Add(footer); Children.Add(panel);
        _release = () => { closed = true; cancellation.Cancel(); cancellation.Dispose(); ReleaseMedia(); image.Source = null; };
        byte[]? data = null;
        uint currentPage = 0, pageCount = 0;
        bool rendering = false;
        bool pdf = false, picture = false, textual = false;
        async Task RenderAsync()
        {
            if (closed || (!entry.IsPortable && data is null) || rendering) return;
            rendering = true; previous.IsEnabled = next.IsEnabled = false;
            try
            {
                int limit = (pdf ? 128 : 32) * 1024 * 1024;
                if (entry.IsPortable && data is null)
                    data = await PortableDeviceService.ReadRenderInputAsync(entry.FullPath, limit, requestToken);
                if (closed) return;
                if (data!.Length > limit) throw new IOException(UiText.Get("PreviewSizeLimit"));
                using var input = new MemoryStream(data, writable: false).AsRandomAccessStream();
                var timer = System.Diagnostics.Stopwatch.StartNew();
                var bitmap = new BitmapImage { DecodePixelWidth = 1600 };
                if (pdf)
                {
                    var document = await PdfDocument.LoadFromStreamAsync(input);
                    if (closed) return;
                    pageCount = document.PageCount;
                    if (pageCount == 0) throw new IOException(UiText.Get("PdfNoPages"));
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
                if (entry.IsPortable) AppLog.Write("portable-preview", $"renderMs={timer.ElapsedMilliseconds} path={entry.FullPath}");
                status.Text = entry.FullPath;
                if (pdf) { pages.Visibility = Visibility.Visible; pageLabel.Text = $"{currentPage + 1} / {pageCount}"; }
            }
            catch (OperationCanceledException) when (closed) { }
            catch (Exception ex)
            {
                AppLog.Write("preview-pane", $"render failed path={entry.FullPath}", ex);
                if (!closed) status.Text = UiText.Get("PreviewDefaultError") + UiText.ErrorMessage(ex.Message);
            }
            finally
            {
                rendering = false;
                if (!closed) { previous.IsEnabled = currentPage > 0; next.IsEnabled = currentPage + 1 < pageCount; }
            }
        }
        previous.Click += async (_, _) => { if (rendering || currentPage == 0) return; currentPage--; await RenderAsync(); };
        next.Click += async (_, _) => { if (rendering || currentPage + 1 >= pageCount) return; currentPage++; await RenderAsync(); };
        async Task LoadAsync()
        {

            ReleaseMedia();

            data = null; currentPage = pageCount = 0;
            image.Source = null; image.Visibility = textScroll.Visibility = pages.Visibility = Visibility.Collapsed;
            text.Text = ""; status.Text = UiText.Get("Loading");

            string extension = Path.GetExtension(entry.Name).ToLowerInvariant();
            pdf = extension == ".pdf";
            picture = new[] { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".ico", ".heic", ".heif", ".avif" }.Contains(extension);
            textual = new[] { ".txt", ".log", ".csv", ".tsv", ".md", ".markdown", ".json", ".xml", ".yaml", ".yml", ".ini", ".toml", ".cs", ".py", ".rs", ".js", ".ts", ".css", ".html", ".ps1", ".cmd", ".sql" }.Contains(extension);
            try
            {
                bool video = !entry.IsDirectory && new[] { ".mp4", ".mov", ".mkv", ".avi", ".webm", ".wmv", ".mp3", ".m4a", ".wav", ".flac" }.Contains(extension);
                if (video)
                {
                    var file = entry.IsPortable ? await PortableDeviceService.GetFileAsync(entry.FullPath, requestToken)
                        : await Windows.Storage.StorageFile.GetFileFromPathAsync(entry.FullPath);
                    if (closed) return;
                    mediaSource = MediaSource.CreateFromStorageFile(file);
                    var player = new MediaPlayer { AutoPlay = false };
                    mediaPlayer = player;
                    player.MediaFailed += (_, failure) => DispatcherQueue.TryEnqueue(() =>
                    {
                        if (closed || mediaPlayer != player) return;
                        AppLog.Write("preview-pane", AppLog.DetailedLogging
                            ? $"portable media failed path={entry.FullPath} error={failure.Error} message={failure.ErrorMessage}"
                            : $"portable media failed error={failure.Error}");
                        status.Text = UiText.Get("MediaPreviewFailed");
                    });
                    player.Source = mediaSource;
                    media.SetMediaPlayer(player); media.Visibility = Visibility.Visible;
                    status.Text = UiText.Get("PressPlay");
                    return;
                }
                if (entry.IsPortable && !entry.IsDirectory && (pdf || picture))
                {
                    var render = RenderAsync();
                    if (picture && thumbnail is not null && image.Source is null)
                    {
                        try
                        {
                            var cached = await PreviewImages.GetAsync(thumbnail);
                            if (!closed && image.Source is null)
                            {
                                image.Source = cached;
                                image.Visibility = Visibility.Visible;
                            }
                        }
                        catch (Exception ex) { AppLog.Write("portable-preview", "cached image decode failed", ex); }
                    }
                    await render;
                    return;
                }
                bool office = !entry.IsDirectory && new[] { ".doc", ".docx", ".xls", ".xlsx", ".xlsm", ".ppt", ".pptx" }.Contains(extension);
                if (office)
                {
                    status.Text = UiText.Get("ExtractingText");
                    string path = entry.FullPath;
                    var officeToken = requestToken;
                    if (entry.IsPortable)
                    {
                        status.Text = UiText.Get("FetchingTextCopy");
                        path = await PortableDeviceService.PrepareOpenAsync(path, officeToken);
                        if (closed) return;
                    }
                    var extracted = await Task.Run(() => OfficeTextPreview.ExtractAsync(path, officeToken), officeToken);
                    if (closed) return;
                    text.Text = extracted.Text;
                    textScroll.Visibility = Visibility.Visible;
                    status.Text = extracted.Text.Length == 0 ? UiText.Get("NoExtractedText")
                        : UiText.Get("TextPreviewHelp") + (extracted.Truncated ? UiText.Get("TextPreviewTruncated") : "");
                    return;
                }
                if (entry.IsDirectory || (!pdf && !picture && !textual))
                {
                    textScroll.Visibility = Visibility.Visible;
                    status.Text = UiText.Get("PreviewFileInfo");
                    text.Text = UiText.Format("PreviewMetadata", entry.FullPath, entry.Type, entry.ModifiedText);
                    return;
                }
                int limit = textual ? 1024 * 1024 : pdf ? 128 * 1024 * 1024 : 32 * 1024 * 1024;
                var token = requestToken;
                var loaded = entry.IsPortable
                    ? await ReadPortableTextAsync(entry.FullPath, limit, token)
                    : await DirectoryWork.RunAsync(() =>
                {
                    using var file = new FileStream(entry.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    if (!textual && file.Length > limit) throw new IOException(UiText.Get("PreviewSizeLimit"));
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
                    status.Text = loaded.Truncated ? UiText.Get("PreviewFirstMb") : entry.FullPath;
                }
                else await RenderAsync();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                AppLog.Write("preview-pane", $"load failed path={entry.FullPath}", ex);
                if (!closed) status.Text = UiText.Get("PreviewErrorPrefix") + UiText.ErrorMessage(ex.Message);
            }

        }
        await LoadAsync();
    }
    private static async Task<(byte[] Bytes, bool Truncated)> ReadPortableTextAsync(string path, int limit, CancellationToken token)
    {
        var file = await PortableDeviceService.GetFileAsync(path, token);
        using var native = await file.OpenReadAsync();
        token.ThrowIfCancellationRequested();
        using var stream = native.AsStreamForRead();
        return await PortableDeviceService.ReadPreviewBytesAsync(stream, limit, token);
    }
}
