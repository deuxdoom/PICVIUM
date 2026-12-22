using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Picvium.App.Tests.Platform;

// Opt-in verification only: PrintWindow captures the real OS window, including its native caption.
// It injects no input and does not move or activate the user's other windows.
[SupportedOSPlatform("windows")]
internal static class DesktopWindowScreenshot
{
    internal static void Save(TopLevel window, string path)
    {
        var handle = window.TryGetPlatformHandle()?.Handle ?? 0;
        if (handle == 0 || !GetWindowRect(handle, out var rect)) throw new InvalidOperationException("No native window to capture.");
        var width = rect.Right - rect.Left; var height = rect.Bottom - rect.Top;
        var info = new BitmapInfo { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
        var dc = CreateCompatibleDC(0);
        if (dc == 0) throw new InvalidOperationException("Screenshot DC creation failed.");
        nint dib = 0, previous = 0;
        try
        {
            dib = CreateDIBSection(dc, ref info, 0, out var pixels, 0, 0);
            if (dib == 0) throw new InvalidOperationException("Screenshot buffer creation failed.");
            previous = SelectObject(dc, dib);
            if (!PrintWindow(handle, dc, 2)) throw new InvalidOperationException("PrintWindow did not capture the window.");
            using var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            using (var buffer = bitmap.Lock())
            {
                var row = new byte[checked(width * 4)];
                for (var y = 0; y < height; y++)
                {
                    Marshal.Copy(pixels + y * row.Length, row, 0, row.Length);
                    Marshal.Copy(row, 0, buffer.Address + y * buffer.RowBytes, row.Length);
                }
            }
            bitmap.Save(path, PngBitmapEncoderOptions.Default);
        }
        finally
        {
            if (previous != 0) SelectObject(dc, previous);
            if (dib != 0) DeleteObject(dib);
            DeleteDC(dc);
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo
    {
        public uint Size; public int Width, Height; public ushort Planes, BitCount;
        public uint Compression, ImageSize; public int XPelsPerMeter, YPelsPerMeter; public uint ColorsUsed, ColorsImportant, Colors;
    }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint window, nint dc, uint flags);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint pixels, nint section, uint offset);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint item);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
}
