using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using WolfDeck;
using WolfDeck.Identity;
using WolfDeck.Transport;

internal static class LanProfileChecks
{
    internal static async Task Run(bool isPublic, IdentityChecks identities, string[] java,
        Func<X509Certificate2, IPAddress, HttpMessageInvoker> http, CancellationToken token)
    {
        var identity = identities.Renewed;
        var live = isPublic ? null : WindowsLan.Choices().FirstOrDefault(c => !c.Public && c.Endpoint.IsAvailable);
        var reference = live ?? new WindowsLan.Choice("Fixture", "Fixture", Guid.NewGuid(), Guid.NewGuid(), isPublic,
            true, new(IPAddress.Parse("192.168.10.3"), 24, () => true));
        var settings = new LanApprovalStore(Path.Combine(identities.BoardDirectory, "approval"));
        settings.Save(reference.Approval);
        var approved = settings.Load()!;
        var current = reference;
        var endpoint = new PrivateEndpoint(reference.Endpoint.Address, reference.Endpoint.Prefix,
            () => WindowsLan.Matches(approved, current) && reference.Endpoint.IsAvailable);
        Require(endpoint.IsAvailable &&
            !WindowsLan.Matches(approved, reference with { Public = !reference.Public }) &&
            !WindowsLan.Matches(approved, reference with { Network = Guid.NewGuid() }), "Unauthorised network matched");
        var newIp = reference.Approval.Address == "192.168.10.3" ? IPAddress.Parse("192.168.10.4") : reference.Endpoint.Address;
        Require(WindowsLan.Matches(approved, reference with { Endpoint = new(newIp, endpoint.Prefix, () => true) }),
            "Same subnet rejected after DHCP");

        var devices = new PairedDeviceStore(identities.DeviceDirectory);
        using var pairing = new PairingSession(devices.Register);
        await using var pairHost = LoopbackProbe.CreateHost(identity.Server,
            privateEndpoint: live is null ? null : endpoint, port: PrivateEndpoint.PairingPort);
        LoopbackPairing.Map(pairHost, pairing);
        var sessions = new DeviceSessions(devices.Authenticate, devices.Active);
        await using var sessionHost = LoopbackProbe.CreateHost(identity.Server, privateEndpoint: live is null ? null : endpoint);
        sessions.Map(sessionHost, context => live is null ? endpoint.IsAvailable
            : endpoint.Allows(context.Connection.LocalIpAddress, context.Connection.RemoteIpAddress));
        await pairHost.StartAsync(token);
        await sessionHost.StartAsync(token);

        var invitation = pairing.CreateQr(identity.ServerName, LoopbackPairing.Port(pairHost), identity.Authority.RawData, endpoint);
        var fields = (await PairingChecks.Decode(java, invitation.Png, token, "fields")).Split('\n').Select(x => x.Trim()).ToArray();
        Require(fields is [_, _, _, "47440", _] && fields[2] == endpoint.Address.ToString() &&
            fields[4] == identity.ServerName, "LAN QR validation failed");
        var bearer = RandomNumberGenerator.GetBytes(32);
        using var trusted = http(identity.Authority, live is null ? IPAddress.Loopback : endpoint.Address);
        using var pairingClient = Socket();
        await pairingClient.ConnectAsync(Uri(pairHost, "/v1/pair"), trusted, token);
        var confirmation = new TaskCompletionSource<PairingPrompt>(TaskCreationOptions.RunContinuationsAsynchronously);
        pairing.ConfirmationRequested += prompt => confirmation.TrySetResult(prompt);
        await Send(pairingClient, new { v = 1, type = "pair.request", id = Guid.Parse(fields[0]),
            payload = new { secret = fields[1], verifier = Encode(SHA256.HashData(bearer)) } });
        var prompt = await confirmation.Task.WaitAsync(token);
        var preview = await Receive(pairingClient);
        Require(preview.GetProperty("id").GetGuid() == prompt.AttemptId &&
            preview.GetProperty("payload").GetProperty("code").GetString() == prompt.Code &&
            pairing.Decide(prompt.AttemptId, true), "Local confirmation failed");
        var result = (await Receive(pairingClient)).GetProperty("payload");
        Require(result.GetProperty("status").GetString() == "approved", "Pairing failed");
        Guid device = result.GetProperty("deviceId").GetGuid();
        var sessionUri = Uri(sessionHost, "/v1/session");
        await Reject(Guid.NewGuid(), "401");
        using var accepted = await Open(device);
        Guid session = (await Receive(accepted)).GetProperty("sessionId").GetGuid();
        await Pulse(1);
        var response = await Receive(accepted);
        Require(response.GetProperty("payload").GetProperty("status").GetString() == "ok", "Simulation failed");
        current = reference with { Network = Guid.NewGuid() };
        Require(!endpoint.IsAvailable, "Connected to an unapproved network");
        await Pulse(2);
        var close = await accepted.ReceiveAsync(new byte[64].AsMemory(), token);
        Require(close.MessageType == WebSocketMessageType.Close, "Session stayed active after network change");
        await Reject(device, "403");
        Console.WriteLine($"PASS {(isPublic ? "Public" : "Private")}: QR, local confirmation, WSS, simulated action, " +
            $"unauthorized device and network switch ({(live is null ? "loopback with simulated NLM" : "real Windows interface, same-PC client")})");

        Uri Uri(Microsoft.AspNetCore.Builder.WebApplication host, string path) =>
            new($"wss://{identity.ServerName}:{LoopbackPairing.Port(host)}{path}");
        ValueTask Pulse(int seq) => Send(accepted, new { v = 1, type = "sim.pulse", id = Guid.NewGuid(), seq,
            sessionId = session, operationId = Guid.NewGuid(), payload = new { } });
        async Task<ClientWebSocket> Open(Guid id)
        {
            var socket = Socket();
            socket.Options.SetRequestHeader("X-WolfDeck-Device", id.ToString());
            socket.Options.SetRequestHeader("Authorization", "Bearer " + Encode(bearer));
            try { await socket.ConnectAsync(sessionUri, trusted, token); return socket; }
            catch { socket.Dispose(); throw; }
        }
        async Task Reject(Guid id, string status)
        {
            try { using var denied = await Open(id); }
            catch (WebSocketException error) when (error.Message.Contains(status, StringComparison.Ordinal)) { return; }
            throw new InvalidOperationException("Expected a denied device or network.");
        }
        ValueTask Send(ClientWebSocket socket, object value) => socket.SendAsync(
            JsonSerializer.SerializeToUtf8Bytes(value).AsMemory(), WebSocketMessageType.Text, true, token);
        async Task<JsonElement> Receive(ClientWebSocket socket)
        {
            var buffer = new byte[4096];
            var response = await socket.ReceiveAsync(buffer.AsMemory(), token);
            Require(response.MessageType == WebSocketMessageType.Text && response.EndOfMessage, "Expected message");
            using var json = JsonDocument.Parse(buffer.AsMemory(0, response.Count));
            return json.RootElement.Clone();
        }
    }

    private static ClientWebSocket Socket()
    {
        var socket = new ClientWebSocket();
        socket.Options.AddSubProtocol("wolfdeck.v1");
        return socket;
    }

    private static string Encode(byte[] value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
