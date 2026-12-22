using System.Runtime.InteropServices;
using ImageMagick;

namespace Picvium.Imaging;

internal static class PixelExport
{
    // Rows are converted in small chunks so no full-size managed copy of the image is created.
    // Chunks stay below the 85 000-byte large-object threshold, so they die in Gen0 instead of piling up
    // on the LOH across consecutive opens (measured: +150 MB per 48 MP reopen with 4 MiB chunks).
    private const int ChunkBytes = 64 * 1024;

    /// <summary>
    /// Writes 8-bit BGRA rows with straight (unpremultiplied) alpha; opaque images get alpha 255.
    /// Bytes past <c>Width * 4</c> in each destination row are untouched.
    /// </summary>
    public static void CopyBgra(MagickImage image, nint destination, int rowBytes, CancellationToken cancellationToken)
    {
        var width = (int)image.Width;
        var height = (int)image.Height;
        var packedRow = width * 4;
        ArgumentOutOfRangeException.ThrowIfLessThan(rowBytes, packedRow);
        var rowsPerChunk = Math.Max(1, ChunkBytes / packedRow);
        using var pixels = image.GetPixels();
        for (var y = 0; y < height; y += rowsPerChunk)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rows = Math.Min(rowsPerChunk, height - y);
            var bytes = pixels.ToByteArray(0, y, (uint)width, (uint)rows, PixelMapping.BGRA)
                ?? throw new InvalidOperationException("The engine returned no pixel data.");
            for (var row = 0; row < rows; row++)
                Marshal.Copy(bytes, row * packedRow, destination + (nint)(y + row) * rowBytes, packedRow);
        }
    }
}
