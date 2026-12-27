using System.Security.Cryptography;
using System.Text.Json;

namespace WolfDeck.Identity;

public sealed record IntegrationAccess(bool Enabled, int ObsPort, string ObsPassword, string StarPassphrase)
{
    public static IntegrationAccess Default { get; } = new(false, 4455, "", "");
}

public sealed class IntegrationCredentials(string directory)
{
    private static ReadOnlySpan<byte> Purpose => "WolfDeck/integrations/local/v1"u8;
    private const string Record = "credentials.dpapi";

    public IntegrationAccess Load()
    {
        if (!Directory.Exists(directory)) return IntegrationAccess.Default;
        var files = new IdentityFiles(directory);
        using var gate = files.Lock(out _);
        var record = files.Read(Record);
        if (record is null) return IntegrationAccess.Default;
        var plaintext = CurrentUserProtection.Unprotect(record, Purpose);
        try { return Check(JsonSerializer.Deserialize<IntegrationAccess>(plaintext) ?? throw new InvalidDataException()); }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    public void Save(IntegrationAccess value)
    {
        var files = new IdentityFiles(directory);
        using var gate = files.Lock(out _);
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(Check(value));
        try { files.Write(Record, CurrentUserProtection.Protect(plaintext, Purpose), replace: true); }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    private static IntegrationAccess Check(IntegrationAccess value)
    {
        if (value.ObsPort is < 1 or > 65535 || value.ObsPassword is null || value.ObsPassword.Length > 256 ||
            value.StarPassphrase is null || value.StarPassphrase.Length > 128 ||
            value.StarPassphrase.Any(c => c is < ' ' or > '~'))
            throw new InvalidDataException("Invalid integration credentials.");
        return value;
    }
}
