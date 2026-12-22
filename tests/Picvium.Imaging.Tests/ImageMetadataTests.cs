using System.Security.Cryptography;

namespace Picvium.Imaging.Tests;

public sealed class ImageMetadataTests
{
    [Fact]
    public void IndependentExifNumbersDatesGpsAndSourceOrientationSurviveDisplayConversion()
    {
        var path = TestImages.FixturePath("metadata-independent.jpg");
        var bytes = SHA256.HashData(File.ReadAllBytes(path));
        using var decoded = ImageDecoder.Decode(path, TestContext.Current.CancellationToken);
        var m = Assert.IsType<ImageMetadata>(decoded.SourceInfo.Metadata);
        Assert.Equal("Picvium fixture camera", m.Make);
        Assert.Equal("Independent model", m.Model);
        Assert.Equal("Independent 35 mm f/2.8 lens", m.Lens);
        Assert.Equal("1/125 s", m.Exposure);
        Assert.Equal(2.8, m.Aperture!.Value, 5);
        Assert.Equal(800u, m.Iso);
        Assert.Equal(35d, m.FocalLength);
        Assert.Equal(-1d / 3, m.ExposureBias!.Value, 5);
        Assert.Equal((ushort)0, m.Flash);
        Assert.Equal((ushort)3, m.ExposureProgram);
        Assert.Equal((ushort)5, m.MeteringMode);
        Assert.Equal((ushort)0, m.WhiteBalance);
        Assert.Equal((ushort)1, m.ExifColorSpace);
        Assert.Equal(6, m.Orientation);
        Assert.Equal(6, decoded.SourceOrientation);
        Assert.Equal((64, 48), (m.SourceWidth, m.SourceHeight));
        Assert.Equal((48, 64), (decoded.Size.Width, decoded.Size.Height));
        Assert.Equal("Pillow fixture writer", m.Software);
        Assert.Equal(new DateTime(2024, 2, 29, 13, 45, 6), decoded.SourceInfo.CapturedAt);
        Assert.Equal(TimeSpan.FromHours(9), decoded.SourceInfo.CapturedOffset);
        Assert.Equal(new DateTime(2024, 2, 29, 13, 46, 7), m.DigitizedAt);
        Assert.Equal(DateTimeKind.Unspecified, m.DigitizedAt!.Value.Kind);
        Assert.Equal(TimeSpan.FromMinutes(-330), m.DigitizedOffset);
        Assert.Equal(37 + 29d / 60 + 52.45 / 3600, m.Latitude!.Value, 8);
        Assert.Equal(127 + 6d / 60 + 20.92 / 3600, m.Longitude!.Value, 8);
        Assert.Equal(-12.5, m.Altitude);
        Assert.Contains("sRGB", m.IccDescription);
        _ = TestImages.CopyOut(decoded);
        Assert.Equal(bytes, SHA256.HashData(File.ReadAllBytes(path)));
        Assert.Equal(6, m.Orientation); // no source metadata mutation or second orientation application
    }

    [Fact]
    public void InvalidTagTypesAndZeroDenominatorsAreIsolatedFromOtherFieldsAndPixels()
    {
        using var decoded = ImageDecoder.Decode(TestImages.FixturePath("metadata-invalid-tags.jpg"), TestContext.Current.CancellationToken);
        var m = Assert.IsType<ImageMetadata>(decoded.SourceInfo.Metadata);
        Assert.Null(m.Exposure);
        Assert.Null(m.Aperture);
        Assert.Equal("Independent model", m.Model);
        Assert.Equal(800u, m.Iso);
        Assert.Equal(48, decoded.Size.Width);
        _ = TestImages.CopyOut(decoded);
    }

    [Theory]
    [InlineData("metadata-none.jpg")]
    [InlineData("metadata-corrupt-profile.jpg")]
    public void MissingOrCorruptOptionalProfilesStillOpenWithoutInventedCameraData(string fixture)
    {
        using var decoded = ImageDecoder.Decode(TestImages.FixturePath(fixture), TestContext.Current.CancellationToken);
        var m = Assert.IsType<ImageMetadata>(decoded.SourceInfo.Metadata);
        if (fixture == "metadata-none.jpg")
        {
            Assert.Null(m.Make); Assert.Null(m.Model); Assert.Null(m.Exposure); Assert.Null(m.Latitude);
            Assert.Null(decoded.SourceInfo.CapturedAt);
        }
        else
        {
            // ImageMagick can repair the invalid root-IFD offset. Only genuine recovered values are allowed.
            Assert.True(m.Make is null or "Picvium fixture camera");
            Assert.True(m.Model is null or "Independent model");
        }
        Assert.Equal(64, m.SourceWidth);
        _ = TestImages.CopyOut(decoded);
    }

    [Fact]
    public void LargeKnownTagIsBoundedAndControlCharactersDoNotReachTheUi()
    {
        using var decoded = ImageDecoder.Decode(TestImages.FixturePath("metadata-long-tag.jpg"), TestContext.Current.CancellationToken);
        var m = Assert.IsType<ImageMetadata>(decoded.SourceInfo.Metadata);
        Assert.Equal(new string('X', 512) + "…", m.Make);
        Assert.Equal("Independent model", m.Model);
        Assert.DoesNotContain(m.Make!, char.IsControl);
    }
}
