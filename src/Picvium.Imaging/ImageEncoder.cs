using ImageMagick;
using System.Security.Cryptography;
using Picvium.Core.Editing;
using Picvium.Core.Imaging;

namespace Picvium.Imaging;

/// <summary>A format "Save As" can write. Quality applies to the lossy ones (1-100).</summary>
public sealed record SaveFormatInfo(string Name, IReadOnlyList<string> Extensions, bool HasQuality, int DefaultQuality)
{
    internal MagickFormat Coder { get; init; }

    public string Extension => Extensions[0];
}

/// <summary>
/// file.saveAs (T4-01, D-042): decodes the source again at full precision (same page, EXIF orientation applied once),
/// re-applies the edit steps with the engine and encodes the target format for real. The target is written to a
/// temporary file next to it and then replaces it, so a failed save leaves any existing file intact. The source is
/// only read; writing over it is a separate, explicit decision of the caller.
/// </summary>
public static partial class ImageEncoder
{
    public static IReadOnlyList<SaveFormatInfo> Formats { get; } =
    [
        new("JPEG", ["jpg", "jpeg"], true, 90) { Coder = MagickFormat.Jpeg },
        new("PNG", ["png"], false, 0) { Coder = MagickFormat.Png },
        new("BMP", ["bmp"], false, 0) { Coder = MagickFormat.Bmp },
        new("TIFF", ["tif", "tiff"], false, 0) { Coder = MagickFormat.Tiff },
        new("WebP", ["webp"], true, 90) { Coder = MagickFormat.WebP },
        new("AVIF", ["avif"], true, 80) { Coder = MagickFormat.Avif },
        new("GIF", ["gif"], false, 0) { Coder = MagickFormat.Gif },
        new("JPEG XL", ["jxl"], true, 90) { Coder = MagickFormat.Jxl },
    ];

    public static SaveFormatInfo? ForExtension(string? extension)
    {
        var name = (extension ?? "").TrimStart('.').ToLowerInvariant();
        return Formats.FirstOrDefault(f => f.Extensions.Contains(name));
    }

    /// <summary>Replacing an original must keep the actual format, even when its extension is misleading.</summary>
    public static bool CanWriteOriginal(string path, ImageFileFormat detected)
    {
        var extension = Path.GetExtension(path).TrimStart('.');
        return ForExtension(extension) is not null && ImageFormats.Get(detected).Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
    }

    public static Task SaveAsync(string sourcePath, int? page, IReadOnlyList<ImageEdit> edits, string targetPath,
        SaveFormatInfo format, int quality, CancellationToken cancellationToken, string? expectedTargetHash = null, ImageSaveOptions? options = null)
        => Task.Run(() => Save(sourcePath, page, edits, targetPath, format, quality, cancellationToken, expectedTargetHash, options), cancellationToken);

    public static void Save(string sourcePath, int? page, IReadOnlyList<ImageEdit> edits, string targetPath,
        SaveFormatInfo format, int quality, CancellationToken cancellationToken, string? expectedTargetHash = null, ImageSaveOptions? options = null)
    {
        MagickImage image;
        using (var decoded = ImageDecoder.Decode(sourcePath, cancellationToken, page: page))
        {
            // Sessions may export before a preview has been rendered. Check the snapshot at the point of use as well.
            if ((expectedTargetHash is not null || Path.GetFullPath(sourcePath).Equals(Path.GetFullPath(targetPath),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                && (decoded.PageCount > 1 || decoded.SourceInfo.HdrHandling != SourceHdrHandling.None
                    || !CanWriteOriginal(targetPath, decoded.Format)))
                throw new IOException("This image must be saved to a different file.");
            image = decoded.Detach();
        }
        using (image)
        {
            foreach (var edit in edits)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Apply(image, edit, cancellationToken);
            }
            Write(image, targetPath, format, quality, cancellationToken, expectedTargetHash: expectedTargetHash, options: options);
        }
    }

    /// <summary>Batch export: selected static image, metadata removed except ICC, atomic creation without overwrite.</summary>
    internal static void SaveNew(string sourcePath, string targetPath, SaveFormatInfo format, int quality, CancellationToken token,
        Picvium.Core.Batch.BatchRunOptions? options = null)
    {
        using var decoded = ImageDecoder.Decode(sourcePath, token);
        using var image = decoded.Detach();
        options ??= new(); options.Validate();
        foreach (var step in options.Steps(decoded.Size)) { token.ThrowIfCancellationRequested(); Apply(image, step, token); }
        // Remove file metadata explicitly: Strip also suppresses the ICC chunk in PNG output.
        if (!options.PreserveMetadata) RemoveMetadata(image);
        if (image.GetColorProfile() is { ColorSpace: not (ColorSpace.RGB or ColorSpace.sRGB) })
            image.SetProfile(ColorProfiles.SRGB); // the decoder already converted CMYK/gray pixels
        Write(image, targetPath, format, quality, token, overwrite: false, options: options.Encoding with { PreserveMetadata = options.PreserveMetadata });
    }

    /// <summary>
    /// Saves an AI upscale result (T5A-03) as a new file. It carries no source metadata: the engine result has none, so
    /// no stale EXIF size, orientation or thumbnail can reach the file. The result itself is not changed.
    /// </summary>
    public static Task SaveAsync(Upscale.UpscaledImage upscaled, string targetPath, SaveFormatInfo format, int quality,
        CancellationToken cancellationToken, ImageSaveOptions? options = null)
        => Task.Run(() =>
        {
            using var image = (MagickImage)upscaled.Image.Clone();
            Write(image, targetPath, format, quality, cancellationToken, options: options);
        }, cancellationToken);

    // Encodes into a temporary file beside the target, then replaces the target: a failed save leaves it intact.
    internal static void Write(MagickImage image, string targetPath, SaveFormatInfo format, int quality, CancellationToken cancellationToken,
        bool overwrite = true, string? expectedTargetHash = null, ImageSaveOptions? options = null)
    {
        targetPath = Path.GetFullPath(targetPath);
        var folder = Path.GetDirectoryName(targetPath)!;
        var temporary = Path.Combine(folder, $".picvium-{Guid.NewGuid():N}.tmp");
        void Progress(object? sender, ProgressEventArgs e) => e.Cancel = cancellationToken.IsCancellationRequested;
        image.Progress += Progress;
        try
        {
            Prepare(image, format, quality, options);
            cancellationToken.ThrowIfCancellationRequested();
            image.Write(temporary, format.Coder);
            cancellationToken.ThrowIfCancellationRequested();
            using (var verification = new MagickImage())
            {
                verification.Ping(temporary);
                if (verification.Width != image.Width || verification.Height != image.Height)
                    throw new IOException("Encoded image dimensions do not match the requested output.");
            }
            if (expectedTargetHash is not null)
            {
                if (!File.Exists(targetPath)) throw new EditorSourceChangedException();
                using var current = new FileStream(targetPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var input = new CancellationReadStream(current, cancellationToken);
                if (Convert.ToHexString(SHA256.HashData(input)) != expectedTargetHash) throw new EditorSourceChangedException();
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, targetPath, overwrite);
        }
        catch (MagickException) when (cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested(); throw;
        }
        catch (MagickException ex)
        {
            throw new ImageDecodeException(ImageDecodeFailure.Corrupt, $"Encoding {format.Name} failed.", ex);
        }
        finally
        {
            try { image.Progress -= Progress; }
            catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested) { }
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { System.Diagnostics.Trace.TraceWarning($"Encoder temporary file cleanup: {ex.GetType().Name}"); }
        }
    }

    // The same steps as the preview (BgraTransforms + Lanczos), on the full-precision engine image.
    internal static void Apply(MagickImage image, ImageEdit edit, CancellationToken cancellationToken = default)
    {
        ImageDecoder.CheckLimits(edit.SizeAfter(new((int)image.Width, (int)image.Height)), ImageDecodeLimits.Default);
        switch (edit.Kind)
        {
            case EditKind.RotateLeft:
                image.Rotate(270);
                break;
            case EditKind.RotateRight:
                image.Rotate(90);
                break;
            case EditKind.Rotate180:
                image.Rotate(180);
                break;
            case EditKind.FlipHorizontal:
                image.Flop();
                break;
            case EditKind.FlipVertical:
                image.Flip();
                break;
            case EditKind.Crop:
                // The engine would silently clip; the preview rejects such a step, so saving must too.
                if (edit.Area.X < 0 || edit.Area.Y < 0 || edit.Area.Width <= 0 || edit.Area.Height <= 0
                    || (long)edit.Area.X + edit.Area.Width > image.Width || (long)edit.Area.Y + edit.Area.Height > image.Height)
                    throw new ArgumentOutOfRangeException(nameof(edit), $"Crop area {edit.Area} is outside {image.Width}×{image.Height}.");
                image.Crop(new MagickGeometry(edit.Area.X, edit.Area.Y, (uint)edit.Area.Width, (uint)edit.Area.Height));
                break;
            case EditKind.Resize:
                image.FilterType = ImageEditing.Filter(edit.Resampling);
                image.Resize(new MagickGeometry((uint)edit.Size.Width, (uint)edit.Size.Height) { IgnoreAspectRatio = true });
                break;
            case EditKind.AdjustColor:
                ImageEditing.AdjustColors(image, edit.Adjustments ?? throw new ArgumentException("Missing adjustment parameters.", nameof(edit)), cancellationToken);
                break;
            case EditKind.Sharpen:
                ImageEditing.Sharpen(image, edit.Sharpening ?? throw new ArgumentException("Missing sharpen parameters."), cancellationToken);
                break;
            case EditKind.BlackWhite:
                ImageEditing.BlackWhite(image, edit.Monochrome ?? throw new ArgumentException("Missing monochrome parameters."), cancellationToken);
                break;
            case EditKind.Levels:
                ImageEditing.Levels(image, edit.InputLevels ?? throw new ArgumentException("Missing levels parameters."), cancellationToken);
                break;
            case EditKind.Vibrance:
                ImageEditing.Vibrance(image, edit.AdaptiveSaturation ?? throw new ArgumentException("Missing vibrance parameters."), cancellationToken);
                break;
            case EditKind.ToneCurve:
                ImageEditing.ToneCurve(image, edit.Curve ?? throw new ArgumentException("Missing curve parameters."), cancellationToken);
                break;
            case EditKind.Blur:
                ImageEditing.GaussianBlur(image, edit.Gaussian ?? throw new ArgumentException("Missing blur parameters."), cancellationToken);
                break;
            case EditKind.Vignette:
                ImageEditing.Vignette(image, edit.VignetteMask ?? throw new ArgumentException("Missing vignette parameters."), cancellationToken);
                break;
            case EditKind.Straighten:
                ImageEditing.Straighten(image, edit.Straightening ?? throw new ArgumentException("Missing straighten parameters."), cancellationToken);
                break;
            case EditKind.ShadowsHighlights:
                ImageEditing.ShadowsHighlights(image, edit.ToneRecovery ?? throw new ArgumentException("Missing tone recovery parameters."), cancellationToken);
                break;
            case EditKind.Clarity:
                ImageEditing.Clarity(image, edit.LocalContrast ?? throw new ArgumentException("Missing local contrast parameters."), cancellationToken);
                break;
            case EditKind.AutoEnhance:
                ImageEditing.AutoEnhance(image, edit.Enhancement ?? throw new ArgumentException("Missing enhancement parameters."), cancellationToken);
                break;
            case EditKind.NoiseReduction:
                ImageEditing.NoiseReduction(image, edit.Denoising ?? throw new ArgumentException("Missing denoise parameters."), cancellationToken);
                break;
            case EditKind.FilmGrain:
                ImageEditing.FilmGrain(image, edit.Grain ?? throw new ArgumentException("Missing grain parameters."), cancellationToken);
                break;
            case EditKind.RedEye:
                ImageEditing.RedEye(image, edit.RedEyes ?? throw new ArgumentException("Missing red-eye parameters."), cancellationToken);
                break;
            case EditKind.SpotRepair:
                ImageEditing.SpotRepair(image, edit.Repair ?? throw new ArgumentException("Missing repair parameters."), cancellationToken);
                break;
            case EditKind.Mosaic:
            case EditKind.RegionBlur:
                ImageEditing.RegionEffect(image, edit.Region ?? throw new ArgumentException("Missing region parameters."), edit.Kind == EditKind.Mosaic, cancellationToken);
                break;
            case EditKind.Annotation: ImageEditing.Annotate(image,edit.Drawing ?? throw new ArgumentException("Missing annotation settings."),cancellationToken); break;
            case EditKind.Watermark: ImageEditing.Watermark(image,edit.WatermarkText ?? throw new ArgumentException("Missing watermark settings."),cancellationToken); break;
            case EditKind.Canvas:
                var canvas=edit.CanvasSize ?? throw new ArgumentException("Missing canvas settings."); canvas.Validate();
                image.Extent((uint)canvas.Target.Width,(uint)canvas.Target.Height,ImageEditing.DecorationGravity(canvas.Anchor),new MagickColor(canvas.Color)); break;
            case EditKind.Border:
                var border=edit.BorderFrame ?? throw new ArgumentException("Missing border settings."); border.Validate(); image.BorderColor=new MagickColor(border.Color); image.Border((uint)border.Thickness); break;
            default:
                throw new ArgumentOutOfRangeException(nameof(edit));
        }
        image.ResetPage();
    }

    private static void Prepare(MagickImage image, SaveFormatInfo format, int quality, ImageSaveOptions? options = null)
    {
        options ??= new(); options.Validate();
        if (!options.PreserveMetadata) RemoveMetadata(image);
        if (format.Coder == MagickFormat.Jpeg)
        {
            image.Settings.Interlace = options.JpegProgressive ? Interlace.Plane : Interlace.NoInterlace;
            if (options.JpegSubsampling > 0)
                image.Settings.SetDefines(new ImageMagick.Formats.JpegWriteDefines { SamplingFactor = options.JpegSubsampling switch
                    { 1 => ImageMagick.Formats.JpegSamplingFactor.Ratio444, 2 => ImageMagick.Formats.JpegSamplingFactor.Ratio422, _ => ImageMagick.Formats.JpegSamplingFactor.Ratio420 } });
        }
        if (format.Coder == MagickFormat.Png)
        {
            image.Settings.SetDefine(MagickFormat.Png, "compression-level", options.PngCompression.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if(image.Depth>8) image.Settings.SetDefines(new ImageMagick.Formats.PngWriteDefines { BitDepth=16,ColorType=image.HasAlpha ? ColorType.TrueColorAlpha : ColorType.TrueColor });
        }
        // Pixels are upright already (D-040): the written orientation must be "normal" so no viewer turns them again.
        image.Orientation = Orientation.TopLeft;
        if (format.Coder == MagickFormat.Png && image.GetColorProfile() is not null)
            image.Settings.SetDefine(MagickFormat.Png, "preserve-iCCP", "true");
        if (image.GetExifProfile() is { } exif)
        {
            exif.SetValue(ExifTag.Orientation, (ushort)1);
            exif.SetValue(ExifTag.PixelXDimension, new Number(image.Width));
            exif.SetValue(ExifTag.PixelYDimension, new Number(image.Height));
            exif.SetValue(ExifTag.ImageWidth, new Number(image.Width));
            exif.SetValue(ExifTag.ImageLength, new Number(image.Height));
            exif.RemoveThumbnail();
            image.SetProfile(exif);
        }
        if (format.HasQuality)
            image.Quality = (uint)Math.Clamp(quality, 1, 100);
        if (format.Coder == MagickFormat.Jpeg && image.HasAlpha)
        {
            // JPEG has no alpha: transparent areas become white, as in common viewers' "save as JPEG".
            image.BackgroundColor = MagickColors.White;
            image.Alpha(AlphaAction.Remove);
        }
        if (format.Coder == MagickFormat.Tiff)
        {
            image.Settings.Compression = CompressionMethod.LZW;
            if(options.PreserveMetadata) PrepareTiffMetadata(image);
        }
    }

    internal static void RemoveMetadata(MagickImage image)
    {
        foreach (var profile in image.ProfileNames.Where(n => !n.Equals("icc", StringComparison.OrdinalIgnoreCase)).ToArray()) image.RemoveProfile(profile);
        foreach (var attribute in image.AttributeNames.ToArray()) image.RemoveAttribute(attribute);
    }
}
