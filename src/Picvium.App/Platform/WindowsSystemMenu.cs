using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;

namespace Picvium.App.Platform;

// The Win32 interop is confined to the platform module. No native handles leak to Core.
internal static class WindowsSystemMenu
{
    private const uint WmSysChar = 0x0106;
    private const uint WmSysCommand = 0x0112;

    public static void Show(Window window, PixelPoint position)
    {
        if (!OperatingSystem.IsWindows())
            return;
        var handle = window.TryGetPlatformHandle()?.Handle ?? 0;
        if (handle == 0)
            return;
        var menu = GetSystemMenu(handle, false);
        if (menu == 0)
            return;
        // Alt+Space is handled on WM_SYSKEYDOWN, so TranslateMessage has already queued WM_SYSCHAR(' ').
        // The menu loop would read it as an unmatched mnemonic and Avalonia answers WM_MENUCHAR with
        // MNC_CLOSE, closing the menu before it is drawn.
        if (PeekMessage(out var pending, handle, WmSysChar, WmSysChar, 0) && pending.WParam == ' ')
            PeekMessage(out _, handle, WmSysChar, WmSysChar, 1); // PM_REMOVE
        // Avalonia disables the native caption Close item when client chrome is extended.
        // The menu must remain usable even though our caption uses an Avalonia Button.
        EnableMenuItem(menu, 0xF060, 0); // SC_CLOSE, MF_BYCOMMAND | MF_ENABLED
        var command = TrackPopupMenuEx(menu, 0x0100 | 0x0002, position.X, position.Y, handle, 0);
        // Posted, not sent: SC_MOVE/SC_SIZE start modal loops and SC_CLOSE destroys the window,
        // neither of which should run inside the key handler that opened the menu.
        if (command != 0)
            PostMessage(handle, WmSysCommand, (nuint)command, 0);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public nint Window;
        public uint Message;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int X;
        public int Y;
        public uint Private;
    }

    [DllImport("user32.dll")]
    private static extern nint GetSystemMenu(nint window, [MarshalAs(UnmanagedType.Bool)] bool revert);
    [DllImport("user32.dll")]
    private static extern uint EnableMenuItem(nint menu, uint item, uint enable);
    [DllImport("user32.dll")]
    private static extern int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint window, nint parameters);
    [DllImport("user32.dll", EntryPoint = "PeekMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessage(out Msg message, nint window, uint filterMin, uint filterMax, uint remove);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(nint window, uint message, nuint wParam, nint lParam);
}
