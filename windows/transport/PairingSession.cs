using System.Globalization;
using System.Buffers.Binary;
using System.Security.Cryptography;
using QRCoder;

namespace WolfDeck.Transport;

public sealed record PairingPrompt(Guid AttemptId, string Code);
public sealed record PairingResult(string Status, Guid? DeviceId = null);
public sealed record PairingQr(byte[] Png, int Modules, int PayloadBytes);

public sealed class PairingSession(Action<Guid, byte[]> registerDevice, TimeProvider? clock = null) : IDisposable
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);
    private readonly object gate = new();
    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private readonly long issued = (clock ?? TimeProvider.System).GetTimestamp();
    private readonly DateTimeOffset expires = (clock ?? TimeProvider.System).GetUtcNow().Add(Lifetime);
    private readonly Guid invitation = Guid.NewGuid();
    private readonly byte[] secret = RandomNumberGenerator.GetBytes(32);
    private readonly TaskCompletionSource<PairingResult> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private (PairingPrompt Prompt, byte[] Verifier)? pending;
    private long? attemptWindow;
    private int attempts;

    public event Action<PairingPrompt>? ConfirmationRequested;
    public Task<PairingResult> Completion => completion.Task;
    public TimeSpan Remaining => Lifetime - time.GetElapsedTime(issued);

    public PairingQr CreateQr(string serverName, int port, byte[] authorityDer, PrivateEndpoint? endpoint = null,
        bool legacyLan = false)
    {
        lock (gate)
        {
            if (Remaining <= TimeSpan.Zero || completion.Task.IsCompleted || pending is not null)
                throw new InvalidOperationException("The pairing invitation is no longer available.");

            var hostId = serverName.Split('.')[0];
            var payload = string.Join(".", endpoint is null ? "WD1" : "WD2", hostId, port.ToString(CultureInfo.InvariantCulture),
                expires.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), invitation.ToString("N"),
                Base64Url(secret), Base64Url(authorityDer));
            if (endpoint is not null) payload += "." + endpoint.Address.ToString().Replace('.', '-');
            if (endpoint is not null && !legacyLan)
            {
                var bytes = new byte[78 + authorityDer.Length];
                Convert.FromHexString(hostId).CopyTo(bytes, 0);
                BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(16), checked((ushort)port));
                BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(18), expires.ToUnixTimeSeconds());
                Convert.FromHexString(invitation.ToString("N")).CopyTo(bytes, 26);
                secret.CopyTo(bytes, 42);
                endpoint.Address.GetAddressBytes().CopyTo(bytes, 74);
                authorityDer.CopyTo(bytes, 78);
                try { payload = "WD3:" + EncodeBase45(bytes); }
                finally { CryptographicOperations.ZeroMemory(bytes); }
            }
            using var qr = QRCodeGenerator.GenerateQrCode(payload, QRCodeGenerator.ECCLevel.M);
            using var image = new PngByteQRCode(qr);
            return new PairingQr(image.GetGraphic(6), qr.ModuleMatrix.Count - 8, payload.Length);
        }
    }

    private static string EncodeBase45(byte[] bytes)
    {
        const string alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ $%*+-./:";
        var result = new System.Text.StringBuilder((bytes.Length * 3 + 1) / 2);
        for (int i = 0; i < bytes.Length;)
        {
            int value = bytes[i++];
            bool pair = i < bytes.Length;
            if (pair) value = value * 256 + bytes[i++];
            result.Append(alphabet[value % 45]).Append(alphabet[value / 45 % 45]);
            if (pair) result.Append(alphabet[value / 2025]);
        }
        return result.ToString();
    }

    internal PairingPrompt? Reserve(Guid requestedInvitation, byte[] presentedSecret, byte[] verifier)
    {
        lock (gate)
        {
            if (Remaining <= TimeSpan.Zero)
                Finish("expired");
            if (completion.Task.IsCompleted || pending is not null)
                return null;

            if (attemptWindow is null || time.GetElapsedTime(attemptWindow.Value) >= TimeSpan.FromMinutes(1))
            {
                attemptWindow = time.GetTimestamp();
                attempts = 0;
            }

            if (attempts >= 5)
                return null;
            attempts++;
            if (requestedInvitation != invitation || !CryptographicOperations.FixedTimeEquals(secret, presentedSecret))
                return null;

            var code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
            var prompt = new PairingPrompt(Guid.NewGuid(), code);
            pending = (prompt, verifier.ToArray());
            CryptographicOperations.ZeroMemory(secret);
            return prompt;
        }
    }

    internal void Notify(PairingPrompt prompt) => ConfirmationRequested?.Invoke(prompt);

    public bool Decide(Guid attemptId, bool approve)
    {
        lock (gate)
        {
            if (pending is not { } reservation || reservation.Prompt.AttemptId != attemptId)
                return false;

            if (Remaining <= TimeSpan.Zero)
                Finish("expired");
            else if (!approve)
                Finish("rejected");
            else
            {
                var deviceId = Guid.NewGuid();
                try
                {
                    registerDevice(deviceId, reservation.Verifier);
                    Finish("approved", deviceId);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
                {
                    Finish("storage_error");
                }
            }

            return true;
        }
    }

    internal void Disconnect(Guid attemptId, string status)
    {
        lock (gate)
        {
            if (pending?.Prompt.AttemptId == attemptId)
                Finish(status);
        }
    }

    public void Expire()
    {
        lock (gate)
        {
            if (Remaining <= TimeSpan.Zero)
                Finish("expired");
        }
    }

    public void Dispose()
    {
        lock (gate)
            Finish("cancelled");
    }

    private void Finish(string status, Guid? id = null)
    {
        CryptographicOperations.ZeroMemory(secret);
        if (pending is { } reservation)
            CryptographicOperations.ZeroMemory(reservation.Verifier);
        pending = null;
        completion.TrySetResult(new PairingResult(status, id));
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
