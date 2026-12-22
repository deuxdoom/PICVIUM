using System.Runtime.InteropServices;
using System.Text;

namespace Picvium.App.Platform;

internal static class MonitorColorProfile
{
    internal static bool IsSupported => OperatingSystem.IsWindows();
    internal static byte[]? Read(nint window)
    {
        if (!IsSupported || window == 0) return null;
        var monitor = MonitorFromWindow(window, 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>(), Device = "" };
        if (!GetMonitorInfo(monitor, ref info)) return null;
        var dc = CreateDC("DISPLAY", info.Device, null, 0);
        if (dc == 0) return null;
        try
        {
            uint length = 32768;
            var path = new StringBuilder((int)length);
            if (!GetICMProfile(dc, ref length, path)) return null;
            var file = new FileInfo(path.ToString());
            if (!file.Exists || file.Length is < 128 or > 4194304) return null;
            return File.ReadAllBytes(file.FullName);
        }
        finally { DeleteDC(dc); }
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct MonitorInfo
    {
        public int Size; public int Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom, Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("gdi32.dll", EntryPoint = "CreateDCW", CharSet = CharSet.Unicode)] private static extern nint CreateDC(string driver, string device, string? output, nint mode);
    [DllImport("gdi32.dll", EntryPoint = "GetICMProfileW", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetICMProfile(nint dc, ref uint length, StringBuilder path);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDC(nint dc);
}
