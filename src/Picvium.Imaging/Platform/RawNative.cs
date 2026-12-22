using System.Runtime.InteropServices;

namespace Picvium.Imaging.Platform;

/// <summary>ABI1 of the replaceable LibRaw/X3F library. Only the verified Windows x64 binary is enabled.</summary>
internal static unsafe class RawNative
{
    private const string Library = "Picvium.Raw";
    private static readonly nint Handle = Load();
    internal static bool IsAvailable => Handle != 0;
    private static nint Load()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return 0;
        var path = Path.Combine(AppContext.BaseDirectory, "lib", Library + ".dll");
        if (!NativeLibrary.TryLoad(path, out var handle)) return 0;
        try
        {
            var abi = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(handle, "pvraw_abi");
            var caps = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(handle, "libraw_capabilities");
            if (abi() != 1 || (caps() & 16) == 0) { NativeLibrary.Free(handle); return 0; }
            NativeLibrary.SetDllImportResolver(typeof(RawNative).Assembly, (name, _, _) => name == Library ? handle : 0);
            return handle; // lifetime of the process, including all pending native callbacks
        }
        catch (EntryPointNotFoundException) { NativeLibrary.Free(handle); return 0; }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Information
    {
        internal int Width, Height, RawWidth, RawHeight, Flip;
        internal float Iso, Exposure, Aperture, FocalLength;
        internal fixed byte Make[64];
        internal fixed byte Model[64];
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Image
    {
        internal int Type;
        internal ushort Height, Width, Colors, Bits;
        internal uint Bytes;
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int Progress(nint context, int stage, int iteration, int expected);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "libraw_init")]
    internal static extern nint Init(uint flags);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "libraw_close")]
    internal static extern void Close(nint raw);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "pvraw_configure")]
    internal static extern void Configure(nint raw);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "pvraw_info")]
    internal static extern void Info(nint raw, out Information info);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "libraw_set_progress_handler")]
    internal static extern void SetProgress(nint raw, Progress callback, nint context);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "libraw_open_buffer")]
    internal static extern int Open(nint raw, byte* buffer, nuint size);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "libraw_unpack")]
    internal static extern int Unpack(nint raw);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "libraw_unpack_thumb")]
    internal static extern int UnpackThumbnail(nint raw);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "libraw_dcraw_process")]
    internal static extern int Process(nint raw);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "libraw_dcraw_make_mem_image")]
    internal static extern nint MakeImage(nint raw, out int error);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "libraw_dcraw_make_mem_thumb")]
    internal static extern nint MakeThumbnail(nint raw, out int error);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "libraw_dcraw_clear_mem")]
    internal static extern void FreeImage(nint image);
}
