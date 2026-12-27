using System.Buffers.Binary;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WolfDeck;
using WolfDeck.Identity;

internal static class IntegrationChecks
{
    internal static async Task Run(string directory, CancellationToken token)
    {
        var storage = new IntegrationCredentials(Path.Combine(directory, "phase4-private"));
        var access = new IntegrationAccess(true, 4455, "phase4-fixture-only", "fixture");
        storage.Save(access);
        Require(storage.Load() == access, "integration settings did not round trip");
        Require(File.ReadAllBytes(Path.Combine(directory, "phase4-private", "credentials.dpapi"))
            .AsSpan().IndexOf(Encoding.UTF8.GetBytes(access.ObsPassword)) < 0, "credential was written in clear text");
        await CheckObs(storage, access, directory, token);
        await CheckStar(token);
        using var hardware = new HardwareMonitor();
        _ = hardware.Sample(true, true);
        await Task.Delay(350, token);
        var metrics = hardware.Sample(true, true);
        Require(metrics.TryGetValue("cpu", out var cpu) && cpu.Value is >= 0 and <= 100 &&
            metrics.TryGetValue("ram", out var ram) && ram.Value is >= 0 and <= 100, "native CPU/RAM measurements missing");
        Console.WriteLine($"PASS DPAPI credentials and native CPU/RAM; GPU: {metrics.ContainsKey("gpu")}; temperature: {metrics.ContainsKey("temp")}");
        Console.WriteLine($"Core Audio render sessions discovered: {AudioMixer.Read().Length}");
    }

    private static async Task CheckObs(IntegrationCredentials storage, IntegrationAccess access, string directory, CancellationToken token)
    {
        var builder = NewHost(HttpProtocols.Http1);
        await using var host = builder.Build();
        host.UseWebSockets();
        var calls = new List<string>();
        string scene = "Initial";
        bool source = false, muted = false, recording = false, streaming = false;
        int drop = 0, connections = 0;
        host.Map("/", async context =>
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync("obswebsocket.json");
            Interlocked.Increment(ref connections);
            await Send(socket, new { op = 0, d = new { rpcVersion = 1, authentication = new { salt = "s", challenge = "c" } } }, context.RequestAborted);
            var identity = await Read(socket, context.RequestAborted);
            if (identity is null || identity.Value.GetProperty("op").GetInt32() != 1 ||
                identity.Value.GetProperty("d").GetProperty("authentication").GetString() != ObsClient.Authentication(access.ObsPassword, "s", "c")) return;
            await Send(socket, new { op = 2, d = new { negotiatedRpcVersion = 1 } }, context.RequestAborted);
            while (await Read(socket, context.RequestAborted) is { } message)
            {
                if (Interlocked.Exchange(ref drop, 0) != 0) { context.Abort(); return; }
                var request = message.GetProperty("d");
                string type = request.GetProperty("requestType").GetString()!;
                calls.Add(type);
                var data = request.GetProperty("requestData");
                object body = new { };
                switch (type)
                {
                    case "SetCurrentProgramScene": scene = data.GetProperty("sceneName").GetString()!; break;
                    case "GetCurrentProgramScene": body = new { currentProgramSceneName = scene }; break;
                    case "StartRecord": recording = true; break;
                    case "StopRecord": recording = false; break;
                    case "StartStream": streaming = true; break;
                    case "StopStream": streaming = false; break;
                    case "GetRecordStatus": body = new { outputActive = recording }; break;
                    case "GetStreamStatus": body = new { outputActive = streaming }; break;
                    case "ToggleInputMute": muted = !muted; break;
                    case "GetInputMute": body = new { inputMuted = muted }; break;
                    case "GetInputVolume": body = new { inputVolumeMul = .42 }; break;
                    case "GetSceneItemId": body = new { sceneItemId = 7 }; break;
                    case "GetSceneItemEnabled": body = new { sceneItemEnabled = source }; break;
                    case "SetSceneItemEnabled": source = data.GetProperty("sceneItemEnabled").GetBoolean(); break;
                    default: throw new InvalidOperationException(type);
                }
                await Send(socket, new { op = 7, d = new { requestType = type,
                    requestId = request.GetProperty("requestId").GetString(), requestStatus = new { result = true, code = 100 },
                    responseData = body } }, context.RequestAborted);
            }
        });
        await host.StartAsync(token);
        using var obs = new ObsClient();
        access = access with { ObsPort = Port(host) };
        BoardAction[] actions = [new("obs_scene", "Studio"), new("obs_record_start", ""), new("obs_stream_start", ""),
            new("obs_mic", "Mic"), new("obs_audio", "Audio"), new("obs_source", "Studio|Camera")];
        foreach (var action in actions.Take(4).Append(actions[^1]))
            Require(await obs.Execute(action, access, token), "OBS action failed");
        var readings = await obs.Sample(actions, access, token);
        Require(readings[actions[0]].Active == true && readings[actions[1]].Active == true &&
            readings[actions[2]].Active == true && readings[actions[3]].Active == false && readings[actions[4]].Value == 42 &&
            readings[actions[5]].Active == true, "OBS status mismatch");
        Require(await obs.Execute(new("obs_record_stop", ""), access, token) &&
            await obs.Execute(new("obs_stream_stop", ""), access, token), "OBS stop failed");
        Require(calls.Contains("StopRecord") && calls.Contains("StopStream"), "missing official requests");
        obs.Dispose();

        storage.Save(access);
        using var hub = new IntegrationHub(storage);
        var store = new BoardStore(Path.Combine(directory, "obs-board"));
        var board = new BoardRuntime(store, new BoardAssets(Path.Combine(directory, "obs-media")), hub);
        var profile = store.Snapshot().Document.Profiles.Single();
        var tile = new DeckButton(Guid.NewGuid(), 0, "Record", new(), null, [new("obs_record_start", "", true)], []);
        store.Update(d => d with { Profiles = [profile with { Pages = [profile.Pages[0] with { Buttons = [tile] }] }] });
        var device = Guid.NewGuid();
        string revision = "";
        var first = await Poll(async () => await ReadBoard() is { } cell &&
            cell.GetProperty("reading").TryGetProperty("active", out var active) && active.ValueKind == JsonValueKind.False, token);
        Require(first, "OBS status did not reach the Android board contract");
        int connected = Volatile.Read(ref connections);
        Interlocked.Exchange(ref drop, 1);
        Require(await Poll(async () => await ReadBoard() is { } cell &&
            cell.GetProperty("reading").GetProperty("available").ValueKind == JsonValueKind.False, token), "OBS disconnect was not reflected on the board");
        Require(await Poll(async () => await ReadBoard() is { } cell &&
            cell.GetProperty("reading").TryGetProperty("active", out var active) && active.ValueKind == JsonValueKind.False &&
            Volatile.Read(ref connections) > connected, token), "OBS did not reconnect and restore board state");
        hub.Dispose();
        await host.StopAsync(token);
        Console.WriteLine("PASS OBS WebSocket 5 actions, incremental board state, disconnect and automatic reconnect (loopback fixture)");

        async Task<JsonElement?> ReadBoard()
        {
            var result = JsonSerializer.SerializeToElement(await board.Handle(device, "board.get",
                JsonSerializer.SerializeToElement(new { revision }), token), BoardStore.Json);
            if (!result.TryGetProperty("cells", out var cells) || cells.GetArrayLength() == 0) return null;
            revision = result.GetProperty("revision").GetString()!;
            return cells[0];
        }
    }

    private static async Task CheckStar(CancellationToken token)
    {
        var builder = NewHost(HttpProtocols.Http2);
        await using var host = builder.Build();
        byte[] frame = Pack(Message(3, Message(2, Pack(Message(8, Message(3, Pack(Float(1, 123), Float(2, .75f)))),
            Message(10, Float(1, .5f))))),
            Message(6, Message(1, Message(1, Pack(Float(1, 40), Float(2, 80))))),
            Message(9, Message(5, Float(1, 60))));
        int triggered = 0, drop = 0;
        host.MapPost("/sc.game.telemetry.v1.GameTelemetryService/{method}", async context =>
        {
            if (Interlocked.Exchange(ref drop, 0) != 0) { context.Abort(); return; }
            bool authorized = context.Request.Headers.Authorization == "Bearer fixture";
            context.Response.ContentType = "application/grpc";
            context.Response.DeclareTrailer("grpc-status");
            if (!authorized) { context.Response.Headers["grpc-status"] = "16"; return; }
            byte[] answer = (string)context.Request.RouteValues["method"]! switch
            {
                "TelemetryStream" => frame,
                "ListTriggerableActions" => Message(1, Pack(Message(1, "v_lights"u8.ToArray()), Message(2, "lights"u8.ToArray()))),
                "TriggerGameAction" => await Trigger(context),
                _ => throw new InvalidOperationException()
            };
            byte[] wire = new byte[answer.Length + 5];
            BinaryPrimitives.WriteInt32BigEndian(wire.AsSpan(1), answer.Length);
            answer.CopyTo(wire, 5);
            await context.Response.Body.WriteAsync(wire, context.RequestAborted);
            context.Response.AppendTrailer("grpc-status", "0");
        });
        await host.StartAsync(token);
        using var client = new StarCitizenClient(Port(host));
        Require((await client.Sample("incorrect", token)).Count == 0, "unauthenticated telemetry accepted");
        var status = await client.Sample("fixture", token);
        Require(status["speed"].Value == 123 && status["fuel"].Value == 75 &&
            status["shields"].Value == 50 && status["health"].Value == 50 && status["fps"].Value == 60, "telemetry decoding mismatch");
        Require(!await client.Trigger("arbitrary", "fixture", token) &&
            await client.Trigger("v_lights", "fixture", token) && triggered == 1, "game action allowlist mismatch");
        Interlocked.Exchange(ref drop, 1);
        Require((await client.Sample("fixture", token)).Count == 0, "lost CIG connection retained telemetry");
        Require(await Poll(async () => (await client.Sample("fixture", token)).TryGetValue("speed", out var value) &&
            value.Value == 123, token), "CIG telemetry did not resume after disconnect");
        Console.WriteLine("PASS CIG HTTP/2 telemetry, passphrase, catalog-only single tap, disconnect and reconnect (loopback fixture)");

        async Task<byte[]> Trigger(HttpContext context)
        {
            using var request = new MemoryStream();
            await context.Request.Body.CopyToAsync(request, context.RequestAborted);
            Require(request.ToArray().AsSpan(5).SequenceEqual(Message(1, "v_lights"u8.ToArray())), "unexpected game command body");
            triggered++;
            return [8, 1];
        }
    }

    private static byte[] Pack(params byte[][] data) => data.SelectMany(x => x).ToArray();
    private static byte[] Message(int field, byte[] bytes) => [(byte)(field * 8 + 2), checked((byte)bytes.Length), .. bytes];
    private static byte[] Float(int field, float value)
    {
        byte[] bytes = [(byte)(field * 8 + 5), 0, 0, 0, 0];
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(1), value);
        return bytes;
    }

    private static WebApplicationBuilder NewHost(HttpProtocols protocol)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0, endpoint => endpoint.Protocols = protocol));
        return builder;
    }
    private static int Port(WebApplication app) => new Uri(app.Services.GetRequiredService<IServer>().Features
        .Get<IServerAddressesFeature>()!.Addresses.Single()).Port;
    private static async Task Send(WebSocket socket, object data, CancellationToken token) =>
        await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(data), WebSocketMessageType.Text, true, token);
    private static async Task<JsonElement?> Read(WebSocket socket, CancellationToken token)
    {
        var bytes = new byte[8192];
        try
        {
            var result = await socket.ReceiveAsync(bytes.AsMemory(), token);
            if (result.MessageType != WebSocketMessageType.Text || !result.EndOfMessage) return null;
            using var document = JsonDocument.Parse(bytes.AsMemory(0, result.Count));
            return document.RootElement.Clone();
        }
        catch (WebSocketException) { return null; }
    }
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static async Task<bool> Poll(Func<Task<bool>> condition, CancellationToken token)
    {
        long end = Environment.TickCount64 + 9500;
        do
        {
            if (await condition()) return true;
            await Task.Delay(150, token);
        } while (Environment.TickCount64 < end);
        return false;
    }
}
