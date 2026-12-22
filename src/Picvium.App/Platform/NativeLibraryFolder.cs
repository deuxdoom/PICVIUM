using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

namespace Picvium.App.Platform;

/// <summary>
/// Release layout: Picvium.exe holds the managed assemblies; third-party native libraries (Skia, HarfBuzz, ANGLE,
/// the replaceable LGPL Magick.Native) live in lib/ beside it. Must run first in Main, before any of them loads.
/// Development output keeps them beside the assemblies, where the default probing finds them first.
/// </summary>
internal static class NativeLibraryFolder
{
    internal static string Path { get; } = System.IO.Path.Combine(AppContext.BaseDirectory, "lib");

    internal static void Register()
    {
        if (!Directory.Exists(Path)) return;
        // ANGLE is loaded by name with LoadLibrary, which honours the DLL directory; P/Invoke libraries are resolved below.
        if (OperatingSystem.IsWindows()) SetDllDirectoryW(Path);
        AssemblyLoadContext.Default.ResolvingUnmanagedDll += Resolve;
    }

    private static nint Resolve(Assembly assembly, string name)
    {
        if (name.Contains('/') || name.Contains('\\')) return 0;
        foreach (var candidate in Candidates(name))
            if (NativeLibrary.TryLoad(System.IO.Path.Combine(Path, candidate), out var handle)) return handle;
        return 0;
    }

    private static IEnumerable<string> Candidates(string name)
    {
        yield return name;
        if (OperatingSystem.IsWindows()) { if (!name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) yield return name + ".dll"; }
        else
        {
            var extension = OperatingSystem.IsMacOS() ? ".dylib" : ".so";
            yield return name + extension;
            if (!name.StartsWith("lib", StringComparison.Ordinal)) yield return "lib" + name + extension;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectoryW(string path);
}
