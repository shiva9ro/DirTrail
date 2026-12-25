using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using DirTrail.Models;
using DirTrail.Services;

namespace DirTrail.Views;

public sealed class FilePreview : Grid
{
    public static readonly DependencyProperty TypeIconItemProperty = DependencyProperty.Register(
        nameof(TypeIconItem), typeof(FileItem), typeof(FilePreview),
        new PropertyMetadata(null, (sender, args) => ((FilePreview)sender).SetItem((FileItem?)args.NewValue, false, 24, typeOnly: true)));

    public FileItem? TypeIconItem
    {
        get => (FileItem?)GetValue(TypeIconItemProperty);
        set => SetValue(TypeIconItemProperty, value);
    }

    private readonly FontIcon _icon = new() { FontSize = 22 };
    private readonly Image _image = new() { Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed };
    private CancellationTokenSource? _request;
    private FileItem? _item;
    internal FileItem? Item => _item;
    internal byte[]? DragImageBytes { get; private set; }
    private bool _enabled;
    private bool _allowNetworkThumbnails;
    private bool _networkThumbnail;
    private bool _typeOnly;
    private double _logicalSize = 24;
    private XamlRoot? _root;
    private double _scale = 1;
    private string? _typeKey;
    private bool _needsRetry;
    private bool _inViewport;
    private static long _nextDiagnosticId;
    private readonly long _diagnosticId = System.Threading.Interlocked.Increment(ref _nextDiagnosticId);
    private long _diagnosticRequest;
    private void TracePreview(string action)
    {
        if (!AppLog.DetailedLogging) return;

        string details;
        try
        {
            details = $"id={_diagnosticId} request={_diagnosticRequest} action={action} path={_item?.FullPath} dataPath={(DataContext as FileItem)?.FullPath} loaded={IsLoaded} image={_image.Source is not null} imageVisibility={_image.Visibility} fallbackVisibility={_icon.Visibility} pending={_request is not null} size={_logicalSize} bounds={ActualWidth}x{ActualHeight}";
        }
        catch (COMException)
        {
            // WinUI properties can become unavailable while the preview is being recycled.
            return;
        }

        AppLog.Write("preview-detail", details);
    }

    internal void RetryMissing()
    {
        if (_networkThumbnail && !_inViewport) return;
        if (_request is null && (_image.Source is null || _needsRetry)) Refresh(keepImage: true);
    }

    public FilePreview()
    {
        Width = 28; Height = 32;
        Children.Add(_icon); Children.Add(_image);
        EffectiveViewportChanged += (_, args) =>
        {
            var viewport = args.EffectiveViewport;
            bool visible = viewport.Width > 0 && viewport.Height > 0 && viewport.Right > 0 && viewport.Bottom > 0 &&
                viewport.Left < ActualWidth && viewport.Top < ActualHeight;
            if (_inViewport == visible) return;
            _inViewport = visible;
            if (!_enabled) return;
            if (_item?.IsPortable == true)
            {
                if (!visible) Cancel();
                else if (_request is null && (_image.Source is null || _needsRetry)) Refresh(keepImage: true);
            }
            else if (_networkThumbnail)
            {
                // The generic icon remains visible; only the network thumbnail request is cancelled.
                if (!visible && _request is not null)
                {
                    _needsRetry = true;
                    Cancel();
                }
                else if (visible && _request is null && (_image.Source is null || _needsRetry))
                    Refresh(keepImage: true);
            }
        };
        Loaded += (_, _) =>
        {
            TracePreview("loaded");
            if (_root is not null) _root.Changed -= RootChanged;
            _root = XamlRoot;
            _scale = _root?.RasterizationScale ?? 1;
            if (_root is not null) _root.Changed += RootChanged;
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            // WinUI can deliver an old Unloaded after this recycled row has loaded again.
            DispatcherQueue.TryEnqueue(() =>
            {
                if (IsLoaded) { TracePreview("unloaded-ignored-reloaded"); return; }
                if (_root is not null) _root.Changed -= RootChanged;
                _root = null;
                Cancel();
                DragImageBytes = null;
                _image.Source = null;
                _image.Visibility = Visibility.Collapsed;
                _icon.Visibility = Visibility.Visible;
                TracePreview("unloaded-cleared");
            });
        };
    }

    private void RootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (Math.Abs(_scale - sender.RasterizationScale) < 0.01) return;
        _scale = sender.RasterizationScale;
        Refresh();
    }

    public void SetItem(FileItem? item, bool enabled, double logicalSize = 24, bool typeOnly = false,
        bool allowNetworkThumbnails = false)
    {
        typeOnly |= item?.RecycleEntry is not null;
        if (ReferenceEquals(item, _item) && enabled == _enabled && logicalSize == _logicalSize &&
            typeOnly == _typeOnly && allowNetworkThumbnails == _allowNetworkThumbnails) { TracePreview("set-item-skipped"); return; }
        _item = item; _enabled = enabled;
        _typeOnly = typeOnly;
        _allowNetworkThumbnails = allowNetworkThumbnails;
        TracePreview("set-item");
        _logicalSize = logicalSize;
        Width = logicalSize + 4; Height = logicalSize + 8;
        _image.Width = _image.Height = logicalSize;
        _icon.FontSize = Math.Min(logicalSize, 48);
        Refresh();
    }

    private void Cancel()
    {
        _request?.Cancel(); _request?.Dispose(); _request = null;
    }

    internal void RefreshMetadata()
    {
        if (_item is null) return;
        if (_item.IsPortable) { if (_enabled) Refresh(keepImage: true); return; }
        string key = ShellIconService.TypeKey(_item, ShellIconService.PixelSize(_logicalSize, _scale));
        bool typeChanged = _typeKey != key;
        if (typeChanged || (_image.Source is null && _request is null) ||
            (!_typeOnly && ((_enabled && ThumbnailService.IsEligible(_item, _allowNetworkThumbnails)) || ShellIconService.NeedsIndividualIcon(_item))))
            Refresh(keepImage: !typeChanged);
    }

    private async void Refresh(bool keepImage = false)
    {
        Cancel();
        ++_diagnosticRequest;
        TracePreview("refresh-begin");
        _needsRetry = false;
        _networkThumbnail = false;
        bool hasImage = keepImage && _image.Source is not null;
        if (!hasImage)
        {
            DragImageBytes = null;
            _image.Source = null; _image.Visibility = Visibility.Collapsed;
            _icon.Visibility = Visibility.Visible;
        }
        _icon.Glyph = _item?.IconGlyph ?? "\uE7C3";
        _icon.Foreground = IconPalette.Brush(_item?.IconRgb ?? 0xA8BCD4u);
        if (!IsLoaded || _item is null || _item.Name == ".." ||
            (_item.IsPortable && (_typeOnly || !_enabled || !_inViewport || !ThumbnailService.IsPortableEligible(_item)))) { TracePreview("refresh-skipped"); return; }
        var item = _item;
        bool thumbnails = _enabled;
        int size = ShellIconService.PixelSize(_logicalSize, _scale);
        _typeKey = item.IsPortable ? null : ShellIconService.TypeKey(item, size);
        var request = _request = new CancellationTokenSource();
        var token = request.Token;
        try
        {
            if (item.IsPortable)
            {
                // Let rapid scrolling settle, and never send virtual portable paths to Win32 icon APIs.
                await System.Threading.Tasks.Task.Delay(60, token);
                if (!_inViewport || !IsLoaded) return;
                var bytes = await ThumbnailService.GetPortableAsync(item, token);
                token.ThrowIfCancellationRequested();
                _needsRetry = bytes is null;
                await ShowImageAsync(bytes, token);
                return;
            }
            // Paint the shared extension/folder icon first. No target-file access.
            if (!hasImage)
            {
                // Only this visible unresolved row retries. Successful shared icons stay cached.
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    if (attempt > 0) await System.Threading.Tasks.Task.Delay(attempt == 1 ? 500 : 1500, token);
                    token.ThrowIfCancellationRequested();
                    if (!ReferenceEquals(_request, request) || !IsLoaded) return;
                    try
                    {
                        var generic = await ShellIconService.GetTypeAsync(item, size, token, retryFailed: attempt > 0);
                        await ShowImageAsync(generic, token);
                        if (generic is not null)
                        {
                            if (attempt > 0) AppLog.Write("preview", $"type recovered attempt={attempt + 1} path={item.FullPath}");
                            break;
                        }
                        AppLog.Write("preview", $"type empty attempt={attempt + 1} path={item.FullPath}");
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { AppLog.Write("preview", $"type failed attempt={attempt + 1} path={item.FullPath}", ex); }
                }
            }
            if (_typeOnly) return;
            // Avoid work for rows crossed during fast scrolling.
            await System.Threading.Tasks.Task.Delay(120, token);
            if (ShellIconService.NeedsIndividualIcon(item))
                {
                var bytes = await ShellIconService.GetIndividualAsync(item, size, token, retryFailed: true);
                if (bytes is null) { _needsRetry = true; AppLog.Write("preview-detail", $"individual empty path={item.FullPath}"); }
                await ShowImageAsync(bytes, token);
            }
            if (thumbnails && ThumbnailService.IsEligible(item, _allowNetworkThumbnails))
            {
                bool allowNetwork = _allowNetworkThumbnails;
                bool isNetwork = await ThumbnailService.IsNetworkPathAsync(item.FullPath, token);
                token.ThrowIfCancellationRequested();
                if (isNetwork)
                {
                    if (!allowNetwork) return;
                    _networkThumbnail = true;
                    if (!_inViewport)
                    {
                        _needsRetry = true;
                        return;
                    }
                }
                var bytes = await ThumbnailService.GetClassifiedAsync(item, token, size,
                    retryFailed: true, allowNetwork: allowNetwork, isNetwork: isNetwork);
                if (bytes is null) { _needsRetry = true; AppLog.Write("preview-detail", $"thumbnail empty path={item.FullPath}"); }
                await ShowImageAsync(bytes, token);
            }
        }
        catch (OperationCanceledException) { /* Row recycled or replaced; its next request owns the image. */ }
        catch (Exception ex) { _needsRetry = true; AppLog.Write("preview", $"individual/thumbnail failed path={item.FullPath}", ex); }
        finally
        {
            if (ReferenceEquals(_request, request)) { _request = null; request.Dispose(); TracePreview("refresh-end"); }
        }
    }

    private async System.Threading.Tasks.Task ShowImageAsync(byte[]? bytes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (bytes is null) return;
        var bitmap = await PreviewImages.GetAsync(bytes);
        token.ThrowIfCancellationRequested();
        DragImageBytes = bytes;
        _image.Source = bitmap;
        _image.Visibility = Visibility.Visible;
        _icon.Visibility = Visibility.Collapsed;
        TracePreview("image-assigned");
    }
}
