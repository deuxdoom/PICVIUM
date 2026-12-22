using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Picvium.Imaging.Platform;

public enum VulkanSupport { Available, Unavailable, Unknown }

/// <summary>Why <see cref="VulkanStatus"/> is not <see cref="VulkanSupport.Available"/>; the UI words it.</summary>
public enum VulkanIssue
{
    None,
    /// <summary>No Vulkan loader (vulkan-1.dll): no Vulkan graphics driver is installed.</summary>
    NoLoader,
    /// <summary>The driver could not create a Vulkan instance.</summary>
    NoInstance,
    /// <summary>No Vulkan device was found.</summary>
    NoDevice,
    /// <summary>Only a CPU (software) Vulkan device exists.</summary>
    CpuOnly,
    /// <summary>The check did not finish in time; the AI upscale stays enabled.</summary>
    TimedOut,
    /// <summary>The check could not run, or answered with an unknown code; the AI upscale stays enabled.</summary>
    NotChecked,
}

public sealed record VulkanStatus(VulkanSupport Support, VulkanIssue Issue, IReadOnlyList<string> Devices)
{
    /// <summary>Only a definite "no GPU" blocks the AI upscale; an unknown result lets the engine try.</summary>
    public bool BlocksAiUpscale => Support == VulkanSupport.Unavailable;
}

/// <summary>
/// Finds Vulkan GPUs for the AI upscale engine (ImageUpscaler Platform/VulkanProbe.cs, D-075). Driver initialization can
/// crash or hang on broken installations, so <see cref="Run"/> executes in a child process (Picvium.exe --vulkan-probe)
/// and the app only reads its exit code and the device names it prints.
/// </summary>
public static class VulkanProbe
{
    public const string Argument = "--vulkan-probe";
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    internal const int Found = 0, NoLoader = 10, NoInstance = 11, NoDevice = 12, CpuOnly = 13, Failed = 14;
    private const int CpuDeviceType = 4;

    /// <summary>
    /// The child process side: enumerates the Vulkan physical devices, writes the non-CPU device names to stdout
    /// (UTF-8, one per line) and returns the exit code.
    /// </summary>
    public static int Run()
    {
        try
        {
            var info = new InstanceCreateInfo { SType = 1 };
            if (vkCreateInstance(ref info, 0, out var instance) != 0) return NoInstance;
            try
            {
                uint count = 0;
                if (vkEnumeratePhysicalDevices(instance, ref count, null) != 0 || count == 0) return NoDevice;
                var devices = new nint[count];
                if (vkEnumeratePhysicalDevices(instance, ref count, devices) < 0) return NoDevice;
                // VkPhysicalDeviceProperties is under 1 KiB: deviceType at offset 16, the UTF-8 deviceName at 20.
                var properties = Marshal.AllocHGlobal(4096);
                try
                {
                    var names = new List<string>();
                    foreach (var device in devices.Take((int)count))
                    {
                        vkGetPhysicalDeviceProperties(device, properties);
                        if (Marshal.ReadInt32(properties, 16) != CpuDeviceType) names.Add(Marshal.PtrToStringUTF8(properties + 20) ?? "GPU");
                    }
                    using var output = Console.OpenStandardOutput();
                    output.Write(Encoding.UTF8.GetBytes(string.Join("\n", names)));
                    return names.Count > 0 ? Found : CpuOnly;
                }
                finally { Marshal.FreeHGlobal(properties); }
            }
            finally { vkDestroyInstance(instance, 0); }
        }
        catch (DllNotFoundException) { return NoLoader; }
        catch (Exception ex) when (ex is EntryPointNotFoundException or BadImageFormatException or ExternalException) { return Failed; }
    }

    /// <summary>
    /// Runs this executable with <see cref="Argument"/>. Only Picvium's own executable answers it; another host (a test
    /// runner, a designer) reports <see cref="VulkanIssue.NotChecked"/> instead of starting a copy of itself.
    /// PICVIUM_VULKAN=off reports "no device" without probing, so the no-GPU experience can be checked on a GPU machine.
    /// </summary>
    public static Task<VulkanStatus> DetectAsync(CancellationToken token)
    {
        if (Environment.GetEnvironmentVariable("PICVIUM_VULKAN") == "off") return Task.FromResult(Describe(NoDevice, ""));
        return Environment.ProcessPath is { } program
               && string.Equals(Path.GetFileNameWithoutExtension(program), "Picvium", StringComparison.OrdinalIgnoreCase)
            ? DetectAsync(program, [Argument], Timeout, token)
            : Task.FromResult(new VulkanStatus(VulkanSupport.Unknown, VulkanIssue.NotChecked, []));
    }

    internal static async Task<VulkanStatus> DetectAsync(string program, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken token)
    {
        try
        {
            var start = new ProcessStartInfo(program)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8,
            };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("The Vulkan check did not start.");
            var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(timeout);
            try { await process.WaitForExitAsync(limit.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                try { process.Kill(); } catch (InvalidOperationException) { }
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                await output.ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return new VulkanStatus(VulkanSupport.Unknown, VulkanIssue.TimedOut, []);
            }
            return Describe(process.ExitCode, await output.ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return new VulkanStatus(VulkanSupport.Unknown, VulkanIssue.NotChecked, []);
        }
    }

    internal static VulkanStatus Describe(int code, string output) => code switch
    {
        Found => new(VulkanSupport.Available, VulkanIssue.None,
            output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)),
        NoLoader => new(VulkanSupport.Unavailable, VulkanIssue.NoLoader, []),
        NoInstance => new(VulkanSupport.Unavailable, VulkanIssue.NoInstance, []),
        NoDevice => new(VulkanSupport.Unavailable, VulkanIssue.NoDevice, []),
        CpuOnly => new(VulkanSupport.Unavailable, VulkanIssue.CpuOnly, []),
        _ => new(VulkanSupport.Unknown, VulkanIssue.NotChecked, []),
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct InstanceCreateInfo
    {
        public int SType;
        public nint Next;
        public uint Flags;
        public nint ApplicationInfo;
        public uint LayerCount;
        public nint Layers;
        public uint ExtensionCount;
        public nint Extensions;
    }

    [DllImport("vulkan-1.dll")] private static extern int vkCreateInstance(ref InstanceCreateInfo info, nint allocator, out nint instance);
    [DllImport("vulkan-1.dll")] private static extern void vkDestroyInstance(nint instance, nint allocator);
    [DllImport("vulkan-1.dll")] private static extern int vkEnumeratePhysicalDevices(nint instance, ref uint count, [Out] nint[]? devices);
    [DllImport("vulkan-1.dll")] private static extern void vkGetPhysicalDeviceProperties(nint device, nint properties);
}
