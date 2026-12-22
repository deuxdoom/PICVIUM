using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ImageMagick;

namespace Picvium.Imaging.Tests;

internal static class EngineSetup
{
    // Every test runs under the production policy. It has to load before any test touches the engine directly,
    // otherwise the native library starts with the default (open) policy.
    [ModuleInitializer]
    internal static void Initialize() => ImagingEngine.EnsureInitialized();
}

/// <summary>Pixel-array fixtures (the policy denies the engine's "xc:" canvas coder) and pixel checks.</summary>
internal static class TestImages
{
    // Pattern shared with FixtureGenerator/make_fixtures.py: top-left red, top-right green, bottom-left blue,
    // bottom-right white.
    public static readonly byte[][] QuadrantColors = [[255, 0, 0], [0, 255, 0], [0, 0, 255], [255, 255, 255]];

    public static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    public static MagickImage FromPixels(byte[] data, uint width, uint height, StorageType storage, PixelMapping mapping)
        => new(data, new PixelReadSettings(width, height, storage, mapping));

    public static MagickImage Solid(byte red, byte green, byte blue, uint width, uint height)
    {
        var pixels = new byte[width * height * 3];
        for (var i = 0; i < pixels.Length; i += 3)
        {
            pixels[i] = red;
            pixels[i + 1] = green;
            pixels[i + 2] = blue;
        }
        return FromPixels(pixels, width, height, StorageType.Char, PixelMapping.RGB);
    }

    public static MagickImage Quadrants(uint width, uint height)
    {
        var pixels = new byte[width * height * 3];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            QuadrantColors[(y < height / 2 ? 0 : 2) + (x < width / 2 ? 0 : 1)].CopyTo(pixels, (y * (int)width + x) * 3);
        return FromPixels(pixels, width, height, StorageType.Char, PixelMapping.RGB);
    }

    public static byte[] CopyOut(DecodedImage decoded) => CopyOut(decoded, decoded.Size.Width * 4, padding: 0);

    public static byte[] CopyOut(DecodedImage decoded, int rowBytes, byte padding)
    {
        var buffer = new byte[rowBytes * decoded.Size.Height];
        Array.Fill(buffer, padding);
        var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            decoded.CopyBgraTo(handle.AddrOfPinnedObject(), rowBytes, CancellationToken.None);
        }
        finally
        {
            handle.Free();
        }
        return buffer;
    }

    /// <summary>RGBA at (x, y) of a packed BGRA buffer.</summary>
    public static byte[] Rgba(byte[] bgra, int width, int x, int y)
    {
        var offset = (y * width + x) * 4;
        return [bgra[offset + 2], bgra[offset + 1], bgra[offset], bgra[offset + 3]];
    }

    /// <summary>Samples the middle of each quadrant (away from edges, so lossy codecs can be checked too).</summary>
    public static void AssertQuadrants(DecodedImage decoded, int tolerance, string because = "")
    {
        var width = decoded.Size.Width;
        var height = decoded.Size.Height;
        var bgra = CopyOut(decoded);
        (int X, int Y)[] points = [(width / 4, height / 6), (width * 3 / 4, height / 6),
            (width / 4, height * 5 / 6), (width * 3 / 4, height * 5 / 6)];
        for (var i = 0; i < points.Length; i++)
        {
            var actual = Rgba(bgra, width, points[i].X, points[i].Y);
            for (var c = 0; c < 3; c++)
            {
                Assert.True(Math.Abs(actual[c] - QuadrantColors[i][c]) <= tolerance,
                    $"{because} quadrant {i} at {points[i]}: expected {string.Join(",", QuadrantColors[i])}, " +
                    $"got {string.Join(",", actual)} (tolerance {tolerance})");
            }
            Assert.Equal(255, actual[3]);
        }
    }
}
