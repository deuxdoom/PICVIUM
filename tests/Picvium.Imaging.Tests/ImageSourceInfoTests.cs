using System.Security.Cryptography;
using ImageMagick;

namespace Picvium.Imaging.Tests;

public sealed class ImageSourceInfoTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-info-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("pillow.bmp", 24)]
    [InlineData("pillow.dib", 24)]
    [InlineData("hand-rle8.rle", 8)]
    [InlineData("hand.wbmp", 1)]
    [InlineData("hand.psd", 24)]
    public void SourceDepthIsIndependentOfEightBitBgraDisplay(string file, int expectedBits)
    {
        using var decoded = ImageDecoder.Decode(TestImages.FixturePath(file), CancellationToken.None);
        Assert.Equal(expectedBits, decoded.SourceInfo.BitsPerPixel);
        _ = TestImages.CopyOut(decoded);
        Assert.Equal(expectedBits, decoded.SourceInfo.BitsPerPixel);
    }

    [Theory]
    [InlineData("2024:02:29 13:45:06", true)]
    [InlineData("2023:02:29 13:45:06", false)]
    [InlineData("unknown", false)]
    [InlineData(null, false)]
    public void ExifCaptureDateIsOptionalAndDoesNotSubstituteFileDates(string? value, bool valid)
    {
        using var image = TestImages.Quadrants(16, 16);
        if (value is not null)
        {
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.DateTimeOriginal, value);
            image.SetProfile(exif);
        }
        var path = Path.Combine(_folder, "date.jpg");
        image.Write(path, MagickFormat.Jpeg);
        File.SetLastWriteTime(path, new DateTime(2026, 10, 13, 1, 2, 3));
        var before = SHA256.HashData(File.ReadAllBytes(path));
        var modified = File.GetLastWriteTime(path);

        using var decoded = ImageDecoder.Decode(path, CancellationToken.None);
        Assert.Equal(24, decoded.SourceInfo.BitsPerPixel);
        if (valid)
        {
            Assert.Equal(new DateTime(2024, 2, 29, 13, 45, 6), decoded.SourceInfo.CapturedAt);
            Assert.Equal(DateTimeKind.Unspecified, decoded.SourceInfo.CapturedAt!.Value.Kind);
        }
        else
            Assert.Null(decoded.SourceInfo.CapturedAt);
        Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(path)));
        Assert.Equal(modified, File.GetLastWriteTime(path));
    }

    [Theory]
    [InlineData("+09:00", 540)]
    [InlineData("-05:30", -330)]
    [InlineData("+00:00", 0)]
    [InlineData("+14:00", 840)]
    [InlineData("+14:01", null)]
    [InlineData("+15:00", null)]
    [InlineData("+09:60", null)]
    [InlineData("+9:00", null)]
    [InlineData("unknown", null)]
    [InlineData(null, null)]
    public void CaptureOffsetIsOnlyTakenFromValidOriginalExifTag(string? offset, int? minutes)
    {
        using var image = TestImages.Quadrants(16, 16);
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.DateTimeOriginal, "2024:02:29 13:45:06");
        if (offset is not null) exif.SetValue(ExifTag.OffsetTimeOriginal, offset);
        image.SetProfile(exif);
        var path = Path.Combine(_folder, "offset.jpg");
        image.Write(path, MagickFormat.Jpeg);
        using var decoded = ImageDecoder.Decode(path, CancellationToken.None);
        Assert.Equal(new DateTime(2024, 2, 29, 13, 45, 6), decoded.SourceInfo.CapturedAt);
        Assert.Equal(minutes is { } m ? TimeSpan.FromMinutes(m) : (TimeSpan?)null, decoded.SourceInfo.CapturedOffset);
    }
}
