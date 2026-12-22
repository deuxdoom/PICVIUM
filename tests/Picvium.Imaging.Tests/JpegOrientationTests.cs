using System.Security.Cryptography;
using ImageMagick;

namespace Picvium.Imaging.Tests;

public sealed class JpegOrientationTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("picvium-jpeg-orientation-").FullName;
    public void Dispose() => Directory.Delete(_directory, true);
    public static TheoryData<int, JpegOrientationOperation> Cases
    {
        get
        {
            var cases = new TheoryData<int, JpegOrientationOperation>();
            foreach (var orientation in Enumerable.Range(1, 8))
            foreach (var operation in Enum.GetValues<JpegOrientationOperation>()) cases.Add(orientation, operation);
            return cases;
        }
    }

    [Theory, MemberData(nameof(Cases))]
    public void EveryExistingOrientationComposesInDisplayedCoordinatesAndKeepsScanData(int orientation, JpegOrientationOperation operation)
    {
        using var source = TestImages.Quadrants(32, 20); source.Quality = 98;
        var exif = new ExifProfile(); exif.SetValue(ExifTag.Orientation, (ushort)orientation); exif.SetValue(ExifTag.Make, "Keep camera");
        source.SetProfile(exif); source.Orientation = (Orientation)orientation; source.SetProfile(ColorProfiles.AdobeRGB1998);
        var bytes = source.ToByteArray(MagickFormat.Jpeg);
        var changed = JpegOrientationEditor.Transform(bytes, operation);
        Assert.Equal(Scan(bytes), Scan(changed));
        using var reference = new MagickImage(bytes); reference.AutoOrient();
        switch (operation)
        {
            case JpegOrientationOperation.RotateLeft: reference.Rotate(270); break;
            case JpegOrientationOperation.RotateRight: reference.Rotate(90); break;
            case JpegOrientationOperation.Rotate180: reference.Rotate(180); break;
            case JpegOrientationOperation.FlipHorizontal: reference.Flop(); break;
            case JpegOrientationOperation.FlipVertical: reference.Flip(); break;
        }
        using var actual = new MagickImage(changed); actual.AutoOrient();
        Assert.Equal(reference.Width, actual.Width); Assert.Equal(reference.Height, actual.Height);
        using var expectedPixels = reference.GetPixels(); using var pixels = actual.GetPixels();
        Assert.Equal(expectedPixels.ToShortArray(PixelMapping.RGB), pixels.ToShortArray(PixelMapping.RGB));
        Assert.Equal("Keep camera", actual.GetExifProfile()!.GetValue(ExifTag.Make)!.Value);
        Assert.Equal(ColorProfiles.AdobeRGB1998.ToByteArray(), actual.GetColorProfile()!.ToByteArray());
    }

    [Fact]
    public void MissingExifOrOrientationCanBeAddedAndSourceChangesPreventOverwrite()
    {
        using var source = TestImages.Quadrants(16, 12);
        foreach (var withExif in new[] { false, true })
        {
            if (withExif) { var profile = new ExifProfile(); profile.SetValue(ExifTag.Model, "Preserved model"); source.SetProfile(profile); }
            var original = source.ToByteArray(MagickFormat.Jpeg);
            var changed = JpegOrientationEditor.Transform(original, JpegOrientationOperation.RotateRight);
            using var result = new MagickImage(changed); Assert.Equal((ushort)6, result.GetExifProfile()!.GetValue(ExifTag.Orientation)!.Value);
            Assert.Equal(Scan(original), Scan(changed));
            if (withExif) Assert.Equal("Preserved model", result.GetExifProfile()!.GetValue(ExifTag.Model)!.Value);
            var path = Path.Combine(_directory, "image.jpg"); File.WriteAllBytes(path, original);
            Assert.Throws<IOException>(() => JpegOrientationEditor.Apply(path, new string('0', 64), JpegOrientationOperation.RotateLeft, TestContext.Current.CancellationToken));
            Assert.Equal(original, File.ReadAllBytes(path));
            JpegOrientationEditor.Apply(path, Convert.ToHexString(SHA256.HashData(original)), JpegOrientationOperation.RotateRight, TestContext.Current.CancellationToken);
            Assert.Equal(changed, File.ReadAllBytes(path));
        }
        Assert.Throws<InvalidDataException>(() => JpegOrientationEditor.Transform([255,216,255,225,255,255], JpegOrientationOperation.RotateLeft));
    }

    private static byte[] Scan(byte[] bytes)
    {
        var position = 2;
        while (position < bytes.Length - 3)
        {
            var start = position; while (bytes[position] == 255) position++;
            var marker = bytes[position++]; if (marker == 218) return bytes[start..];
            position += System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(position));
        }
        throw new InvalidDataException();
    }
}
