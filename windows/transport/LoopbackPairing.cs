using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace WolfDeck.Transport;

public static class LoopbackPairing
{
    public static WebApplication Create(X509Certificate2 certificate, PairingSession session, PrivateEndpoint? endpoint = null)
    {
        var app = LoopbackProbe.CreateHost(certificate, privateEndpoint: endpoint,
            port: endpoint is null ? 0 : PrivateEndpoint.PairingPort);
        Map(app, session);
        return app;
    }

    internal static void Map(WebApplication app, PairingSession session) =>
        app.MapGet("/v1/pair", context => Handle(context, session));

    public static int Port(WebApplication app)
    {
        var server = app.Services.GetRequiredService<IServer>();
        return new Uri(server.Features.Get<IServerAddressesFeature>()!.Addresses.Single()).Port;
    }

    private static async Task Handle(HttpContext context, PairingSession session)
    {
        if (!LoopbackProbe.AcceptsUpgrade(context))
        {
            context.Response.StatusCode = 400;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync(ProbeProtocol.Subprotocol);
        using var initial = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        initial.CancelAfter(TimeSpan.FromSeconds(5));
        var buffer = new byte[4097];
        PairingPrompt? prompt = null;
        try
        {
            int length = 0;
            ValueWebSocketReceiveResult chunk;
            do
            {
                chunk = await socket.ReceiveAsync(buffer.AsMemory(length), initial.Token);
                if (chunk.MessageType == WebSocketMessageType.Close)
                    return;
                length += chunk.Count;
                if (chunk.MessageType != WebSocketMessageType.Text || length > 4096)
                {
                    await socket.CloseOutputAsync(length > 4096 ? WebSocketCloseStatus.MessageTooBig :
                        WebSocketCloseStatus.InvalidMessageType, "", initial.Token);
                    return;
                }
            } while (!chunk.EndOfMessage);

            prompt = DecodeRequest(buffer.AsMemory(0, length), session);
            CryptographicOperations.ZeroMemory(buffer);
            if (prompt is null)
            {
                await Send(socket, "pair.result", null, new { status = "unavailable" }, initial.Token);
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "", initial.Token);
                return;
            }

            using var pending = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
            var remaining = session.Remaining;
            if (remaining <= TimeSpan.Zero)
                session.Expire();
            else
                pending.CancelAfter(remaining);
            var peer = WatchPeer(socket, session, prompt.AttemptId, pending.Token);
            try
            {
                if (!session.Completion.IsCompleted)
                {
                    await Send(socket, "pair.confirm", prompt.AttemptId, new { code = prompt.Code }, pending.Token);
                    session.Notify(prompt);
                }
                var result = await session.Completion;
                if (socket.State == WebSocketState.Open)
                {
                    // Keep the concurrent reader alive through the close handshake. Cancelling it
                    // immediately can abort TLS before the final pairing response arrives.
                    pending.CancelAfter(TimeSpan.FromSeconds(4));
                    using var response = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                    response.CancelAfter(TimeSpan.FromSeconds(3));
                    await Send(socket, "pair.result", prompt.AttemptId,
                        new { status = result.Status, deviceId = result.DeviceId }, response.Token);
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", response.Token);
                    await peer;
                }
            }
            finally
            {
                pending.Cancel();
                await peer;
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer);
            if (prompt is not null)
                session.Disconnect(prompt.AttemptId, "cancelled");
        }
    }

    private static async Task WatchPeer(WebSocket socket, PairingSession session, Guid attempt, CancellationToken token)
    {
        try { await socket.ReceiveAsync(new byte[1].AsMemory(), token); }
        catch (OperationCanceledException) { session.Expire(); }
        catch (WebSocketException) { }
        finally { session.Disconnect(attempt, "cancelled"); }
    }

    private static PairingPrompt? DecodeRequest(ReadOnlyMemory<byte> request, PairingSession session)
    {
        byte[]? secret = null;
        byte[]? verifier = null;
        try
        {
            using var json = JsonDocument.Parse(request, new JsonDocumentOptions { MaxDepth = 4 });
            var root = json.RootElement;
            if (!HasFields(root, "v", "type", "id", "payload") ||
                root.GetProperty("v").GetRawText() != "1" || root.GetProperty("type").GetString() != "pair.request" ||
                !Guid.TryParseExact(root.GetProperty("id").GetString(), "D", out var id) ||
                root.GetProperty("id").GetString() != id.ToString("D"))
                return null;
            var payload = root.GetProperty("payload");
            if (!HasFields(payload, "secret", "verifier"))
                return null;
            secret = ReadKey(payload.GetProperty("secret").GetString());
            verifier = ReadKey(payload.GetProperty("verifier").GetString());
            return secret is not null && verifier is not null ? session.Reserve(id, secret, verifier) : null;
        }
        catch (JsonException) { return null; }
        catch (InvalidOperationException) { return null; }
        finally
        {
            if (secret is not null) CryptographicOperations.ZeroMemory(secret);
            if (verifier is not null) CryptographicOperations.ZeroMemory(verifier);
        }
    }

    private static bool HasFields(JsonElement element, params string[] fields)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return false;
        var remaining = new HashSet<string>(fields, StringComparer.Ordinal);
        return element.EnumerateObject().All(property => remaining.Remove(property.Name)) && remaining.Count == 0;
    }

    private static byte[]? ReadKey(string? value)
    {
        if (value is not { Length: 43 } ||
            value.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_'))
            return null;
        var key = Convert.FromBase64String(value.Replace('-', '+').Replace('_', '/') + "=");
        if (Convert.ToBase64String(key).TrimEnd('=').Replace('+', '-').Replace('/', '_') == value)
            return key;
        CryptographicOperations.ZeroMemory(key);
        return null;
    }

    private static ValueTask Send(WebSocket socket, string type, Guid? id, object payload, CancellationToken token) =>
        socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { v = 1, type, id, payload }).AsMemory(),
            WebSocketMessageType.Text, true, token);
}
