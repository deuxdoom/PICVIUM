namespace Picvium.Core.Imaging;

public static class FrameDelay
{
    private static readonly TimeSpan Shortest = TimeSpan.FromMilliseconds(10);

    /// <summary>The delay used for frames that ask for 0–10 ms.</summary>
    public static TimeSpan Substitute { get; } = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// Browsers (Chromium, Firefox) show frames with a delay of 10 ms or less for 100 ms, for every animated format;
    /// files rely on it, so the viewer does the same (D-030).
    /// </summary>
    public static TimeSpan Normalize(TimeSpan delay) => delay <= Shortest ? Substitute : delay;
}
