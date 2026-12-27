using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WolfDeck.Identity;

namespace WolfDeck;

internal sealed class ObsClient : IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private static readonly HttpMessageInvoker Direct = new(new SocketsHttpHandler
    {
        UseProxy = false, AllowAutoRedirect = false, UseCookies = false
    });
    private ClientWebSocket? socket;
    private IntegrationAccess? connection;
    private long blockedUntil;

    internal async Task<bool> Execute(BoardAction action, IntegrationAccess settings, CancellationToken token) =>
        await Use(settings, false, async ct =>
        {
            switch (action.Kind)
            {
                case "obs_scene":
                    return (await Ask("SetCurrentProgramScene", new { sceneName = action.Target }, ct)).HasValue;
                case "obs_record_start": return (await Ask("StartRecord", null, ct)).HasValue;
                case "obs_record_stop": return (await Ask("StopRecord", null, ct)).HasValue;
                case "obs_stream_start": return (await Ask("StartStream", null, ct)).HasValue;
                case "obs_stream_stop": return (await Ask("StopStream", null, ct)).HasValue;
                case "obs_mic":
                case "obs_audio":
                    return (await Ask("ToggleInputMute", new { inputName = action.Target }, ct)).HasValue;
                case "obs_source":
                    if (await FindSceneItem(action.Target, ct) is not { } item) return false;
                    var state = Boolean(await Ask("GetSceneItemEnabled", item, ct), "sceneItemEnabled");
                    return state is bool enabled && (await Ask("SetSceneItemEnabled",
                        new { item.sceneName, item.sceneItemId, sceneItemEnabled = !enabled }, ct)).HasValue;
                default: return false;
            }
        }, token, wait: true);

    internal async Task<IReadOnlyDictionary<BoardAction, TileReading>> Sample(
        BoardAction[] actions, IntegrationAccess settings, CancellationToken token) =>
        await Use<IReadOnlyDictionary<BoardAction, TileReading>>(settings, new Dictionary<BoardAction, TileReading>(), async ct =>
        {
            var result = new Dictionary<BoardAction, TileReading>();
            bool? record = null, stream = null;
            string? currentScene = null;
            if (actions.Any(a => a.Kind.StartsWith("obs_record_", StringComparison.Ordinal)))
                record = Boolean(await Ask("GetRecordStatus", null, ct), "outputActive");
            if (actions.Any(a => a.Kind.StartsWith("obs_stream_", StringComparison.Ordinal)))
                stream = Boolean(await Ask("GetStreamStatus", null, ct), "outputActive");
            if (actions.Any(a => a.Kind == "obs_scene"))
            {
                var scene = await Ask("GetCurrentProgramScene", null, ct);
                if (scene is { } value && (value.TryGetProperty("currentProgramSceneName", out var name) ||
                    value.TryGetProperty("sceneName", out name))) currentScene = name.GetString();
            }
            var audio = new Dictionary<string, TileReading>(StringComparer.Ordinal);
            foreach (var action in actions.Take(20))
            {
                result[action] = action.Kind switch
                {
                    "obs_scene" => currentScene is null ? TileReading.Missing : TileReading.State(currentScene == action.Target),
                    "obs_record_start" or "obs_record_stop" => State(record),
                    "obs_stream_start" or "obs_stream_stop" => State(stream),
                    "obs_mic" or "obs_audio" => await InputState(action.Target),
                    "obs_source" when await FindSceneItem(action.Target, ct) is { } item =>
                        State(Boolean(await Ask("GetSceneItemEnabled", item, ct), "sceneItemEnabled")),
                    _ => TileReading.Missing
                };
            }
            return result;

            async Task<TileReading> InputState(string inputName)
            {
                if (audio.TryGetValue(inputName, out var cached)) return cached;
                var input = new { inputName };
                var muted = Boolean(await Ask("GetInputMute", input, ct), "inputMuted");
                if (muted is null) return audio[inputName] = TileReading.Missing;
                var volume = await Ask("GetInputVolume", input, ct);
                return audio[inputName] = volume is { } v && v.TryGetProperty("inputVolumeMul", out var multiplier)
                    ? TileReading.Number(multiplier.GetDouble() * 100, "%", !muted.Value) : TileReading.State(!muted.Value);
            }
        }, token);

    private static TileReading State(bool? value) => value.HasValue ? TileReading.State(value.Value) : TileReading.Missing;
    private static bool? Boolean(JsonElement? data, string key) =>
        data is { } d && d.TryGetProperty(key, out var value) ? value.GetBoolean() : null;

    private sealed record SceneItem(string sceneName, int sceneItemId);

    private async Task<SceneItem?> FindSceneItem(string target, CancellationToken token)
    {
        var names = target.Split('|', 2, StringSplitOptions.TrimEntries);
        if (names.Length != 2 || names.Any(string.IsNullOrEmpty)) return null;
        var response = await Ask("GetSceneItemId", new { sceneName = names[0], sourceName = names[1] }, token);
        return response.HasValue ? new(names[0], response.Value.GetProperty("sceneItemId").GetInt32()) : null;
    }

    private async Task<T> Use<T>(IntegrationAccess access, T fallback, Func<CancellationToken, Task<T>> work, CancellationToken token, bool wait = false)
    {
        if (!access.Enabled) return fallback;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(4));
        var ct = limit.Token;
        try { if (!await gate.WaitAsync(wait ? Timeout.Infinite : 0, ct)) return fallback; }
        catch (OperationCanceledException) { return fallback; }
        try
        {
            if (connection?.ObsPort != access.ObsPort || connection?.ObsPassword != access.ObsPassword)
            {
                Reset();
                blockedUntil = 0;
                connection = access;
            }
            if (Environment.TickCount64 < blockedUntil) return fallback;
            if (socket is not { State: WebSocketState.Open }) await Connect(access, ct);
            return await work(ct);
        }
        catch (Exception error) when (error is IOException or WebSocketException or JsonException or InvalidOperationException
            or KeyNotFoundException or FormatException or OperationCanceledException or InvalidDataException)
        {
            Reset();
            blockedUntil = Environment.TickCount64 + 3000;
            return fallback;
        }
        finally { gate.Release(); }
    }

    private async Task Connect(IntegrationAccess access, CancellationToken token)
    {
        Reset();
        socket = new ClientWebSocket();
        socket.Options.AddSubProtocol("obswebsocket.json");
        await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{access.ObsPort}/"), Direct, token);
        var hello = await Receive(0, token);
        if (hello.GetProperty("rpcVersion").GetInt32() < 1) throw new InvalidDataException();
        string? auth = null;
        if (hello.TryGetProperty("authentication", out var challenge))
        {
            if (access.ObsPassword.Length == 0) throw new InvalidDataException();
            auth = Authentication(access.ObsPassword, challenge.GetProperty("salt").GetString()!,
                challenge.GetProperty("challenge").GetString()!);
        }
        await Send(new { op = 1, d = auth is null ? (object)new { rpcVersion = 1, eventSubscriptions = 0 }
            : new { rpcVersion = 1, eventSubscriptions = 0, authentication = auth } }, token);
        if ((await Receive(2, token)).GetProperty("negotiatedRpcVersion").GetInt32() != 1)
            throw new InvalidDataException();
    }

    internal static string Authentication(string password, string salt, string challenge)
    {
        static string Hash(string value) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
        return Hash(Hash(password + salt) + challenge);
    }

    private async Task<JsonElement?> Ask(string type, object? data, CancellationToken token)
    {
        var id = Guid.NewGuid().ToString("N");
        await Send(new { op = 6, d = new { requestType = type, requestId = id, requestData = data ?? new { } } }, token);
        var reply = await Receive(7, token);
        if (reply.GetProperty("requestId").GetString() != id || reply.GetProperty("requestType").GetString() != type)
            throw new InvalidDataException();
        return !reply.GetProperty("requestStatus").GetProperty("result").GetBoolean() ? null :
            reply.TryGetProperty("responseData", out var response) ? response : reply;
    }

    private Task Send(object value, CancellationToken token) => socket!.SendAsync(
        new ArraySegment<byte>(JsonSerializer.SerializeToUtf8Bytes(value)), WebSocketMessageType.Text, true, token);

    private async Task<JsonElement> Receive(int op, CancellationToken token)
    {
        using var data = new MemoryStream();
        byte[] buffer = new byte[4096];
        WebSocketReceiveResult result;
        do
        {
            result = await socket!.ReceiveAsync(new ArraySegment<byte>(buffer), token);
            if (result.MessageType != WebSocketMessageType.Text || data.Length + result.Count > 65536)
                throw new InvalidDataException();
            data.Write(buffer, 0, result.Count);
        } while (!result.EndOfMessage);
        using var message = JsonDocument.Parse(data.ToArray(), new JsonDocumentOptions { MaxDepth = 16 });
        if (message.RootElement.GetProperty("op").GetInt32() != op) throw new InvalidDataException();
        return message.RootElement.GetProperty("d").Clone();
    }

    private void Reset() { socket?.Dispose(); socket = null; }
    public void Dispose() => Reset();
}
