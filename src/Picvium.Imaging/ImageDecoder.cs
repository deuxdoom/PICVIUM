using ImageMagick;
using Picvium.Core.Imaging;
using Picvium.Imaging.Animation;
using Picvium.Imaging.Vector;

namespace Picvium.Imaging;

/// <summary>
/// Opens image files for display. Call from a background thread (or use <see cref="DecodeAsync"/>);
/// the source file is only ever opened for reading.
/// </summary>
public static partial class ImageDecoder
{
    public static ImageFileFormat? DetectFormat(string path,CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); using var input=File.OpenRead(path); var bytes=new byte[ImageFormats.HeaderLength];
        var count=input.ReadAtLeast(bytes,bytes.Length,false); token.ThrowIfCancellationRequested();
        return ImageFormats.Detect(bytes.AsSpan(0,count),Path.GetExtension(path),input.Length);
    }
    /// <summary>Header-only capture date lookup for folder ordering; no pixel decoding.</summary>
    public static DateTime? ReadCapturedDate(string path, CancellationToken token)
        => ReadSourceInfo(path, token)?.CapturedAt;

    public static ImageSourceInfo? ReadSourceInfo(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ImagingEngine.EnsureInitialized();
        using var stream = File.OpenRead(path);
        var header = new byte[ImageFormats.HeaderLength];
        var count = stream.ReadAtLeast(header, header.Length, false);
        var format = ImageFormats.Detect(header.AsSpan(0, count), Path.GetExtension(path), stream.Length);
        if (format is null || ImageFormats.Get(format.Value).IsVector || format is ImageFileFormat.Pdf or ImageFileFormat.EpsPreview) return null;
        using var image = new MagickImage();
        stream.Position = 0;
        image.Ping(stream, new MagickReadSettings { Format = ImageFormats.Get(format.Value).Coder, FrameIndex = 0, FrameCount = 1 });
        token.ThrowIfCancellationRequested();
        return ImageSourceInfo.Read(image, format.Value, header.AsSpan(0, count));
    }
    public static Task<DecodedImage> DecodeAsync(string path, CancellationToken cancellationToken,
        ImageDecodeLimits? limits = null, int? page = null)
        => Task.Run(() => Decode(path, cancellationToken, limits, page), cancellationToken);

    /// <summary>
    /// Decodes the one image the viewer shows: the first frame, the PSD composite, the first ANI step, or one page of
    /// a file with pages (<see cref="ImageFormatInfo.HasPages"/>): <paramref name="page"/>, by default the first page
    /// or the largest icon entry.
    /// An optional <paramref name="pdfRenderSize"/> sets a PDF display raster's longer side (bounded to 4096);
    /// other formats and the default export raster size are unaffected.
    /// </summary>
    public static DecodedImage Decode(string path, CancellationToken cancellationToken, ImageDecodeLimits? limits = null,
        int? page = null, int? pdfRenderSize = null)
        => Decode(path, cancellationToken, limits, page, sizeHint: null, pdfRenderSize);

    /// <summary>RAW embedded preview when usable; a missing/unsafe preview falls back to full development.</summary>
    public static DecodedImage DecodeRawPreview(string path, int maxSide, CancellationToken token)
        => Decode(path, token, null, null, sizeHint: Math.Clamp(maxSide, 256, 4096));

    /// <summary>Renders only a visible PDF region at the requested device-pixel resolution, without a full-page allocation.</summary>
    public static DecodedImage DecodePdfRegion(string path, int page, PdfRenderRegion region, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(region);
        region.Validate();
        return Decode(path, cancellationToken, null, page, null, pdfRegion: region);
    }
    public static DecodedImage DecodeSvgRegion(string path, PdfRenderRegion region, CancellationToken token)
        => SvgRegionDecoder.Decode(path,region,token);

    /// <summary>
    /// A small upright preview of the same image the viewer shows (same frame/page choice and orientation, D-040),
    /// at most <paramref name="maxSide"/> pixels on its longer side. JPEG is decoded at a reduced DCT scale.
    /// </summary>
    public static DecodedImage DecodeThumbnail(string path, int maxSide, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSide, 8);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxSide, 16384);
        var full = TryExifThumbnail(path, maxSide, cancellationToken) ?? Decode(path, cancellationToken, null, null, sizeHint: maxSide * 2);
        var format = full.Format; var source = full.SourceInfo; var orientation = full.SourceOrientation;
        var page = full.Page; var pages = full.PageCount;
        var image = full.Detach();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (image.Width > (uint)maxSide || image.Height > (uint)maxSide)
                image.Thumbnail(new MagickGeometry((uint)maxSide, (uint)maxSide) { Greater = true });
            var thumbnail = new DecodedImage(image, format, page, pages, source) { SourceOrientation = orientation };
            image = null;
            return thumbnail;
        }
        finally { image?.Dispose(); }
    }

    private static DecodedImage Decode(string path, CancellationToken cancellationToken, ImageDecodeLimits? limits,
        int? page, int? sizeHint, int? pdfRenderSize = null, PdfRenderRegion? pdfRegion = null)
    {
        if (pdfRenderSize is <= 0) throw new ArgumentOutOfRangeException(nameof(pdfRenderSize));
        limits ??= ImageDecodeLimits.Default;
        cancellationToken.ThrowIfCancellationRequested();
        ImagingEngine.EnsureInitialized();
        // The app opens the stream itself, so the engine never interprets the path (no "@file" or coder prefixes).
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
            FileOptions.SequentialScan);
        return DecodeStream(stream, Path.GetExtension(path), cancellationToken, limits, page, sizeHint, pdfRenderSize, pdfRegion);
    }

    /// <summary>Decodes a bounded immutable raster snapshot without retaining an open source-file handle.</summary>
    public static DecodedImage DecodeRasterSnapshot(byte[] bytes, string extension, ImageDecodeLimits limits, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        token.ThrowIfCancellationRequested();
        ImagingEngine.EnsureInitialized();
        using var stream = new MemoryStream(bytes, writable: false);
        return DecodeStream(stream, extension, token, limits, null, null, null, null, rasterOnly: true);
    }

    private static DecodedImage DecodeStream(Stream stream, string extension, CancellationToken cancellationToken, ImageDecodeLimits limits,
        int? page, int? sizeHint, int? pdfRenderSize, PdfRenderRegion? pdfRegion, bool rasterOnly = false)
    {
        var header = new byte[ImageFormats.HeaderLength];
        var length = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        var format = ImageFormats.Detect(header.AsSpan(0, length), extension, stream.Length)
            ?? throw new ImageDecodeException(ImageDecodeFailure.UnsupportedFormat,
                "The file is not in a format the app can open.");
        var info = ImageFormats.Get(format);
        if (rasterOnly && (info.IsVector || format is ImageFileFormat.Pdf or ImageFileFormat.EpsPreview
            or ImageFileFormat.CameraRaw or ImageFileFormat.SigmaX3f or ImageFileFormat.GoProGpr or ImageFileFormat.Ani))
            throw new ImageDecodeException(ImageDecodeFailure.UnsupportedFormat, "Prefetch snapshots require a raster image.");
        if (pdfRegion is not null && format != ImageFileFormat.Pdf)
            throw new ImageDecodeException(ImageDecodeFailure.UnsupportedFormat, "A PDF region requires a PDF document.");
        if (!info.IsAvailable)
            throw new ImageDecodeException(ImageDecodeFailure.UnsupportedFormat, "This vector renderer is unavailable on this platform.");
        if (page is not null && page != 0 && !info.HasPages)
            throw new ArgumentOutOfRangeException(nameof(page), page, $"{info.Name} files have one page.");

        MagickImage? image = null;
        try
        {
            if (format == ImageFileFormat.Pdf)
                return PdfDecoder.Decode((FileStream)stream, limits, page, sizeHint, cancellationToken, pdfRenderSize, pdfRegion);
            if (format == ImageFileFormat.EpsPreview)
                return EpsPreviewDecoder.Decode((FileStream)stream, limits, cancellationToken);
            if (format == ImageFileFormat.SigmaX3f)
                return Raw.X3fDecoder.Decode((FileStream)stream, limits, sizeHint, cancellationToken);
            if (format == ImageFileFormat.GoProGpr)
                return Raw.GprDecoder.Decode((FileStream)stream, limits, cancellationToken);
            if (format == ImageFileFormat.CameraRaw)
                return Raw.RawDecoder.Decode((FileStream)stream, limits, sizeHint, cancellationToken);
            if (format is ImageFileFormat.Svg or ImageFileFormat.Svgz)
            {
                var source = SvgSource.Read(stream, format == ImageFileFormat.Svgz, limits, cancellationToken);
                image = new MagickImage(source.Bytes, new MagickReadSettings
                {
                    Format = MagickFormat.Rsvg, Density = new Density(96), BackgroundColor = MagickColors.Transparent,
                });
                cancellationToken.ThrowIfCancellationRequested();
                CheckLimits(new ImagePixelSize((int)image.Width, (int)image.Height), limits);
                var vector = new DecodedImage(image, format, 0, 1, new ImageSourceInfo(0, null, null));
                image = null;
                return vector;
            }
            if (format == ImageFileFormat.Ani)
            {
                image = FirstAniFrame((FileStream)stream, limits);
                var still = new DecodedImage(image, format, 0, 1, ImageSourceInfo.Read(image, format, []));
                image = null;
                return still;
            }
            if (format is ImageFileFormat.Wmf or ImageFileFormat.Emf)
                MetafileSource.Validate(stream, format, cancellationToken);
            // An explicit coder stops the engine from guessing another format from the content.
            var settings = new MagickReadSettings { Format = info.Coder, FrameIndex = 0, FrameCount = 1 };
            if (info.IsVector) settings.Density = new Density(96);
            var pageCount = 1;
            if (info.HasPages)
            {
                var pages = PingPages(stream, info.Coder);
                pageCount = pages.Count;
                var index = page ?? (info.Frames == FrameSelection.LargestEntry ? LargestEntry(pages) : 0);
                if (index < 0 || index >= pageCount)
                    throw new ArgumentOutOfRangeException(nameof(page), page, $"The file has {pageCount} pages.");
                settings.FrameIndex = (uint)index;
                CheckLimits(pages[index].Size, limits);
            }
            image = new MagickImage();
            stream.Position = 0;
            // TIFF's single-image ping rejects nonzero FrameIndex; collection ping already checked this page.
            if (!info.HasPages)
            {
                image.Ping(stream, settings);
                CheckLimits(DisplaySize(image, info), limits);
                if (info.IsVector && (image.Width > SvgSource.MaxRasterDimension || image.Height > SvgSource.MaxRasterDimension))
                    throw new ImageDecodeException(ImageDecodeFailure.TooLarge, "The vector raster is too large.");
                // libjpeg then decodes at a 1/2..1/8 DCT scale to at least this size (orientation is applied after).
                // Only for larger images: libjpeg would otherwise scale small ones up.
                if (sizeHint is { } hint && format == ImageFileFormat.Jpeg && (image.Width > (uint)hint || image.Height > (uint)hint))
                    settings.SetDefine(MagickFormat.Jpeg, "size", $"{hint}x{hint}");
            }
            cancellationToken.ThrowIfCancellationRequested();

            stream.Position = 0;
            ReadWithCancellation(image, stream, settings, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var sourceInfo = info.IsVector ? new ImageSourceInfo(0, null, null) : ImageSourceInfo.Read(image, format, header.AsSpan(0, length));
            var orientation = Orient(image);
            if (info.Frames == FrameSelection.FirstOnCanvas)
                PlaceOnCanvas(image);
            sourceInfo = HdrProcessing.Normalize(image, format, sourceInfo, stream, header.AsSpan(0, length), cancellationToken);
            var decoded = new DecodedImage(image, format, (int)settings.FrameIndex.Value, pageCount, sourceInfo)
            {
                SourceOrientation = orientation,
            };
            image = null;
            return decoded;
        }
        catch (MagickException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (InvalidDataException ex)
        {
            throw new ImageDecodeException(ImageDecodeFailure.Corrupt, "The compressed image data could not be read.", ex);
        }
        catch (MagickPolicyErrorException ex)
        {
            throw new ImageDecodeException(ImageDecodeFailure.Blocked, "The security policy denied part of the file.", ex);
        }
        catch (MagickResourceLimitErrorException ex)
        {
            throw new ImageDecodeException(ImageDecodeFailure.TooLarge, "Decoding exceeded an engine resource limit.", ex);
        }
        catch (MagickException ex)
        {
            throw new ImageDecodeException(ImageDecodeFailure.Corrupt, "The image data could not be decoded.", ex);
        }
        finally
        {
            image?.Dispose();
        }
    }

    internal static void ReadWithCancellation(MagickImage image, Stream stream, MagickReadSettings settings, CancellationToken token)
    {
        void Progress(object? sender, ProgressEventArgs args) => args.Cancel = token.IsCancellationRequested;
        image.Progress += Progress;
        try
        {
            token.ThrowIfCancellationRequested();
            using var input = new CancellationReadStream(stream, token);
            image.Read(input, settings);
            token.ThrowIfCancellationRequested();
        }
        catch (MagickException) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        finally { image.Progress -= Progress; }
    }

    // Pages of a TIFF/DCX, or the entries of an ICO/CUR (one bitmap per size). Bounded by the list-length policy.
    private static List<(ImagePixelSize Size, uint Depth)> PingPages(Stream stream, MagickFormat coder)
    {
        stream.Position = 0;
        using var pages = new MagickImageCollection();
        pages.Ping(stream, new MagickReadSettings { Format = coder });
        return pages.Select(p => (new ImagePixelSize((int)p.Width, (int)p.Height), p.Depth)).ToList();
    }

    // Icons show the largest entry first (more bits per pixel on a tie).
    private static int LargestEntry(List<(ImagePixelSize Size, uint Depth)> entries)
    {
        var best = 0;
        for (var i = 1; i < entries.Count; i++)
        {
            if (entries[i].Size.PixelCount > entries[best].Size.PixelCount
                || (entries[i].Size.PixelCount == entries[best].Size.PixelCount && entries[i].Depth > entries[best].Depth))
                best = i;
        }
        return best;
    }

    // ANI: the still is the first step of the animation (its largest icon entry).
    private static MagickImage FirstAniFrame(FileStream stream, ImageDecodeLimits limits)
    {
        if (stream.Length > AnimationLimits.Default.MaxFileBytes)
            throw new ImageDecodeException(ImageDecodeFailure.TooLarge, "The file is too large.");
        var data = new byte[stream.Length];
        stream.Position = 0;
        stream.ReadExactly(data);
        var container = AniDemuxer.Read(data);
        if (container is null || container.Frames.Count == 0)
            throw new ImageDecodeException(ImageDecodeFailure.UnsupportedFormat,
                "The animated cursor has no icon frames (raw-bitmap ANI files are not supported).");
        var frame = container.Frames[0];
        CheckLimits(new ImagePixelSize(frame.Area.Width, frame.Area.Height), limits);
        return AnimationDecoder.ReadFrame(frame, 0);
    }

    /// <summary>
    /// Applies the EXIF/TIFF orientation exactly once, here (D-040): afterwards the pixels are upright and the engine's
    /// orientation is TopLeft, so nothing downstream rotates again. Returns the source orientation (1-8, 1 = none).
    /// </summary>
    internal static int Orient(MagickImage image)
    {
        var orientation = image.Orientation;
        if (orientation is not (Orientation.Undefined or Orientation.TopLeft))
            image.AutoOrient();
        return orientation is Orientation.Undefined ? 1 : (int)orientation;
    }

    internal static void CheckLimits(ImagePixelSize size, ImageDecodeLimits limits)
    {
        if (size.Width > limits.MaxDimension || size.Height > limits.MaxDimension || size.PixelCount > limits.MaxPixels)
            throw new ImageDecodeException(ImageDecodeFailure.TooLarge, $"The image is too large ({size}).");
    }

    private static ImagePixelSize DisplaySize(MagickImage image, ImageFormatInfo info)
    {
        var width = (ulong)image.Width;
        var height = (ulong)image.Height;
        if (info.Frames == FrameSelection.FirstOnCanvas && image.Page is { Width: > 0, Height: > 0 } page)
        {
            width = Math.Max(width, page.Width);
            height = Math.Max(height, page.Height);
        }
        return new ImagePixelSize((int)Math.Min(width, int.MaxValue), (int)Math.Min(height, int.MaxValue));
    }

    // An animation frame can cover part of its logical screen; the rest of the first frame is transparent.
    private static void PlaceOnCanvas(MagickImage frame)
    {
        var page = frame.Page;
        if (page.Width > 0 && page.Height > 0
            && (page.X != 0 || page.Y != 0 || page.Width != frame.Width || page.Height != frame.Height))
        {
            frame.BackgroundColor = MagickColors.Transparent;
            frame.Extent(new MagickGeometry(-page.X, -page.Y, page.Width, page.Height));
        }
        frame.ResetPage();
    }
}
