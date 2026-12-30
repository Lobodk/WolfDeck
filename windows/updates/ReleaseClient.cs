using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace WolfDeck.Updates;

public sealed record DownloadProgress(long Bytes, long Total, double BytesPerSecond);
public sealed record ReleaseEnvelope(string Tag, VerifiedUpdate Update, byte[] Manifest, byte[] Signature,
    byte[]? Delegation, byte[]? DelegationSignature);

public sealed class ReleaseRateLimitedException() : HttpRequestException("GitHub update API rate limit reached.");

public sealed class ReleaseClient : IDisposable
{
    private static readonly Uri Releases = new("https://api.github.com/repos/Lobodk/WolfDeck/releases?per_page=30");
    private static readonly Uri LatestStable = new($"https://github.com/{UpdateTrust.Repository}/releases/latest");
    private static readonly string ReleaseTagPrefix = $"/{UpdateTrust.Repository}/releases/tag/";
    private readonly UpdateTrust trust;
    private readonly HttpClient http;

    public ReleaseClient(UpdateTrust trust, HttpMessageHandler? testHandler = null)
    {
        this.trust = trust;
        http = new HttpClient(testHandler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None
        }) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("WolfDeck-Updater/1");
    }

    public async Task<ReleaseEnvelope?> Check(string channel, UpdateVersion installed, CancellationToken token)
    {
        if (channel is not ("beta" or "stable")) throw new ArgumentException("Unknown update channel.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(35));
        using var response = await http.GetAsync(Releases, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
        if (IsRateLimited(response))
        {
            if (channel != "stable") throw new ReleaseRateLimitedException();
            return await CheckLatestStable(installed, deadline.Token).ConfigureAwait(false);
        }
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await ReadBounded(response.Content, 2 * 1024 * 1024, deadline.Token).ConfigureAwait(false));
        var candidates = new List<(UpdateVersion Version, string Tag, bool Delegated)>();
        foreach (var release in doc.RootElement.EnumerateArray())
        {
            if (release.GetProperty("draft").GetBoolean() ||
                release.GetProperty("prerelease").GetBoolean() != (channel == "beta")) continue;
            string tag = release.GetProperty("tag_name").GetString() ?? "";
            if (!tag.StartsWith('v')) continue;
            UpdateVersion version;
            try { version = UpdateVersion.Parse(tag[1..]); }
            catch (InvalidDataException) { continue; }
            if (version.CompareTo(installed) <= 0) continue;
            var names = release.GetProperty("assets").EnumerateArray().Select(asset => asset.GetProperty("name").GetString()).ToArray();
            if (!names.Contains(UpdateTrust.ManifestFile) && !names.Contains(UpdateTrust.SignatureFile)) continue;
            var official = new[] { UpdateTrust.ManifestFile, UpdateTrust.SignatureFile, UpdateTrust.PackageFile,
                UpdateTrust.SetupFile, UpdateTrust.AndroidFile };
            if (official.Any(asset => names.Count(name => name == asset) != 1) ||
                names.Count(name => name == UpdateTrust.DelegationFile) != names.Count(name => name == UpdateTrust.DelegationSignatureFile) ||
                names.Count(name => name == UpdateTrust.DelegationFile) > 1)
                throw new InvalidDataException("Incomplete GitHub release assets.");
            candidates.Add((version, tag, names.Contains(UpdateTrust.DelegationFile)));
        }
        if (candidates.Count == 0) return null;
        var latest = candidates.MaxBy(entry => entry.Version);
        return await VerifyRelease(latest.Tag, latest.Version, channel, latest.Delegated, deadline.Token).ConfigureAwait(false);
    }

    private static bool IsRateLimited(HttpResponseMessage response) =>
        response.StatusCode == HttpStatusCode.TooManyRequests ||
        response.StatusCode == HttpStatusCode.Forbidden &&
        (response.Headers.RetryAfter is not null ||
         response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.Contains("0"));

    private async Task<ReleaseEnvelope?> CheckLatestStable(UpdateVersion installed, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestStable);
        request.Headers.CacheControl = new() { NoCache = true };
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (IsRateLimited(response)) throw new ReleaseRateLimitedException();
        if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) ||
            response.Headers.Location is not { } target ||
            !Uri.TryCreate(LatestStable, target, out var location) ||
            location is not { Scheme: "https", Host: "github.com", IsDefaultPort: true, UserInfo: "", Query: "", Fragment: "" } ||
            !location.AbsolutePath.StartsWith(ReleaseTagPrefix, StringComparison.Ordinal))
            throw new InvalidDataException("Untrusted latest release redirect.");

        string tag = location.AbsolutePath[ReleaseTagPrefix.Length..];
        if (!tag.StartsWith('v')) throw new InvalidDataException("Invalid latest release tag.");
        var version = UpdateVersion.Parse(tag[1..]);
        if (version.Beta.HasValue)
            throw new InvalidDataException("Invalid stable release tag.");
        if (version.CompareTo(installed) <= 0) return null;
        return await VerifyRelease(tag, version, "stable", delegated: null, token).ConfigureAwait(false);
    }

    private async Task<ReleaseEnvelope> VerifyRelease(string tag, UpdateVersion version, string channel, bool? delegated,
        CancellationToken token)
    {
        var manifest = await ReadAsset(tag, UpdateTrust.ManifestFile, UpdateTrust.ManifestLimit, token).ConfigureAwait(false);
        var signature = await ReadAsset(tag, UpdateTrust.SignatureFile, 64, token).ConfigureAwait(false);
        var delegation = await ReadDelegationAsset(UpdateTrust.DelegationFile, UpdateTrust.DelegationLimit).ConfigureAwait(false);
        var delegationSignature = await ReadDelegationAsset(UpdateTrust.DelegationSignatureFile, 64).ConfigureAwait(false);
        var verified = trust.Verify(manifest, signature, delegation, delegationSignature, DateTimeOffset.UtcNow);
        if (verified.Version != version || tag != "v" + verified.Manifest.Version ||
            verified.Manifest.Channel != channel)
            throw new InvalidDataException("Signed version does not match the GitHub release.");
        return new(tag, verified, manifest, signature, delegation, delegationSignature);

        async Task<byte[]?> ReadDelegationAsset(string name, int maximum)
        {
            if (delegated == false) return null;
            using var response = await GetAsset(tag, name, token, allowMissing: delegated is null).ConfigureAwait(false);
            return response.StatusCode == HttpStatusCode.NotFound
                ? null : await ReadBounded(response.Content, maximum, token).ConfigureAwait(false);
        }
    }

    public async Task Download(ReleaseEnvelope release, string directory, IProgress<DownloadProgress>? progress, CancellationToken token)
    {
        var asset = release.Update.Package;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, "package.partial");
        string package = Path.Combine(directory, UpdateTrust.PackageFile);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(30));
            using var response = await GetAsset(release.Tag, asset.Name, timeout.Token).ConfigureAwait(false);
            if (response.Content.Headers.ContentLength is long length && length != asset.Size)
                throw new InvalidDataException("Incorrect Content-Length.");
            await using var source = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long total = 0;
            var clock = Stopwatch.StartNew();
            long lastReport = -250;
            await using (var destination = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                var buffer = new byte[65536];
                int count;
                while ((count = await source.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) != 0)
                {
                    if ((total += count) > asset.Size) throw new InvalidDataException("Update exceeds signed size.");
                    digest.AppendData(buffer.AsSpan(0, count));
                    await destination.WriteAsync(buffer.AsMemory(0, count), timeout.Token).ConfigureAwait(false);
                    if (clock.ElapsedMilliseconds - lastReport >= 250)
                    {
                        lastReport = clock.ElapsedMilliseconds;
                        progress?.Report(new(total, asset.Size, total / Math.Max(0.001, clock.Elapsed.TotalSeconds)));
                    }
                }
                await destination.FlushAsync(timeout.Token).ConfigureAwait(false);
            }
            if (total == asset.Size)
                progress?.Report(new(total, asset.Size, total / Math.Max(0.001, clock.Elapsed.TotalSeconds)));
            if (total != asset.Size || !CryptographicOperations.FixedTimeEquals(digest.GetHashAndReset(), Convert.FromHexString(asset.Sha256)))
                throw new InvalidDataException("Update size or SHA-256 does not match the signed manifest.");
            await File.WriteAllBytesAsync(Path.Combine(directory, UpdateTrust.ManifestFile), release.Manifest, timeout.Token).ConfigureAwait(false);
            await File.WriteAllBytesAsync(Path.Combine(directory, UpdateTrust.SignatureFile), release.Signature, timeout.Token).ConfigureAwait(false);
            if (release.Delegation is not null && release.DelegationSignature is not null)
            {
                await File.WriteAllBytesAsync(Path.Combine(directory, UpdateTrust.DelegationFile), release.Delegation, timeout.Token).ConfigureAwait(false);
                await File.WriteAllBytesAsync(Path.Combine(directory, UpdateTrust.DelegationSignatureFile), release.DelegationSignature, timeout.Token)
                    .ConfigureAwait(false);
            }
            File.Move(temporary, package);
        }
        finally { File.Delete(temporary); }
    }

    private async Task<byte[]> ReadAsset(string tag, string asset, int bound, CancellationToken token)
    {
        using var response = await GetAsset(tag, asset, token).ConfigureAwait(false);
        return await ReadBounded(response.Content, bound, token).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> GetAsset(string tag, string asset, CancellationToken token, bool allowMissing = false)
    {
        var url = new Uri($"https://github.com/{UpdateTrust.Repository}/releases/download/{Uri.EscapeDataString(tag)}/{asset}");
        for (int step = 0; step < 3; step++)
        {
            var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308))
            {
                if (response.IsSuccessStatusCode || allowMissing && response.StatusCode == HttpStatusCode.NotFound)
                    return response;
                if (IsRateLimited(response))
                {
                    response.Dispose();
                    throw new ReleaseRateLimitedException();
                }
                using (response) response.EnsureSuccessStatusCode();
            }
            using (response)
            {
                var next = response.Headers.Location;
                if (next is not { IsAbsoluteUri: true, IsDefaultPort: true, Scheme: "https", UserInfo: "" } ||
                    next.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                    throw new InvalidDataException("Untrusted update redirect.");
                url = next;
            }
        }
        throw new InvalidDataException("Too many update redirects.");
    }

    private static async Task<byte[]> ReadBounded(HttpContent content, int maximum, CancellationToken token)
    {
        if (content.Headers.ContentLength > maximum) throw new InvalidDataException("Update metadata too large.");
        await using var source = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var result = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await source.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            if (result.Length + read > maximum) throw new InvalidDataException("Update metadata too large.");
            result.Write(buffer, 0, read);
        }
        return result.ToArray();
    }

    public void Dispose() => http.Dispose();
}
