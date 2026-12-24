using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;
using Windows.UI;

namespace Clutch;

internal sealed record LoadedAttachmentPreview(
    string FilePath,
    AttachmentPreviewKind Kind,
    ImageSource? Image = null,
    TextPreviewSnippet? Text = null,
    uint PdfPageCount = 0);

/// <summary>
/// Non-locking asynchronous attachment preview loader and bounded thumbnail cache
/// supporting Images, Video posters, Audio album art, PDF pages, and UTF-8 Text snippets.
/// </summary>
internal sealed class AttachmentPreviewService
{
    private const long MaxDirectImageBytes = 40L * 1024 * 1024;
    private const long MaxPdfBytes = 64L * 1024 * 1024;
    private const int MaxCachedThumbnails = 48;

    private readonly record struct CacheKey(string Path, long LastWriteTicks, long Length, int TargetPx);
    private readonly Dictionary<CacheKey, ImageSource> thumbnailCache = new();
    private readonly LinkedList<CacheKey> cacheOrder = new();

    public async Task<ImageSource?> LoadThumbnailAsync(
        string filePath,
        AttachmentPreviewKind kind,
        int targetPx,
        CancellationToken token)
    {
        if (!AttachmentPreviewPolicy.SupportsThumbnail(kind) || string.IsNullOrWhiteSpace(filePath))
            return null;

        if (!TryGetFileStamp(filePath, out long ticks, out long length))
            return null;

        var key = new CacheKey(filePath.ToLowerInvariant(), ticks, length, targetPx);
        if (thumbnailCache.TryGetValue(key, out var cached))
            return cached;

        ImageSource? loaded = kind switch
        {
            AttachmentPreviewKind.Image => await LoadImageAsync(filePath, length, targetPx, token),
            AttachmentPreviewKind.Video => await LoadShellThumbnailAsync(filePath, ThumbnailMode.VideosView, targetPx, token),
            AttachmentPreviewKind.Audio => await LoadShellThumbnailAsync(filePath, ThumbnailMode.MusicView, targetPx, token),
            AttachmentPreviewKind.Pdf => (await LoadPdfPageAsync(filePath, length, 0, targetPx, token)).Image,
            _ => null
        };

        if (loaded != null && !token.IsCancellationRequested)
            StoreThumbnail(key, loaded);

        return loaded;
    }

    public async Task<LoadedAttachmentPreview?> LoadPreviewAsync(
        string filePath,
        AttachmentPreviewKind kind,
        int targetWidthPx,
        CancellationToken token)
    {
        if (kind == AttachmentPreviewKind.None || string.IsNullOrWhiteSpace(filePath))
            return null;

        if (!TryGetFileStamp(filePath, out _, out long length))
            return null;

        switch (kind)
        {
            case AttachmentPreviewKind.Image:
            {
                var image = await LoadImageAsync(filePath, length, targetWidthPx, token);
                return image != null ? new LoadedAttachmentPreview(filePath, kind, Image: image) : null;
            }
            case AttachmentPreviewKind.Video:
            {
                var poster = await LoadShellThumbnailAsync(filePath, ThumbnailMode.VideosView, targetWidthPx, token);
                return new LoadedAttachmentPreview(filePath, kind, Image: poster);
            }
            case AttachmentPreviewKind.Audio:
            {
                var art = await LoadShellThumbnailAsync(filePath, ThumbnailMode.MusicView, Math.Min(targetWidthPx, 256), token);
                return new LoadedAttachmentPreview(filePath, kind, Image: art);
            }
            case AttachmentPreviewKind.Pdf:
            {
                var (image, pageCount) = await LoadPdfPageAsync(filePath, length, 0, targetWidthPx, token);
                return image != null ? new LoadedAttachmentPreview(filePath, kind, Image: image, PdfPageCount: pageCount) : null;
            }
            case AttachmentPreviewKind.Text:
            {
                var snippet = await Task.Run(() => AttachmentPreviewPolicy.TryReadTextSnippet(filePath), token);
                return snippet != null ? new LoadedAttachmentPreview(filePath, kind, Text: snippet) : null;
            }
            default:
                return null;
        }
    }

    public static async Task<(PdfDocument? Document, InMemoryRandomAccessStream? BackingStream)> OpenPdfDocumentInMemoryAsync(
        string filePath,
        CancellationToken token)
    {
        if (!TryGetFileStamp(filePath, out _, out long length) || length <= 0 || length > MaxPdfBytes)
            return (null, null);

        byte[]? bytes = await ReadFileBytesSharedAsync(filePath, MaxPdfBytes, token);
        if (bytes is null || token.IsCancellationRequested)
            return (null, null);

        var stream = new InMemoryRandomAccessStream();
        try
        {
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync().AsTask(token);
                writer.DetachStream();
            }
            stream.Seek(0);
            var doc = await PdfDocument.LoadFromStreamAsync(stream).AsTask(token);
            return (doc, stream);
        }
        catch
        {
            stream.Dispose();
            return (null, null);
        }
    }

    public static async Task<BitmapImage?> RenderPdfPageAsync(
        PdfDocument doc,
        uint pageIndex,
        uint destinationWidth,
        CancellationToken token)
    {
        if (pageIndex >= doc.PageCount)
            return null;

        using var page = doc.GetPage(pageIndex);
        using var output = new InMemoryRandomAccessStream();
        var options = new PdfPageRenderOptions
        {
            DestinationWidth = Math.Max(64u, destinationWidth),
            BackgroundColor = Colors.White
        };
        await page.RenderToStreamAsync(output, options).AsTask(token);
        if (token.IsCancellationRequested)
            return null;

        output.Seek(0);
        var bmp = new BitmapImage();
        await bmp.SetSourceAsync(output).AsTask(token);
        return bmp;
    }

    private void StoreThumbnail(CacheKey key, ImageSource source)
    {
        if (thumbnailCache.ContainsKey(key))
            return;

        while (cacheOrder.Count >= MaxCachedThumbnails && cacheOrder.First is { } oldest)
        {
            thumbnailCache.Remove(oldest.Value);
            cacheOrder.RemoveFirst();
        }

        thumbnailCache[key] = source;
        cacheOrder.AddLast(key);
    }

    private static bool TryGetFileStamp(string filePath, out long lastWriteTicks, out long length)
    {
        lastWriteTicks = 0;
        length = 0;
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists)
                return false;
            lastWriteTicks = info.LastWriteTimeUtc.Ticks;
            length = info.Length;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<byte[]?> ReadFileBytesSharedAsync(string filePath, long maxBytes, CancellationToken token)
    {
        return await Task.Run(() =>
        {
            try
            {
                using var fs = new FileStream(
                    filePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length <= 0 || fs.Length > maxBytes)
                    return null;
                byte[] data = new byte[fs.Length];
                int offset = 0;
                while (offset < data.Length)
                {
                    token.ThrowIfCancellationRequested();
                    int read = fs.Read(data, offset, data.Length - offset);
                    if (read == 0)
                        break;
                    offset += read;
                }
                if (offset < data.Length)
                    Array.Resize(ref data, offset);
                return data;
            }
            catch
            {
                return null;
            }
        }, token);
    }

    private static async Task<ImageSource?> LoadImageAsync(
        string filePath,
        long length,
        int targetPx,
        CancellationToken token)
    {
        if (length > 0 && length <= MaxDirectImageBytes)
        {
            byte[]? bytes = await ReadFileBytesSharedAsync(filePath, MaxDirectImageBytes, token);
            if (bytes != null && !token.IsCancellationRequested)
            {
                try
                {
                    using var stream = new InMemoryRandomAccessStream();
                    using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
                    {
                        writer.WriteBytes(bytes);
                        await writer.StoreAsync().AsTask(token);
                        writer.DetachStream();
                    }
                    stream.Seek(0);
                    var bmp = new BitmapImage
                    {
                        DecodePixelWidth = Math.Max(32, targetPx),
                        DecodePixelType = DecodePixelType.Logical
                    };
                    await bmp.SetSourceAsync(stream).AsTask(token);
                    return bmp;
                }
                catch { }
            }
        }

        // Fallback to Windows shell codec thumbnail (handles HEIC/AVIF and very large photos).
        return await LoadShellThumbnailAsync(filePath, ThumbnailMode.PicturesView, targetPx, token);
    }

    private static async Task<ImageSource?> LoadShellThumbnailAsync(
        string filePath,
        ThumbnailMode mode,
        int targetPx,
        CancellationToken token)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(filePath).AsTask(token);
            using var thumb = await file.GetThumbnailAsync(
                mode,
                (uint)Math.Clamp(targetPx, 48, 512),
                ThumbnailOptions.ResizeThumbnail).AsTask(token);
            if (thumb is null || thumb.Size == 0 || thumb.Type != ThumbnailType.Image || token.IsCancellationRequested)
                return null;

            var bmp = new BitmapImage();
            await bmp.SetSourceAsync(thumb).AsTask(token);
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<(ImageSource? Image, uint PageCount)> LoadPdfPageAsync(
        string filePath,
        long length,
        uint pageIndex,
        int targetWidthPx,
        CancellationToken token)
    {
        if (length <= 0 || length > MaxPdfBytes)
            return (null, 0);

        var (doc, backingStream) = await OpenPdfDocumentInMemoryAsync(filePath, token);
        using (backingStream)
        {
            if (doc is null || doc.PageCount == 0 || token.IsCancellationRequested)
                return (null, 0);

            var bmp = await RenderPdfPageAsync(doc, pageIndex, (uint)Math.Clamp(targetWidthPx, 64, 900), token);
            return (bmp, doc.PageCount);
        }
    }
}

public sealed partial class MainWindow
{
    private readonly AttachmentPreviewService previewService = new();
    private CancellationTokenSource? composePreviewCts;
    private CancellationTokenSource? resultPreviewCts;
    private LoadedAttachmentPreview? currentComposePreview;
    private string? currentResultPreviewPath;
    private AttachmentPreviewKind currentResultPreviewKind = AttachmentPreviewKind.None;

    private void CancelComposePreview()
    {
        composePreviewCts?.Cancel();
        composePreviewCts?.Dispose();
        composePreviewCts = null;
        currentComposePreview = null;
        ComposePreviewCard.Visibility = Visibility.Collapsed;
        ComposePreviewStage.Children.Clear();
    }

    private void CancelResultPreview()
    {
        resultPreviewCts?.Cancel();
        resultPreviewCts?.Dispose();
        resultPreviewCts = null;
        currentResultPreviewPath = null;
        currentResultPreviewKind = AttachmentPreviewKind.None;
        ResultPreviewBtn.Visibility = Visibility.Collapsed;
        ResultItemThumb.Source = null;
        ResultItemThumb.Visibility = Visibility.Collapsed;
        ResultItemIcon.Visibility = Visibility.Visible;
        ResultIconBadge.Width = 40;
        ResultIconBadge.Height = 40;
        ResultIconBadge.CornerRadius = new CornerRadius(9);
        ResultIconBadge.Background = new SolidColorBrush(WithAlpha(accentColor, 0x26));
    }

    private async Task LoadComposePreviewAsync(string filePath, AttachmentPreviewKind kind)
    {
        CancelComposePreview();
        SourceThumb.Source = null;
        SourceThumb.Visibility = Visibility.Collapsed;
        SourceIcon.Visibility = Visibility.Visible;
        SourceIconBadge.Width = 38;
        SourceIconBadge.Height = 38;
        SourceIconBadge.Background = new SolidColorBrush(WithAlpha(accentColor, isLightTheme ? (byte)0x16 : (byte)0x22));

        if (kind == AttachmentPreviewKind.None || !File.Exists(filePath))
            return;

        var cts = new CancellationTokenSource();
        composePreviewCts = cts;
        var token = cts.Token;

        try
        {
            var preview = await previewService.LoadPreviewAsync(filePath, kind, targetWidthPx: 640, token);
            if (token.IsCancellationRequested || windowClosed || preview is null || Form.Visibility != Visibility.Visible)
                return;

            currentComposePreview = preview;
            if (preview.Image != null)
            {
                SourceThumb.Source = preview.Image;
                SourceThumb.Visibility = Visibility.Visible;
                SourceIcon.Visibility = Visibility.Collapsed;
                SourceIconBadge.Background = new SolidColorBrush(Colors.Transparent);
                SyncBadgeForThumbnail(SourceIconBadge, SourceTextStack.ActualHeight, minSide: 38);
            }
            RenderComposePreviewCard(preview);
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    private void RenderComposePreviewCard(LoadedAttachmentPreview preview)
    {
        ComposePreviewStage.Children.Clear();

        var wellBg = new SolidColorBrush(isLightTheme
            ? Color.FromArgb(0x0A, 0, 0, 0)
            : Color.FromArgb(0x2A, 0, 0, 0));

        string actionLabel = preview.Kind is AttachmentPreviewKind.Video or AttachmentPreviewKind.Audio
            ? Loc.Get("PreviewPlay")
            : Loc.Get("PreviewExpand");
        string actionGlyph = preview.Kind is AttachmentPreviewKind.Video or AttachmentPreviewKind.Audio
            ? "\uE768"
            : "\uE740";

        ComposePreviewHeaderText.Text = preview.Kind == AttachmentPreviewKind.Pdf && preview.PdfPageCount > 1
            ? $"{Loc.Get("PreviewTitle")}  ·  {Loc.Get("PreviewPdfPages", preview.PdfPageCount)}"
            : Loc.Get("PreviewTitle");
        ComposePreviewActionText.Text = actionLabel;
        ComposePreviewActionIcon.Glyph = actionGlyph;

        switch (preview.Kind)
        {
            case AttachmentPreviewKind.Image when preview.Image != null:
            {
                var img = new Image
                {
                    Source = preview.Image,
                    MaxHeight = layoutTier.IsShortHeight ? 132 : 176,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                ComposePreviewStage.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Background = wellBg,
                    Padding = new Thickness(6),
                    Child = img
                });
                break;
            }
            case AttachmentPreviewKind.Video:
            {
                var overlay = new Grid
                {
                    MinHeight = 110,
                    MaxHeight = layoutTier.IsShortHeight ? 136 : 180
                };
                if (preview.Image != null)
                {
                    overlay.Children.Add(new Image
                    {
                        Source = preview.Image,
                        Stretch = Stretch.Uniform,
                        HorizontalAlignment = HorizontalAlignment.Center
                    });
                }
                else
                {
                    overlay.Children.Add(new FontIcon
                    {
                        Glyph = "\uE714",
                        FontSize = 36,
                        Opacity = 0.5,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }
                var playPill = new Border
                {
                    Width = 44,
                    Height = 44,
                    CornerRadius = new CornerRadius(22),
                    Background = new SolidColorBrush(Color.FromArgb(0xC8, 0, 0, 0)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 255, 255, 255)),
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new FontIcon
                    {
                        Glyph = "\uE768",
                        FontSize = 16,
                        Foreground = new SolidColorBrush(Colors.White),
                        Margin = new Thickness(2, 0, 0, 0),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                overlay.Children.Add(playPill);
                ComposePreviewStage.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Background = wellBg,
                    Padding = new Thickness(6),
                    Child = overlay
                });
                break;
            }
            case AttachmentPreviewKind.Audio:
            {
                var row = new Grid { ColumnSpacing = 12 };
                row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });

                var artBox = new Border
                {
                    Width = 44,
                    Height = 44,
                    CornerRadius = new CornerRadius(8),
                    Background = preview.Image != null
                        ? new SolidColorBrush(Colors.Transparent)
                        : new SolidColorBrush(WithAlpha(accentColor, isLightTheme ? (byte)0x16 : (byte)0x24)),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = preview.Image != null
                        ? new Image { Source = preview.Image, Stretch = Stretch.UniformToFill }
                        : new FontIcon
                        {
                            Glyph = "\uE8D6",
                            FontSize = 20,
                            Foreground = new SolidColorBrush(liveAccentColor),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center
                        }
                };
                var audioMeta = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                audioMeta.Children.Add(new MarqueeText
                {
                    Text = Path.GetFileName(preview.FilePath),
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 13.5
                });
                audioMeta.Children.Add(new TextBlock
                {
                    Text = Loc.Get("PreviewAudioHint"),
                    Style = (Style)Application.Current.Resources["Hint"]
                });
                if (preview.Image != null)
                {
                    audioMeta.SizeChanged += (_, e) =>
                        SyncBadgeForThumbnail(artBox, e.NewSize.Height, minSide: 40);
                }
                Grid.SetColumn(audioMeta, 1);
                row.Children.Add(artBox);
                row.Children.Add(audioMeta);
                ComposePreviewStage.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Background = wellBg,
                    Padding = new Thickness(10, 8, 10, 8),
                    Child = row
                });
                break;
            }
            case AttachmentPreviewKind.Pdf when preview.Image != null:
            {
                var img = new Image
                {
                    Source = preview.Image,
                    MaxHeight = layoutTier.IsShortHeight ? 140 : 190,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                ComposePreviewStage.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Background = wellBg,
                    Padding = new Thickness(8),
                    Child = new Border
                    {
                        CornerRadius = new CornerRadius(4),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Child = img
                    }
                });
                break;
            }
            case AttachmentPreviewKind.Text when preview.Text != null:
            {
                var snippetStack = new StackPanel { Spacing = 6 };
                snippetStack.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrEmpty(preview.Text.CompactSnippet)
                        ? Loc.Get("PreviewEmptyFile")
                        : preview.Text.CompactSnippet,
                    FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.NoWrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxLines = AttachmentPreviewPolicy.CompactTextPreviewMaxLines
                });
                if (preview.Text.TruncatedByLines || preview.Text.TruncatedByBytes)
                {
                    snippetStack.Children.Add(new TextBlock
                    {
                        Text = preview.Text.TruncatedByBytes
                            ? Loc.Get("Web.PreviewTruncated")
                            : Loc.Get("PreviewOpenFullTextHint"),
                        Style = (Style)Application.Current.Resources["Hint"],
                        FontSize = 11.5
                    });
                }
                ComposePreviewStage.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Background = wellBg,
                    Padding = new Thickness(11, 9, 11, 9),
                    Child = snippetStack
                });
                break;
            }
            default:
                return;
        }

        ComposePreviewCard.Visibility = Visibility.Visible;
    }

    private async Task LoadResultHeaderPreviewAsync(Share share)
    {
        CancelResultPreview();
        var kind = AttachmentPreviewPolicy.Classify(share.Path, share.Directory, share.Drive, share.Bundle);
        if (kind == AttachmentPreviewKind.None || !File.Exists(share.Path))
            return;

        currentResultPreviewPath = share.Path;
        currentResultPreviewKind = kind;
        ResultPreviewBtn.Visibility = Visibility.Visible;
        ToolTipService.SetToolTip(ResultPreviewBtn, Loc.Get("PreviewTitle"));
        AutomationProperties.SetName(ResultPreviewBtn, Loc.Get("PreviewTitle"));

        if (!AttachmentPreviewPolicy.SupportsThumbnail(kind))
            return;

        var cts = new CancellationTokenSource();
        resultPreviewCts = cts;
        var token = cts.Token;

        try
        {
            var thumb = await previewService.LoadThumbnailAsync(share.Path, kind, targetPx: 128, token);
            if (token.IsCancellationRequested || windowClosed || selected?.Id != share.Id || thumb is null)
                return;

            ResultItemThumb.Source = thumb;
            ResultItemThumb.Visibility = Visibility.Visible;
            ResultItemIcon.Visibility = Visibility.Collapsed;
            ResultIconBadge.CornerRadius = new CornerRadius(8);
            ResultIconBadge.Background = new SolidColorBrush(Colors.Transparent);
            SyncBadgeForThumbnail(ResultIconBadge, ResultTextStack.ActualHeight, minSide: 40);
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    private async void AttachLinkRowThumbnailAsync(
        Share share,
        Border iconBadge,
        Image targetImage,
        UIElement fallbackVisual,
        FrameworkElement textStack)
    {
        var kind = AttachmentPreviewPolicy.Classify(share.Path, share.Directory, share.Drive, share.Bundle);
        if (!AttachmentPreviewPolicy.SupportsThumbnail(kind) || !File.Exists(share.Path))
            return;

        try
        {
            var thumb = await previewService.LoadThumbnailAsync(share.Path, kind, targetPx: 128, CancellationToken.None);
            if (windowClosed || thumb is null || !live.Any(s => s.Id == share.Id))
                return;

            targetImage.Source = thumb;
            targetImage.Visibility = Visibility.Visible;
            fallbackVisual.Visibility = Visibility.Collapsed;
            iconBadge.CornerRadius = new CornerRadius(8);
            iconBadge.BorderThickness = new Thickness(0);
            iconBadge.Background = new SolidColorBrush(Colors.Transparent);
            SyncBadgeForThumbnail(iconBadge, textStack.ActualHeight, minSide: 40);
        }
        catch { }
    }

    private async void ComposePreviewOpen_Click(object sender, RoutedEventArgs e)
    {
        if (currentComposePreview is { } preview)
            await ShowAttachmentPreviewDialogAsync(preview.FilePath, preview.Kind);
    }

    private async void ComposePreviewStage_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if (currentComposePreview is { } preview)
            await ShowAttachmentPreviewDialogAsync(preview.FilePath, preview.Kind);
    }

    private async void ResultPreviewBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(currentResultPreviewPath) && currentResultPreviewKind != AttachmentPreviewKind.None)
            await ShowAttachmentPreviewDialogAsync(currentResultPreviewPath, currentResultPreviewKind);
    }

    private async Task ShowAttachmentPreviewDialogAsync(string filePath, AttachmentPreviewKind kind)
    {
        if (asking || windowClosed || exiting || Root.XamlRoot is null || !File.Exists(filePath))
            return;

        asking = true;
        using var cts = new CancellationTokenSource();
        MediaPlayer? activePlayer = null;
        MediaSource? activeMediaSource = null;
        InMemoryRandomAccessStream? pdfBackingStream = null;
        PdfDocument? pdfDoc = null;

        try
        {
            string fileName = Path.GetFileName(filePath);
            UIElement? dialogBody = null;

            switch (kind)
            {
                case AttachmentPreviewKind.Image:
                {
                    var preview = await previewService.LoadPreviewAsync(filePath, kind, targetWidthPx: 1200, cts.Token);
                    if (preview?.Image is null) return;
                    dialogBody = new Border
                    {
                        CornerRadius = new CornerRadius(8),
                        Background = new SolidColorBrush(isLightTheme
                            ? Color.FromArgb(0x0A, 0, 0, 0)
                            : Color.FromArgb(0x2A, 0, 0, 0)),
                        Padding = new Thickness(6),
                        Child = new Image
                        {
                            Source = preview.Image,
                            MaxHeight = 420,
                            Stretch = Stretch.Uniform,
                            HorizontalAlignment = HorizontalAlignment.Center
                        }
                    };
                    break;
                }
                case AttachmentPreviewKind.Video:
                {
                    var file = await StorageFile.GetFileFromPathAsync(filePath);
                    activeMediaSource = MediaSource.CreateFromStorageFile(file);
                    activePlayer = new MediaPlayer { Source = activeMediaSource, AutoPlay = true };
                    var playerElement = new MediaPlayerElement
                    {
                        AreTransportControlsEnabled = true,
                        AutoPlay = true,
                        MaxHeight = 380,
                        MinWidth = 320,
                        HorizontalAlignment = HorizontalAlignment.Stretch
                    };
                    playerElement.SetMediaPlayer(activePlayer);
                    dialogBody = new Border
                    {
                        CornerRadius = new CornerRadius(8),
                        Background = new SolidColorBrush(Colors.Black),
                        Child = playerElement
                    };
                    break;
                }
                case AttachmentPreviewKind.Audio:
                {
                    var art = await previewService.LoadThumbnailAsync(filePath, kind, targetPx: 256, cts.Token);
                    var file = await StorageFile.GetFileFromPathAsync(filePath);
                    activeMediaSource = MediaSource.CreateFromStorageFile(file);
                    activePlayer = new MediaPlayer { Source = activeMediaSource, AutoPlay = true };

                    var stack = new StackPanel { Spacing = 12, MinWidth = 320 };
                    if (art != null)
                    {
                        stack.Children.Add(new Border
                        {
                            Width = 148,
                            Height = 148,
                            CornerRadius = new CornerRadius(10),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            Child = new Image { Source = art, Stretch = Stretch.UniformToFill }
                        });
                    }
                    var playerElement = new MediaPlayerElement
                    {
                        AreTransportControlsEnabled = true,
                        AutoPlay = true,
                        Height = 96,
                        HorizontalAlignment = HorizontalAlignment.Stretch
                    };
                    playerElement.TransportControls.IsCompact = true;
                    playerElement.SetMediaPlayer(activePlayer);
                    stack.Children.Add(playerElement);
                    dialogBody = stack;
                    break;
                }
                case AttachmentPreviewKind.Pdf:
                {
                    (pdfDoc, pdfBackingStream) = await AttachmentPreviewService.OpenPdfDocumentInMemoryAsync(filePath, cts.Token);
                    if (pdfDoc is null || pdfDoc.PageCount == 0) return;

                    uint currentPage = 0;
                    uint pageCount = pdfDoc.PageCount;
                    var pageImage = new Image
                    {
                        MaxHeight = 400,
                        Stretch = Stretch.Uniform,
                        HorizontalAlignment = HorizontalAlignment.Center
                    };
                    var pageStatus = new TextBlock
                    {
                        VerticalAlignment = VerticalAlignment.Center,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Style = (Style)Application.Current.Resources["SecondaryText"],
                        FontSize = 12.5
                    };
                    var prevBtn = new Button
                    {
                        Style = (Style)Application.Current.Resources["Choice"],
                        Padding = new Thickness(10, 5, 10, 5),
                        Content = Loc.Get("Web.Previous")
                    };
                    var nextBtn = new Button
                    {
                        Style = (Style)Application.Current.Resources["Choice"],
                        Padding = new Thickness(10, 5, 10, 5),
                        Content = Loc.Get("Web.Next")
                    };

                    async Task RenderPageAsync(uint index)
                    {
                        prevBtn.IsEnabled = false;
                        nextBtn.IsEnabled = false;
                        var bmp = await AttachmentPreviewService.RenderPdfPageAsync(pdfDoc, index, 900, cts.Token);
                        if (bmp != null)
                            pageImage.Source = bmp;
                        pageStatus.Text = Loc.Get("Web.PageOf", index + 1, pageCount);
                        prevBtn.IsEnabled = index > 0;
                        nextBtn.IsEnabled = index + 1 < pageCount;
                    }

                    prevBtn.Click += async (_, _) =>
                    {
                        if (currentPage > 0)
                            await RenderPageAsync(--currentPage);
                    };
                    nextBtn.Click += async (_, _) =>
                    {
                        if (currentPage + 1 < pageCount)
                            await RenderPageAsync(++currentPage);
                    };

                    await RenderPageAsync(0);

                    var pdfStack = new StackPanel { Spacing = 10, MinWidth = 320 };
                    pdfStack.Children.Add(new Border
                    {
                        CornerRadius = new CornerRadius(8),
                        Background = new SolidColorBrush(isLightTheme
                            ? Color.FromArgb(0x0A, 0, 0, 0)
                            : Color.FromArgb(0x2A, 0, 0, 0)),
                        Padding = new Thickness(8),
                        Child = pageImage
                    });
                    if (pageCount > 1)
                    {
                        var nav = new Grid { ColumnSpacing = 10 };
                        nav.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                        nav.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                        nav.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                        Grid.SetColumn(pageStatus, 1);
                        Grid.SetColumn(nextBtn, 2);
                        nav.Children.Add(prevBtn);
                        nav.Children.Add(pageStatus);
                        nav.Children.Add(nextBtn);
                        pdfStack.Children.Add(nav);
                    }
                    dialogBody = pdfStack;
                    break;
                }
                case AttachmentPreviewKind.Text:
                {
                    var snippet = await Task.Run(() => AttachmentPreviewPolicy.TryReadTextSnippet(filePath), cts.Token);
                    if (snippet is null) return;
                    var textStack = new StackPanel { Spacing = 8, MinWidth = 340 };
                    textStack.Children.Add(new ScrollViewer
                    {
                        MaxHeight = 380,
                        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        Content = new Border
                        {
                            CornerRadius = new CornerRadius(6),
                            Background = new SolidColorBrush(isLightTheme
                                ? Color.FromArgb(0x0A, 0, 0, 0)
                                : Color.FromArgb(0x2A, 0, 0, 0)),
                            Padding = new Thickness(12, 10, 12, 10),
                            Child = new TextBlock
                            {
                                Text = string.IsNullOrEmpty(snippet.FullSnippet)
                                    ? Loc.Get("PreviewEmptyFile")
                                    : snippet.FullSnippet,
                                FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
                                FontSize = 12,
                                IsTextSelectionEnabled = true,
                                TextWrapping = TextWrapping.NoWrap
                            }
                        }
                    });
                    if (snippet.TruncatedByBytes)
                    {
                        textStack.Children.Add(new TextBlock
                        {
                            Text = Loc.Get("Web.PreviewTruncated"),
                            Style = (Style)Application.Current.Resources["Hint"]
                        });
                    }
                    dialogBody = textStack;
                    break;
                }
            }

            if (dialogBody is null || windowClosed || exiting)
                return;

            var dialog = new ContentDialog
            {
                Title = fileName,
                Content = dialogBody,
                CloseButtonText = Loc.Get("Close"),
                XamlRoot = Root.XamlRoot,
                RequestedTheme = ResolveRequestedTheme(),
                DefaultButton = ContentDialogButton.Close
            };
            await dialog.ShowAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ShowError(ex);
        }
        finally
        {
            cts.Cancel();
            if (activePlayer != null)
            {
                try { activePlayer.Pause(); activePlayer.Source = null; } catch { }
                activePlayer.Dispose();
            }
            activeMediaSource?.Dispose();
            pdfBackingStream?.Dispose();
            asking = false;
        }
    }
}
