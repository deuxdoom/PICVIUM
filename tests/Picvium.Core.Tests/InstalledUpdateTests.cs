using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Picvium.Core.Updates;

namespace Picvium.Core.Tests;

public sealed class InstalledUpdateTests
{
    [Theory]
    [InlineData("1.0.2", "102")]
    [InlineData("10.20.30", "102030")]
    public void EveryVersionUsesTheSetupAndPortableAssetNamingPolicy(string version, string digits)
    {
        var parsed = UpdateRelease.ParseVersion(version);
        Assert.Equal($"PICVIUM_v{digits}_Setup.exe", UpdateRelease.PackageName(parsed, UpdatePackageKind.Installed));
        Assert.Equal($"PICVIUM_v{digits}_Portable.zip", UpdateRelease.PackageName(parsed));
        var json = Metadata([1, 2, 3]);
        var renamed = json.Replace("_Portable.zip", ".zip", StringComparison.Ordinal);
        Assert.Equal("asset", UpdateRelease.Parse(renamed, new(1, 0, 2))!.Problem);
    }

    private static string Metadata(byte[] bytes, bool setup = true, bool zip = true, string? digest = null)
    {
        var assets = new List<object>();
        foreach (var kind in new[] { UpdatePackageKind.Portable, UpdatePackageKind.Installed })
        {
            if (kind == UpdatePackageKind.Installed && !setup || kind == UpdatePackageKind.Portable && !zip) continue;
            var name = UpdateRelease.PackageName(new(1, 0, 3), kind);
            assets.Add(new { name, state = "uploaded", size = bytes.Length, digest = digest ?? "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)),
                browser_download_url = $"https://github.com/deuxdoom/PICVIUM/releases/download/1.0.3/{name}" });
        }
        return JsonSerializer.Serialize(new { tag_name = "1.0.3", draft = false, prerelease = false, body = "Update", assets });
    }

    [Fact]
    public void MixedReleaseSelectsOnlyTheRequestedKindAndNeverFallsBack()
    {
        var json = Metadata([1, 2, 3]);
        Assert.Equal("PICVIUM_v103_Portable.zip", UpdateRelease.Parse(json, new(1, 0, 2))!.Asset!.Name);
        var installed = UpdateRelease.Parse(json, new(1, 0, 2), UpdatePackageKind.Installed)!;
        Assert.Equal("PICVIUM_v103_Setup.exe", installed.Asset!.Name);
        Assert.Equal(UpdatePackageKind.Installed, installed.PackageKind);
        Assert.Null(UpdateRelease.Parse(Metadata([1], setup: false), new(1, 0, 2), UpdatePackageKind.Installed)!.Asset);
        Assert.Null(UpdateRelease.Parse(Metadata([1], zip: false), new(1, 0, 2))!.Asset);
        Assert.Null(UpdateRelease.Parse(json, new(1, 0, 3), UpdatePackageKind.Installed));
        Assert.Equal("digest", UpdateRelease.Parse(Metadata([1], digest: ""), new(1, 0, 2), UpdatePackageKind.Installed)!.Problem);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        { token.ThrowIfCancellationRequested(); return Task.FromResult(send(request)); }
    }

    [Fact]
    public async Task SetupUsesTheSameBoundedDigestDownloaderAndCancellation()
    {
        var folder = Directory.CreateTempSubdirectory("picvium-setup-download-").FullName;
        try
        {
            byte[] bytes = [1, 2, 3];
            var metadata = Metadata(bytes);
            using var client = new UpdateClient(new Handler(r => new(HttpStatusCode.OK)
                { Content = new ByteArrayContent(r.RequestUri == UpdateRelease.Latest ? Encoding.UTF8.GetBytes(metadata) : bytes) }));
            var release = await client.CheckAsync(new(1, 0, 2), TestContext.Current.CancellationToken, UpdatePackageKind.Installed);
            var file = Path.Combine(folder, "setup.exe");
            await client.DownloadAsync(release!, file, null, TestContext.Current.CancellationToken);
            Assert.Equal(bytes, File.ReadAllBytes(file));
            using var mismatch = new UpdateClient(new Handler(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent([9, 8, 7]) }));
            var bad = Path.Combine(folder, "bad.exe");
            await Assert.ThrowsAsync<InvalidDataException>(() => mismatch.DownloadAsync(release!, bad, null, TestContext.Current.CancellationToken));
            Assert.False(File.Exists(bad));
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.DownloadAsync(release!, bad, null, cancelled.Token));
            using var offline = new UpdateClient(new Handler(_ => throw new HttpRequestException("offline")));
            await Assert.ThrowsAsync<HttpRequestException>(() => offline.CheckAsync(new(1, 0, 2), TestContext.Current.CancellationToken, UpdatePackageKind.Installed));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task InstalledPlansRequireExternalTempAndCannotEnterZipTransaction()
    {
        var root = Directory.CreateTempSubdirectory("picvium-install-plan-").FullName;
        var workspace = Path.Combine(UpdatePlan.InstalledWorkspaceParent, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            var release = UpdateRelease.Parse(Metadata([1]), new(1, 0, 2), UpdatePackageKind.Installed)!;
            var plan = new UpdatePlan(root, workspace, "1.0.2", release, 1, 1, Guid.NewGuid().ToString("N"));
            plan.Save(); Assert.Equal(plan, UpdatePlan.Read(plan.PlanFile));
            Assert.EndsWith("setup.exe", plan.Package);
            Assert.EndsWith("helper", plan.Staged);
            Assert.Throws<InvalidDataException>(() => (plan with { Workspace = Path.Combine(root, ".picvium-update", Guid.NewGuid().ToString("N")) }).Validate());
            Assert.Throws<InvalidDataException>(() => (plan with { CurrentVersion = "1.0.3" }).Validate());
            Assert.Throws<InvalidDataException>(() => UpdatePackage.Extract(plan.Package, plan.Staged, release, CancellationToken.None));
            await Assert.ThrowsAsync<InvalidDataException>(() => UpdateTransaction.ApplyAsync(plan, () => Task.CompletedTask));
            Assert.False(Directory.Exists(Path.Combine(root, ".picvium-update")));
        }
        finally { Directory.Delete(workspace, true); Directory.Delete(root, true); }
    }
}
