using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace Picvium.App.Tests.Platform;

internal static class NativeWindowIcons
{
    internal static void AssertAssigned(Window window)
    {
        var handle = window.TryGetPlatformHandle()!.Handle;
        // Check the actual HWND, not just Avalonia's managed Icon property (the original native-titlebar defect).
        Assert.NotEqual(0, SendMessageW(handle, 0x007f, 0, 0)); // WM_GETICON / ICON_SMALL
        Assert.NotEqual(0, SendMessageW(handle, 0x007f, 1, 0)); // ICON_BIG
    }

    [DllImport("user32.dll")]
    private static extern nint SendMessageW(nint window, uint message, nint wParam, nint lParam);
}
