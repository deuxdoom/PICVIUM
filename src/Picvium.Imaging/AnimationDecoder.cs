using System.Buffers;
using ImageMagick;
using Picvium.Core.Imaging;
using Picvium.Imaging.Animation;

namespace Picvium.Imaging;

/// <summary>
/// Decodes every frame of an animated GIF, APNG, WebP, ANI or JPEG XL into composed pictures (D-030). GIF, APNG, WebP
/// and ANI are split by the app's own demuxers and each frame is decoded on its own (one frame in the engine at a time, a
/// fresh engine time limit per frame); JPEG XL frames come from the engine. Call from a background thread.
/// </summary>
public static partial class AnimationDecoder
{
    public static bool CanAnimate(ImageFileFormat format)
        => format is ImageFileFormat.Gif or ImageFileFormat.Png or ImageFileFormat.WebP or ImageFileFormat.JpegXl
            or ImageFileFormat.Ani;

    public static Task<DecodedAnimation?> DecodeAsync(string path, CancellationToken cancellationToken,
        AnimationLimits? limits = null)
        => Task.Run(() => Decode(path, cancellationToken, limits), cancellationToken);

    /// <summary>
    /// Returns null when the file is not animated (one frame); the still decoder shows it. Throws
    /// <see cref="ImageDecodeException"/> (TooLarge) above <paramref name="limits"/>, or Corrupt when fewer than two
    /// frames can be read. Damage after the second frame keeps the readable frames (<see cref="DecodedAnimation.IsTruncated"/>).
    /// </summary>
    public static DecodedAnimation? Decode(string path, CancellationToken cancellationToken, AnimationLimits? limits = null)
    {
        limits ??= AnimationLimits.Default;
        cancellationToken.ThrowIfCancellationRequested();
        ImagingEngine.EnsureInitialized();
        byte[] data;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
            FileOptions.SequentialScan))
        {
            if (stream.Length > limits.MaxFileBytes)
                throw TooLarge($"The file is larger than {limits.MaxFileBytes} bytes.");
            data = new byte[stream.Length];
            stream.ReadExactly(data);
        }
        var format = ImageFormats.Detect(data.AsSpan(0, Math.Min(data.Length, ImageFormats.HeaderLength)),
            Path.GetExtension(path), data.Length);
        try
        {
            return format switch
            {
                ImageFileFormat.Gif => Compose(GifDemuxer.Read(data), ImageFileFormat.Gif, limits, cancellationToken),
                ImageFileFormat.Png => Compose(ApngDemuxer.Read(data, Math.Min(limits.MaxFileBytes, AnimationLimits.Default.MaxFileBytes)),
                    ImageFileFormat.Png, limits, cancellationToken),
                ImageFileFormat.WebP => Compose(WebPDemuxer.Read(data), ImageFileFormat.WebP, limits, cancellationToken),
                ImageFileFormat.Ani => Compose(AniDemuxer.Read(data), ImageFileFormat.Ani, limits, cancellationToken),
                ImageFileFormat.JpegXl => FromEngineFrames(data, limits, cancellationToken),
                _ => null,
            };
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
            throw new ImageDecodeException(ImageDecodeFailure.Corrupt, "An animation frame could not be decoded.", ex);
        }
    }

    private static DecodedAnimation? Compose(AnimationContainer? container, ImageFileFormat format, AnimationLimits limits,
        CancellationToken cancellationToken)
    {
        if (container is null || container.Frames.Count < 2)
            return null;
        CheckBudget(container.Canvas, container.Frames.Count, limits);
        var animation = new DecodedAnimation(format, container.Canvas, container.Frames.Count, container.PlayCount);
        try
        {
            var canvas = new AnimationCanvas(container.Canvas);
            var truncated = container.Truncated;
            var count = 0;
            for (; count < container.Frames.Count; count++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var frame = container.Frames[count];
                if ((long)frame.Area.Width * frame.Area.Height * 4 > limits.MaxFrameBytes)
                    throw TooLarge($"Frame {count} is too large ({frame.Area.Width}×{frame.Area.Height}).");
                var bytes = frame.Area.Width * frame.Area.Height * 4;
                var buffer = ArrayPool<byte>.Shared.Rent(bytes);
                try
                {
                    if (!TryDecodeFrame(frame, buffer, count, cancellationToken))
                    {
                        truncated = true;
                        break;
                    }
                    canvas.Draw(buffer.AsSpan(0, bytes), frame.Area, frame.Blend, frame.Disposal);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
                animation.SetFrame(count, canvas.Pixels, FrameDelay.Normalize(frame.Delay));
            }
            return Finish(animation, count, truncated);
        }
        catch
        {
            animation.Dispose();
            throw;
        }
    }

    // A damaged frame after the second one ends the animation there (truncated); earlier damage is an error.
    private static unsafe bool TryDecodeFrame(EncodedFrame frame, byte[] buffer, int index, CancellationToken cancellationToken)
    {
        try
        {
            using var image = ReadFrame(frame, index, cancellationToken);
            fixed (byte* pixels = buffer)
                PixelExport.CopyBgra(image, (nint)pixels, frame.Area.Width * 4, cancellationToken);
            return true;
        }
        catch (Exception ex) when (index >= 2 && ex is MagickCorruptImageErrorException or MagickCorruptImageWarningException
            or MagickCoderErrorException or ImageDecodeException { Failure: ImageDecodeFailure.Corrupt })
        {
            return false;
        }
    }

    /// <summary>Decodes one demuxed frame with its explicit coder and checks it against the size the container declared.</summary>
    internal static MagickImage ReadFrame(EncodedFrame frame, int index, CancellationToken token = default)
    {
        var image = new MagickImage();
        try
        {
            void Progress(object? sender, ProgressEventArgs e) => e.Cancel = token.IsCancellationRequested;
            image.Progress += Progress;
            try { image.Read(frame.Image, new MagickReadSettings { Format = frame.Coder, FrameIndex = frame.Entry, FrameCount = 1 }); }
            catch (MagickException) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
            finally { image.Progress -= Progress; }
            if (image.Width != frame.Area.Width || image.Height != frame.Area.Height)
                throw new ImageDecodeException(ImageDecodeFailure.Corrupt,
                    $"Frame {index} is {image.Width}×{image.Height}, its header says {frame.Area.Width}×{frame.Area.Height}.");
            if (frame.ColorProfile is not null) image.SetProfile(new ColorProfile(frame.ColorProfile));
            ImageColorManagement.Normalize(image, token);
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    // JPEG XL: the engine (libjxl) returns full-canvas frames with delays and the loop count. Engine round trip only.
    private static DecodedAnimation? FromEngineFrames(byte[] data, AnimationLimits limits, CancellationToken cancellationToken)
    {
        var settings = new MagickReadSettings { Format = MagickFormat.Jxl };
        using var frames = new MagickImageCollection();
        frames.Ping(data, settings);
        if (frames.Count < 2)
            return null;
        var canvas = new ImagePixelSize((int)frames[0].Width, (int)frames[0].Height);
        CheckBudget(canvas, frames.Count, limits);
        cancellationToken.ThrowIfCancellationRequested();
        frames.Read(data, settings);
        frames.Coalesce();
        var animation = new DecodedAnimation(ImageFileFormat.JpegXl, canvas, frames.Count, (int)frames[0].AnimationIterations);
        try
        {
            var buffer = new byte[canvas.Width * canvas.Height * 4];
            for (var i = 0; i < frames.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var image = (MagickImage)frames[i];
                if (image.Width != canvas.Width || image.Height != canvas.Height)
                    throw new ImageDecodeException(ImageDecodeFailure.Corrupt, $"Frame {i} does not cover the canvas.");
                ImageColorManagement.Normalize(image, cancellationToken);
                unsafe
                {
                    fixed (byte* pixels = buffer)
                        PixelExport.CopyBgra(image, (nint)pixels, canvas.Width * 4, cancellationToken);
                }
                var ticks = image.AnimationTicksPerSecond > 0 ? image.AnimationTicksPerSecond : 100;
                animation.SetFrame(i, buffer, FrameDelay.Normalize(TimeSpan.FromMilliseconds(image.AnimationDelay * 1000.0 / ticks)));
            }
            return Finish(animation, frames.Count, truncated: false);
        }
        catch
        {
            animation.Dispose();
            throw;
        }
    }

    private static DecodedAnimation? Finish(DecodedAnimation animation, int count, bool truncated)
    {
        animation.Complete(count, truncated);
        if (count >= 2)
            return animation;
        animation.Dispose();
        return null;
    }

    private static void CheckBudget(ImagePixelSize canvas, int frames, AnimationLimits limits)
    {
        var still = ImageDecodeLimits.Default;
        if (canvas.IsEmpty || canvas.Width > still.MaxDimension || canvas.Height > still.MaxDimension
            || canvas.PixelCount > still.MaxPixels)
            throw TooLarge($"The animation canvas is {canvas}.");
        if ((ulong)frames > EngineSecurityPolicy.ListLength || canvas.PixelCount * 4 * frames > limits.MaxFrameBytes)
            throw TooLarge($"{frames} frames of {canvas} exceed the animation memory limit.");
    }

    private static ImageDecodeException TooLarge(string message) => new(ImageDecodeFailure.TooLarge, message);
}
