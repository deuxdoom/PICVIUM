using System.Runtime.InteropServices;

namespace Picvium.App.Platform;

/// <summary>
/// Keeps the display and the system awake while pictures play without any input (slideshow). Windows keeps this state
/// for the calling thread, so both calls come from the UI thread; ending the process also releases it.
/// </summary>
internal static class DisplayWake
{
    private const uint Continuous = 0x80000000, SystemRequired = 0x00000001, DisplayRequired = 0x00000002;

    /// <summary>Replaceable so tests can verify the slideshow without changing the machine's power state.</summary>
    public static Action<bool> Keep { get; set; } = KeepWithSystem;

    private static void KeepWithSystem(bool awake)
    {
        if (OperatingSystem.IsWindows())
            _ = SetThreadExecutionState(awake ? Continuous | SystemRequired | DisplayRequired : Continuous);
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint state);
}
