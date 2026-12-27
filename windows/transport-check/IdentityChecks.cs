using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Security.Cryptography;
using WolfDeck.Identity;

internal sealed class IdentityChecks : IDisposable
{
    private readonly string workspace;
    private readonly DateTimeOffset now = DateTimeOffset.UtcNow;

    internal TlsIdentity Original { get; }
    internal TlsIdentity Renewed { get; }
    internal TlsIdentity OtherInstallation { get; }
    internal string DeviceDirectory => Path.Combine(workspace, "devices");
    internal string BoardDirectory => Path.Combine(workspace, "boards");

    internal static IdentityChecks Create()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, $"identity-tests-{Guid.NewGuid():N}");
        try { return new IdentityChecks(directory); }
        catch { DeleteFixture(directory); throw; }
    }

    private IdentityChecks(string directory)
    {
        workspace = directory;
        var path = Path.Combine(workspace, "primary");
        using var seed = Open(path, now.AddDays(-70));
        var leaf = seed.Server.Thumbprint;
        Original = Open(path, now.AddDays(-40));
        Require(Original.Server.Thumbprint == leaf, "An early load must not renew the leaf");
        Require(Original.Authority.Thumbprint == seed.Authority.Thumbprint, "CA must remain stable");
        Require(Original.ServerName == seed.ServerName, "Server name must remain stable");

        using (var locked = File.Open(Path.Combine(path, "server.dpapi"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try
            {
                using var unexpected = Open(path, now);
                throw new InvalidOperationException("Renewal should fail while the leaf file prohibits replacement");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine("PASS safe failure: blocked renewal write");
            }
        }
        using (var unchanged = Open(path, now.AddDays(-40)))
            Require(unchanged.Server.Thumbprint == leaf, "Failed write altered the previous leaf");

        Renewed = Open(path, now);
        Require(Renewed.Server.Thumbprint != leaf, "The leaf must rotate near expiration");
        Require(!Renewed.Server.GetPublicKey().AsSpan().SequenceEqual(Original.Server.GetPublicKey()),
            "Leaf renewal must create a new key");
        Require(Renewed.Authority.Thumbprint == Original.Authority.Thumbprint &&
                Renewed.ServerName == Original.ServerName, "Renewal must preserve CA and name");
        Require(Renewed.Server.NotAfter > Original.Server.NotAfter, "Renewal must extend the validity");
        OtherInstallation = Open(Path.Combine(workspace, "other"), now);
        Require(OtherInstallation.Authority.Thumbprint != Renewed.Authority.Thumbprint &&
                OtherInstallation.ServerName != Renewed.ServerName, "Independent installations must have distinct identities");
        Console.WriteLine("PASS persistence, isolated installations and renewal with the same CA");
    }

    internal async Task CheckRestartAndFailures(CancellationToken token)
    {
        var path = Path.Combine(workspace, "primary");
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("No process path");
        var info = new ProcessStartInfo(executable) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(typeof(IdentityChecks).Assembly.Location);
        foreach (var arg in new[] { "--reload", path, Renewed.ServerName,
                     Renewed.Authority.Thumbprint, Renewed.Server.Thumbprint })
            info.ArgumentList.Add(arg);

        using var child = Process.Start(info) ?? throw new InvalidOperationException("Cannot restart identity check");
        await child.WaitForExitAsync(token);
        Require(child.ExitCode == 0, "Process restart did not recover the same identity");

        ExpectFailure<CryptographicException>(() => Open(path, now.AddYears(4)), "expired CA");
        ExpectFailure<CryptographicException>(() => Open(path, now.AddYears(-1)), "CA not yet valid");
        using (var current = Open(path, now))
            Require(current.Server.Thumbprint == Renewed.Server.Thumbprint, "CA validity failure changed the identity");

        var sharedPath = Path.Combine(workspace, "shared");
        var shared = Directory.CreateDirectory(sharedPath);
        var acl = shared.GetAccessControl();
        acl.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.WorldSid, null), FileSystemRights.Read, AccessControlType.Allow));
        shared.SetAccessControl(acl);
        ExpectFailure<UnauthorizedAccessException>(() => Open(sharedPath, now), "directory accessible to other users");

        var expiredPath = Path.Combine(workspace, "expired-leaf");
        using var expired = Open(expiredPath, now.AddDays(-100));
        using var recovered = Open(expiredPath, now);
        Require(expired.Server.NotAfter.ToUniversalTime() < now.UtcDateTime &&
                recovered.Server.NotAfter.ToUniversalTime() > now.UtcDateTime &&
                expired.Authority.Thumbprint == recovered.Authority.Thumbprint &&
                expired.Server.Thumbprint != recovered.Server.Thumbprint, "Expired leaf recovery failed");
        Console.WriteLine("PASS expired leaf renewed under its existing CA");

        var serverFile = Path.Combine(expiredPath, "server.dpapi");
        var corrupt = File.ReadAllBytes(serverFile);
        corrupt[^1] ^= 0x80;
        File.WriteAllBytes(serverFile, corrupt);
        ExpectFailure<CryptographicException>(() => Open(expiredPath, now), "corrupted DPAPI leaf");
        Require(File.ReadAllBytes(serverFile).AsSpan().SequenceEqual(corrupt), "Corrupt identity must not be overwritten");

        var authorityFile = Path.Combine(path, "authority.dpapi");
        var protectedCa = File.ReadAllBytes(authorityFile);
        var badCa = (byte[])protectedCa.Clone();
        badCa[^1] ^= 0x80;
        File.WriteAllBytes(authorityFile, badCa);
        ExpectFailure<InvalidDataException>(() => Open(path, now), "corrupted CA without renewal");
        File.Delete(authorityFile);
        ExpectFailure<InvalidDataException>(() => Open(path, now), "missing CA key");
        Require(!File.Exists(authorityFile), "Missing CA key must not be regenerated silently");
        File.WriteAllBytes(authorityFile, protectedCa);
        File.Delete(Path.Combine(path, "server.dpapi"));
        ExpectFailure<InvalidDataException>(() => Open(path, now), "missing leaf key");
        File.Delete(authorityFile);
        File.Delete(Path.Combine(path, "installation.dpapi"));
        ExpectFailure<InvalidDataException>(() => Open(path, now), "all identity records missing but marker remains");
    }

    internal static void Reload(string[] args)
    {
        using var identity = new TlsIdentityStore(args[1]).LoadOrCreate();
        Require(identity.ServerName == args[2] && identity.Authority.Thumbprint == args[3] &&
                identity.Server.Thumbprint == args[4], "Restart identity mismatch");
        Console.WriteLine("PASS identity persisted across Windows processes");
    }

    public void Dispose()
    {
        Original.Dispose();
        Renewed.Dispose();
        OtherInstallation.Dispose();
        DeleteFixture(workspace);
    }

    private static void DeleteFixture(string directory)
    {
        if (Path.GetDirectoryName(directory) == Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory) &&
            Path.GetFileName(directory).StartsWith("identity-tests-", StringComparison.Ordinal) &&
            Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }

    private static TlsIdentity Open(string path, DateTimeOffset now) =>
        new TlsIdentityStore(path, new FixedClock(now)).LoadOrCreate();

    private static void ExpectFailure<T>(Func<TlsIdentity> action, string scenario) where T : Exception
    {
        try
        {
            using var unexpected = action();
        }
        catch (T)
        {
            Console.WriteLine($"PASS safe failure: {scenario}");
            return;
        }
        throw new InvalidOperationException($"Expected safe failure: {scenario}");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
