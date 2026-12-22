using System.Buffers.Binary;
using Picvium.Core.Imaging;
using Picvium.Imaging.Raw;

namespace Picvium.Imaging.Tests;

public sealed class RawTiffMetadataTests
{
    [Theory]
    [InlineData("raw-cfa8-bggr.dng", 8, 1)]
    [InlineData("raw-cfa12-preview.dng", 12, 6)]
    [InlineData("raw-cfa16.dng", 16, 8)]
    public void IndependentDngMetadataUsesRawPrecisionInsteadOfPreviewRgb8(string name, uint bits, int orientation)
    {
        using var stream = File.OpenRead(TestImages.FixturePath(name));
        stream.Position = 5;
        var information = RawTiffMetadata.Read(stream, ImageDecodeLimits.Default, CancellationToken.None)!;
        Assert.Equal(5, stream.Position);
        Assert.True(information.IsDng);
        Assert.True(information.HasRawContent);
        var plane = Assert.Single(information.Planes);
        Assert.Equal(new ImagePixelSize(64, 48), plane.Size);
        Assert.Equal(new uint[] { bits }, plane.StoredSampleBits);
        Assert.Equal(orientation, plane.Orientation);
        Assert.Null(information.CapturedAt);
    }

    [Fact]
    public void OrdinaryMultipageTiffIsNotClaimedAsRaw()
    {
        using var stream = File.OpenRead(TestImages.FixturePath("pillow-3page.tif"));
        var information = RawTiffMetadata.Read(stream, ImageDecodeLimits.Default, CancellationToken.None)!;
        Assert.False(information.HasRawContent);
        Assert.Empty(information.Planes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LittleAndBigEndianCfaDirectoriesAreDetectedAndOriginalDateHasNoInventedZone(bool big)
    {
        var bytes = MetadataFixture(big);
        using var stream = new MemoryStream(bytes);
        var information = RawTiffMetadata.Read(stream, ImageDecodeLimits.Default, CancellationToken.None)!;
        Assert.False(information.IsDng);
        Assert.True(information.HasRawContent);
        Assert.Equal(new ImagePixelSize(64, 48), Assert.Single(information.Planes).Size);
        Assert.Equal(new DateTime(2025, 1, 2, 3, 4, 5), information.CapturedAt);
        Assert.Equal(DateTimeKind.Unspecified, information.CapturedAt!.Value.Kind);
    }

    [Theory]
    [InlineData("cycle")]
    [InlineData("outside-ifd")]
    [InlineData("zero-width")]
    [InlineData("truncated")]
    public void InvalidDirectoryMetadataIsRejectedBeforeTheNativeEngine(string damage)
    {
        var bytes = MetadataFixture(false);
        if (damage == "cycle") BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8 + 2 + 12 * 6), 8);
        if (damage == "outside-ifd") BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), uint.MaxValue);
        if (damage == "zero-width") BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8 + 2 + 8), 0);
        if (damage == "truncated") bytes = bytes[..12];
        using var stream = new MemoryStream(bytes);
        var error = Assert.Throws<ImageDecodeException>(() => RawTiffMetadata.Read(stream, ImageDecodeLimits.Default, CancellationToken.None));
        Assert.Equal(ImageDecodeFailure.Corrupt, error.Failure);
    }

    [Fact]
    public void RawDimensionsAndPayloadRangesAreChecked()
    {
        using var stream = File.OpenRead(TestImages.FixturePath("raw-cfa12-preview.dng"));
        Assert.Equal(ImageDecodeFailure.TooLarge, Assert.Throws<ImageDecodeException>(() =>
            RawTiffMetadata.Read(stream, new ImageDecodeLimits(32, 1000), CancellationToken.None)).Failure);
        var bytes = File.ReadAllBytes(TestImages.FixturePath("raw-cfa16.dng"));
        using var truncated = new MemoryStream(bytes[..^16]);
        Assert.Equal(ImageDecodeFailure.Corrupt, Assert.Throws<ImageDecodeException>(() =>
            RawTiffMetadata.Read(truncated, ImageDecodeLimits.Default, CancellationToken.None)).Failure);
    }

    [Fact]
    public void ManyPeerDirectoriesDoNotConsumeTheCallStack()
    {
        var bytes = new byte[8 + 2000 * 6];
        "II"u8.CopyTo(bytes); bytes[2] = 42; bytes[4] = 8;
        for (var index = 0; index < 1999; index++)
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8 + index * 6 + 2), (uint)(8 + (index + 1) * 6));
        using var stream = new MemoryStream(bytes);
        Assert.False(RawTiffMetadata.Read(stream, ImageDecodeLimits.Default, CancellationToken.None)!.HasRawContent);
    }

    [Fact]
    public void CancellationRestoresTheStreamPositionAndNonTiffReturnsNull()
    {
        using var stream = File.OpenRead(TestImages.FixturePath("raw-cfa16.dng"));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        stream.Position = 3;
        Assert.Throws<OperationCanceledException>(() => RawTiffMetadata.Read(stream, ImageDecodeLimits.Default, cancellation.Token));
        Assert.Equal(3, stream.Position);
        using var other = new MemoryStream("not TIFF data"u8.ToArray());
        Assert.Null(RawTiffMetadata.Read(other, ImageDecodeLimits.Default, CancellationToken.None));
    }

    [Fact]
    public void NestedDirectoriesAndOversizedMetadataArraysAreBounded()
    {
        var bytes = new byte[8 + 35 * 18];
        "II"u8.CopyTo(bytes); bytes[2] = 42; bytes[4] = 8;
        for (var index = 0; index < 35; index++)
        {
            var offset = 8 + index * 18;
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset + 2), 330);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset + 4), 4);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset + 6), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset + 10), index == 34 ? 0 : (uint)(offset + 18));
        }
        using var nested = new MemoryStream(bytes);
        Assert.Equal(ImageDecodeFailure.TooLarge, Assert.Throws<ImageDecodeException>(() =>
            RawTiffMetadata.Read(nested, ImageDecodeLimits.Default, CancellationToken.None)).Failure);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8 + 6), uint.MaxValue);
        using var oversized = new MemoryStream(bytes);
        Assert.Equal(ImageDecodeFailure.TooLarge, Assert.Throws<ImageDecodeException>(() =>
            RawTiffMetadata.Read(oversized, ImageDecodeLimits.Default, CancellationToken.None)).Failure);
    }

    // Independently constructed metadata-only TIFF: one CFA directory plus original-date field, no engine writer.
    private static byte[] MetadataFixture(bool big)
    {
        var bytes = new byte[8 + 2 + 6 * 12 + 4 + 20];
        bytes[0] = bytes[1] = (byte)(big ? 'M' : 'I');
        void U16(int offset, ushort value) { if (big) BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(offset), value); else BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset), value); }
        void U32(int offset, uint value) { if (big) BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset), value); else BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value); }
        U16(2, 42); U32(4, 8); U16(8, 6);
        (ushort Tag, ushort Type, uint Count, uint Value)[] entries = [(256,4,1,64),(257,4,1,48),(258,3,1,12),(262,3,1,32803),(274,3,1,6),(36867,2,20,86)];
        for (var index = 0; index < entries.Length; index++)
        {
            var offset = 10 + 12 * index; var entry = entries[index];
            U16(offset, entry.Tag); U16(offset + 2, entry.Type); U32(offset + 4, entry.Count);
            if (entry.Type == 3) U16(offset + 8, (ushort)entry.Value); else U32(offset + 8, entry.Value);
        }
        "2025:01:02 03:04:05\0"u8.CopyTo(bytes.AsSpan(86));
        return bytes;
    }
}
