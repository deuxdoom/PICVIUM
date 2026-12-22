using System.Runtime.InteropServices;

namespace Picvium.Imaging.Platform;

/// <summary>PDFium C ABI, verified Windows x64 build without V8/XFA. All use is serialized by PdfDecoder.</summary>
internal static unsafe class PdfNative
{
    private static readonly nint Handle = Load();
    internal static bool IsAvailable => Handle != 0;
    private static nint Load()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return 0;
        foreach (var path in new[] {
            Path.Combine(AppContext.BaseDirectory, "lib", "pdfium.dll"),
            Path.Combine(AppContext.BaseDirectory, "pdfium.dll"),
            Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64", "native", "pdfium.dll") })
        {
            if (!NativeLibrary.TryLoad(path, out var handle)) continue;
            foreach (var name in new[] { "FPDF_InitLibrary", "FPDF_SetSandBoxPolicy", "FPDF_LoadMemDocument64",
                "FPDF_CloseDocument", "FPDF_GetLastError", "FPDF_GetPageCount", "FPDF_LoadPage", "FPDF_ClosePage",
                "FPDF_GetPageWidthF", "FPDF_GetPageHeightF", "FPDFBitmap_CreateEx", "FPDFBitmap_Destroy",
                "FPDF_RenderPageBitmap_Start", "FPDF_RenderPage_Continue", "FPDF_RenderPage_Close" })
                if (!NativeLibrary.TryGetExport(handle, name, out _)) { NativeLibrary.Free(handle); return 0; }
            ((delegate* unmanaged[Stdcall]<void>)NativeLibrary.GetExport(handle, "FPDF_InitLibrary"))();
            ((delegate* unmanaged[Stdcall]<uint, int, void>)NativeLibrary.GetExport(handle, "FPDF_SetSandBoxPolicy"))(1, 0);
            return handle; // lifetime of the process; never unload while another decode may be waiting
        }
        return 0;
    }

    private static nint Export(string name) => NativeLibrary.GetExport(Handle, name);
    internal static nint Open(byte* data, nuint size) => ((delegate* unmanaged[Stdcall]<byte*, nuint, nint, nint>)Export("FPDF_LoadMemDocument64"))(data, size, 0);
    internal static void Close(nint doc) => ((delegate* unmanaged[Stdcall]<nint, void>)Export("FPDF_CloseDocument"))(doc);
    internal static uint Error() => ((delegate* unmanaged[Stdcall]<uint>)Export("FPDF_GetLastError"))();
    internal static int Count(nint doc) => ((delegate* unmanaged[Stdcall]<nint, int>)Export("FPDF_GetPageCount"))(doc);
    internal static nint Page(nint doc, int index) => ((delegate* unmanaged[Stdcall]<nint, int, nint>)Export("FPDF_LoadPage"))(doc, index);
    internal static void ClosePage(nint page) => ((delegate* unmanaged[Stdcall]<nint, void>)Export("FPDF_ClosePage"))(page);
    internal static float Width(nint page) => ((delegate* unmanaged[Stdcall]<nint, float>)Export("FPDF_GetPageWidthF"))(page);
    internal static float Height(nint page) => ((delegate* unmanaged[Stdcall]<nint, float>)Export("FPDF_GetPageHeightF"))(page);
    internal static nint Bitmap(int width, int height, byte* data) => ((delegate* unmanaged[Stdcall]<int, int, int, byte*, int, nint>)Export("FPDFBitmap_CreateEx"))(width, height, 4, data, checked(width * 4));
    internal static void CloseBitmap(nint bitmap) => ((delegate* unmanaged[Stdcall]<nint, void>)Export("FPDFBitmap_Destroy"))(bitmap);
    [StructLayout(LayoutKind.Sequential)]
    internal struct Pause
    {
        internal int Version;
        internal delegate* unmanaged[Cdecl]<Pause*, int> Callback;
        internal nint User;
    }
    internal static int Start(nint bitmap, nint page, int width, int height, Pause* pause, int x = 0, int y = 0)
        => ((delegate* unmanaged[Stdcall]<nint, nint, int, int, int, int, int, int, Pause*, int>)Export("FPDF_RenderPageBitmap_Start"))(bitmap, page, x, y, width, height, 0, 1, pause);
    internal static int Continue(nint page, Pause* pause) => ((delegate* unmanaged[Stdcall]<nint, Pause*, int>)Export("FPDF_RenderPage_Continue"))(page, pause);
    internal static void CloseRender(nint page) => ((delegate* unmanaged[Stdcall]<nint, void>)Export("FPDF_RenderPage_Close"))(page);
}
