using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Picvium.Core.Updates;

/// <summary>Public, unauthenticated GitHub requests. Redirects are checked before each request.</summary>
public sealed class UpdateClient : IDisposable
{
    private readonly HttpClient _http;
    public UpdateClient(HttpMessageHandler? handler = null)
    {
        _http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Picvium-Updater/1.0");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public async Task<UpdateRelease?> CheckAsync(Version current, CancellationToken token, UpdatePackageKind kind = UpdatePackageKind.Portable)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await _http.GetAsync(UpdateRelease.Latest, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        var data = await ReadLimitedAsync(response.Content, 2 * 1024 * 1024, timeout.Token).ConfigureAwait(false);
        return UpdateRelease.Parse(Encoding.UTF8.GetString(data), current, kind);
    }

    public async Task DownloadAsync(UpdateRelease release, string destination, IProgress<long>? progress, CancellationToken token)
    {
        var asset = release.Asset ?? throw new InvalidDataException("No verified release asset.");
        if (asset.Size <= 0 || asset.Size > UpdateRelease.MaximumDownload || !UpdateRelease.IsHash(asset.Sha256)
            || asset.Name != UpdateRelease.PackageName(release.Version, release.PackageKind)
            || asset.Url.AbsoluteUri != $"https://github.com/{UpdateRelease.Repository}/releases/download/{release.Tag}/{asset.Name}")
            throw new InvalidDataException("Invalid release asset.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        token = timeout.Token;
        using var response = await GetAssetAsync(asset.Url, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is { } length && length != asset.Size) throw new InvalidDataException("Download size mismatch.");
        var created = false;
        try
        {
            await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, FileOptions.Asynchronous))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                created = true;
                var buffer = new byte[131072]; long received = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
                {
                    received += read;
                    if (received > asset.Size) throw new InvalidDataException("Download exceeded release size.");
                    hash.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    progress?.Report(received);
                }
                token.ThrowIfCancellationRequested();
                if (received != asset.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Download size or SHA-256 mismatch.");
                await output.FlushAsync(token).ConfigureAwait(false);
                output.Flush(true);
            }
        }
        catch { if (created) File.Delete(destination); throw; }
    }

    private async Task<HttpResponseMessage> GetAssetAsync(Uri uri, CancellationToken token)
    {
        for (var hop = 0; hop < 6; hop++)
        {
            if (!IsAssetUri(uri)) throw new InvalidDataException("Untrusted release redirect.");
            var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) return response;
            var location = response.Headers.Location;
            response.Dispose();
            if (location is null) throw new InvalidDataException("Empty release redirect.");
            uri = new Uri(uri, location);
        }
        throw new InvalidDataException("Too many release redirects.");
    }

    public static bool IsAssetUri(Uri uri) => uri.IsAbsoluteUri && uri.Scheme == "https" && uri.Port == 443
        && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 && (uri.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com"
            or "github-releases.githubusercontent.com" || uri.Host == "github.com"
                && uri.AbsolutePath.StartsWith($"/{UpdateRelease.Repository}/releases/download/", StringComparison.Ordinal));

    internal static async Task<byte[]> ReadLimitedAsync(HttpContent content, int limit, CancellationToken token)
    {
        if (content.Headers.ContentLength > limit) throw new InvalidDataException("Response is too large.");
        await using var input = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var output = new MemoryStream(); var buffer = new byte[8192]; int read;
        while ((read = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            if (output.Length + read > limit) throw new InvalidDataException("Response is too large.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }
    public void Dispose() => _http.Dispose();
}
