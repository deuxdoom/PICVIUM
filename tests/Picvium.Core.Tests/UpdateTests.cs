using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Picvium.Core.Updates;

namespace Picvium.Core.Tests;

public sealed class UpdateTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("picvium-update-tests-").FullName;
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    public void Dispose() => Directory.Delete(_root, true);
    private string PathTo(string name) => Path.Combine(_root, name);
    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    internal static string ReleaseJson(byte[]? data = null, string version = "v1.0.3", string? digest = null, string? url = null)
    {
        data ??= [1, 2, 3];
        var name = UpdateRelease.PackageName(UpdateRelease.ParseVersion(version));
        return JsonSerializer.Serialize(new { tag_name = version, draft = false, prerelease = false, body = "- Improvement",
            assets = new[] { new { name, state = "uploaded", size = data.Length, digest = digest ?? "sha256:" + Hash(data),
                browser_download_url = url ?? $"https://github.com/deuxdoom/PICVIUM/releases/download/{version}/{name}" } } });
    }

    [Theory]
    [InlineData("v1.0.3")]
    [InlineData("1.0.3")]
    public void ExactStableReleaseSelectsMatchingPackage(string tag)
    {
        var release = UpdateRelease.Parse(ReleaseJson(version: tag), new(1, 0, 2))!;
        Assert.Equal(new Version(1, 0, 3), release.Version);
        Assert.Equal("PICVIUM_v103_Portable.zip", release.Asset!.Name);
    }

    [Theory]
    [InlineData("v1.0.3-beta")]
    [InlineData("1.0")]
    [InlineData("v01.0.3")]
    [InlineData("1.0.3.0")]
    [InlineData("../1.0.3")]
    public void AmbiguousVersionsAreRejected(string version) => Assert.Throws<InvalidDataException>(() => UpdateRelease.ParseVersion(version));

    [Fact]
    public void OlderDraftAndPrereleaseCannotInstall()
    {
        Assert.Null(UpdateRelease.Parse(ReleaseJson(), new(1, 0, 3)));
        Assert.Null(UpdateRelease.Parse(ReleaseJson().Replace("\"draft\":false", "\"draft\":true"), new(1, 0, 2)));
        Assert.Null(UpdateRelease.Parse(ReleaseJson().Replace("\"prerelease\":false", "\"prerelease\":true"), new(1, 0, 2)));
        Assert.Equal("digest", UpdateRelease.Parse(ReleaseJson(digest: ""), new(1, 0, 2))!.Problem);
        Assert.Equal("asset", UpdateRelease.Parse(ReleaseJson(url: "https://example.com/file.zip"), new(1, 0, 2))!.Problem);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        { cancellationToken.ThrowIfCancellationRequested(); Requests.Add(request.RequestUri!); return Task.FromResult(send(request)); }
    }
    private static HttpResponseMessage Response(byte[] content) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };

    [Fact]
    public async Task CheckHandlesNoReleaseAndBoundsMetadata()
    {
        using var missing = new UpdateClient(new Handler(_ => new(HttpStatusCode.NotFound)));
        Assert.Null(await missing.CheckAsync(new(1, 0, 2), Token));
        using var huge = new UpdateClient(new Handler(_ => Response(new byte[2 * 1024 * 1024 + 1])));
        await Assert.ThrowsAsync<InvalidDataException>(() => huge.CheckAsync(new(1, 0, 2), Token));
        using var malformed = new UpdateClient(new Handler(_ => Response(Encoding.UTF8.GetBytes("{}"))));
        await Assert.ThrowsAsync<InvalidDataException>(() => malformed.CheckAsync(new(1, 0, 2), Token));
    }

    [Fact]
    public async Task DownloadChecksHashSizeAndPreservesExistingDestination()
    {
        byte[] data = [1, 2, 3];
        var release = UpdateRelease.Parse(ReleaseJson(data), new(1, 0, 2))!;
        using var valid = new UpdateClient(new Handler(_ => Response(data)));
        await valid.DownloadAsync(release, PathTo("good.zip"), null, Token);
        Assert.Equal(data, await File.ReadAllBytesAsync(PathTo("good.zip"), Token));
        await Assert.ThrowsAsync<IOException>(() => valid.DownloadAsync(release, PathTo("good.zip"), null, Token));
        Assert.Equal(data, await File.ReadAllBytesAsync(PathTo("good.zip"), Token));
        using var badHash = new UpdateClient(new Handler(_ => Response([9, 9, 9])));
        await Assert.ThrowsAsync<InvalidDataException>(() => badHash.DownloadAsync(release, PathTo("bad.zip"), null, Token));
        Assert.False(File.Exists(PathTo("bad.zip")));
        using var shortBody = new UpdateClient(new Handler(_ => Response([1, 2])));
        await Assert.ThrowsAsync<InvalidDataException>(() => shortBody.DownloadAsync(release, PathTo("short.zip"), null, Token));
        Assert.False(File.Exists(PathTo("short.zip")));
    }

    [Theory]
    [InlineData("http://release-assets.githubusercontent.com/x")]
    [InlineData("https://example.com/x")]
    [InlineData("https://api.github.com/x")]
    [InlineData("https://github.com/other/repo/releases/download/x")]
    [InlineData("https://github.com:444/deuxdoom/PICVIUM/releases/download/x")]
    public async Task RedirectIsRejectedBeforeUntrustedRequest(string location)
    {
        var handler = new Handler(_ => { var r = new HttpResponseMessage(HttpStatusCode.Redirect); r.Headers.Location = new(location); return r; });
        using var client = new UpdateClient(handler);
        await Assert.ThrowsAsync<InvalidDataException>(() => client.DownloadAsync(UpdateRelease.Parse(ReleaseJson(), new(1, 0, 2))!, PathTo("redirect.zip"), null, Token));
        Assert.Single(handler.Requests);
        Assert.False(File.Exists(PathTo("redirect.zip")));
    }

    [Fact]
    public async Task DownloadFollowsGithubAssetHostAndHonorsCancellation()
    {
        var handler = new Handler(request =>
        {
            if (request.RequestUri!.Host != "github.com") return Response([1, 2, 3]);
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new("https://release-assets.githubusercontent.com/github-production-release-asset/x"); return response;
        });
        using var client = new UpdateClient(handler);
        var release = UpdateRelease.Parse(ReleaseJson(), new(1, 0, 2))!;
        await client.DownloadAsync(release, PathTo("redirect-good.zip"), null, Token);
        Assert.Equal(2, handler.Requests.Count);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.DownloadAsync(release, PathTo("cancel.zip"), null, cancelled.Token));
        Assert.False(File.Exists(PathTo("cancel.zip")));
    }

    internal static Dictionary<string, byte[]> PackageFiles()
    {
        var pe = new byte[256]; pe[0] = 0x4D; pe[1] = 0x5A; pe[0x3C] = 64; pe[64] = 0x50; pe[65] = 0x45; pe[68] = 0x64; pe[69] = 0x86;
        return new() { ["Picvium.exe"] = pe, ["lib/libSkiaSharp.dll"] = [1], ["lang/Korean.lang"] = [2], ["lang/English.lang"] = [3],
            ["lib/dotnet/host/fxr/10.0.13/hostfxr.dll"] = [4], ["lib/dotnet/shared/Microsoft.NETCore.App/10.0.13/coreclr.dll"] = [5] };
    }

    internal static PackageManifest Manifest(Dictionary<string, byte[]> files, string version = "1.0.3")
        => new(1, version, files.Select(f => new PackageFile(f.Key, f.Value.Length, Hash(f.Value))).ToArray());

    private UpdateRelease MakeZip(Dictionary<string, byte[]>? files = null, string? extra = null, bool corruptManifest = false)
    {
        files ??= PackageFiles();
        using (var zip = ZipFile.Open(PathTo("package.zip"), ZipArchiveMode.Create))
        {
            foreach (var item in files) { using var output = zip.CreateEntry(item.Key).Open(); output.Write(item.Value); }
            using (var output = zip.CreateEntry(UpdatePackage.ManifestPath).Open())
            {
                var manifest = Manifest(files);
                if (corruptManifest) manifest = manifest with { Version = "1.0.4" };
                JsonSerializer.Serialize(output, manifest, UpdatePackage.JsonOptions);
            }
            if (extra is not null) { using var output = zip.CreateEntry(extra).Open(); output.WriteByte(1); }
        }
        return UpdateRelease.Parse(ReleaseJson(File.ReadAllBytes(PathTo("package.zip"))), new(1, 0, 2))!;
    }

    [Fact]
    public void ValidPackageIsFullyVerifiedAndExistingStagingIsPreserved()
    {
        var release = MakeZip();
        var manifest = UpdatePackage.Extract(PathTo("package.zip"), PathTo("new"), release, Token);
        UpdatePackage.VerifyDirectory(PathTo("new"), manifest, Token);
        Assert.Throws<IOException>(() => UpdatePackage.Extract(PathTo("package.zip"), PathTo("new"), release, Token));
        File.WriteAllText(PathTo("new/lang/Korean.lang"), "changed");
        Assert.Throws<InvalidDataException>(() => UpdatePackage.VerifyDirectory(PathTo("new"), manifest, Token));
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("/outside.txt")]
    [InlineData("lib/../outside.txt")]
    [InlineData("lib/file:stream")]
    [InlineData("lib/CON.txt")]
    [InlineData("lib/CONOUT$")]
    [InlineData("lib/COM¹.txt")]
    [InlineData("lib/NUL")]
    [InlineData("lib/a. /file")]
    [InlineData("data/settings.ini")]
    [InlineData("settings.ini")]
    [InlineData("settings.ini.bak")]
    [InlineData("settings.v8.bak.ini")]
    [InlineData("settings.json")]
    [InlineData("portable.flag")]
    [InlineData("themes/custom/icon.svg")]
    [InlineData("themes/custom.theme")]
    [InlineData("themes/default.theme/extra.svg")]
    [InlineData("lib\\file.dll")]
    [InlineData("LANG/Korean.lang")]
    [InlineData("lang/KOREAN.lang")]
    public void UnsafeUnexpectedOrDuplicateZipIsRejectedBeforeExtraction(string extra)
    {
        var release = MakeZip(extra: extra);
        Assert.Throws<InvalidDataException>(() => UpdatePackage.Extract(PathTo("package.zip"), PathTo("new"), release, Token));
        Assert.False(Directory.Exists(PathTo("new")));
        Assert.False(File.Exists(PathTo("outside.txt")));
    }

    [Fact]
    public void ManifestVersionAndDownloadHashMismatchCannotExtract()
    {
        var release = MakeZip(corruptManifest: true);
        Assert.Throws<InvalidDataException>(() => UpdatePackage.Extract(PathTo("package.zip"), PathTo("new"), release, Token));
        var changed = release with { Asset = release.Asset! with { Sha256 = new string('A', 64) } };
        Assert.Throws<InvalidDataException>(() => UpdatePackage.Extract(PathTo("package.zip"), PathTo("new2"), changed, Token));
    }

    [Fact]
    public void SymlinkZipAndLinkedDestinationCannotExtract()
    {
        var release = MakeZip();
        using (var zip = ZipFile.Open(PathTo("package.zip"), ZipArchiveMode.Update))
            zip.GetEntry("lib/libSkiaSharp.dll")!.ExternalAttributes = unchecked((int)0xA1FF0000);
        release = UpdateRelease.Parse(ReleaseJson(File.ReadAllBytes(PathTo("package.zip"))), new(1, 0, 2))!;
        Assert.Throws<InvalidDataException>(() => UpdatePackage.Extract(PathTo("package.zip"), PathTo("new"), release, Token));
        Assert.False(Directory.Exists(PathTo("new")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExcessiveOrFalseDirectoryCountIsRejectedBeforeExtraction(bool excessive)
    {
        MakeZip();
        var data = File.ReadAllBytes(PathTo("package.zip"));
        var end = data.Length - 22;
        data[end + 8] = data[end + 10] = excessive ? (byte)255 : (byte)1;
        data[end + 9] = data[end + 11] = excessive ? (byte)255 : (byte)0;
        File.WriteAllBytes(PathTo("package.zip"), data);
        var release = UpdateRelease.Parse(ReleaseJson(data), new(1, 0, 2))!;
        Assert.Throws<InvalidDataException>(() => UpdatePackage.Extract(PathTo("package.zip"), PathTo("new"), release, Token));
        Assert.False(Directory.Exists(PathTo("new")));
    }
}
