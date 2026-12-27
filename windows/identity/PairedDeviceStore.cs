using System.Security.Cryptography;

namespace WolfDeck.Identity;

public sealed class PairedDeviceStore(string directory, TimeProvider? clock = null)
{
    public sealed record Device(Guid Id, DateTimeOffset Expires, bool Revoked);
    private static ReadOnlySpan<byte> Purpose => "WolfDeck/pairing/device/v1"u8;
    private readonly object sync = new();
    private readonly TimeProvider time = clock ?? TimeProvider.System;
    public static PairedDeviceStore ForCurrentUser()
    {
        var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(localData))
            throw new IOException("The Windows user profile has no local application data path.");
        return new PairedDeviceStore(Path.Combine(localData, "WolfDeck", "PairedDevices"));
    }

    public void Register(Guid deviceId, byte[] verifier)
    {
        if (deviceId == Guid.Empty || verifier.Length != 32)
            throw new ArgumentException("Invalid device registration.");

        lock (sync)
        {
            Write(deviceId, verifier);
        }
    }

    private void Write(Guid deviceId, byte[] verifier)
    {
        var files = new IdentityFiles(directory);
        using var gate = files.Lock(out _);
        var record = new byte[58];
        record[0] = 2;
        deviceId.TryWriteBytes(record.AsSpan(1, 16));
        verifier.CopyTo(record, 17);
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(record.AsSpan(49), time.GetUtcNow().AddDays(180).ToUnixTimeSeconds());
        try
        {
            var protectedRecord = CurrentUserProtection.Protect(record, Purpose);
            files.Write($"{deviceId:N}.dpapi", protectedRecord);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(record);
        }
    }

    public bool Authenticate(Guid id, byte[] token)
    {
        if (token.Length != 32 || id == Guid.Empty)
            return false;
        lock (sync)
        {
            using var record = Open(id);
            return record is not null && !record.Device.Revoked && record.Device.Expires > time.GetUtcNow() &&
                CryptographicOperations.FixedTimeEquals(SHA256.HashData(token), record.Data.AsSpan(17, 32));
        }
    }

    public bool Active(Guid id)
    {
        lock (sync)
        {
            using var record = Open(id);
            return record is not null && !record.Device.Revoked && record.Device.Expires > time.GetUtcNow();
        }
    }

    public IReadOnlyList<Device> List()
    {
        lock (sync)
        {
            _ = new IdentityFiles(directory);
            var result = new List<Device>();
            foreach (var path in Directory.EnumerateFiles(directory, "*.dpapi"))
            {
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id))
                    continue;
                using var record = Open(id);
                if (record is not null) result.Add(record.Device);
            }
            return result;
        }
    }

    public bool Revoke(Guid id)
    {
        lock (sync)
        {
            using var record = Open(id);
            if (record is null || record.Device.Revoked) return false;
            var tombstone = new byte[58];
            tombstone[0] = 2;
            id.TryWriteBytes(tombstone.AsSpan(1, 16));
            System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(tombstone.AsSpan(49), record.Device.Expires.ToUnixTimeSeconds());
            tombstone[57] = 1;
            var files = new IdentityFiles(directory);
            using var gate = files.Lock(out _);
            files.Write($"{id:N}.dpapi", CurrentUserProtection.Protect(tombstone, Purpose), replace: true);
            return true;
        }
    }

    private Record? Open(Guid id)
    {
        var files = new IdentityFiles(directory);
        using var gate = files.Lock(out _);
        var encrypted = files.Read($"{id:N}.dpapi");
        if (encrypted is null) return null;
        var data = CurrentUserProtection.Unprotect(encrypted, Purpose);
        try
        {
            if (data.Length is not (49 or 58) || new Guid(data.AsSpan(1, 16)) != id)
                throw new InvalidDataException("Invalid device record.");
            // Version 1 has no authenticated issue date. It requires a new pairing.
            if (data.Length == 49 && data[0] == 1) return new(new Device(id, DateTimeOffset.UnixEpoch, false), data);
            if (data.Length != 58 || data[0] != 2 || data[57] > 1)
                throw new InvalidDataException("Invalid device record.");
            var expires = DateTimeOffset.FromUnixTimeSeconds(System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(49)));
            return new(new Device(id, expires, data[57] != 0), data);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(data);
            throw;
        }
    }

    private sealed record Record(Device Device, byte[] Data) : IDisposable
    {
        public void Dispose() => CryptographicOperations.ZeroMemory(Data);
    }
}
