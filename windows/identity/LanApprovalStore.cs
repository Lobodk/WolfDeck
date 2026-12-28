using System.Security.Cryptography;
using System.Text.Json;

namespace WolfDeck.Identity;

public sealed record LanApproval(Guid Adapter, Guid Network, string Address, int Prefix, bool Public = false);

public sealed class LanApprovalStore(string directory)
{
    private static ReadOnlySpan<byte> Purpose => "WolfDeck/private-lan/approval/v1"u8;
    private const string Record = "network.dpapi";

    public LanApproval? Load()
    {
        if (!Directory.Exists(directory)) return null;
        var files = new IdentityFiles(directory);
        using var gate = files.Lock(out _);
        var record = files.Read(Record);
        if (record is null) return null;
        var clear = CurrentUserProtection.Unprotect(record, Purpose);
        try { return JsonSerializer.Deserialize<LanApproval>(clear) ?? throw new InvalidDataException(); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    public void Save(LanApproval approval)
    {
        var files = new IdentityFiles(directory);
        using var gate = files.Lock(out _);
        var clear = JsonSerializer.SerializeToUtf8Bytes(approval);
        try { files.Write(Record, CurrentUserProtection.Protect(clear, Purpose), replace: true); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }
}
