using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace WolfDeck.Identity;

public sealed class TlsIdentity(string serverName, X509Certificate2 authority, X509Certificate2 server) : IDisposable
{
    public string ServerName { get; } = serverName;
    public X509Certificate2 Authority { get; } = authority;
    public X509Certificate2 Server { get; } = server;

    public void Dispose()
    {
        Server.Dispose();
        Authority.Dispose();
    }
}

public sealed class TlsIdentityStore(string directory, TimeProvider? clock = null)
{
    private const string InstallationFile = "installation.dpapi";
    private const string AuthorityFile = "authority.dpapi";
    private const string ServerFile = "server.dpapi";
    private const string ServerAuthentication = "1.3.6.1.5.5.7.3.1";
    private static ReadOnlySpan<byte> InstallationPurpose => "WolfDeck/TLS/installation/v1"u8;
    private static ReadOnlySpan<byte> AuthorityPurpose => "WolfDeck/TLS/authority/v1"u8;
    private static ReadOnlySpan<byte> ServerPurpose => "WolfDeck/TLS/server/v1"u8;
    private readonly TimeProvider time = clock ?? TimeProvider.System;

    public static TlsIdentityStore ForCurrentUser()
    {
        var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(localData))
            throw new IOException("The Windows user profile has no local application data path.");
        return new TlsIdentityStore(Path.Combine(localData, "WolfDeck", "TlsIdentity"));
    }

    public TlsIdentity LoadOrCreate()
    {
        var files = new IdentityFiles(directory);
        using var gate = files.Lock(out bool firstOpen);
        var current = DateTimeOffset.FromUnixTimeSeconds(time.GetUtcNow().ToUnixTimeSeconds());
        var installation = files.Read(InstallationFile);
        var authorityKey = files.Read(AuthorityFile);
        var serverKey = files.Read(ServerFile);

        if (firstOpen && installation is null && authorityKey is null && serverKey is null)
        {
            Initialize(files, current);
            installation = files.Read(InstallationFile);
            authorityKey = files.Read(AuthorityFile);
            serverKey = files.Read(ServerFile);
        }
        if (installation is null || authorityKey is null || serverKey is null)
            throw new InvalidDataException("The TLS identity is incomplete. Local recovery is required.");

        var record = JsonSerializer.Deserialize<Installation>(CurrentUserProtection.Unprotect(installation, InstallationPurpose));
        if (record is null || record.Version != 1 ||
            !Guid.TryParseExact(record.HostId, "N", out var hostId) || hostId == Guid.Empty ||
            record.HostId != hostId.ToString("N") || record.AuthorityDer is null ||
            record.AuthorityDigest is null || !SHA256.HashData(authorityKey).AsSpan().SequenceEqual(record.AuthorityDigest))
            throw new InvalidDataException("The TLS identity record or CA key is invalid.");

        var name = $"{record.HostId}.wolfdeck.invalid";
        var ca = X509CertificateLoader.LoadCertificate(record.AuthorityDer);
        X509Certificate2? server = null;
        try
        {
            RequireCurrentAuthority(ca, current);
            server = ReadKey(serverKey, ServerPurpose, X509KeyStorageFlags.UserKeySet);
            ValidateServer(server, ca, name, current);

            var latestEnd = ServerEnd(ca, current);
            if (End(server) <= current || (End(server) <= current.AddDays(30) && latestEnd > End(server)))
            {
                using var signingKey = ReadKey(authorityKey, AuthorityPurpose, X509KeyStorageFlags.EphemeralKeySet);
                if (!signingKey.HasPrivateKey || !signingKey.RawData.AsSpan().SequenceEqual(ca.RawData))
                    throw new CryptographicException("The signing key does not match the installation CA.");
                using var issued = IssueServer(signingKey, name, current);
                var protectedKey = ProtectKey(issued, ServerPurpose);
                var replacement = ReadKey(protectedKey, ServerPurpose, X509KeyStorageFlags.UserKeySet);
                try
                {
                    ValidateServer(replacement, ca, name, current);
                    files.Write(ServerFile, protectedKey, replace: true);
                }
                catch
                {
                    replacement.Dispose();
                    throw;
                }
                server.Dispose();
                server = replacement;
            }

            return new TlsIdentity(name, ca, server);
        }
        catch
        {
            server?.Dispose();
            ca.Dispose();
            throw;
        }
    }

    private static void Initialize(IdentityFiles files, DateTimeOffset now)
    {
        var hostId = Guid.NewGuid().ToString("N");
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN=WolfDeck CA {hostId}", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        using var authority = request.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(3));
        using var leaf = IssueServer(authority, $"{hostId}.wolfdeck.invalid", now);
        var protectedCa = ProtectKey(authority, AuthorityPurpose);
        var protectedServer = ProtectKey(leaf, ServerPurpose);
        var record = new Installation(1, hostId, authority.RawData, SHA256.HashData(protectedCa));

        // Commit the installation marker first so interrupted provisioning requires local recovery.
        files.Write(InstallationFile, CurrentUserProtection.Protect(JsonSerializer.SerializeToUtf8Bytes(record), InstallationPurpose));
        files.Write(AuthorityFile, protectedCa);
        files.Write(ServerFile, protectedServer);
    }

    private static X509Certificate2 IssueServer(X509Certificate2 ca, string name, DateTimeOffset now)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=WolfDeck TLS", key, HashAlgorithmName.SHA256);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(name);
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new(ServerAuthentication) }, true));
        var start = now.AddMinutes(-5) > Start(ca) ? now.AddMinutes(-5) : Start(ca);
        using var certificate = request.Create(ca, start, ServerEnd(ca, now), RandomNumberGenerator.GetBytes(16));
        return certificate.CopyWithPrivateKey(key);
    }

    private static void RequireCurrentAuthority(X509Certificate2 ca, DateTimeOffset now)
    {
        var constraints = ca.Extensions.OfType<X509BasicConstraintsExtension>().SingleOrDefault();
        if (constraints is not { CertificateAuthority: true, HasPathLengthConstraint: true, PathLengthConstraint: 0 } ||
            Start(ca) > now || End(ca) <= now)
            throw new CryptographicException("The installation CA is invalid or outside its validity period.");
    }

    private static void ValidateServer(X509Certificate2 leaf, X509Certificate2 ca, string name, DateTimeOffset now)
    {
        var san = leaf.Extensions.OfType<X509SubjectAlternativeNameExtension>().SingleOrDefault();
        if (!leaf.HasPrivateKey || san is null || !san.EnumerateDnsNames().SequenceEqual([name]) ||
            san.EnumerateIPAddresses().Any() || Start(leaf) > now || End(leaf) > End(ca))
            throw new CryptographicException("The persisted server certificate is invalid.");

        // Check even an expired leaf's provenance before deciding whether it can be renewed.
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(ca);
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid(ServerAuthentication));
        chain.ChainPolicy.VerificationTime = (End(leaf) <= now ? End(leaf).AddSeconds(-1) : now).UtcDateTime;
        if (!chain.Build(leaf) || chain.ChainElements.Count != 2)
            throw new CryptographicException("The server certificate does not chain to its installation CA.");
    }

    private static DateTimeOffset Start(X509Certificate2 certificate) => certificate.NotBefore.ToUniversalTime();
    private static DateTimeOffset End(X509Certificate2 certificate) => certificate.NotAfter.ToUniversalTime();
    private static DateTimeOffset ServerEnd(X509Certificate2 ca, DateTimeOffset now) =>
        now.AddDays(90) < End(ca) ? now.AddDays(90) : End(ca);

    private static byte[] ProtectKey(X509Certificate2 certificate, ReadOnlySpan<byte> purpose)
    {
        var pfx = certificate.Export(X509ContentType.Pkcs12);
        try { return CurrentUserProtection.Protect(pfx, purpose); }
        finally { CryptographicOperations.ZeroMemory(pfx); }
    }

    private static X509Certificate2 ReadKey(byte[] bytes, ReadOnlySpan<byte> purpose, X509KeyStorageFlags flags)
    {
        var pfx = CurrentUserProtection.Unprotect(bytes, purpose);
        try { return X509CertificateLoader.LoadPkcs12(pfx, null, flags); }
        finally { CryptographicOperations.ZeroMemory(pfx); }
    }

    private sealed record Installation(int Version, string HostId, byte[] AuthorityDer, byte[] AuthorityDigest);
}
