using System.Net;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using WolfDeck.Identity;
using WolfDeck.Transport;

internal static class SessionChecks
{
    internal static async Task Run(TlsIdentity identity, string directory,
        Func<X509Certificate2, IPAddress, HttpMessageInvoker> http, string[] java, CancellationToken token)
    {
        var path = Path.Combine(directory, "sessions");
        var store = new PairedDeviceStore(path);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var expired = Guid.NewGuid();
        var a = RandomNumberGenerator.GetBytes(32);
        var b = RandomNumberGenerator.GetBytes(32);
        store.Register(first, SHA256.HashData(a));
        store.Register(second, SHA256.HashData(b));
        new PairedDeviceStore(path, new OldClock()).Register(expired, SHA256.HashData(a));
        store = new PairedDeviceStore(path);
        long clock = 0;
        var sessions = new DeviceSessions(store.Authenticate, store.Active, () => Interlocked.Read(ref clock));
        await using var host = sessions.Create(identity.Server);
        await host.StartAsync(token);
        var bound = host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        var uri = new UriBuilder(bound) { Scheme = "wss", Host = identity.ServerName, Path = "/v1/session" }.Uri;
        using var trusted = http(identity.Authority, IPAddress.Loopback);
        await Reject(first, b);
        await Reject(expired, a);
        if (java.Length == 3)
        {
            await CheckJava(a, true);
            await CheckJava(b, false);
            Console.WriteLine("PASS Java client with a bound socket: accepted persistent credential and rejected incorrect credential");
        }
        using var primary = await Open(first, a);
        using var other = await Open(second, b);
        Guid primaryId = await Welcome(primary);
        Guid otherId = await Welcome(other);
        var operation = Guid.NewGuid();
        Require((await Request(primary, primaryId, 1, "sim.hold", operation)).Held, "hold absent");
        Require(!(await Request(other, otherId, 1, "session.ping")).Held, "hold leaked to another device");
        Interlocked.Exchange(ref clock, 3100);
        Require(!(await Request(primary, primaryId, 2, "sim.renew")).Held, "expired hold renewed");
        Require((await Request(primary, primaryId, 3, "sim.hold", operation)).Status == "duplicate", "operation re-executed");
        Require((await Request(other, otherId, 2, "sim.hold", operation)).Held, "deduplication leaked across devices");

        using var reopened = await Open(first, a);
        Guid nextId = await Welcome(reopened);
        Require(nextId != primaryId, "session not rotated");
        Require((await Request(reopened, nextId, 1, "sim.hold", operation)).Status == "duplicate", "deduplication lost on reconnect");
        Require(!(await Request(reopened, nextId, 2, "session.ping")).Held, "hold restored on reconnect");
        await Send(reopened, nextId, 2, "session.ping", null);
        var closed = await reopened.ReceiveAsync(new byte[64].AsMemory(), token);
        Require(closed.MessageType == WebSocketMessageType.Close &&
            reopened.CloseStatus == WebSocketCloseStatus.PolicyViolation, "repeated sequence accepted");

        Require(sessions.Revoke(second, store.Revoke), "device not revoked");
        await Reject(second, b);
        Require(!new PairedDeviceStore(path).Active(second), "revocation did not persist");
        Require(new PairedDeviceStore(path).Active(first), "revoked unrelated device");
        using (var burst = await Open(first, a))
        {
            var burstId = await Welcome(burst);
            for (int i = 1; i <= 60; i++) await Request(burst, burstId, i, "session.ping");
            await Send(burst, burstId, 61, "session.ping", null);
            var limited = await burst.ReceiveAsync(new byte[64].AsMemory(), token);
            Require(limited.MessageType == WebSocketMessageType.Close &&
                burst.CloseStatus == WebSocketCloseStatus.PolicyViolation, "rate limit not enforced");
        }
        var available = true;
        var endpoint = new PrivateEndpoint(IPAddress.Parse("192.168.10.3"), 24, () => available);
        Require(endpoint.Allows(endpoint.Address, IPAddress.Parse("192.168.10.4")) &&
            !endpoint.Allows(endpoint.Address, IPAddress.Parse("192.168.11.4")) &&
            !endpoint.Allows(endpoint.Address, IPAddress.Parse("192.168.10.255")), "subnet filter failed");
        available = false;
        Require(!endpoint.Allows(endpoint.Address, IPAddress.Parse("192.168.10.4")), "inactive profile accepted");
        Require(endpoint.SameSubnet(new PrivateEndpoint(IPAddress.Parse("192.168.10.7"), 24, () => true)) &&
            !endpoint.SameSubnet(new PrivateEndpoint(IPAddress.Parse("192.168.11.7"), 24, () => true)), "DHCP scope mismatch");
        Console.WriteLine($"Windows private profiles matched to eligible interfaces: {WolfDeck.WindowsLan.Choices().Count}");
        Console.WriteLine("PASS persistent authentication, expired/incorrect/revoked tokens, two simultaneous clients, session replacement, deduplication, rate limit, simulated lease expiry and private subnet policy");

        async Task CheckJava(byte[] key, bool accept)
        {
            var start = new ProcessStartInfo(java[0]) { UseShellExecute = false, RedirectStandardInput = true };
            foreach (var arg in new[] { "-cp", java[1],
                Path.Combine(Path.GetDirectoryName(java[2])!, "SessionAuthCheck.java"),
                uri.Host, uri.Port.ToString(), first.ToString(), Convert.ToBase64String(identity.Authority.RawData),
                accept.ToString() })
                start.ArgumentList.Add(arg);
            using var child = Process.Start(start) ?? throw new InvalidOperationException("Java session test failed to start.");
            await child.StandardInput.WriteLineAsync(Encode(key));
            child.StandardInput.Close();
            await child.WaitForExitAsync(token);
            Require(child.ExitCode == 0, "Java session test failed");
        }

        async Task<ClientWebSocket> Open(Guid device, byte[] bearer)
        {
            var socket = new ClientWebSocket();
            socket.Options.AddSubProtocol("wolfdeck.v1");
            socket.Options.SetRequestHeader("X-WolfDeck-Device", device.ToString());
            socket.Options.SetRequestHeader("Authorization", "Bearer " + Encode(bearer));
            try { await socket.ConnectAsync(uri, trusted, token); return socket; }
            catch { socket.Dispose(); throw; }
        }

        async Task Reject(Guid device, byte[] bearer)
        {
            try { using var denied = await Open(device, bearer); }
            catch (WebSocketException error) when (error.Message.Contains("401", StringComparison.Ordinal)) { return; }
            throw new InvalidOperationException("Unauthorized credential accepted.");
        }

        async Task<Guid> Welcome(ClientWebSocket socket)
        {
            using var json = await Read(socket);
            Require(json.RootElement.GetProperty("type").GetString() == "session.ready", "welcome missing");
            return json.RootElement.GetProperty("sessionId").GetGuid();
        }

        async Task<(string? Status, bool Held)> Request(ClientWebSocket socket, Guid session, long seq, string type, Guid? op = null)
        {
            var id = await Send(socket, session, seq, type, op);
            using var json = await Read(socket);
            Require(json.RootElement.GetProperty("id").GetGuid() == id, "confirmation correlation failed");
            var payload = json.RootElement.GetProperty("payload");
            return (payload.GetProperty("status").GetString(), payload.GetProperty("held").GetBoolean());
        }

        async Task<Guid> Send(ClientWebSocket socket, Guid session, long seq, string type, Guid? op)
        {
            var id = Guid.NewGuid();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new { v = 1, type, id, sessionId = session, seq,
                operationId = op, payload = new { } });
            await socket.SendAsync(bytes.AsMemory(), WebSocketMessageType.Text, true, token);
            return id;
        }

        async Task<JsonDocument> Read(ClientWebSocket socket)
        {
            var bytes = new byte[4096];
            var result = await socket.ReceiveAsync(bytes.AsMemory(), token);
            Require(result.EndOfMessage && result.MessageType == WebSocketMessageType.Text, "expected session response");
            return JsonDocument.Parse(bytes.AsMemory(0, result.Count));
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static string Encode(byte[] bearer) =>
        Convert.ToBase64String(bearer).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed class OldClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddDays(-181);
    }
}
