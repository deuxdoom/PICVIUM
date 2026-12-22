using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using ImageMagick;

namespace Picvium.Imaging.Tests;

public sealed class HdrRenditionTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-hdr-").FullName;
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public void ReferenceSignalsAndKneeAreMonotone()
    {
        Assert.Equal(0, HdrProcessing.PqNits(0));
        Assert.Equal(100, HdrProcessing.PqNits(.5080784215), 4);
        Assert.Equal(1000, HdrProcessing.PqNits(.751827096), 3);
        Assert.Equal(10000, HdrProcessing.PqNits(1), 4);
        Assert.Equal(1.0 / 12, HdrProcessing.HlgScene(.5), 8);
        Assert.InRange(1000 * Math.Pow(HdrProcessing.HlgScene(.75), 1.2), 202, 204);
        Assert.Equal(.8, HdrProcessing.Tone(203), 10);
        var previous = -1.0;
        for (var i = 0; i <= 10000; i++)
        {
            var mapped = HdrProcessing.Tone(i);
            Assert.True(mapped > previous && mapped < 1);
            previous = mapped;
        }
    }

    [Theory]
    [InlineData(null, SourceHdrHandling.None)]
    [InlineData("9/13/9/1", SourceHdrHandling.None)]
    [InlineData("9/16/9/0", SourceHdrHandling.PqToSdr)]
    [InlineData("12/18/1/1", SourceHdrHandling.HlgToSdr)]
    [InlineData("2/18/1/1", SourceHdrHandling.Unverified)]
    [InlineData("9/16/12/1", SourceHdrHandling.Unverified)]
    [InlineData("9/16", SourceHdrHandling.Unverified)]
    public void OnlyKnownTransferAndColourCombinationsAreMapped(string? cicp, SourceHdrHandling expected)
        => Assert.Equal(expected, HdrProcessing.Classify(cicp, out _));

    [Fact]
    public void ConflictingIccProfileDoesNotReceiveASecondTransfer()
    {
        using var image = TestImages.Solid(133, 85, 24, 8, 8);
        image.SetProfile(ColorProfiles.SRGB);
        image.SetAttribute("heic:cicp", "9/16/9/1");
        var info = HdrProcessing.Normalize(image, ImageFileFormat.Avif, new(8, 24, null), Stream.Null, [], Token);
        Assert.Equal(SourceHdrHandling.Unverified, info.HdrHandling);
        Assert.Equal(SourceColorHandling.EmbeddedProfile, info.ColorHandling);
        Assert.Null(image.GetAttribute("heic:cicp"));
        using var pixels = image.GetPixels();
        Assert.Equal(new byte[] { 133, 85, 24 }, pixels.ToByteArray(PixelMapping.RGB)![..3]);
    }

    [Theory]
    [InlineData(SourceHdrHandling.PqToSdr, 9, 33297, 47700, 48000)]
    [InlineData(SourceHdrHandling.HlgToSdr, 12, 49151, 59300, 59500)]
    public void ToneMappingIsNeutralAtReferenceGreyAndPreservesSixteenBitAlpha(
        SourceHdrHandling handling, int primaries, ushort code, int min, int max)
    {
        ushort[] rgba = [0, 0, 0, 123, code, code, code, 32123, code, 0, 0, 0];
        using var image = TestImages.FromPixels(MemoryMarshal.AsBytes(rgba.AsSpan()).ToArray(),
            3, 1, StorageType.Short, PixelMapping.RGBA);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => HdrProcessing.MapPixels(image, handling, primaries, cancelled.Token));
        HdrProcessing.MapPixels(image, handling, primaries, Token);
        using var pixels = image.GetPixels();
        var actual = pixels.ToShortArray(PixelMapping.RGBA)!;
        Assert.Equal(rgba[..4], actual[..4]);
        Assert.InRange((int)actual[4], min, max);
        Assert.Equal(actual[4], actual[5]);
        Assert.Equal(actual[4], actual[6]);
        Assert.Equal(rgba[7], actual[7]);
        Assert.True(actual[8] > actual[9] && actual[8] > actual[10]);
        Assert.Equal(rgba[11], actual[11]);
    }

    [Theory]
    [InlineData("pq-10.avif", SourceHdrHandling.PqToSdr, 520, 186, 255)]
    [InlineData("hlg-10.avif", SourceHdrHandling.HlgToSdr, 767, 231, 251)]
    public void IndependentTenBitAvifRampReachesReferenceLuminanceAndRetainsMoreThanEightBits(
        string fixture, SourceHdrHandling expected, int referenceX, int reference, int peak)
    {
        // Original test signal made with FFmpeg 9.1 + libaom, no external photo. Y=x, Cb=Cr=512.
        // Set T=smpte2084 for pq-10.avif and T=arib-std-b67 for hlg-10.avif in the following command.
        // ffmpeg -filter_threads 1 -f lavfi -i "nullsrc=s=1024x96:r=1,format=yuv420p10le,geq=lum=X:cb=512:cr=512,setparams=range=full:color_primaries=bt2020:color_trc=T:colorspace=bt2020nc"
        //   -frames:v 1 -colorspace bt2020nc -color_primaries bt2020 -color_trc T -color_range pc
        //   -c:v libaom-av1 -threads 1 -still-picture 1 -crf 0 -cpu-used 4 -pix_fmt yuv420p10le OUTPUT.avif
        using var decoded = ImageDecoder.Decode(TestImages.FixturePath(fixture), Token);
        Assert.Equal(expected, decoded.SourceInfo.HdrHandling);
        Assert.Equal(10U, decoded.SourceInfo.ChannelDepth);
        Assert.Equal(1024, decoded.Size.Width);
        var bgra = TestImages.CopyOut(decoded);
        for (var c = 0; c < 3; c++)
        {
            Assert.InRange((int)bgra[c], 0, 2);
            Assert.InRange((int)bgra[referenceX * 4 + c], reference - 3, reference + 3);
            Assert.InRange((int)bgra[1023 * 4 + c], peak - 2, peak + 2);
        }
        using var image = decoded.Detach();
        using var pixels = image.GetPixels();
        var values = pixels.ToShortArray(PixelMapping.RGB)!;
        var red = Enumerable.Range(0, 1024).Select(x => values[3 * x]).ToArray();
        Assert.True(red.Distinct().Count() > 512);
        Assert.Equal(red.Order().ToArray(), red);
    }

    [Theory]
    [InlineData("pillow.avif", 16, SourceHdrHandling.PqToSdr)]
    [InlineData("pillow.avif", 18, SourceHdrHandling.HlgToSdr)]
    [InlineData("wic.heic", 16, SourceHdrHandling.PqToSdr)]
    [InlineData("wic.heic", 18, SourceHdrHandling.HlgToSdr)]
    public async Task NativePrimaryNclxAppliesToViewerSnapshotThumbnailEditorAndSdrExport(
        string fixture, byte transfer, SourceHdrHandling expected)
    {
        var original = TestImages.FixturePath(fixture);
        var bytes = File.ReadAllBytes(original);
        if (fixture == "wic.heic") bytes = AddHeicNclx(bytes);
        var at = bytes.AsSpan().IndexOf("nclx"u8);
        Assert.True(at > 0);
        bytes[at + 7] = transfer;
        var path = Path.Combine(_folder, fixture);
        File.WriteAllBytes(path, bytes);
        using var ordinary = ImageDecoder.Decode(original, Token);
        Assert.Equal(SourceHdrHandling.None, ordinary.SourceInfo.HdrHandling);
        using var decoded = ImageDecoder.Decode(path, Token);
        Assert.Equal(expected, decoded.SourceInfo.HdrHandling);
        var pixels = TestImages.CopyOut(decoded);
        Assert.NotEqual(TestImages.CopyOut(ordinary), pixels);
        using var thumbnail = ImageDecoder.DecodeThumbnail(path, 24, Token);
        Assert.Equal(expected, thumbnail.SourceInfo.HdrHandling);
        using var snapshot = ImageDecoder.DecodeRasterSnapshot(bytes, Path.GetExtension(path), ImageDecodeLimits.Default, Token);
        Assert.Equal(pixels, TestImages.CopyOut(snapshot));
        await using var session = await ImageEditorSession.CreateAsync(path, null, Token);
        var preview = await session.RenderAsync([], Token);
        Assert.False(session.CanWriteOriginal);
        Assert.Equal(pixels, preview.Bgra);
        var copy = Path.Combine(_folder, "mapped.png");
        await session.SaveAsync([], copy, ImageEncoder.ForExtension("png")!, 0, Token);
        using var saved = ImageDecoder.Decode(copy, Token);
        Assert.Equal(SourceHdrHandling.None, saved.SourceInfo.HdrHandling);
        Assert.Equal(16U, saved.SourceInfo.ChannelDepth);
        Assert.Equal(pixels, TestImages.CopyOut(saved));
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    // WIC's 8-bit HEVC fixture has three primary item properties and a 64-byte free box. Add one
    // colour property and its association, using free space so the source bitstream stays untouched.
    private static byte[] AddHeicNclx(byte[] bytes)
    {
        static int Grow(byte[] data, ReadOnlySpan<byte> kind, int extra)
        {
            var start = data.AsSpan().IndexOf(kind) - 4;
            var size = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(start));
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(start), size + extra);
            return start;
        }
        byte[] colr = [0, 0, 0, 19, .. "colrnclx"u8, 0, 1, 0, 13, 0, 6, 128];
        Grow(bytes, "meta"u8, 20);
        Grow(bytes, "iprp"u8, 20);
        Grow(bytes, "ipco"u8, 19);
        var ipma = Grow(bytes, "ipma"u8, 1);
        var end = ipma + 22;
        var free = Grow(bytes, "free"u8, -20);
        Assert.Equal(3, bytes[ipma + 18]);
        bytes[ipma + 18] = 4;
        return [.. bytes[..ipma], .. colr, .. bytes[ipma..end], 4, .. bytes[end..(free + 8)], .. bytes[(free + 28)..]];
    }

    [Theory]
    [InlineData("1", 0, SourceHdrHandling.UltraHdrSdrBase)]
    [InlineData("0", 0, SourceHdrHandling.Unverified)]
    [InlineData("NaN", 0, SourceHdrHandling.Unverified)]
    [InlineData(">", 0, SourceHdrHandling.Unverified)]
    [InlineData("<", 0, SourceHdrHandling.Unverified)]
    [InlineData("1", 1, SourceHdrHandling.Unverified)]
    public async Task JpegCompanionUsesAuthorSdrPixelsProtectsSourceAndDropsStaleGainMapOnSave(
        string gamma, int lengthDelta, SourceHdrHandling expected)
    {
        using var source = TestImages.Quadrants(64, 48);
        var plain = source.ToByteArray(MagickFormat.Jpeg);
        var gain = WithXmp(plain, $"""
            <rdf:Description hdrgm:Version="1.0" hdrgm:GainMapMax="3" hdrgm:HDRCapacityMax="3" hdrgm:Gamma="{gamma}"/>
            """);
        var primary = WithXmp(plain, $"""
            <rdf:Description hdrgm:Version="1.0" xmlns:xmp="http://ns.adobe.com/xap/1.0/" xmp:Rating="4"
                xmlns:Container="http://ns.google.com/photos/1.0/container/"
                xmlns:Item="http://ns.google.com/photos/1.0/container/item/">
              <Container:Directory><rdf:Seq>
                <rdf:li><Container:Item Item:Semantic="Primary" Item:Mime="image/jpeg"/></rdf:li>
                <rdf:li><Container:Item Item:Semantic="GainMap" Item:Mime="image/jpeg" Item:Length="{gain.Length + lengthDelta}"/></rdf:li>
              </rdf:Seq></Container:Directory>
            </rdf:Description>
            """);
        byte[] input = [.. primary, .. gain];
        var path = Path.Combine(_folder, "paired.jpg");
        File.WriteAllBytes(path, input);
        using var reference = ImageDecoder.DecodeRasterSnapshot(plain, ".jpg", ImageDecodeLimits.Default, Token);
        using var decoded = ImageDecoder.Decode(path, Token);
        Assert.Equal(expected, decoded.SourceInfo.HdrHandling);
        Assert.Equal(TestImages.CopyOut(reference), TestImages.CopyOut(decoded));
        using var thumbnail = ImageDecoder.DecodeThumbnail(path, 20, Token);
        Assert.Equal(expected, thumbnail.SourceInfo.HdrHandling);
        var jpeg = ImageEncoder.ForExtension("jpg")!;
        var hash = Convert.ToHexString(SHA256.HashData(input));
        Assert.Throws<IOException>(() => MetadataEditor.Apply(path, hash, 2, [], Token));
        Assert.Throws<IOException>(() => JpegOrientationEditor.Apply(path, hash, JpegOrientationOperation.RotateLeft, Token));
        await Assert.ThrowsAsync<IOException>(() => ImageEncoder.SaveAsync(path, null, [], path, jpeg, 90, Token));
        await using var session = await ImageEditorSession.CreateAsync(path, null, Token);
        await Assert.ThrowsAsync<IOException>(() => session.SaveAsync([], path, jpeg, 90, Token));
        await session.RenderAsync([], Token);
        Assert.False(session.CanWriteOriginal);
        var copy = Path.Combine(_folder, "sdr.jpg");
        await session.SaveAsync([], copy, jpeg, 90, Token);
        Assert.Equal(input, File.ReadAllBytes(path));
        using var saved = ImageDecoder.Decode(copy, Token);
        Assert.Equal(SourceHdrHandling.None, saved.SourceInfo.HdrHandling);
        var text = Encoding.Latin1.GetString(File.ReadAllBytes(copy));
        Assert.DoesNotContain("hdr-gain-map", text);
        Assert.DoesNotContain("GainMap", text);
        Assert.Contains("Rating", text);
    }

    private static byte[] WithXmp(byte[] jpeg, string description)
    {
        var payload = Encoding.UTF8.GetBytes("http://ns.adobe.com/xap/1.0/\0" + $"""
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"
                xmlns:hdrgm="http://ns.adobe.com/hdr-gain-map/1.0/">{description}</rdf:RDF></x:xmpmeta>
            """);
        var length = payload.Length + 2;
        return [255, 216, 255, 225, (byte)(length >> 8), (byte)length, .. payload, .. jpeg[2..]];
    }
}
