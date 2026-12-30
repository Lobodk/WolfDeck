using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.X509;
using WolfDeck.Identity;
using WolfDeck.Setup;
using WolfDeck.Updates;

if (args is ["--release-fallback", var current, var expected])
{
    var officialTrust = new UpdateTrust(UpdateTrust.EmbeddedPublicKey!);
    var installed = UpdateVersion.Parse(current);
    var proposed = UpdateVersion.Parse(expected);
    using var throttled = new ReleaseClient(officialTrust, new ThrottledReleaseHttp());
    var offer = await throttled.Check("stable", installed, default);
    Check(offer?.Update.Version == proposed, "official stable offer with a throttled API");
    Check(await throttled.Check("stable", proposed, default) is null, "current version is not offered");
    try
    {
        await throttled.Check("beta", installed, default);
        throw new Exception("A stable update was offered on the beta channel.");
    }
    catch (ReleaseRateLimitedException) { }
    using var foreign = new ReleaseClient(officialTrust,
        new ThrottledReleaseHttp(new Uri("https://example.invalid/Lobodk/WolfDeck/releases/tag/v" + expected)));
    await RejectAsync(() => foreign.Check("stable", installed, default), "foreign latest redirect");
    using var corrupt = new ReleaseClient(officialTrust, new ThrottledReleaseHttp(corruptSignature: true));
    await RejectAsync(() => corrupt.Check("stable", installed, default), "invalid signature on fallback");
    Console.WriteLine($"PASS throttled API, signed v{expected}, channel/version filters, hostile redirect and bad signature");
    return;
}

if (args is ["--live-stable", var currentLive, var expectedLive])
{
    using var live = new ReleaseClient(new UpdateTrust(UpdateTrust.EmbeddedPublicKey!));
    var offer = await live.Check("stable", UpdateVersion.Parse(currentLive), default);
    Check(offer?.Update.Version == UpdateVersion.Parse(expectedLive), "live stable update version");
    Console.WriteLine($"PASS live stable v{currentLive} → v{expectedLive} (signed sequence {offer!.Update.Manifest.Sequence})");
    return;
}

if (args is ["--verify-root", var directory])
{
    var verifier = new UpdateTrust(UpdateTrust.EmbeddedPublicKey!);
    byte[] Read(string name, int maximum) => InstallLayout.ReadSmall(Path.Combine(directory, name), maximum);
    var official = verifier.Verify(Read(UpdateTrust.ManifestFile, UpdateTrust.ManifestLimit),
        Read(UpdateTrust.SignatureFile, 64), null, null, DateTimeOffset.UtcNow);
    foreach (var asset in official.Manifest.Assets)
        using (InstallTransaction.OpenVerifiedPackage(Path.Combine(directory, asset.Name), asset)) { }
    using var capsule = InstallerPayload.Open(Path.Combine(directory, UpdateTrust.SetupFile), verifier);
    capsule.VerifyPackage(Stream.Null);
    Console.WriteLine($"PASS official pinned signatures and all artifacts for {official.Version}");
    return;
}

if (args is ["--child", var marker])
{
    File.WriteAllText(marker, "ready");
    return;
}

if (args.Length is not (3 or 4)) throw new ArgumentException("Expected test folder, old/new executables and optional production ZIP.");
string root = Path.Combine(Path.GetFullPath(args[0]), Guid.NewGuid().ToString("N"));
var layout = new InstallLayout(Path.Combine(root, "program"), Path.Combine(root, "data"));
var transaction = new InstallTransaction(layout);
var now = DateTimeOffset.UtcNow;
var key = new Ed25519PrivateKeyParameters(new SecureRandom());
var other = new Ed25519PrivateKeyParameters(new SecureRandom());
string Public(Ed25519PrivateKeyParameters privateKey) => Convert.ToBase64String(
    SubjectPublicKeyInfoFactory.CreateSubjectPublicKeyInfo(privateKey.GeneratePublicKey()).GetEncoded());
var trust = new UpdateTrust(Public(key));

byte[] old = Package(args[1]);
byte[] next = Package(args[2]);
var oldVersion = UpdateVersion.FromFile(args[1]);
var nextVersion = UpdateVersion.FromFile(args[2]);
Check(nextVersion.CompareTo(oldVersion) > 0, "test fixture versions");
var package = Describe(UpdateTrust.PackageFile, "win-x64", next);
string channel = nextVersion.Beta.HasValue ? "beta" : "stable";
var manifest = new UpdateManifest(1, UpdateTrust.Repository, nextVersion.ToString(), channel, 3, 0,
    now.AddMinutes(-1), now.AddDays(1), "fixture",
    [Describe(UpdateTrust.SetupFile, "win-x64", [1]), package, Describe(UpdateTrust.AndroidFile, "android", [2])]);
byte[] data = Encode(manifest);
byte[] signature = Sign(key, data);
var valid = trust.Verify(data, signature, null, null, now);
Reject(() => trust.Verify(data, Sign(other, data), null, null, now), "incorrect signature");
Reject(() => trust.Verify([.. data, 32], signature, null, null, now), "modified manifest");
Reject(() => Verify(manifest with { Repository = "local/not-wolfdeck" }), "repository substitution");
Reject(() => Verify(manifest with { ExpiresAt = now.AddSeconds(-1) }), "expired manifest");
string otherChannel = channel == "beta" ? "stable" : "beta";
Reject(() => Verify(manifest with { Channel = otherChannel }), "incorrect channel");
Reject(() => Verify(manifest with { Assets = [package with { Platform = "linux" }, .. manifest.Assets.Where(x => x != package)] }),
    "incorrect platform");
byte[] delegation = Encode(new SigningDelegation(1, UpdateTrust.Repository, 2, Public(other), now.AddMinutes(-1), now.AddDays(30)));
byte[] rotated = Encode(manifest with { KeyEpoch = 2, Sequence = 4 });
var delegated = trust.Verify(rotated, Sign(other, rotated), delegation, Sign(key, delegation), now);
Reject(() => trust.Verify(rotated, Sign(other, rotated), delegation, Sign(other, delegation), now), "untrusted delegation");
layout.Observe(valid, oldVersion);
layout.Observe(valid, oldVersion);
Reject(() => layout.Observe(valid, nextVersion), "already installed");
Reject(() => layout.Observe(Verify(manifest with { Sequence = 2 }), oldVersion), "sequence replay");
Reject(() => layout.Observe(Verify(manifest with { Notes = "changed sequence" }), oldVersion), "sequence reuse");
layout.Observe(delegated, oldVersion);
Reject(() => layout.Observe(Verify(manifest with { Sequence = 5 }), oldVersion), "key rollback");
Console.WriteLine("PASS Ed25519, repository, version, expiry, platform, replay and delegated rotation");

var url = new Uri($"https://github.com/{UpdateTrust.Repository}/releases/download/v{nextVersion}/");
var api = Encode(new[] { new { draft = false, prerelease = nextVersion.Beta.HasValue, tag_name = "v" + nextVersion,
    assets = new[] { UpdateTrust.ManifestFile, UpdateTrust.SignatureFile, UpdateTrust.SetupFile, UpdateTrust.PackageFile, UpdateTrust.AndroidFile }
        .Select(name => new { name }) } });
var handler = new FakeHttp(uri => uri.Host == "api.github.com" ? new ByteArrayContent(api) : uri.Segments[^1] switch
{
    UpdateTrust.ManifestFile => new ByteArrayContent(data),
    UpdateTrust.SignatureFile => new ByteArrayContent(signature),
    UpdateTrust.PackageFile => new ByteArrayContent(next),
    _ => throw new InvalidOperationException("Unexpected network request")
});
using var client = new ReleaseClient(trust, handler);
var available = await client.Check(channel, oldVersion, default) ?? throw new Exception("Update not detected.");
Check(await client.Check(otherChannel, oldVersion, default) is null && await client.Check(channel, nextVersion, default) is null,
    "channel or installed version filter");
await client.Download(available, layout.Download(Guid.NewGuid()), null, default);
foreach (var failed in new[] { next[..^1], next.Select((v, i) => i == 0 ? (byte)(v ^ 1) : v).ToArray() })
{
    string stage = layout.Download(Guid.NewGuid());
    using var corrupt = new ReleaseClient(trust, new FakeHttp(_ => new ByteArrayContent(failed)));
    await RejectAsync(() => corrupt.Download(available, stage, null, default), "incorrect/incomplete archive");
    Check(!File.Exists(Path.Combine(stage, UpdateTrust.PackageFile)) && !File.Exists(Path.Combine(stage, "package.partial")), "partial download survived");
}
string cancelled = layout.Download(Guid.NewGuid());
using (var cancel = new CancellationTokenSource())
using (var slow = new ReleaseClient(trust, new FakeHttp(_ => new StreamContent(new SlowStream(next, cancel)))))
{
    try { await slow.Download(available, cancelled, null, cancel.Token); throw new Exception("Cancellation ignored."); }
    catch (OperationCanceledException) { }
    Check(!File.Exists(Path.Combine(cancelled, "package.partial")), "cancelled download survived");
}
using var redirect = new ReleaseClient(trust, new FakeHttp(_ => new ByteArrayContent([]), new("http://release-assets.githubusercontent.com/file")));
await RejectAsync(() => redirect.Download(available, layout.Download(Guid.NewGuid()), null, default), "non-HTTPS redirect");
Check(url.Scheme == "https" && handler.Calls.Any(uri => uri.Host == "github.com"), "official HTTPS endpoint");
Console.WriteLine("PASS release check, progress/download, redirect policy, modified and incomplete files, and cancellation");

byte[] installJson = Encode(new InstallAuthorization(1, UpdateTrust.Repository, "install", nextVersion.ToString(), package));
string capsulePath = Path.Combine(root, "test-setup.exe");
using (var capsuleFile = File.Create(capsulePath))
{
    capsuleFile.Write("test stub"u8);
    capsuleFile.Write(next);
    capsuleFile.Write(installJson);
    capsuleFile.Write(Sign(key, installJson));
    byte[] footer = new byte[24];
    BinaryPrimitives.WriteInt64LittleEndian(footer, next.Length);
    BinaryPrimitives.WriteInt32LittleEndian(footer.AsSpan(8), installJson.Length);
    BinaryPrimitives.WriteInt32LittleEndian(footer.AsSpan(12), 64);
    "WDSETUP1"u8.CopyTo(footer.AsSpan(16));
    capsuleFile.Write(footer);
}
using (var capsule = InstallerPayload.Open(capsulePath, trust))
    capsule.VerifyPackage(Stream.Null);
using (var tamper = File.OpenWrite(capsulePath))
{
    tamper.Position = "test stub"u8.Length;
    tamper.WriteByte((byte)(next[0] ^ 1));
}
using (var capsule = InstallerPayload.Open(capsulePath, trust))
    Reject(() => capsule.VerifyPackage(Stream.Null), "modified installer capsule");

string identityPath = Path.Combine(layout.DataRoot, "TlsIdentity");
string profile = Path.Combine(layout.DataRoot, "profiles.json");
var access = new IntegrationCredentials(Path.Combine(layout.DataRoot, "Integrations"));
string tlsName;
using (transaction.Lock())
{
    transaction.Apply(new MemoryStream(old), oldVersion, executable =>
    {
        Check(File.Exists(executable) && !Directory.Exists(identityPath) && string.IsNullOrEmpty(access.Load().ObsPassword), "initial state was not clean");
        return true;
    });
    using (var identity = new TlsIdentityStore(identityPath).LoadOrCreate()) tlsName = identity.ServerName;
    access.Save(new(false, 4455, "isolated-test-value", ""));
    File.WriteAllText(profile, "{\"profile\":\"isolated test\"}");
    using (var unsafeZip = new MemoryStream())
    {
        using (var archive = new ZipArchive(unsafeZip, ZipArchiveMode.Create, leaveOpen: true)) archive.CreateEntry("../escape.txt");
        unsafeZip.Position = 0;
        Reject(() => transaction.Apply(unsafeZip, nextVersion, _ => true), "archive traversal");
        Check(!File.Exists(Path.Combine(layout.ProgramRoot, "escape.txt")), "archive escaped staging");
    }
    Reject(() => transaction.Apply(new MemoryStream(next), nextVersion, _ => false), "failed restart");
    Check(UpdateVersion.FromFile(layout.Executable) == oldVersion, "previous files were not recovered");
    Directory.Move(layout.Current, Path.Combine(layout.ProgramRoot, "previous"));
    File.WriteAllBytes(Path.Combine(layout.ProgramRoot, "install.pending"), [1]);
    transaction.Recover();
    Check(UpdateVersion.FromFile(layout.Executable) == oldVersion, "interrupted transaction was not recovered");
    using Stream candidate = args.Length == 4 ? File.OpenRead(args[3]) : new MemoryStream(next);
    transaction.Apply(candidate, nextVersion, executable =>
    {
        Check(UpdateVersion.FromFile(executable) == nextVersion, "new executable not selected");
        var marker = Path.Combine(root, "child.ready");
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("--child");
        start.ArgumentList.Add(marker);
        using var child = Process.Start(start)!;
        return child.WaitForExit(5000) && child.ExitCode == 0 && File.Exists(marker);
    });
    Reject(() => transaction.Apply(new MemoryStream(old), oldVersion, _ => true), "old installer");
    using (var identity = new TlsIdentityStore(identityPath).LoadOrCreate()) Check(identity.ServerName == tlsName, "TLS state changed");
    Check(File.Exists(profile) && access.Load().ObsPassword == "isolated-test-value", "user state lost");
    transaction.RemoveProgram();
    Check(!File.Exists(layout.Executable) && File.Exists(profile) && access.Load().ObsPassword == "isolated-test-value", "uninstall lost user data");
}
Console.WriteLine("PASS signed setup capsule, clean install, failed restart and rollback, child restart handshake, DPAPI/TLS/profile preservation and uninstall keeping data");

VerifiedUpdate Verify(UpdateManifest value)
{
    byte[] bytes = Encode(value);
    return trust.Verify(bytes, Sign(key, bytes), null, null, now);
}

static void Check(bool success, string label) { if (!success) throw new Exception(label); }
static void Reject(Action action, string label)
{
    try { action(); }
    catch (IOException) { return; }
    catch (InvalidDataException) { return; }
    throw new Exception("Accepted " + label);
}
static async Task RejectAsync(Func<Task> action, string label)
{
    try { await action(); }
    catch (InvalidDataException) { return; }
    throw new Exception("Accepted " + label);
}
static byte[] Encode<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
static ReleaseAsset Describe(string name, string platform, byte[] bytes) =>
    new(name, platform, bytes.LongLength, Convert.ToHexString(SHA256.HashData(bytes)));
static byte[] Sign(Ed25519PrivateKeyParameters key, byte[] data)
{
    var engine = new Ed25519Signer();
    engine.Init(true, key);
    engine.BlockUpdate(data, 0, data.Length);
    return engine.GenerateSignature();
}
static byte[] Package(string executable)
{
    using var buffer = new MemoryStream();
    using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        zip.CreateEntryFromFile(executable, InstallLayout.ApplicationName);
    return buffer.ToArray();
}

sealed class FakeHttp(Func<Uri, HttpContent> body, Uri? redirect = null) : HttpMessageHandler
{
    internal List<Uri> Calls { get; } = [];
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Calls.Add(request.RequestUri!);
        var response = new HttpResponseMessage(redirect is null ? HttpStatusCode.OK : HttpStatusCode.Found);
        response.Content = body(request.RequestUri!);
        response.Headers.Location = redirect;
        return Task.FromResult(response);
    }
}

sealed class ThrottledReleaseHttp(Uri? untrustedLatest = null, bool corruptSignature = false) :
    DelegatingHandler(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.RequestUri!.Host == "api.github.com")
        {
            var limited = new HttpResponseMessage(HttpStatusCode.Forbidden);
            limited.Headers.Add("X-RateLimit-Remaining", "0");
            return Task.FromResult(limited);
        }
        if (untrustedLatest is not null && request.RequestUri.AbsolutePath.EndsWith("/latest", StringComparison.Ordinal))
        {
            var moved = new HttpResponseMessage(HttpStatusCode.Found);
            moved.Headers.Location = untrustedLatest;
            return Task.FromResult(moved);
        }
        if (corruptSignature && request.RequestUri.AbsolutePath.EndsWith("/" + UpdateTrust.SignatureFile, StringComparison.Ordinal))
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[64]) });
        }
        return base.SendAsync(request, token);
    }
}

sealed class SlowStream(byte[] data, CancellationTokenSource cancellation) : MemoryStream(data)
{
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
    {
        cancellation.Cancel();
        return ValueTask.FromCanceled<int>(token);
    }
}
