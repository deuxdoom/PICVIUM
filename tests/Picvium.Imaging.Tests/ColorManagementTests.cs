using System.Security.Cryptography;
using ImageMagick;

namespace Picvium.Imaging.Tests;

public sealed class ColorManagementTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("picvium-icc-").FullName;
    public void Dispose() => Directory.Delete(_directory, true);

    [Fact]
    public async Task TaggedRgbIsConvertedOnceAndRetainsSixteenBitAlphaInDecoderAndExport()
    {
        ushort[] values = [34000, 22000, 15000, 31001, 12000, 28000, 39000, 65535];
        var bytes = new byte[values.Length * 2]; Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
        using var source = TestImages.FromPixels(bytes, 2, 1, StorageType.Short, PixelMapping.RGBA);
        source.Depth = 16; source.SetProfile(ColorProfiles.AdobeRGB1998);
        var path = Path.Combine(_directory, "adobe.png"); source.Write(path, MagickFormat.Png);
        var hash = SHA256.HashData(File.ReadAllBytes(path));
        using var reference = new MagickImage(path);
        Assert.True(reference.TransformColorSpace(ColorProfiles.SRGB));
        using var pixels = reference.GetPixels();
        var expected = pixels.ToShortArray(PixelMapping.RGBA)!;
        using var decoded = ImageDecoder.Decode(path, TestContext.Current.CancellationToken);
        Assert.Equal(SourceColorHandling.EmbeddedProfile, decoded.SourceInfo.ColorHandling);
        Assert.Equal(16U, decoded.SourceInfo.ChannelDepth);
        using var working = decoded.Detach();
        Assert.Equal(16U, working.Depth);
        using var actual = working.GetPixels();
        Assert.Equal(expected, actual.ToShortArray(PixelMapping.RGBA));
        Assert.Equal((ushort)31001, actual.ToShortArray(PixelMapping.RGBA)![3]);
        var before = actual.ToShortArray(PixelMapping.RGBA)!;
        ImageColorManagement.Normalize(working, TestContext.Current.CancellationToken);
        using var again = working.GetPixels(); Assert.Equal(before, again.ToShortArray(PixelMapping.RGBA));
        var output = Path.Combine(_directory, "saved.png");
        await ImageEncoder.SaveAsync(path, null, [], output, ImageEncoder.ForExtension("png")!, 90, TestContext.Current.CancellationToken);
        using var saved = new MagickImage(output); using var savedPixels = saved.GetPixels();
        Assert.Equal(expected, savedPixels.ToShortArray(PixelMapping.RGBA));
        Assert.Equal(ColorProfiles.SRGB.ToByteArray(), saved.GetColorProfile()!.ToByteArray());
        Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(path)));
        using var thumbnail = ImageDecoder.DecodeThumbnail(path, 16, TestContext.Current.CancellationToken);
        Assert.Equal(SourceColorHandling.EmbeddedProfile, thumbnail.SourceInfo.ColorHandling);
    }

    [Fact]
    public void CmykIccAndDisplayTransformUseTheirActualProfilesWithoutChangingCanonicalPixels()
    {
        using var source = TestImages.Solid(180, 90, 60, 2, 2);
        source.ColorSpace = ColorSpace.CMYK; source.SetProfile(ColorProfiles.USWebCoatedSWOP);
        var path = Path.Combine(_directory, "cmyk.tiff"); source.Write(path, MagickFormat.Tiff);
        using var reference = new MagickImage(path); Assert.True(reference.TransformColorSpace(ColorProfiles.SRGB));
        using var expected = reference.GetPixels();
        using var decoded = ImageDecoder.Decode(path, TestContext.Current.CancellationToken);
        var pixels = TestImages.CopyOut(decoded); var original = pixels.ToArray();
        using var working = decoded.Detach(); using var actual = working.GetPixels();
        Assert.Equal(expected.ToShortArray(PixelMapping.RGB), actual.ToShortArray(PixelMapping.RGB));
        var display = ImageColorManagement.ForDisplay(pixels, 2, 2, ColorProfiles.AdobeRGB1998.ToByteArray(), TestContext.Current.CancellationToken);
        Assert.Equal(original, pixels); Assert.NotEqual(pixels, display);
        Assert.True(ImageColorManagement.IsDisplayProfile(ColorProfiles.AdobeRGB1998.ToByteArray()));
        Assert.False(ImageColorManagement.IsDisplayProfile(new byte[128]));
    }
}
