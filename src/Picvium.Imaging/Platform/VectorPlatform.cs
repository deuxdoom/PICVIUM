namespace Picvium.Imaging.Platform;

internal static class VectorPlatform
{
    // The shipped engine's EMF module uses Windows GDI+. No such capability is claimed on other OSes.
    internal static bool IsWindows => OperatingSystem.IsWindows();
}
