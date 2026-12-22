using System.Diagnostics;
using Picvium.Core.Imaging;
using Picvium.Imaging.Platform;
using Picvium.Imaging.Upscale;

namespace Picvium.Imaging.Tests;

// T5A-02: the engine process contract (arguments, progress, failures, cancellation, job limits) and the Vulkan check,
// exercised with Windows PowerShell as a stand-in process. No GPU needed.
public sealed class RealEsrganEngineTests
{
    private static readonly string PowerShell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
    private static bool CanRunProcesses => OperatingSystem.IsWindows() && File.Exists(PowerShell);

    [Fact]
    public void ArgumentsAreImageUpscalers()
    {
        var engine = new RealEsrganEngine(Path.Combine("engine", RealEsrganEngine.ProgramName));
        Assert.Equal(["-i", "in.png", "-o", "out.png", "-m", Path.Combine("engine", "models"), "-n", "realesrgan-x4plus-anime",
            "-s", "4", "-t", "128", "-j", "1:1:1", "-f", "png"], engine.Arguments("in.png", "out.png", UpscaleModel.Illustration));
        Assert.Equal("realesrgan-x4plus", RealEsrganEngine.ModelName(UpscaleModel.Photo));
        var start = engine.StartInfo("in.png", "out.png", UpscaleModel.Photo, "work");
        Assert.Equal("work", start.Environment["TEMP"]);
        Assert.Equal("work", start.Environment["TMP"]);
        Assert.Equal("engine", start.WorkingDirectory);
        Assert.Equal((3L << 30) + 1000L * 16 * 24, RealEsrganEngine.MemoryLimit(new ImagePixelSize(100, 10)));
    }

    [Theory]
    [InlineData("0.00%", 0.0)]
    [InlineData("12.50%", 0.125)]
    [InlineData(" 75.00% ", 0.75)]
    [InlineData("150%", 1.0)]
    [InlineData("[0 NVIDIA GeForce RTX 4080 SUPER]  queueC=2[8]  queueG=0[16]  queueT=1[2]", null)]
    [InlineData("abc%", null)]
    [InlineData("", null)]
    public void ProgressComesFromThePercentLines(string line, double? expected)
        => Assert.Equal(expected, RealEsrganEngine.ParseProgress(line));

    [Fact]
    public void TheCheckNamesWhatIsMissing()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"picvium-engine-{Guid.NewGuid():N}")).FullName;
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(AiUpscaleSupport.UnsupportedPlatform, RealEsrganEngine.Check(folder, out _));
                return;
            }
            Assert.Equal(AiUpscaleSupport.EngineMissing, RealEsrganEngine.Check(folder, out var engine));
            Assert.Null(engine);
            CreateEngineFiles(folder, runtime: false);
            var installed = File.Exists(Path.Combine(Environment.SystemDirectory, RealEsrganEngine.RuntimeName));
            Assert.Equal(installed ? AiUpscaleSupport.Available : AiUpscaleSupport.RuntimeMissing, RealEsrganEngine.Check(folder, out _));
            File.WriteAllBytes(Path.Combine(folder, RealEsrganEngine.RuntimeName), [0]);
            Assert.Equal(AiUpscaleSupport.Available, RealEsrganEngine.Check(folder, out engine));
            Assert.Equal(Path.Combine(folder, RealEsrganEngine.ProgramName), engine!.Program);
            File.Delete(Path.Combine(folder, "models", "realesrgan-x4plus-anime.bin"));
            Assert.Equal(AiUpscaleSupport.EngineMissing, RealEsrganEngine.Check(folder, out _));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void ModelPathsMustFitTheEnginesPathBuffer()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), $"picvium-long-{Guid.NewGuid():N}");
        // The longest model path is <folder>\models\realesrgan-x4plus-anime.param (38 more characters).
        var folder = Path.Combine(root, new string('x', Math.Max(1, 205 - root.Length)));
        Assert.InRange(Path.Combine(folder, "models", "realesrgan-x4plus-anime.param").Length, 240, 259);
        try
        {
            CreateEngineFiles(folder, runtime: true);
            Assert.Equal(AiUpscaleSupport.PathTooLong, RealEsrganEngine.Check(folder, out _));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task ProgressAndGpuNamesAreReadFromStandardError()
    {
        if (!CanRunProcesses) return;
        var progress = new List<double>();
        var run = await RealEsrganEngine.RunAsync(Script(
            "[Console]::Error.WriteLine('[0 Test GPU]  queueC=2[8]  queueG=0[16]  queueT=1[2]');" +
            "[Console]::Error.WriteLine('[0 Test GPU]  bugsbn1=0  bugbilz=0');" +
            "[Console]::Error.WriteLine('0.00%'); [Console]::Error.WriteLine('50.00%'); exit 0"),
            1L << 30, progress.Add, CancellationToken.None);
        Assert.Equal(["Test GPU"], run.Devices);
        Assert.Equal([0.0, 0.5], progress);
        Assert.True(run.PeakMemory > 0);
    }

    [Theory]
    [InlineData(3, UpscaleFailure.EngineFailed)]
    [InlineData(-1073741515, UpscaleFailure.RuntimeMissing)] // STATUS_DLL_NOT_FOUND
    public async Task ExitCodesBecomeResultCodes(int code, UpscaleFailure failure)
    {
        if (!CanRunProcesses) return;
        var error = await Assert.ThrowsAsync<UpscaleException>(() => RealEsrganEngine.RunAsync(
            Script($"[Console]::Error.WriteLine('invalid gpu device'); exit {code}"), 1L << 30, null, CancellationToken.None));
        Assert.Equal(failure, error.Failure);
        Assert.Contains("invalid gpu device", error.EngineLog);
    }

    [Fact]
    public async Task TheJobMemoryLimitIsReported()
    {
        if (!CanRunProcesses) return;
        var error = await Assert.ThrowsAsync<UpscaleException>(() => RealEsrganEngine.RunAsync(
            Script("$l = [Collections.Generic.List[byte[]]]::new(); while ($true) { $b = [byte[]]::new(8MB); $b[0] = 1; $l.Add($b) }"),
            512L << 20, null, CancellationToken.None));
        Assert.Equal(UpscaleFailure.OutOfMemory, error.Failure);
    }

    [Fact]
    public async Task CancellationKillsTheProcess()
    {
        if (!CanRunProcesses) return;
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var timer = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RealEsrganEngine.RunAsync(
            Script("[Console]::Error.WriteLine('0.00%'); Start-Sleep -Seconds 60"), 1L << 30, null, cancel.Token));
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(20), timer.Elapsed.ToString());
    }

    [Fact]
    public void VulkanExitCodesAreDescribed()
    {
        var found = VulkanProbe.Describe(VulkanProbe.Found, "GPU A\nGPU B\n");
        Assert.Equal((VulkanSupport.Available, VulkanIssue.None), (found.Support, found.Issue));
        Assert.Equal(["GPU A", "GPU B"], found.Devices);
        Assert.False(found.BlocksAiUpscale);
        Assert.Equal(VulkanIssue.NoLoader, VulkanProbe.Describe(VulkanProbe.NoLoader, "").Issue);
        Assert.Equal(VulkanIssue.NoInstance, VulkanProbe.Describe(VulkanProbe.NoInstance, "").Issue);
        Assert.Equal(VulkanIssue.NoDevice, VulkanProbe.Describe(VulkanProbe.NoDevice, "").Issue);
        var cpu = VulkanProbe.Describe(VulkanProbe.CpuOnly, "");
        Assert.Equal((VulkanSupport.Unavailable, VulkanIssue.CpuOnly), (cpu.Support, cpu.Issue));
        Assert.True(cpu.BlocksAiUpscale);
        var unknown = VulkanProbe.Describe(VulkanProbe.Failed, "");
        Assert.Equal((VulkanSupport.Unknown, VulkanIssue.NotChecked), (unknown.Support, unknown.Issue));
        Assert.False(unknown.BlocksAiUpscale);
    }

    [Fact]
    public async Task TheVulkanCheckRunsAsAChildProcessWithATimeLimit()
    {
        if (!CanRunProcesses) return;
        var found = await VulkanProbe.DetectAsync(PowerShell, ["-NoProfile", "-Command", "[Console]::Out.Write('GPU A'); exit 0"],
            TimeSpan.FromSeconds(30), CancellationToken.None);
        Assert.Equal(["GPU A"], found.Devices);
        var none = await VulkanProbe.DetectAsync(PowerShell, ["-NoProfile", "-Command", "exit 12"], TimeSpan.FromSeconds(30), CancellationToken.None);
        Assert.True(none.BlocksAiUpscale);
        var slow = await VulkanProbe.DetectAsync(PowerShell, ["-NoProfile", "-Command", "Start-Sleep -Seconds 60"],
            TimeSpan.FromSeconds(1), CancellationToken.None);
        Assert.Equal((VulkanSupport.Unknown, VulkanIssue.TimedOut), (slow.Support, slow.Issue));
        var missing = await VulkanProbe.DetectAsync(Path.Combine(Path.GetTempPath(), "no-such-probe.exe"), [], TimeSpan.FromSeconds(1),
            CancellationToken.None);
        Assert.Equal(VulkanIssue.NotChecked, missing.Issue);
    }

    private static ProcessStartInfo Script(string command)
    {
        var start = new ProcessStartInfo(PowerShell)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
        };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-Command", command }) start.ArgumentList.Add(argument);
        return start;
    }

    private static void CreateEngineFiles(string folder, bool runtime)
    {
        Directory.CreateDirectory(Path.Combine(folder, "models"));
        File.WriteAllBytes(Path.Combine(folder, RealEsrganEngine.ProgramName), [0]);
        foreach (var model in Enum.GetValues<UpscaleModel>())
            foreach (var extension in new[] { ".param", ".bin" })
                File.WriteAllBytes(Path.Combine(folder, "models", RealEsrganEngine.ModelName(model) + extension), [0]);
        if (runtime) File.WriteAllBytes(Path.Combine(folder, RealEsrganEngine.RuntimeName), [0]);
    }
}
