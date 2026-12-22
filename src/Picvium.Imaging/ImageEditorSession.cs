using ImageMagick;
using System.Security.Cryptography;
using Picvium.Core.Editing;
using Picvium.Core.Imaging;

namespace Picvium.Imaging;

/// <summary>A bounded display proxy and its actual output dimensions. The proxy never becomes the export source.</summary>
public sealed record EditorPreview(byte[] Bgra, ImagePixelSize PixelSize, ImagePixelSize ImageSize);

/// <summary>
/// A private immutable source snapshot for an editor window. Even overwriting the opened file cannot apply the
/// edit steps twice on a later save. IO, full-precision render and cleanup always run on workers.
/// </summary>
public sealed class ImageEditorSession : IAsyncDisposable
{
    public const int PreviewEdge = 1600;
    private readonly TemporaryWorkspace _workspace;
    private readonly int? _page;
    private readonly SemaphoreSlim _renderSlot = new(1);
    private bool _disposed;
    private string? _originalHash;
    private bool? _canWriteOriginal;

    private ImageEditorSession(TemporaryWorkspace workspace, string snapshot, string originalPath, int? page)
    { _workspace = workspace; SourcePath = snapshot; OriginalPath = originalPath; _page = page; }

    public string SourcePath { get; }
    public string OriginalPath { get; }
    public ImagePixelSize OriginalSize { get; private set; }
    public ImageSourceInfo? OriginalInfo { get; private set; }
    public bool NeedsRasterNotice { get; private set; }
    public bool CanWriteOriginal => _canWriteOriginal == true;

    public bool IsOriginalPath(string path) => Path.GetFullPath(path).Equals(OriginalPath,
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public static async Task<ImageEditorSession> CreateAsync(string sourcePath, int? page, CancellationToken token, int? frameIndex = null)
    {
        sourcePath = Path.GetFullPath(sourcePath);
        var workspace = await Task.Run(TemporaryWorkspace.CreateEditor, token).ConfigureAwait(false);
        var directory = workspace.DirectoryPath;
        var snapshot = Path.Combine(directory, Path.GetFileName(sourcePath));
        try
        {
            await Task.Run(async () =>
            {
                await using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
                await using var output = new FileStream(snapshot, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous);
                await input.CopyToAsync(output, token).ConfigureAwait(false);
                await output.FlushAsync(token).ConfigureAwait(false);
            }, token).ConfigureAwait(false);
            var hash = await HashAsync(snapshot, token).ConfigureAwait(false);
            if (frameIndex is { } frame)
            {
                var animationSnapshot = snapshot;
                snapshot = Path.Combine(directory, "selected-frame.png");
                await Task.Run(() => WriteAnimationFrame(animationSnapshot, snapshot, frame, token), token).ConfigureAwait(false);
            }
            var session = new ImageEditorSession(workspace, snapshot, sourcePath, frameIndex is null ? page : null);
            session._originalHash = hash;
            session.NeedsRasterNotice = frameIndex is not null;
            if (frameIndex is not null || page is not null) session._canWriteOriginal = false;
            return session;
        }
        catch
        {
            await Task.Run(workspace.Dispose).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<EditorPreview> RenderAsync(IReadOnlyList<ImageEdit> edits, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var steps = edits.ToArray();
        await _renderSlot.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return await Task.Run(() => Render(steps, token), token).ConfigureAwait(false);
        }
        finally { _renderSlot.Release(); }
    }

    private unsafe EditorPreview Render(ImageEdit[] edits, CancellationToken token)
    {
        using var decoded = ImageDecoder.Decode(SourcePath, token, page: _page);
        _canWriteOriginal ??= decoded.PageCount <= 1 && decoded.SourceInfo.HdrHandling == SourceHdrHandling.None
            && ImageEncoder.CanWriteOriginal(OriginalPath, decoded.Format);
        NeedsRasterNotice |= decoded.SourceInfo.HdrHandling != SourceHdrHandling.None
            || decoded.PageCount > 1 || ImageFormats.Get(decoded.Format).HasPages
            || decoded.Format is ImageFileFormat.CameraRaw or ImageFileFormat.SigmaX3f or ImageFileFormat.GoProGpr
                or ImageFileFormat.Psd or ImageFileFormat.Psb or ImageFileFormat.Heic or ImageFileFormat.Gif
                or ImageFileFormat.WebP or ImageFileFormat.Avif or ImageFileFormat.JpegXl or ImageFileFormat.Png
                or ImageFileFormat.Svg or ImageFileFormat.Svgz or ImageFileFormat.Wmf or ImageFileFormat.Emf;
        if (OriginalSize.IsEmpty) OriginalSize = decoded.Size;
        OriginalInfo ??= decoded.SourceInfo;
        using var image = decoded.Detach();
        foreach (var edit in edits)
        {
            token.ThrowIfCancellationRequested();
            ImageEncoder.Apply(image, edit, token);
        }
        var actualSize = new ImagePixelSize((int)image.Width, (int)image.Height);
        var factor = Math.Min(1, PreviewEdge / (double)Math.Max(image.Width, image.Height));
        if (factor < 1)
        {
            image.FilterType = FilterType.Lanczos;
            image.Resize(new MagickGeometry((uint)Math.Max(1, Math.Round(image.Width * factor)),
                (uint)Math.Max(1, Math.Round(image.Height * factor))) { IgnoreAspectRatio = true });
        }
        token.ThrowIfCancellationRequested();
        var size = new ImagePixelSize((int)image.Width, (int)image.Height);
        var bytes = new byte[checked((int)(size.PixelCount * 4))];
        fixed (byte* buffer = bytes) PixelExport.CopyBgra(image, (nint)buffer, size.Width * 4, token);
        return new(bytes, size, actualSize);
    }

    public static Task<EditorPreview> PreviewAdjustmentAsync(EditorPreview basis, ColorAdjustments adjustment, CancellationToken token)
        => Task.Run(() => new EditorPreview(new ColorAdjustmentTransform(adjustment).ApplyBgra(basis.Bgra, basis.PixelSize, token), basis.PixelSize, basis.ImageSize), token);

    public static Task<EditorPreview> PreviewEditAsync(EditorPreview basis, ImageEdit edit, CancellationToken token)
        => Task.Run(() => PreviewEdit(basis, edit, token), token);

    private static unsafe EditorPreview PreviewEdit(EditorPreview basis, ImageEdit edit, CancellationToken token)
    {
        using var image = new MagickImage();
        image.ReadPixels(basis.Bgra, new PixelReadSettings((uint)basis.PixelSize.Width, (uint)basis.PixelSize.Height, StorageType.Char, PixelMapping.BGRA));
        var scale = basis.PixelSize.Width / (double)basis.ImageSize.Width;
        if (edit.Sharpening is { } sharpen) edit = edit with { Sharpening = sharpen with { Radius = Math.Max(.1, sharpen.Radius * scale) } };
        if (edit.Gaussian is { } blur) edit = edit with { Gaussian = blur with { Radius = blur.Radius * scale } };
        if (edit.Region is { } region)
        {
            if ((long)region.Area.X + region.Area.Width > basis.ImageSize.Width || (long)region.Area.Y + region.Area.Height > basis.ImageSize.Height)
                throw new ArgumentOutOfRangeException(nameof(edit), "The region is outside the edited image.");
            var sx = basis.PixelSize.Width / (double)basis.ImageSize.Width;
            var sy = basis.PixelSize.Height / (double)basis.ImageSize.Height;
            var x = Math.Clamp((int)Math.Round(region.Area.X * sx), 0, basis.PixelSize.Width - 1);
            var y = Math.Clamp((int)Math.Round(region.Area.Y * sy), 0, basis.PixelSize.Height - 1);
            var right = Math.Clamp((int)Math.Round(((long)region.Area.X + region.Area.Width) * sx), x + 1, basis.PixelSize.Width);
            var bottom = Math.Clamp((int)Math.Round(((long)region.Area.Y + region.Area.Height) * sy), y + 1, basis.PixelSize.Height);
            edit = edit with { Region = region with { Area = new(x, y, right - x, bottom - y) } };
        }
        // Proxy-only callers get proportional clarity. The editor uses RenderAsync for exact Q16 effect previews.
        if (edit.LocalContrast is { } clarity) edit = edit with { LocalContrast = clarity with { Radius = Math.Max(5, clarity.Radius * scale) } };
        ImageEncoder.Apply(image, edit, token);
        // Geometry can enlarge even a bounded input proxy (e.g. an uncropped 45-degree rotation).
        var factor = Math.Min(1, PreviewEdge / (double)Math.Max(image.Width, image.Height));
        if (factor < 1)
        {
            image.FilterType = FilterType.Lanczos;
            image.Resize(new MagickGeometry((uint)Math.Max(1, Math.Round(image.Width * factor)),
                (uint)Math.Max(1, Math.Round(image.Height * factor))) { IgnoreAspectRatio = true });
        }
        token.ThrowIfCancellationRequested();
        var size = new ImagePixelSize((int)image.Width, (int)image.Height);
        var bytes = new byte[checked((int)(size.PixelCount * 4))];
        fixed (byte* buffer = bytes) PixelExport.CopyBgra(image, (nint)buffer, size.Width * 4, token);
        return new(bytes, size, edit.SizeAfter(basis.ImageSize));
    }

    public async Task<bool> IsOriginalUnchangedAsync(CancellationToken token)
    {
        try { return await Task.Run(() => HashAsync(OriginalPath, token), token).ConfigureAwait(false) == _originalHash; }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    private static async Task<string> HashAsync(string path, CancellationToken token)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false));
    }

    private static unsafe void WriteAnimationFrame(string source, string target, int frame, CancellationToken token)
    {
        using var animation = AnimationDecoder.Open(source, token) ?? throw new InvalidDataException("The source is not an animation.");
        ArgumentOutOfRangeException.ThrowIfNegative(frame);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(frame, animation.FrameCount);
        var bytes = animation.ReadFrame(frame, token);
        token.ThrowIfCancellationRequested();
        using var image = new MagickImage(bytes, new PixelReadSettings((uint)animation.Size.Width, (uint)animation.Size.Height, StorageType.Char, PixelMapping.BGRA));
        image.Depth = 8; image.Write(target, MagickFormat.Png);
    }

    public async Task SaveAsync(IReadOnlyList<ImageEdit> edits, string targetPath, SaveFormatInfo format, int quality, CancellationToken token, ImageSaveOptions? options = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var steps = edits.ToArray();
        await _renderSlot.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var original = IsOriginalPath(targetPath);
            if (original && (_canWriteOriginal == false
                || format != ImageEncoder.ForExtension(Path.GetExtension(OriginalPath))))
                throw new IOException("This image must be saved to a different file.");
            if (original && !await IsOriginalUnchangedAsync(token).ConfigureAwait(false)) throw new EditorSourceChangedException();
            await ImageEncoder.SaveAsync(SourcePath, _page, steps, targetPath, format, quality, token,
                original ? _originalHash : null, options).ConfigureAwait(false);
            if (original) _originalHash = await HashAsync(OriginalPath, CancellationToken.None).ConfigureAwait(false);
        }
        finally { _renderSlot.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _renderSlot.WaitAsync().ConfigureAwait(false);
        try { await Task.Run(_workspace.Dispose).ConfigureAwait(false); }
        finally { _renderSlot.Release(); }
    }
}

public sealed class EditorSourceChangedException : IOException
{
    public EditorSourceChangedException() : base("The source changed outside this editor. Save to a different file.") { }
}
