using ImageMagick;

namespace Picvium.Imaging;

public enum SourceColorHandling { AssumedSrgb, EmbeddedProfile, InvalidProfile }

/// <summary>Canonical working pixels are sRGB; display profiles never enter saved images.</summary>
public static class ImageColorManagement
{
    public static byte[] ForDisplay(byte[] pixels, int width, int height, byte[]? monitorProfile, CancellationToken token)
    {
        if (monitorProfile is null) return pixels;
        token.ThrowIfCancellationRequested();
        ImagingEngine.EnsureInitialized();
        using var image = new MagickImage(pixels, new PixelReadSettings((uint)width, (uint)height, StorageType.Char, PixelMapping.BGRA));
        ApplyDisplayProfile(image, monitorProfile, token);
        using var collection = image.GetPixels();
        return collection.ToByteArray(PixelMapping.BGRA)!;
    }

    internal static void ApplyDisplayProfile(MagickImage image, byte[] profile, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        void Progress(object? sender, ProgressEventArgs args) => args.Cancel = token.IsCancellationRequested;
        image.Progress += Progress;
        try
        {
            var target = new ColorProfile(profile);
            if (target.ColorSpace != ColorSpace.sRGB) throw new ArgumentException("A display profile must describe RGB.");
            image.SetProfile(ColorProfiles.SRGB);
            if (!image.TransformColorSpace(target)) throw new ArgumentException("Invalid display ICC profile.");
            token.ThrowIfCancellationRequested();
        }
        catch (MagickException) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        finally { image.Progress -= Progress; }
    }

    public static bool IsDisplayProfile(byte[] profile)
    {
        try { _ = ForDisplay([128, 128, 128, 255], 1, 1, profile, CancellationToken.None); return true; }
        catch (Exception ex) when (ex is MagickException or ArgumentException or NotSupportedException) { return false; }
    }
    internal static SourceColorHandling Normalize(MagickImage image, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        void Progress(object? sender, ProgressEventArgs args) => args.Cancel = token.IsCancellationRequested;
        image.Progress += Progress;
        try
        {
            IColorProfile? profile;
            try { profile = image.GetColorProfile(); }
            catch (Exception ex) when (!token.IsCancellationRequested && ex is MagickException or NotSupportedException or ArgumentException)
            {
                image.RemoveProfile("icc"); image.RemoveProfile("icm");
                if (image.ColorSpace != ColorSpace.sRGB) image.ColorSpace = ColorSpace.sRGB;
                image.SetProfile(ColorProfiles.SRGB); return SourceColorHandling.InvalidProfile;
            }
            if (profile is not null)
            {
                try
                {
                    if (!profile.ToByteArray().AsSpan().SequenceEqual(ColorProfiles.SRGB.ToByteArray())
                        && !image.TransformColorSpace(ColorProfiles.SRGB))
                        throw new ArgumentException("Invalid ICC transform.");
                    token.ThrowIfCancellationRequested();
                    return SourceColorHandling.EmbeddedProfile;
                }
                catch (Exception ex) when (!token.IsCancellationRequested && ex is MagickException or ArgumentException or NotSupportedException)
                {
                    image.RemoveProfile("icc");
                    image.RemoveProfile("icm");
                    if (image.ColorSpace != ColorSpace.sRGB) image.ColorSpace = ColorSpace.sRGB;
                    image.SetProfile(ColorProfiles.SRGB);
                    return SourceColorHandling.InvalidProfile;
                }
            }
            if (image.ColorSpace != ColorSpace.sRGB) image.ColorSpace = ColorSpace.sRGB;
            image.SetProfile(ColorProfiles.SRGB);
            token.ThrowIfCancellationRequested();
            return SourceColorHandling.AssumedSrgb;
        }
        catch (MagickException) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        finally { image.Progress -= Progress; }
    }
}
