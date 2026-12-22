using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Media;

namespace Picvium.App.Platform;

// Appearance only. Reads system accessibility colors; never changes OS settings or window controls.
internal static class EditorThemePlatform
{
    internal static IReadOnlyDictionary<string, Color>? HighContrastPalette()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var contrast = new HighContrast { Size = (uint)Marshal.SizeOf<HighContrast>() };
        if (!SystemParametersInfo(0x0042, contrast.Size, ref contrast, 0) || (contrast.Flags & 1) == 0) return null;
        Color SystemColor(int index)
        {
            var value = GetSysColor(index);
            return Color.FromRgb((byte)value, (byte)(value >> 8), (byte)(value >> 16));
        }
        var background = SystemColor(5); var foreground = SystemColor(8); var surface = SystemColor(15);
        var selected = SystemColor(13); var selectedText = SystemColor(14);
        return new Dictionary<string, Color>
        {
            ["Background"] = background, ["EditorTitleBar"] = surface, ["EditorToolbar"] = surface, ["EditorSidebar"] = surface,
            ["Canvas"] = background, ["Surface"] = surface, ["SurfaceElevated"] = surface, ["EditorInput"] = background,
            ["Border"] = foreground, ["EditorSeparator"] = foreground, ["TextPrimary"] = foreground, ["TextSecondary"] = foreground, ["DangerText"] = foreground,
            ["EditorMutedText"] = SystemColor(17), ["Accent"] = selected, ["AccentText"] = selected, ["FocusRing"] = selected,
            ["Highlight"] = selected, ["Hover"] = selected, ["Selected"] = selected, ["EditorOnAccentText"] = selectedText,
            ["EditorCheckerBackground"] = background, ["EditorCheckerTile"] = background == surface ? foreground : surface,
        };
    }

    internal static void Caption(Window window, Color? background, Color? foreground)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) || window.TryGetPlatformHandle()?.Handle is not { } handle || handle == 0) return;
        static uint Native(Color? color) => color is { } c ? (uint)(c.R | c.G << 8 | c.B << 16) : 0xffffffff;
        var caption = Native(background); var text = Native(foreground);
        // DWMWA_CAPTION_COLOR / TEXT_COLOR, Windows 11+. Unsupported OSes retain Avalonia's native Dark caption.
        _ = DwmSetWindowAttribute(handle, 35, ref caption, 4);
        _ = DwmSetWindowAttribute(handle, 36, ref text, 4);
    }

    [StructLayout(LayoutKind.Sequential)] private struct HighContrast { public uint Size, Flags; public nint Scheme; }
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] private static extern bool SystemParametersInfo(uint action, uint parameter, ref HighContrast value, uint flags);
    [DllImport("user32.dll")] private static extern uint GetSysColor(int index);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint handle, int attribute, ref uint value, uint size);
}
