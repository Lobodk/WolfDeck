using System.Net;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace WolfDeck.Transport;

public static class LoopbackProbe
{
    public static WebApplication Create(X509Certificate2 certificate, IPAddress? bindAddress = null)
    {
        var app = CreateHost(certificate, bindAddress);
        app.MapGet("/v1/probe", HandleAsync);
        return app;
    }

    internal static WebApplication CreateHost(X509Certificate2 certificate, IPAddress? bindAddress = null,
        PrivateEndpoint? privateEndpoint = null, int port = 0)
    {
        var address = privateEndpoint?.Address ?? bindAddress ?? IPAddress.Loopback;
        if (privateEndpoint is not null ? !privateEndpoint.IsAvailable :
            address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || !IPAddress.IsLoopback(address))
            throw new ArgumentException("The selected interface is unavailable.");

        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().ConfigureKestrel(options =>
        {
            options.Limits.MaxConcurrentConnections = 8;
            options.Limits.MaxConcurrentUpgradedConnections = 8;
            options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(5);
            options.Listen(address, port, endpoint => endpoint.UseHttps(https =>
            {
                https.ServerCertificate = certificate;
                https.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;
                https.HandshakeTimeout = TimeSpan.FromSeconds(5);
            }));
        });

        builder.Services.AddRouting();
        var app = builder.Build();
        if (privateEndpoint is not null)
            app.Use(async (context, next) =>
            {
                if (!privateEndpoint.Allows(context.Connection.LocalIpAddress, context.Connection.RemoteIpAddress))
                    context.Response.StatusCode = 403;
                else
                    await next(context);
            });
        app.UseWebSockets();
        return app;
    }

    internal static bool AcceptsUpgrade(HttpContext context) =>
        !context.Request.Headers.ContainsKey("Origin") && context.WebSockets.IsWebSocketRequest &&
        context.WebSockets.WebSocketRequestedProtocols.Contains(ProbeProtocol.Subprotocol, StringComparer.Ordinal);

    private static async Task HandleAsync(HttpContext context)
    {
        if (!AcceptsUpgrade(context))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync(ProbeProtocol.Subprotocol);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var buffer = new byte[ProbeProtocol.MaxRequestBytes + 1];
        var bytes = 0;
        var messages = 0;
        try
        {
            while (socket.State == WebSocketState.Open)
            {
                var chunk = await socket.ReceiveAsync(buffer.AsMemory(bytes), timeout.Token);
                if (chunk.MessageType == WebSocketMessageType.Close)
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", timeout.Token);
                    return;
                }
                if (chunk.MessageType != WebSocketMessageType.Text)
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.InvalidMessageType, "text_required", timeout.Token);
                    return;
                }

                bytes += chunk.Count;
                if (bytes > ProbeProtocol.MaxRequestBytes)
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.MessageTooBig, "message_too_large", timeout.Token);
                    return;
                }
                if (!chunk.EndOfMessage)
                    continue;
                if (++messages > 30)
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, "probe_quota", timeout.Token);
                    return;
                }

                var reply = ProbeProtocol.Reply(buffer.AsMemory(0, bytes));
                await socket.SendAsync(reply.AsMemory(), WebSocketMessageType.Text, true, timeout.Token);
                bytes = 0;
            }
        }
        catch (OperationCanceledException)
        {
            socket.Abort();
        }
        catch (WebSocketException)
        {
            socket.Abort();
        }
    }
}
