using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Microsoft.Win32;

namespace Picvium.App.Platform;

/// <summary>Wallpaper placement, as offered by the Windows "Personalize > Background" settings.</summary>
internal enum WallpaperStyle
{
    Fill,
    Fit,
    Stretch,
    Tile,
    Center,
}

/// <summary>
/// Operating-system actions behind the Tools/File commands (T-UI-02, D-043): recycle bin, wallpaper, revealing a
/// file in the file manager. Each action is a replaceable delegate so tests can verify the commands without
/// touching the user's recycle bin, desktop or windows.
/// </summary>
internal static class DesktopShell
{
    public static bool CanRecycle => OperatingSystem.IsWindows();

    public static bool CanSetWallpaper => OperatingSystem.IsWindows();

    /// <summary>Moves a file to the recycle bin (undoable by the user), never a permanent delete.</summary>
    public static Action<string> Recycle { get; set; } = RecycleWithShell;

    public static Action<string, WallpaperStyle> SetWallpaper { get; set; } = SetWallpaperWithShell;

    public static Action<string> Reveal { get; set; } = RevealWithShell;

    /// <summary>Opens a web page in the default browser (Avalonia's launcher works on every desktop platform).</summary>
    public static Func<TopLevel, Uri, Task<bool>> OpenUri { get; set; } = (top, uri) => top.Launcher.LaunchUriAsync(uri);

    /// <summary>Shows a folder in the file manager (the icon theme folder); creates it first.</summary>
    public static Func<TopLevel, string, Task<bool>> OpenFolder { get; set; } = async (top, folder) =>
    {
        await Task.Run(() => Directory.CreateDirectory(folder));
        return await top.Launcher.LaunchUriAsync(new Uri(Path.GetFullPath(folder) + Path.DirectorySeparatorChar));
    };

    /// <summary>Where the wallpaper copy is kept; it must outlive the viewer, unlike a temporary file.</summary>
    public static string WallpaperFolder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Picvium", "Wallpaper");

    private static void RecycleWithShell(string path)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The recycle bin is available on Windows only.");
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
            Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
    }

    private static void SetWallpaperWithShell(string path, WallpaperStyle style)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Setting the wallpaper is available on Windows only.");
        // HKCU\Control Panel\Desktop: WallpaperStyle 10 fill, 6 fit, 2 stretch, 0 center/tile; TileWallpaper 1 tiles.
        using (var desktop = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", writable: true))
        {
            desktop?.SetValue("WallpaperStyle", style switch
            {
                WallpaperStyle.Fill => "10",
                WallpaperStyle.Fit => "6",
                WallpaperStyle.Stretch => "2",
                _ => "0",
            });
            desktop?.SetValue("TileWallpaper", style == WallpaperStyle.Tile ? "1" : "0");
        }
        const uint SetDesktopWallpaper = 0x0014, UpdateIniFile = 0x01, SendChange = 0x02;
        if (!SystemParametersInfo(SetDesktopWallpaper, 0, path, UpdateIniFile | SendChange))
            throw new IOException($"Windows did not accept the wallpaper (error {Marshal.GetLastWin32Error()}).");
    }

    private static void RevealWithShell(string path)
    {
        if (OperatingSystem.IsWindows())
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        else if (OperatingSystem.IsMacOS())
            Process.Start("open", ["-R", path]);
        else
            Process.Start("xdg-open", [Path.GetDirectoryName(path)!]);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, string value, uint flags);
}
