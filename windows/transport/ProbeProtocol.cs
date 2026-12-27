using System.Text;
using System.Text.Json;

namespace WolfDeck.Transport;

internal static class ProbeProtocol
{
    internal const string Subprotocol = "wolfdeck.v1";
    internal const int MaxRequestBytes = 16 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static byte[] Reply(ReadOnlyMemory<byte> data)
    {
        try
        {
            _ = StrictUtf8.GetCharCount(data.Span);
            using var document = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 12 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return Error("invalid_message");

            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in root.EnumerateObject())
            {
                if (field.Name is not ("v" or "type" or "id" or "payload") || !names.Add(field.Name))
                    return Error("invalid_message");
            }

            if (names.Count != 4 ||
                root.GetProperty("v").ValueKind != JsonValueKind.Number ||
                !root.GetProperty("v").TryGetInt32(out int version) ||
                root.GetProperty("type").ValueKind != JsonValueKind.String ||
                root.GetProperty("id").ValueKind != JsonValueKind.String ||
                !Guid.TryParseExact(root.GetProperty("id").GetString(), "D", out Guid id) ||
                id == Guid.Empty || root.GetProperty("id").GetString() != id.ToString() ||
                root.GetProperty("payload").ValueKind != JsonValueKind.Object ||
                root.GetProperty("payload").EnumerateObject().MoveNext())
                return Error("invalid_message");

            if (version != 1)
                return Error("unsupported_version", id);
            if (root.GetProperty("type").GetString() != "probe.ping")
                return Error("unsupported_type", id);

            return JsonSerializer.SerializeToUtf8Bytes(new { v = 1, type = "probe.pong", id, payload = new { } });
        }
        catch (JsonException)
        {
            return Error("invalid_message");
        }
        catch (DecoderFallbackException)
        {
            return Error("invalid_message");
        }
    }

    private static byte[] Error(string code, Guid? id = null) =>
        JsonSerializer.SerializeToUtf8Bytes(new { v = 1, type = "error", id, payload = new { code } });
}
