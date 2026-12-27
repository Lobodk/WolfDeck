using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace WolfDeck;

internal static class WebsiteIcons
{
    private const int PageLimit = 256 * 1024;
    internal const int IconLimit = 512 * 1024;
    private static readonly Regex Link = new(@"<link\b[^>]{0,1600}>", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
    private static readonly Regex Attribute = new("""([\w:-]+)\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s>]+))""",
        RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseProxy = false, UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(3), MaxResponseHeadersLength = 16,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2), MaxConnectionsPerServer = 2,
        ConnectCallback = Connect
    });

    internal static async Task<byte[]?> Fetch(Uri address, CancellationToken token)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(7));
        token = budget.Token;
        if (!Allowed(address)) return null;
        var page = new UriBuilder(address) { Query = "", Fragment = "" }.Uri;
        var html = await Read(page, PageLimit, token, prefix: true);
        var candidates = html is null ? [] : Candidates(html.Value.Address, Encoding.UTF8.GetString(html.Value.Data));
        var scope = html?.Address ?? page;
        foreach (var target in candidates.Append(new Uri(scope, "/favicon.ico")).Distinct().Take(5))
        {
            if (scope.Scheme == "https" && target.Scheme != "https") continue;
            var image = await Read(target, IconLimit, token);
            if (image is { } result && ImageSignature(result.Data)) return result.Data;
        }
        return null;
    }

    internal static Uri[] Candidates(Uri page, string html)
    {
        return Link.Matches(html).Take(256).Select(match =>
        {
            string rel = "", href = "";
            foreach (Match attribute in Attribute.Matches(match.Value))
            {
                var name = attribute.Groups[1].Value;
                var value = attribute.Groups.Values.Skip(2).FirstOrDefault(group => group.Success)?.Value ?? "";
                if (name.Equals("rel", StringComparison.OrdinalIgnoreCase)) rel = value;
                if (name.Equals("href", StringComparison.OrdinalIgnoreCase)) href = WebUtility.HtmlDecode(value);
            }
            if (!rel.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Any(value => value.Equals("icon", StringComparison.OrdinalIgnoreCase) ||
                    value.Equals("apple-touch-icon", StringComparison.OrdinalIgnoreCase))) return null;
            return href.Length > 0 && Uri.TryCreate(page, href, out var address) && Allowed(address) ? address : null;
        }).OfType<Uri>().Distinct().Take(4).ToArray();
    }

    private static async Task<(Uri Address, byte[] Data)?> Read(Uri address, int limit, CancellationToken token, bool prefix = false)
    {
        for (int redirect = 0; redirect <= 3 && Allowed(address); redirect++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.UserAgent.ParseAdd("WolfDeck/1.0");
            try
            {
                using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
                {
                    if (!Uri.TryCreate(address, location, out var next) || address.Scheme == "https" && next.Scheme != "https")
                        return null;
                    address = next;
                    continue;
                }
                if (!response.IsSuccessStatusCode || !prefix && response.Content.Headers.ContentLength > limit ||
                    response.Content.Headers.ContentEncoding.Count > 0) return null;
                await using var stream = await response.Content.ReadAsStreamAsync(token);
                using var data = new MemoryStream();
                byte[] buffer = new byte[8192];
                int count;
                while ((count = await stream.ReadAsync(buffer, token)) > 0)
                {
                    if (data.Length + count > limit)
                    {
                        if (!prefix) return null;
                        data.Write(buffer, 0, limit - (int)data.Length);
                        break;
                    }
                    data.Write(buffer, 0, count);
                }
                return (address, data.ToArray());
            }
            catch (Exception error) when (error is HttpRequestException or IOException) { return null; }
        }
        return null;
    }

    private static bool ImageSignature(byte[] bytes) =>
        bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
        bytes.AsSpan().StartsWith(new byte[] { 0, 0, 1, 0 }) ||
        bytes.AsSpan().StartsWith(new byte[] { 255, 216, 255 }) ||
        bytes.Length >= 12 && bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) && bytes.AsSpan(8, 4).SequenceEqual("WEBP"u8) ||
        BoardAssets.SafeSvg(bytes);

    internal static bool Allowed(Uri address)
    {
        if (!address.IsAbsoluteUri || address.Scheme is not ("http" or "https") || !address.IsDefaultPort ||
            address.UserInfo.Length != 0 || address.AbsoluteUri.Length > 1500) return false;
        if (IPAddress.TryParse(address.DnsSafeHost, out var literal)) return PublicAddress(literal);
        var host = address.IdnHost.TrimEnd('.');
        return address.HostNameType == UriHostNameType.Dns && host.Contains('.') &&
            !new[] { ".local", ".localhost", ".internal", ".home.arpa", ".lan" }
                .Any(tail => host.EndsWith(tail, StringComparison.OrdinalIgnoreCase));
    }

    internal static bool PublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var b = address.GetAddressBytes();
        if (b.Length == 4)
            return b[0] is not (0 or 10 or 127 or >= 224) &&
                !(b[0] == 100 && b[1] is >= 64 and <= 127 || b[0] == 169 && b[1] == 254 ||
                  b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && (b[1] == 168 ||
                    b[1] == 0 && b[2] is 0 or 2 || b[1] == 88 && b[2] == 99) ||
                  b[0] == 198 && (b[1] is 18 or 19 || b[1] == 51 && b[2] == 100) ||
                  b[0] == 203 && b[1] == 0 && b[2] == 113);
        return (b[0] & 0xE0) == 0x20 && address.ScopeId == 0 &&
            !(b[0] == 0x20 && (b[1] == 2 || b[1] == 1 && (b[2] < 2 || b[2] == 0x0d && b[3] == 0xb8)) ||
                b[0] == 0x3f && b[1] == 0xff);
    }

    private static async ValueTask<Stream> Connect(SocketsHttpConnectionContext context, CancellationToken token)
    {
        var destination = context.DnsEndPoint;
        var addresses = IPAddress.TryParse(destination.Host, out var literal)
            ? [literal] : await Dns.GetHostAddressesAsync(destination.Host, token);
        if (addresses.Length == 0 || addresses.Any(address => !PublicAddress(address)))
            throw new HttpRequestException("The icon server must resolve exclusively to public addresses.");
        foreach (var address in addresses.OrderBy(address => address.AddressFamily != AddressFamily.InterNetwork))
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, destination.Port), token);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException) { socket.Dispose(); }
            catch { socket.Dispose(); throw; }
        }
        throw new HttpRequestException("The icon server is unavailable.");
    }
}
