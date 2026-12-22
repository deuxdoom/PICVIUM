using System.Diagnostics;
using System.Text;

namespace Picvium.IntegrationTests;

public sealed class DevEnvironmentTests
{
    [Theory]
    [InlineData("-DevTempRoot", @"F:\temp\Picvium-policy-outside")]
    [InlineData("-DevTempRoot", @"F:\temp\PicviumBackup")]
    [InlineData("-ExpectedProjectRoot", @"F:\PicviumBackup")]
    public async Task WrongDevRootsAreRejectedBeforeChangingTheEnvironment(string parameter, string value)
    {
        var script = Script();
        var run = await RunAsync(["-NoProfile", "-File", script, parameter, value, "-Quiet"]);
        Assert.NotEqual(0, run.Exit);
        Assert.Contains("No changes were made", run.Error);
    }

    [Fact]
    public async Task CleanupGuardRejectsCanonicalParentTraversal()
    {
        var script = Script().Replace("'", "''", StringComparison.Ordinal);
        var command = $"$ErrorActionPreference = 'Stop'; . '{script}' -Quiet; Assert-PicviumOwnedPath -Path 'F:\\temp\\Picvium\\..\\escape' -Root 'F:\\temp\\Picvium'";
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
        var run = await RunAsync(["-NoProfile", "-EncodedCommand", encoded, "-OutputFormat", "Text"]);
        Assert.NotEqual(0, run.Exit);
        Assert.Contains("outside the owned root", run.Error);
    }

    private static string Script()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "Picvium.slnx")))
                return Path.Combine(folder.FullName, "scripts", "Enter-DevEnvironment.ps1");
        throw new InvalidOperationException("Run policy tests in the workspace.");
    }

    private static async Task<(int Exit, string Error)> RunAsync(string[] arguments)
    {
        var start = new ProcessStartInfo("pwsh") { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(15));
        await output;
        return (process.ExitCode, await error);
    }
}
