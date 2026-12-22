using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Picvium.App.Localization;
using Picvium.Core.Viewing;
using Picvium.Imaging;

namespace Picvium.App;

/// <summary>One file of the filmstrip; the thumbnail arrives later (or the item shows its extension when it cannot).</summary>
internal sealed class ThumbnailItem(string path, int index) : INotifyPropertyChanged
{
    private Bitmap? _thumbnail;
    private bool _failed;
    public string Path { get; } = path;
    public int Index { get; } = index;
    public string Name { get; } = System.IO.Path.GetFileName(path);
    public string Extension { get; } = System.IO.Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
    public Bitmap? Thumbnail { get => _thumbnail; set { if (_thumbnail == value) return; _thumbnail = value; Changed(nameof(Thumbnail)); } }
    public bool Failed { get => _failed; set { if (_failed == value) return; _failed = value; Changed(nameof(Failed)); } }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

// view.thumbnails (T2-02, MASTER_SPEC [3.8]): an optional filmstrip of the open folder. The list is virtualized, so a
// folder of 10,000 images only builds (and decodes) what is on screen; at most two thumbnails decode at a time, nearest
// to the current image first, and a new folder cancels the old requests. Thumbnails use the viewer's own decode path
// (same frame/page and EXIF orientation) and live in a 64 MiB least-recently-used cache.
public partial class MainWindow
{
    private const int ThumbnailPixels = 160;
    private const int ThumbnailWorkers = 2;
    // A cancelled native decode can finish late. Generation changes must not start another two alongside it.
    private static readonly SemaphoreSlim ThumbnailSlots = new(ThumbnailWorkers);
    private LruCache<string, Bitmap> _thumbnailCache = null!;
    private ThumbnailItems? _thumbnailItems;
    private readonly HashSet<ThumbnailItem> _realizedThumbnails = [];
    private readonly HashSet<ThumbnailItem> _wantedThumbnails = [];
    private readonly Dictionary<ThumbnailItem, CancellationTokenSource> _loadingThumbnails = [];
    private CancellationTokenSource _thumbnailGeneration = new();
    private ImageFolder? _thumbnailFolder;
    private int _thumbnailFolderCount;
    private bool _showThumbnails, _syncingThumbnails;
    private bool _thumbnailPumpScheduled;

    /// <summary>Thumbnails decoded so far (verification: a large folder must not decode every file).</summary>
    internal static int ThumbnailDecodes;
    internal static int ThumbnailDiskHits;
    private ThumbnailDiskCache? _diskThumbnails;

    private void InitializeThumbnails()
    {
        _thumbnailCache = new(64L << 20, OnThumbnailEvicted, PathComparer);
        ThumbnailList.ItemTemplate = new FuncDataTemplate<ThumbnailItem>((item, _) => ThumbnailView());
        ThumbnailList.ContainerPrepared += (_, e) =>
        {
            if (e.Container.DataContext is not ThumbnailItem item) return;
            _realizedThumbnails.Add(item);
            WantThumbnail(item);
        };
        ThumbnailList.ContainerClearing += (_, e) =>
        {
            if (e.Container.DataContext is not ThumbnailItem item) return;
            _realizedThumbnails.Remove(item);
            _wantedThumbnails.Remove(item);
            if (_loadingThumbnails.TryGetValue(item, out var request)) request.Cancel();
        };
        ThumbnailList.SelectionChanged += OnThumbnailSelected;
        Closed += (_, _) =>
        {
            _thumbnailGeneration.Cancel();
            _thumbnailGeneration.Dispose();
            ThumbnailList.ItemsSource = null;
            _thumbnailCache.Clear();
        };
    }

    private Control ThumbnailView()
    {
        var image = new Image { Width = 80, Height = 64, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
        image.Bind(Image.SourceProperty, new ReflectionBinding(nameof(ThumbnailItem.Thumbnail)));
        var extension = new TextBlock { FontSize = 11, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Opacity = 0.6 };
        extension.Bind(TextBlock.TextProperty, new ReflectionBinding(nameof(ThumbnailItem.Extension)));
        extension.Bind(IsVisibleProperty, new ReflectionBinding(nameof(ThumbnailItem.Failed)));
        var frame = new Border { Width = 84, Height = 66, CornerRadius = new CornerRadius(4), Child = new Panel { Children = { image, extension } } };
        frame.Bind(Border.BackgroundProperty, this.GetResourceObservable("Canvas"));
        var name = new TextBlock { FontSize = 11, Width = 84, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 0, 0) };
        name.Bind(TextBlock.TextProperty, new ReflectionBinding(nameof(ThumbnailItem.Name)));
        var view = new StackPanel { Children = { frame, name } };
        view.Bind(ToolTip.TipProperty, new ReflectionBinding(nameof(ThumbnailItem.Name)));
        return view;
    }

    private void ToggleThumbnails()
    {
        _showThumbnails = !_showThumbnails;
        PreferencesChanged();
        UpdateChrome();
    }

    /// <summary>Shows or hides the strip (hidden in full screen) and keeps it on the current folder and image.</summary>
    private void SyncThumbnails()
    {
        if (_windowClosed) return;
        // A corrupt image still has a place in the list. Keep the strip available
        // so the user can click the adjacent image instead of losing navigation.
        var visible = _showThumbnails && _shownPath is not null && !IsFullScreen && _folder is not null;
        ThumbnailStrip.IsVisible = visible;
        if (!visible)
        {
            if (_thumbnailFolder is not null) ResetThumbnails(null);
            return;
        }
        if (!ReferenceEquals(_folder, _thumbnailFolder) || _folder!.Count != _thumbnailFolderCount) ResetThumbnails(_folder);
        _syncingThumbnails = true;
        try
        {
            ThumbnailList.SelectedIndex = _folder!.Index;
            if (_folder.Index >= 0) ThumbnailList.ScrollIntoView(_folder.Index);
        }
        finally { _syncingThumbnails = false; }
    }

    private void ResetThumbnails(ImageFolder? folder)
    {
        _thumbnailGeneration.Cancel();
        _thumbnailGeneration.Dispose();
        _thumbnailGeneration = new CancellationTokenSource();
        _wantedThumbnails.Clear();
        _loadingThumbnails.Clear();
        _realizedThumbnails.Clear();
        _thumbnailFolder = folder;
        _thumbnailFolderCount = folder?.Count ?? 0;
        _thumbnailItems = folder is null ? null : new ThumbnailItems(folder);
        _syncingThumbnails = true;
        try { ThumbnailList.ItemsSource = folder is null ? null : _thumbnailItems; }
        finally { _syncingThumbnails = false; }
    }

    private void OnThumbnailSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingThumbnails || ThumbnailList.SelectedItem is not ThumbnailItem item || _folder is null) return;
        if (PathComparer.Equals(item.Path, _shownPath) && PathComparer.Equals(item.Path, _folder.Current)) return;
        NavigateTo(item.Path);
    }

    /// <summary>Like the arrow keys, but to any file of the folder.</summary>
    private void NavigateTo(string path)
    {
        if (_folder is null || _folder.IndexOf(path) < 0) return;
        _browsingFolder = true;
        _folder.Select(path);
        UpdateNavigation();
        _ = LoadAsync(path, null, navigating: true);
    }

    private void WantThumbnail(ThumbnailItem item)
    {
        if (_windowClosed) return;
        if (item.Thumbnail is not null || item.Failed) return;
        if (_thumbnailCache.TryGet(item.Path, out var cached)) { item.Thumbnail = cached; return; }
        _wantedThumbnails.Add(item);
        ScheduleThumbnails();
    }

    // Batch container preparation/recycling during layout: choose from the final viewport, rather than starting
    // a decode for the first intermediate container that appears during a long scroll.
    private void ScheduleThumbnails()
    {
        if (_thumbnailPumpScheduled || _windowClosed || _viewerSuspended) return;
        _thumbnailPumpScheduled = true;
        Dispatcher.UIThread.Post(() => { _thumbnailPumpScheduled = false; if (!_windowClosed && !_viewerSuspended) PumpThumbnails(); }, DispatcherPriority.Background);
    }

    private void PumpThumbnails()
    {
        var current = _folder?.Index ?? 0;
        while (_loadingThumbnails.Count < ThumbnailWorkers)
        {
            var next = _wantedThumbnails.Where(i => !_loadingThumbnails.ContainsKey(i))
                .MinBy(i => Math.Abs(i.Index - current));
            if (next is null) return;
            var request = CancellationTokenSource.CreateLinkedTokenSource(_thumbnailGeneration.Token);
            _loadingThumbnails.Add(next, request);
            _ = LoadThumbnailAsync(next, request, _thumbnailGeneration.Token);
        }
    }

    private async Task LoadThumbnailAsync(ThumbnailItem item, CancellationTokenSource request, CancellationToken generation)
    {
        var token = request.Token;
        try
        {
            var bitmap = await Task.Run(async () =>
            {
                await ThumbnailSlots.WaitAsync(token).ConfigureAwait(false);
                try { return DecodeThumbnail(item.Path, token, _diskThumbnails); }
                finally { ThumbnailSlots.Release(); }
            }, token);
            if (token.IsCancellationRequested || _windowClosed) { bitmap.Dispose(); return; }
            _thumbnailCache.Add(item.Path, bitmap, (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height * 4);
            item.Thumbnail = bitmap;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is ImageDecodeException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Trace.TraceWarning($"Thumbnail {item.Name}: {ex.Message}");
            if (!token.IsCancellationRequested) item.Failed = true;
        }
        finally
        {
            if (!generation.IsCancellationRequested)
            {
                _loadingThumbnails.Remove(item);
                // A recycled container can return before a cancelled native decode finishes. Keep its new request.
                if (!token.IsCancellationRequested) _wantedThumbnails.Remove(item);
            }
            request.Dispose();
            ScheduleThumbnails();
        }
    }

    private static WriteableBitmap DecodeThumbnail(string path, CancellationToken token, ThumbnailDiskCache? disk = null)
    {
        string? key = null; Picvium.Imaging.ThumbnailPixels? pixels = null;
        if (disk is not null)
        {
            try { key = disk.Key(path, ThumbnailPixels, token); if (key is not null) pixels = disk.Read(key, token); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        if (pixels is not null) Interlocked.Increment(ref ThumbnailDiskHits);
        else
        {
            Interlocked.Increment(ref ThumbnailDecodes);
            using var decoded = ImageDecoder.DecodeThumbnail(path, ThumbnailPixels, token);
            var bytes = new byte[checked((int)decoded.Size.PixelCount * 4)]; var pin = System.Runtime.InteropServices.GCHandle.Alloc(bytes, System.Runtime.InteropServices.GCHandleType.Pinned);
            try { decoded.CopyBgraTo(pin.AddrOfPinnedObject(), decoded.Size.Width * 4, token); }
            finally { pin.Free(); }
            pixels = new(decoded.Size, bytes);
            if (disk is not null && key is not null)
                try { if (key == disk.Key(path, ThumbnailPixels, token)) disk.Store(key, pixels, token); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        var bitmap = new WriteableBitmap(new PixelSize(pixels.Size.Width, pixels.Size.Height), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        try
        {
            using var buffer = bitmap.Lock(); var rowBytes = pixels.Size.Width * 4;
            for (var row = 0; row < pixels.Size.Height; row++)
            { token.ThrowIfCancellationRequested(); System.Runtime.InteropServices.Marshal.Copy(pixels.Bgra, row * rowBytes, buffer.Address + (nint)row * buffer.RowBytes, rowBytes); }
            return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }

    // The cache owns the bitmaps: an item still showing an evicted one lets go of it before it is disposed.
    private void OnThumbnailEvicted(string path, Bitmap bitmap)
    {
        if (_thumbnailItems?.FindCreated(path) is { } item && ReferenceEquals(item.Thumbnail, bitmap))
        {
            item.Thumbnail = null;
            // Still on screen (rare with this budget): decode it again rather than leave an empty frame.
            if (_realizedThumbnails.Contains(item)) Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (_realizedThumbnails.Contains(item)) WantThumbnail(item);
            });
        }
        bitmap.Dispose();
    }

    /// <summary>A file that was saved or changed gets a new thumbnail the next time it is shown.</summary>
    private void InvalidateThumbnail(string path)
    {
        if (_shownPath is not null && PathComparer.Equals(path, _shownPath)) _pdfDocument.Invalidate();
        _thumbnailCache.Remove(path);
        InvalidateViewerCache(path);
        if (_thumbnailItems?.FindCreated(path) is { } item)
        {
            item.Thumbnail = null; item.Failed = false;
            foreach (var (loading, request) in _loadingThumbnails.Where(pair => PathComparer.Equals(pair.Key.Path, path)).ToArray()) request.Cancel();
            if (_realizedThumbnails.Contains(item)) { _wantedThumbnails.Add(item); ScheduleThumbnails(); }
        }
    }
}
