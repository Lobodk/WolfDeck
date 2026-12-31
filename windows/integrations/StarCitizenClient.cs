using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace WolfDeck;

// Field numbers are from the documented RSI Telemetry API 5.0.4. This adapter does
// not load the game, its SDK binaries, player profiles, or game assets.
internal sealed class StarCitizenClient(int port = 2942) : IDisposable
{
    private const int MaxFrame = 256 * 1024;
    private readonly string service = $"http://127.0.0.1:{port}/sc.game.telemetry.v1.GameTelemetryService/";
    private readonly HttpClient client = new(new SocketsHttpHandler
    {
        UseProxy = false, AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(1)
    }) { Timeout = Timeout.InfiniteTimeSpan };
    private long blockedUntil, lastAction;
    private string? rejectedPassphrase;

    internal async Task<Dictionary<string, TileReading>> Sample(string passphrase, CancellationToken token)
    {
        var frame = await Call("TelemetryStream", [], passphrase, true, token);
        return frame is null ? [] : DecodeFrame(frame);
    }

    internal async Task<(string Name, string Category)[]> Actions(string passphrase, CancellationToken token)
    {
        var reply = await Call("ListTriggerableActions", [], passphrase, false, token);
        if (reply is null) return [];
        return Fields(reply).Where(f => f.Number == 1 && f.Wire == 2).Take(512)
            .Select(f => (Name: Text(f.Data, 1), Category: Text(f.Data, 2)))
            .Where(item => ValidAction(item.Name)).DistinctBy(item => item.Name).ToArray();
    }

    internal async Task<bool> Trigger(string name, string passphrase, CancellationToken token)
    {
        long now = Environment.TickCount64;
        if (!ValidAction(name) || now - Interlocked.Read(ref lastAction) < 750) return false;
        if (!(await Actions(passphrase, token)).Any(item => item.Name == name)) return false;
        Interlocked.Exchange(ref lastAction, now);
        var bytes = Encoding.ASCII.GetBytes(name);
        // The only permitted call is a single named tap. There is no hold_ms field.
        var request = new byte[bytes.Length + 2];
        request[0] = 0x0A;
        request[1] = (byte)bytes.Length;
        bytes.CopyTo(request, 2);
        var result = await Call("TriggerGameAction", request, passphrase, false, token);
        return result is not null && Field(result, 1, 0).Value == 1;
    }

    private async Task<byte[]?> Call(string method, byte[] body, string secret, bool streaming, CancellationToken cancel)
    {
        if (string.IsNullOrEmpty(secret) || secret == Volatile.Read(ref rejectedPassphrase) ||
            Environment.TickCount64 < Interlocked.Read(ref blockedUntil)) return null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(2));
        var token = limit.Token;
        var frame = new byte[body.Length + 5];
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(1), body.Length);
        body.CopyTo(frame, 5);
        using var request = new HttpRequestMessage(HttpMethod.Post, service + method)
        {
            Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = new ByteArrayContent(frame)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");
        request.Headers.TryAddWithoutValidation("te", "trailers");
        request.Headers.TryAddWithoutValidation("authorization", "Bearer " + secret);
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (!response.IsSuccessStatusCode ||
                response.Content.Headers.ContentType?.MediaType is not ("application/grpc" or "application/grpc+proto")) return null;
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            byte[] envelope = new byte[5];
            int header = await stream.ReadAtLeastAsync(envelope, 5, false, token);
            if (header != 5)
            {
                if (Status(response) == "16") Volatile.Write(ref rejectedPassphrase, secret);
                else Backoff();
                return null;
            }
            int length = BinaryPrimitives.ReadInt32BigEndian(envelope.AsSpan(1));
            if (envelope[0] != 0 || length < 0 || length > MaxFrame) throw new InvalidDataException();
            var result = new byte[length];
            await stream.ReadExactlyAsync(result, token);
            if (!streaming)
            {
                if (await stream.ReadAsync(envelope.AsMemory(0, 1), token) != 0) throw new InvalidDataException();
                if (Status(response) != "0")
                {
                    if (Status(response) == "16") Volatile.Write(ref rejectedPassphrase, secret);
                    return null;
                }
            }
            return result;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException or InvalidDataException)
        { Backoff(); return null; }
    }

    private void Backoff() => Interlocked.Exchange(ref blockedUntil, Environment.TickCount64 + 4000);
    private static string? Status(HttpResponseMessage response) =>
        response.TrailingHeaders.TryGetValues("grpc-status", out var tail) ? tail.FirstOrDefault() :
        response.Headers.TryGetValues("grpc-status", out var header) ? header.FirstOrDefault() : null;

    internal static Dictionary<string, TileReading> DecodeFrame(ReadOnlyMemory<byte> frame)
    {
        var result = new Dictionary<string, TileReading>();
        var ship = Message(Message(frame, 3), 2);
        var flight = Message(ship, 8);
        var instruments = Message(flight, 3);
        if (!instruments.IsEmpty)
        {
            result["speed"] = TileReading.Number(Float(instruments, 1), "m/s") with
            {
                VehicleName = VehicleText(ship, 1),
                VehicleManufacturer = VehicleText(ship, 3)
            };
            result["fuel"] = Ratio(Float(instruments, 2));
            if (Field(instruments, 3, 5).Number != 0) result["quantum"] = Ratio(Float(instruments, 3));
            if (Field(instruments, 6, 5).Number != 0) result["altitude"] = TileReading.Number(Float(instruments, 6), "m");
            result["heading"] = TileReading.Number(Float(instruments, 10), "°");
            var boost = Message(instruments, 5);
            if (!boost.IsEmpty) result["boost"] = Ratio(Float(boost, 3));
        }
        var shields = Message(ship, 10);
        if (!shields.IsEmpty) result["shields"] = Ratio(Float(shields, 1));
        if (!ship.IsEmpty) result["lights"] = TileReading.State(Field(ship, 5, 0).Value != 0);
        if (Field(ship, 11, 5).Number != 0) result["hull"] = Ratio(Float(ship, 11));
        var power = Message(ship, 9);
        if (Field(ship, 9, 2).Number != 0)
        {
            result["power"] = TileReading.State(Field(power, 1, 0).Value != 0);
            result["engines"] = TileReading.State(Field(power, 2, 0).Value != 0);
            result["weapons"] = TileReading.State(Field(power, 3, 0).Value != 0);
            result["shields_power"] = TileReading.State(Field(power, 8, 0).Value != 0);
        }
        var mechanical = Message(flight, 1);
        result["gear"] = Deployment(Field(mechanical, 2, 0).Value);
        result["vtol"] = Deployment(Field(mechanical, 3, 0).Value);
        var doors = Message(ship, 6);
        result["doors"] = Field(doors, 1, 0).Value switch
        {
            1 => new(true, Active: true, Status: "Opened"),
            2 => new(true, Active: false, Status: "Closed"),
            _ => TileReading.Missing
        };
        result["locks"] = Field(doors, 2, 0).Value switch
        {
            1 => new(true, Active: false, Status: "Unlocked"),
            2 => new(true, Active: true, Status: "Locked"),
            _ => TileReading.Missing
        };
        result["quantum_state"] = Field(Message(ship, 13), 1, 0).Value switch
        {
            1 => new(true, Active: false, Status: "Off"),
            2 => new(true, Status: "Idle"),
            3 => new(true, Status: "Aligning"),
            4 => new(true, Active: true, Status: "Traveling"),
            5 => new(true, Status: "Cooldown"),
            _ => TileReading.Missing
        };
        result["master"] = Field(Message(ship, 12), 1, 0).Value switch
        {
            1 => new(true, Status: "NAV"), 2 => new(true, Status: "SCM"), 3 => new(true, Status: "Stealth"),
            _ => TileReading.Missing
        };
        var playerHealth = Message(Message(Message(frame, 6), 1), 1);
        float max = Float(playerHealth, 2);
        if (max > 0) result["health"] = Ratio(Float(playerHealth, 1) / max);
        var debug = Message(Message(frame, 9), 5);
        if (!debug.IsEmpty) result["fps"] = TileReading.Number(Float(debug, 1), "FPS");
        return result;
    }

    private static TileReading Ratio(float value) => TileReading.Number(Math.Clamp(value, 0f, 1f) * 100, "%");
    private static TileReading Deployment(ulong value) => value switch
    {
        1 => new(true, Active: false, Status: "Retracted"), 2 => new(true, Status: "Deploying"),
        3 => new(true, Active: true, Status: "Deployed"), 4 => new(true, Status: "Retracting"),
        _ => TileReading.Missing
    };
    private static bool ValidAction(string name) => name.Length is > 0 and <= 100 &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
    private static ReadOnlyMemory<byte> Message(ReadOnlyMemory<byte> data, int number) => Field(data, number, 2).Data;
    private static float Float(ReadOnlyMemory<byte> data, int number) => BitConverter.Int32BitsToSingle((int)Field(data, number, 5).Value);
    private static string Text(ReadOnlyMemory<byte> data, int number)
    {
        var message = Message(data, number);
        return message.Length <= 128 ? Encoding.UTF8.GetString(message.Span) : "";
    }
    private static string? VehicleText(ReadOnlyMemory<byte> data, int number)
    {
        string value = Text(data, number).Trim();
        return value.Length > 0 && !value.Any(char.IsControl) ? value : null;
    }

    private static ProtoField Field(ReadOnlyMemory<byte> data, int number, int wire) =>
        Fields(data).FirstOrDefault(f => f.Number == number && f.Wire == wire);

    private readonly record struct ProtoField(int Number, int Wire, ulong Value, ReadOnlyMemory<byte> Data = default);

    private static IEnumerable<ProtoField> Fields(ReadOnlyMemory<byte> data)
    {
        int offset = 0;
        while (offset < data.Length)
        {
            ulong key = Varint(data, ref offset);
            int number = (int)(key >> 3), wire = (int)(key & 7);
            if (number <= 0) throw new InvalidDataException();
            switch (wire)
            {
                case 0:
                    yield return new(number, wire, Varint(data, ref offset));
                    break;
                case 2:
                    ulong length = Varint(data, ref offset);
                    if (length > (ulong)(data.Length - offset)) throw new InvalidDataException();
                    yield return new(number, wire, 0, data.Slice(offset, (int)length));
                    offset += (int)length;
                    break;
                case 5:
                case 1:
                    int count = wire == 5 ? 4 : 8;
                    if (count > data.Length - offset) throw new InvalidDataException();
                    if (wire == 5) yield return new(number, wire, BinaryPrimitives.ReadUInt32LittleEndian(data.Span.Slice(offset, 4)));
                    offset += count;
                    break;
                default: throw new InvalidDataException();
            }
        }
    }

    private static ulong Varint(ReadOnlyMemory<byte> data, ref int offset)
    {
        ulong value = 0;
        for (int shift = 0; shift <= 63 && offset < data.Length; shift += 7)
        {
            byte next = data.Span[offset++];
            if (shift == 63 && next > 1) break;
            value |= (ulong)(next & 127) << shift;
            if (next < 128) return value;
        }
        throw new InvalidDataException();
    }

    public void Dispose() => client.Dispose();
}
