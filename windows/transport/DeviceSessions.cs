using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace WolfDeck.Transport;

public sealed class DeviceSessions(Func<Guid, byte[], bool> authenticate, Func<Guid, bool> active,
    Func<long>? monotonicMilliseconds = null,
    Func<Guid, string, JsonElement, CancellationToken, Task<object>>? board = null,
    Func<Guid, string, string?>? resource = null)
{
    private readonly Func<long> ticks = monotonicMilliseconds ?? (() => Environment.TickCount64);
    private readonly SemaphoreSlim downloads = new(4, 4);
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);
    public WebApplication Create(System.Security.Cryptography.X509Certificates.X509Certificate2 certificate,
        PrivateEndpoint? endpoint = null)
    {
        var app = LoopbackProbe.CreateHost(certificate, privateEndpoint: endpoint,
            port: endpoint is null ? 0 : PrivateEndpoint.SessionPort);
        Map(app, context => endpoint is null ||
            endpoint.Allows(context.Connection.LocalIpAddress, context.Connection.RemoteIpAddress));
        return app;
    }
    private readonly ConcurrentDictionary<Guid, Slot> devices = new();
    private sealed class Slot
    {
        internal readonly object Gate = new();
        internal readonly Dictionary<Guid, (string Type, long Time)> Operations = new();
        internal CancellationTokenSource? Connection;
        internal long HeldUntil;
    }

    public bool IsConnected(Guid id)
    {
        if (!devices.TryGetValue(id, out var slot)) return false;
        lock (slot.Gate) return slot.Connection is { IsCancellationRequested: false };
    }

    public bool Revoke(Guid id, Func<Guid, bool> revoke)
    {
        var slot = devices.GetOrAdd(id, _ => new Slot());
        lock (slot.Gate)
        {
            if (!revoke(id)) return false;
            slot.HeldUntil = 0;
            slot.Connection?.Cancel();
            return true;
        }
    }

    public void Map(WebApplication app, Func<HttpContext, bool> allowed)
    {
        app.MapGet("/v1/session", context => Handle(context, allowed));
        if (resource is not null)
            app.MapGet("/v1/assets/{asset}", context => SendAsset(context, allowed));
    }

    private async Task SendAsset(HttpContext context, Func<HttpContext, bool> allowed)
    {
        if (!allowed(context) || context.Request.Headers.ContainsKey("Origin"))
        {
            context.Response.StatusCode = 403;
            return;
        }
        if (!Guid.TryParseExact(context.Request.Headers["X-WolfDeck-Device"].ToString(), "D", out var id) ||
            !Authenticate(id, context.Request.Headers.Authorization.ToString()))
        {
            context.Response.StatusCode = 401;
            return;
        }
        if (!await downloads.WaitAsync(0, context.RequestAborted))
        {
            context.Response.StatusCode = 429;
            return;
        }
        try
        {
            if (context.Request.RouteValues["asset"] is not string key || resource?.Invoke(id, key) is not string path)
            {
                context.Response.StatusCode = 404;
                return;
            }
            await using var stream = File.OpenRead(path);
            if (stream.Length is <= 0 or > 8 * 1024 * 1024)
            {
                context.Response.StatusCode = 413;
                return;
            }
            context.Response.ContentType = "application/octet-stream";
            context.Response.ContentLength = stream.Length;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var chunk = new byte[128 * 1024];
            int count;
            while ((count = await stream.ReadAsync(chunk, timeout.Token)) > 0)
            {
                if (!allowed(context) || !active(id)) { context.Abort(); return; }
                await context.Response.Body.WriteAsync(chunk.AsMemory(0, count), timeout.Token);
            }
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or UnauthorizedAccessException)
        {
            context.Abort();
        }
        finally { downloads.Release(); }
    }

    private async Task Handle(HttpContext context, Func<HttpContext, bool> allowed)
    {
        if (!allowed(context) || !LoopbackProbe.AcceptsUpgrade(context))
        {
            context.Response.StatusCode = 403;
            return;
        }
        if (!Guid.TryParseExact(context.Request.Headers["X-WolfDeck-Device"].ToString(), "D", out var id) ||
            !Authenticate(id, context.Request.Headers.Authorization.ToString()))
        {
            context.Response.StatusCode = 401;
            return;
        }

        var slot = devices.GetOrAdd(id, _ => new Slot());
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        lock (slot.Gate)
        {
            slot.Connection?.Cancel();
            slot.Connection = lifetime;
            slot.HeldUntil = 0;
        }
        var session = Guid.NewGuid();
        try
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync(ProbeProtocol.Subprotocol);
            await Send(socket, "session.ready", session, 1, null, new { held = false, board = board is not null }, lifetime.Token);
            var buffer = new byte[ProbeProtocol.MaxRequestBytes + 1];
            long clientSequence = 0, serverSequence = 1;
            double budget = 60;
            long last = ticks();
            while (!lifetime.IsCancellationRequested)
            {
                using var receive = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                receive.CancelAfter(TimeSpan.FromSeconds(10));
                var (length, kind) = await Receive(socket, buffer, receive.Token);
                if (kind == WebSocketMessageType.Close)
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", receive.Token);
                    break;
                }
                if (kind != WebSocketMessageType.Text || length == buffer.Length)
                {
                    await socket.CloseOutputAsync(length == buffer.Length ? WebSocketCloseStatus.MessageTooBig :
                        WebSocketCloseStatus.InvalidMessageType, "", receive.Token);
                    break;
                }
                var now = ticks();
                budget = Math.Min(60, budget + (now - last) * 0.03);
                last = now;
                if (--budget < 0 || !allowed(context) ||
                    !TryRequest(buffer.AsMemory(0, length), session, clientSequence + 1, out var request))
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, "", receive.Token);
                    break;
                }
                clientSequence++;
                object? result;
                lock (slot.Gate)
                {
                    if (!active(id)) break;
                    result = Apply(slot, lifetime, request, now);
                }
                if (result is null)
                    result = board is null ? new { status = "unavailable" } :
                        await board(id, request.Type, request.Payload,
                            request.Type == "board.key" ? lifetime.Token : receive.Token);
                await Send(socket, "session.ack", session, ++serverSequence, request.Id, result, receive.Token);
            }
        }
        catch (Exception error) when (error is WebSocketException or OperationCanceledException or IOException
            or UnauthorizedAccessException or CryptographicException or InvalidDataException)
        {
            context.Abort();
        }
        finally
        {
            lifetime.Cancel();
            lock (slot.Gate)
            {
                if (slot.Connection == lifetime)
                {
                    slot.HeldUntil = 0;
                    slot.Connection = null;
                }
            }
        }
    }

    private bool Authenticate(Guid id, string header)
    {
        if (!header.StartsWith("Bearer ", StringComparison.Ordinal) || header.Length != 50) return false;
        byte[]? token = null;
        try
        {
            token = Convert.FromBase64String(header[7..].Replace('-', '+').Replace('_', '/') + "=");
            return authenticate(id, token);
        }
        catch (Exception error) when (error is FormatException or IOException or UnauthorizedAccessException
            or CryptographicException or InvalidDataException)
        {
            return false;
        }
        finally
        {
            if (token is not null) CryptographicOperations.ZeroMemory(token);
        }
    }

    private static object? Apply(Slot slot, CancellationTokenSource connection, Request request, long now)
    {
            if (slot.Connection != connection || connection.IsCancellationRequested)
                return new { status = "stale", held = false };
            foreach (var old in slot.Operations.Where(item => now - item.Value.Time >= 120_000).Select(item => item.Key).ToArray())
                slot.Operations.Remove(old);
            if (slot.HeldUntil <= now) slot.HeldUntil = 0;
            if (request.Operation is Guid operation)
            {
                var fingerprint = request.Type + request.Payload.GetRawText();
                if (slot.Operations.TryGetValue(operation, out var prior))
                    return new { status = prior.Type == fingerprint ? "duplicate" : "conflict", held = slot.HeldUntil != 0 };
                if (slot.Operations.Count >= 4096) return new { status = "busy", held = slot.HeldUntil != 0 };
                slot.Operations.Add(operation, (fingerprint, now));
            }
            if (request.Type.StartsWith("board.", StringComparison.Ordinal)) return null;
            if (request.Type is "sim.hold" || (request.Type == "sim.renew" && slot.HeldUntil != 0))
                slot.HeldUntil = now + 3000;
            if (request.Type == "sim.release") slot.HeldUntil = 0;
            return new { status = "ok", held = slot.HeldUntil != 0 };
    }

    private sealed record Request(Guid Id, string Type, Guid? Operation, JsonElement Payload);

    private static bool TryRequest(ReadOnlyMemory<byte> bytes, Guid session, long next, out Request request)
    {
        request = null!;
        try
        {
            using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 4 });
            var root = doc.RootElement;
            var fields = root.EnumerateObject().Select(x => x.Name).ToArray();
            if (fields.Length != 7 || fields.Distinct().Count() != 7 ||
                root.GetProperty("v").GetRawText() != "1" || root.GetProperty("sessionId").GetGuid() != session ||
                root.GetProperty("seq").GetInt64() != next)
                return false;
            var type = root.GetProperty("type").GetString();
            var id = root.GetProperty("id").GetGuid();
            var operation = root.GetProperty("operationId");
            var payload = root.GetProperty("payload");
            if (id == Guid.Empty || payload.ValueKind != JsonValueKind.Object) return false;
            Guid? op = operation.ValueKind == JsonValueKind.Null ? null : operation.GetGuid();
            bool needsOperation = type is "sim.pulse" or "sim.hold" or "sim.release" or "board.press" or "board.navigate" or "board.select" ||
                type == "board.key" && (payload.GetProperty("phase").GetString() is "start" or "end");
            if (type is not ("session.ping" or "sim.pulse" or "sim.hold" or "sim.renew" or "sim.release" or "board.get" or "board.press" or "board.navigate" or "board.select" or "board.key") ||
                needsOperation != (op is not null) || op == Guid.Empty)
                return false;
            var names = payload.EnumerateObject().Select(x => x.Name).Order(StringComparer.Ordinal).ToArray();
            if (type == "board.get")
            {
                if (!names.SequenceEqual(["revision"]) || payload.GetProperty("revision").GetString() is not { Length: <= 64 })
                    return false;
            }
            else if (type == "board.navigate")
            {
                if (!names.SequenceEqual(["direction", "revision"]) || payload.GetProperty("direction").GetString() is not ("previous" or "next") ||
                    payload.GetProperty("revision").GetString() is not { Length: <= 64 }) return false;
            }
            else if (type == "board.select")
            {
                if (!names.SequenceEqual(["kind", "revision", "value"]) ||
                    payload.GetProperty("revision").GetString() is not { Length: <= 64 }) return false;
                string? value = payload.GetProperty("value").GetString();
                if (payload.GetProperty("kind").GetString() switch
                    {
                        "profile" => value is not { Length: 36 } || !Guid.TryParseExact(value, "D", out var selected) || selected == Guid.Empty,
                        "mode" => value is not ("classic" or "cabin"),
                        _ => true
                    }) return false;
            }
            else if (type == "board.press")
            {
                if (!names.SequenceEqual(["button", "gesture", "revision"]) || payload.GetProperty("button").GetGuid() == Guid.Empty ||
                    payload.GetProperty("gesture").GetString() is not ("tap" or "hold") ||
                    payload.GetProperty("revision").GetString() is not { Length: <= 64 }) return false;
            }
            else if (type == "board.key")
            {
                if (!names.SequenceEqual(["button", "phase", "revision", "touch"]) ||
                    payload.GetProperty("button").GetGuid() == Guid.Empty ||
                    payload.GetProperty("touch").GetGuid() == Guid.Empty ||
                    payload.GetProperty("phase").GetString() is not ("start" or "renew" or "end") ||
                    payload.GetProperty("revision").GetString() is not { Length: <= 64 }) return false;
            }
            else if (names.Length != 0) return false;
            request = new(id, type, op, payload.Clone());
            return true;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
        {
            return false;
        }
    }

    private static async Task<(int Length, WebSocketMessageType Kind)> Receive(WebSocket socket, byte[] buffer, CancellationToken token)
    {
        var length = 0;
        ValueWebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer.AsMemory(length), token);
            length += result.Count;
        } while (result.MessageType == WebSocketMessageType.Text && !result.EndOfMessage && length < buffer.Length);
        return (length, result.MessageType);
    }

    private static ValueTask Send(WebSocket socket, string type, Guid sessionId, long seq, Guid? id, object payload,
        CancellationToken token) => socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(
        new { v = 1, type, sessionId, seq, id, payload }, Wire).AsMemory(), WebSocketMessageType.Text, true, token);
}
