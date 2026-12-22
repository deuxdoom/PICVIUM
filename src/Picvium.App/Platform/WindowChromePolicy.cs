namespace Picvium.App.Platform;

internal static class WindowChromePolicy
{
    // Keep macOS traffic lights and Linux window-manager chrome until verified there.
    public static bool SupportsCustomChrome => OperatingSystem.IsWindows();
}
