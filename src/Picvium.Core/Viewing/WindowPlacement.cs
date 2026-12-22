using Picvium.Core.Settings;

namespace Picvium.Core.Viewing;

public readonly record struct ScreenArea(int X, int Y, int Width, int Height, double Scaling, bool IsPrimary, string? Name);

/// <summary>Restores a normal window within a current work area, without UI or OS dependencies.</summary>
public static class WindowPlacement
{
    public static bool IsValid(WindowBounds bounds)
        => Math.Abs((long)bounds.X) <= 1_000_000 && Math.Abs((long)bounds.Y) <= 1_000_000
        && double.IsFinite(bounds.Width) && bounds.Width is >= 64 and <= 32768
        && double.IsFinite(bounds.Height) && bounds.Height is >= 64 and <= 32768
        && double.IsFinite(bounds.Scaling) && bounds.Scaling is >= 0.25 and <= 8
        && Math.Abs((long)bounds.ScreenX) <= 1_000_000 && Math.Abs((long)bounds.ScreenY) <= 1_000_000
        && bounds.ScreenWidth is > 0 and <= 131072 && bounds.ScreenHeight is > 0 and <= 131072
        && (bounds.ScreenName is null || bounds.ScreenName.Length <= 128 && !bounds.ScreenName.Any(char.IsControl));

    public static WindowBounds? Restore(WindowBounds? saved, IEnumerable<ScreenArea> available)
    {
        if (saved is null || !IsValid(saved)) return null;
        var screens = available.Where(s => s.Width > 0 && s.Height > 0 && double.IsFinite(s.Scaling) && s.Scaling is >= 0.25 and <= 8).ToArray();
        if (screens.Length == 0) return null; // let the window manager place it when no display is reported
        var screen = saved.ScreenName is { } name ? screens.FirstOrDefault(s => s.Name == name) : default;
        if (screen.Width == 0)
            screen = screens.OrderByDescending(s => Overlap(saved, s)).First();
        var sameDisplay = screen.Name is not null && screen.Name == saved.ScreenName || Overlap(saved, screen) > 0;
        if (!sameDisplay) screen = screens.FirstOrDefault(s => s.IsPrimary) is { Width: > 0 } primary ? primary : screens[0];
        // Reserve enough space for native frame/caption fallback in addition to the saved client size.
        var width = Math.Clamp(saved.Width, Math.Min(640, Math.Max(64, screen.Width / screen.Scaling - 16)), Math.Max(64, screen.Width / screen.Scaling - 16));
        var height = Math.Clamp(saved.Height, Math.Min(400, Math.Max(64, screen.Height / screen.Scaling - 40)), Math.Max(64, screen.Height / screen.Scaling - 40));
        var pixelWidth = Math.Min(screen.Width, (int)Math.Ceiling((width + 16) * screen.Scaling));
        var pixelHeight = Math.Min(screen.Height, (int)Math.Ceiling((height + 40) * screen.Scaling));
        var x = sameDisplay ? screen.X + (saved.X - (double)saved.ScreenX) / saved.Scaling * screen.Scaling : screen.X + (screen.Width - pixelWidth) / 2.0;
        var y = sameDisplay ? screen.Y + (saved.Y - (double)saved.ScreenY) / saved.Scaling * screen.Scaling : screen.Y + (screen.Height - pixelHeight) / 2.0;
        return saved with
        {
            X = (int)Math.Round(Math.Clamp(x, screen.X, (double)screen.X + screen.Width - pixelWidth)),
            Y = (int)Math.Round(Math.Clamp(y, screen.Y, (double)screen.Y + screen.Height - pixelHeight)),
            Width = width, Height = height, Scaling = screen.Scaling,
            ScreenX = screen.X, ScreenY = screen.Y, ScreenWidth = screen.Width, ScreenHeight = screen.Height, ScreenName = screen.Name,
        };
    }

    private static double Overlap(WindowBounds saved, ScreenArea screen)
        => Math.Max(0, Math.Min((double)saved.ScreenX + saved.ScreenWidth, (double)screen.X + screen.Width) - Math.Max(saved.ScreenX, screen.X))
        * Math.Max(0, Math.Min((double)saved.ScreenY + saved.ScreenHeight, (double)screen.Y + screen.Height) - Math.Max(saved.ScreenY, screen.Y));
}
