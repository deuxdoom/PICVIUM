using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Picvium.Core.Imaging;
using Picvium.Imaging.Upscale;

namespace Picvium.Imaging.Platform;

/// <summary>One 4× inference of an 8-bit RGB PNG into a PNG, as the AI upscale pipeline needs it.</summary>
internal interface IUpscaleEngine
{
    /// <returns>The GPU names the engine reported.</returns>
    Task<IReadOnlyList<string>> InferAsync(string input, string output, UpscaleModel model, ImagePixelSize size, string workspace,
        Action<double> progress, CancellationToken token);
}

/// <summary>
/// The official Real-ESRGAN-ncnn-vulkan v0.2.0 engine and the realesrgan-x4plus(-anime) NCNN models in lib/realesrgan,
/// verified by scripts/Get-RealEsrgan.ps1 (D-075, D-076), run with ImageUpscaler's arguments (Engine/NeuralUpscaler.cs).
/// The process runs in a <see cref="WindowsJob"/> and is killed on cancellation. Windows x64 only.
/// </summary>
internal sealed partial class RealEsrganEngine(string program) : IUpscaleEngine
{
    internal const string ProgramName = "realesrgan-ncnn-vulkan.exe";
    internal const string RuntimeName = "vcomp140.dll";
    internal const int LogLimit = 12_000;
    private const int DllNotFound = unchecked((int)0xC0000135);

    /// <summary>lib/realesrgan beside Picvium.exe.</summary>
    internal static string InstalledFolder => Path.Combine(AppContext.BaseDirectory, "lib", "realesrgan");

    internal string Program { get; } = program;

    /// <summary>The engine only accepts a model folder whose path contains "models" (main.cpp).</summary>
    internal string Models => Path.Combine(Path.GetDirectoryName(Program)!, "models");

    internal static string ModelName(UpscaleModel model)
        => model == UpscaleModel.Illustration ? "realesrgan-x4plus-anime" : "realesrgan-x4plus";

    internal static AiUpscaleSupport Check(string folder, out RealEsrganEngine? engine)
    {
        engine = null;
        if (!AiUpscaler.IsPlatformSupported)
            return AiUpscaleSupport.UnsupportedPlatform;
        var program = Path.Combine(folder, ProgramName);
        var models = Enum.GetValues<UpscaleModel>()
            .SelectMany(m => new[] { ".param", ".bin" }.Select(e => Path.Combine(folder, "models", ModelName(m) + e))).ToArray();
        if (!File.Exists(program) || !models.All(File.Exists))
            return AiUpscaleSupport.EngineMissing;
        // The engine formats the model paths into 256-character buffers (main.cpp); ImageUpscaler stops at 240.
        if (models.Any(m => Path.GetFullPath(m).Length >= 240))
            return AiUpscaleSupport.PathTooLong;
        // Loaded from the engine folder (shipped, D-076) or from an installed Microsoft Visual C++ Redistributable.
        if (!File.Exists(Path.Combine(folder, RuntimeName)) && !File.Exists(Path.Combine(Environment.SystemDirectory, RuntimeName)))
            return AiUpscaleSupport.RuntimeMissing;
        engine = new RealEsrganEngine(Path.GetFullPath(program));
        return AiUpscaleSupport.Available;
    }

    /// <summary>ImageUpscaler's fixed arguments: 4× model scale, 128 px tiles, one thread per stage, PNG output.</summary>
    internal IReadOnlyList<string> Arguments(string input, string output, UpscaleModel model)
        => ["-i", input, "-o", output, "-m", Models, "-n", ModelName(model), "-s", "4", "-t", "128", "-j", "1:1:1", "-f", "png"];

    /// <summary>
    /// Commit limit of one run. Measured on an RTX 4080 SUPER (T5A-02): 1,566 MiB for a 64×48 input (mostly the Vulkan
    /// driver) and 2,298 MiB for the largest 4× step (1732×1732 → 48 MP), about 16 bytes per output pixel. The limit leaves
    /// room for other drivers: 3 GiB plus 24 bytes per output pixel (4,170 MiB at 48 MP).
    /// </summary>
    internal static long MemoryLimit(ImagePixelSize input) => (3L << 30) + input.PixelCount * 16 * 24;

    public async Task<IReadOnlyList<string>> InferAsync(string input, string output, UpscaleModel model, ImagePixelSize size,
        string workspace, Action<double> progress, CancellationToken token)
    {
        var run = await RunAsync(StartInfo(input, output, model, workspace), MemoryLimit(size), progress, token).ConfigureAwait(false);
        if (!File.Exists(output))
            throw new UpscaleException(UpscaleFailure.EngineFailed, "The AI engine wrote no result.");
        return run.Devices;
    }

    /// <summary>The engine runs in its own folder (models, OpenMP runtime) with TEMP/TMP in the run's workspace.</summary>
    internal ProcessStartInfo StartInfo(string input, string output, UpscaleModel model, string workspace)
    {
        var start = new ProcessStartInfo(Program)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
            WorkingDirectory = Path.GetDirectoryName(Program)!,
        };
        foreach (var argument in Arguments(input, output, model)) start.ArgumentList.Add(argument);
        start.Environment["TEMP"] = workspace;
        start.Environment["TMP"] = workspace;
        return start;
    }

    /// <param name="PeakMemory">The highest commit of the process, for measuring <see cref="MemoryLimit"/>.</param>
    internal sealed record Run(IReadOnlyList<string> Devices, long? PeakMemory);

    /// <summary>
    /// Runs <paramref name="start"/> in a job until it exits. Progress comes from the engine's "12.50%" stderr lines (one
    /// per finished tile), GPU names from ncnn's "[0 name]  queueC=..." lines. Cancellation kills the process.
    /// </summary>
    internal static async Task<Run> RunAsync(ProcessStartInfo start, long memoryLimit, Action<double>? progress,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        WindowsJob job;
        try { job = WindowsJob.Create(memoryLimit); }
        catch (Win32Exception ex) { throw new UpscaleException(UpscaleFailure.EngineFailed, "The AI engine job could not be created.", null, ex); }
        using var _ = job;
        using var process = new Process { StartInfo = start };
        var log = new StringBuilder();
        var devices = new List<string>();
        try
        {
            try { process.Start(); }
            catch (Win32Exception ex) { throw new UpscaleException(UpscaleFailure.EngineFailed, "The AI engine could not be started.", null, ex); }
            try { job.Assign(process); }
            catch (Win32Exception ex) { throw new UpscaleException(UpscaleFailure.EngineFailed, "The AI engine could not be isolated.", null, ex); }
            using var stop = token.Register(() => Kill(process));
            var errors = Task.Run(async () =>
            {
                while (await process.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    if (log.Length < LogLimit) log.AppendLine(line.Length <= LogLimit - log.Length ? line : line[..(LogLimit - log.Length)]);
                    if (ParseProgress(line) is { } fraction) progress?.Invoke(fraction);
                    else if (DeviceLine().Match(line) is { Success: true } device && !devices.Contains(device.Groups[1].Value))
                        devices.Add(device.Groups[1].Value);
                }
            });
            var discard = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await Task.WhenAll(errors, discard).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (process.ExitCode == DllNotFound)
                throw new UpscaleException(UpscaleFailure.RuntimeMissing, "The AI engine could not load a required library.", log.ToString());
            if (process.ExitCode != 0)
                throw new UpscaleException(job.ReachedMemoryLimit(memoryLimit) ? UpscaleFailure.OutOfMemory : UpscaleFailure.EngineFailed,
                    $"The AI engine stopped with exit code {process.ExitCode}.", log.ToString());
            return new Run(devices, job.PeakProcessMemory);
        }
        finally { Kill(process); }
    }

    /// <summary>"12.50%" → 0.125; other lines → null.</summary>
    internal static double? ParseProgress(string line)
    {
        var text = line.Trim();
        if (!text.EndsWith('%')) return null;
        return double.TryParse(text.AsSpan(0, text.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var percent)
            ? Math.Clamp(percent / 100, 0, 1) : null;
    }

    [GeneratedRegex(@"^\[\d+ (.+?)\]\s+queueC=", RegexOptions.CultureInvariant)]
    private static partial Regex DeviceLine();

    private static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException) { }
    }
}
