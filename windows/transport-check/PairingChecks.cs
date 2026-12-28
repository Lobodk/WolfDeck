using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using WolfDeck.Identity;
using WolfDeck.Transport;

internal static class PairingChecks
{
    internal static async Task Run(IdentityChecks identities, string[] java,
        Func<X509Certificate2, IPAddress, HttpMessageInvoker> http, CancellationToken token)
    {
        var identity = identities.Renewed;
        using var trusted = http(identity.Authority, IPAddress.Loopback);
        using var wrong = http(identities.OtherInstallation.Authority, IPAddress.Loopback);
        var clock = new TestClock();
        int registrations = 0;
        var devices = new PairedDeviceStore(identities.DeviceDirectory);
        void Register(Guid device, byte[] verifier)
        {
            devices.Register(device, verifier);
            registrations++;
        }

        foreach (var scenario in new[] { "approve", "reject", "expire", "rate", "disconnect", "second" })
        {
            using var session = new PairingSession(Register, clock);
            await using var host = LoopbackPairing.Create(identity.Server, session);
            await host.StartAsync(token);
            int port = LoopbackPairing.Port(host);
            var qr = session.CreateQr(identity.ServerName, port, identity.Authority.RawData);
            Require(qr.Modules <= 105 && qr.PayloadBytes <= 900, "QR exceeds the diagnostic density budget");
            string[] invitation = (await Decode(java, qr.Png, token)).Split('.');
            Require(invitation.Length == 7 && invitation[2] == port.ToString(), "QR did not round-trip");
            var uri = new Uri($"wss://{identity.ServerName}:{port}/v1/pair");

            if (scenario == "approve")
            {
                try
                {
                    using var forbidden = await Connect(uri, wrong, token);
                    throw new InvalidOperationException("Pairing accepted the wrong CA");
                }
                catch (WebSocketException error) when (error.InnerException?.GetBaseException() is AuthenticationException) { }

                try
                {
                    using var forbidden = await Connect(
                        new UriBuilder(uri) { Host = identities.OtherInstallation.ServerName }.Uri, trusted, token);
                    throw new InvalidOperationException("Pairing accepted the wrong server name");
                }
                catch (WebSocketException error) when (error.InnerException?.GetBaseException() is AuthenticationException) { }
                using var tampered = await Connect(uri, trusted, token);
                var invalid = invitation.ToArray();
                invalid[5] = Encode(RandomNumberGenerator.GetBytes(32));
                await Request(tampered, invalid, token);
                Require(await Status(tampered, token) == "unavailable", "Tampered secret accepted");
            }

            if (scenario == "rate")
            {
                var invalid = invitation.ToArray();
                invalid[5] = Encode(RandomNumberGenerator.GetBytes(32));
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    using var denied = await Connect(uri, trusted, token);
                    await Request(denied, invalid, token);
                    Require(await Status(denied, token) == "unavailable", "Bad request was accepted");
                }
            }

            if (scenario == "expire")
                clock.Elapsed += TimeSpan.FromSeconds(121);
            using var client = await Connect(uri, trusted, token);
            var confirmation = new TaskCompletionSource<PairingPrompt>(TaskCreationOptions.RunContinuationsAsynchronously);
            session.ConfirmationRequested += value => confirmation.TrySetResult(value);
            await Request(client, invitation, token);
            if (scenario is "expire" or "rate")
            {
                Require(await Status(client, token) == "unavailable", "Unavailable invitation accepted");
            }
            else
            {
                using var response = await Read(client, token);
                var prompt = await confirmation.Task.WaitAsync(token);
                Require(response.RootElement.GetProperty("type").GetString() == "pair.confirm" &&
                    response.RootElement.GetProperty("id").GetGuid() == prompt.AttemptId &&
                    response.RootElement.GetProperty("payload").GetProperty("code").GetString() == prompt.Code &&
                    prompt.Code.Length == 6, "Verification code mismatch");
                Require(!session.Decide(Guid.NewGuid(), true), "Unrelated approval accepted");
                if (scenario == "disconnect")
                {
                    await client.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", token);
                    Require((await session.Completion.WaitAsync(token)).Status == "cancelled" &&
                        !session.Decide(prompt.AttemptId, true), "Disconnected attempt can still be approved");
                }
                else
                {
                    using var rival = await Connect(uri, trusted, token);
                    await Request(rival, invitation, token);
                    Require(await Status(rival, token) == "unavailable", "Concurrent reservation accepted");
                    bool approved = scenario != "reject";
                    Require(session.Decide(prompt.AttemptId, approved), "Local decision failed");
                    Require(await Status(client, token) == (approved ? "approved" : "rejected"), "Unexpected decision");
                }

                using var replay = await Connect(uri, trusted, token);
                await Request(replay, invitation, token);
                Require(await Status(replay, token) == "unavailable", "Invitation replay accepted");
            }
            Console.WriteLine($"PASS pairing {scenario} (QR {qr.PayloadBytes} bytes, {qr.Modules} modules)");
        }
        Require(registrations == 2 && Directory.GetFiles(identities.DeviceDirectory, "*.dpapi").Length == 2,
            "Expected two independent protected registrations and none for other attempts");
        using var lanInvitation = new PairingSession(Register);
        var simulatedEndpoint = new PrivateEndpoint(IPAddress.Parse("192.168.10.3"), 24, () => true);
        var lanQr = lanInvitation.CreateQr(identity.ServerName, PrivateEndpoint.PairingPort,
            identity.Authority.RawData, simulatedEndpoint);
        var decoded = await Decode(java, lanQr.Png, token);
        Require(decoded.StartsWith("WD3:", StringComparison.Ordinal) && lanQr.Modules <= 93,
            "Compact LAN QR format or density budget mismatch");
        var oldLan = lanInvitation.CreateQr(identity.ServerName, PrivateEndpoint.PairingPort,
            identity.Authority.RawData, simulatedEndpoint, legacyLan: true);
        Require((await Decode(java, oldLan.Png, token)).StartsWith("WD2.", StringComparison.Ordinal),
            "Legacy LAN QR compatibility failed");
        Console.WriteLine($"PASS LAN QR digital round trip ({lanQr.PayloadBytes} bytes, {lanQr.Modules} modules)");
    }

    private static string Encode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal static async Task<string> Decode(string[] java, byte[] png, CancellationToken token, string? argument = null)
    {
        var start = new ProcessStartInfo(java[0])
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in new[] { "-cp", java[1], Path.Combine(Path.GetDirectoryName(java[2])!, "PairingQrCheck.java") })
            start.ArgumentList.Add(arg);
        if (argument is not null) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("ZXing test could not start");
        var output = process.StandardOutput.ReadToEndAsync(token);
        var error = process.StandardError.ReadToEndAsync(token);
        await process.StandardInput.BaseStream.WriteAsync(png, token);
        process.StandardInput.Close();
        await process.WaitForExitAsync(token);
        if (process.ExitCode != 0)
        {
            // Report only the error class, never decoder output.
            var line = (await error).Split('\n')[0].Split(':')[0];
            throw new InvalidOperationException($"ZXing failed to decode and validate the PNG ({line}).");
        }
        return await output;
    }

    private static async Task<ClientWebSocket> Connect(Uri uri, HttpMessageInvoker http, CancellationToken token)
    {
        var socket = new ClientWebSocket();
        socket.Options.AddSubProtocol("wolfdeck.v1");
        try { await socket.ConnectAsync(uri, http, token); return socket; }
        catch { socket.Dispose(); throw; }
    }

    private static ValueTask Request(ClientWebSocket socket, string[] invitation, CancellationToken token)
    {
        var id = Guid.ParseExact(invitation[4], "N");
        var verifier = Encode(SHA256.HashData(RandomNumberGenerator.GetBytes(32)));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(
            new { v = 1, type = "pair.request", id, payload = new { secret = invitation[5], verifier } });
        return socket.SendAsync(bytes.AsMemory(), WebSocketMessageType.Text, true, token);
    }

    private static async Task<JsonDocument> Read(ClientWebSocket socket, CancellationToken token)
    {
        var bytes = new byte[4096];
        var result = await socket.ReceiveAsync(bytes.AsMemory(), token);
        Require(result.EndOfMessage && result.MessageType == WebSocketMessageType.Text, "Expected pairing response");
        return JsonDocument.Parse(bytes.AsMemory(0, result.Count));
    }

    private static async Task<string?> Status(ClientWebSocket socket, CancellationToken token)
    {
        using var response = await Read(socket, token);
        var status = response.RootElement.GetProperty("payload").GetProperty("status").GetString();
        var close = await socket.ReceiveAsync(new byte[64].AsMemory(), token);
        Require(close.MessageType == WebSocketMessageType.Close, "Expected close after the pairing result");
        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", token);
        return status;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class TestClock : TimeProvider
    {
        public TimeSpan Elapsed { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Elapsed.Ticks;
    }
}
