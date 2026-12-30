using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;

namespace WolfDeck.Updates;

public sealed record UpdateVersion(int Major, int Minor, int Patch, int? Beta, int Revision = 0, char Hotfix = '\0') : IComparable<UpdateVersion>
{
    private static readonly Regex Format = new(@"\A(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})(?:\.([1-9][0-9]{0,8}))?([A-Za-z])?(?:-beta(?:\.([1-9][0-9]{0,8}))?)?\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static UpdateVersion Parse(string? value)
    {
        var m = Format.Match(value ?? "");
        if (!m.Success) throw new InvalidDataException("Invalid update version.");
        int Part(int index) => int.Parse(m.Groups[index].Value, CultureInfo.InvariantCulture);
        return new(Part(1), Part(2), Part(3), value!.Contains("-beta", StringComparison.Ordinal)
            ? m.Groups[6].Success ? Part(6) : 0 : null,
            m.Groups[4].Success ? Part(4) : 0,
            m.Groups[5].Success ? char.ToUpperInvariant(m.Groups[5].Value[0]) : '\0');
    }

    public int CompareTo(UpdateVersion? other) => other is null ? 1 :
        (Major, Minor, Patch, Revision, Hotfix, Beta ?? int.MaxValue)
            .CompareTo((other.Major, other.Minor, other.Patch, other.Revision, other.Hotfix, other.Beta ?? int.MaxValue));

    public override string ToString()
    {
        string version = Revision == 0 ? FormattableString.Invariant($"{Major}.{Minor}.{Patch}")
            : FormattableString.Invariant($"{Major}.{Minor}.{Patch}.{Revision}");
        if (Hotfix != '\0') version += Hotfix;
        return Beta switch
        {
            null => version,
            0 => version + "-beta",
            _ => version + FormattableString.Invariant($"-beta.{Beta}")
        };
    }

    public static UpdateVersion FromFile(string executable) =>
        Parse(System.Diagnostics.FileVersionInfo.GetVersionInfo(executable).ProductVersion?.Split('+', 2)[0]);
}

public sealed record ReleaseAsset(string Name, string Platform, long Size, string Sha256);

public sealed record UpdateManifest(int Schema, string Repository, string Version, string Channel, long Sequence,
    int KeyEpoch, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt, string Notes, ReleaseAsset[] Assets);

public sealed record SigningDelegation(int Schema, string Repository, int Epoch, string PublicKey,
    DateTimeOffset NotBefore, DateTimeOffset NotAfter);

public sealed record InstallAuthorization(int Schema, string Repository, string Purpose, string Version,
    ReleaseAsset Package);

public sealed record VerifiedUpdate(UpdateManifest Manifest, UpdateVersion Version, ReleaseAsset Package, string Digest);

public sealed class UpdateTrust
{
    public const string Repository = "Lobodk/WolfDeck";
    public const string ManifestFile = "manifest.json";
    public const string SignatureFile = "manifest.sig";
    public const string DelegationFile = "update-key.json";
    public const string DelegationSignatureFile = "update-key.sig";
    public const string PackageFile = "WolfDeck-Portable-x64.zip";
    public const string SetupFile = "WolfDeck-Setup-x64.exe";
    public const string AndroidFile = "WolfDeck-Android.apk";
    public const int ManifestLimit = 64 * 1024;
    public const int DelegationLimit = 4096;
    public const long PackageLimit = 512 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 8
    };
    private readonly Ed25519PublicKeyParameters root;

    public static string? EmbeddedPublicKey => typeof(UpdateTrust).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .SingleOrDefault(a => a.Key == "WolfDeckUpdatePublicKey")?.Value;

    public UpdateTrust(string publicKey) => root = ReadKey(publicKey);

    private static Ed25519PublicKeyParameters ReadKey(string encoded)
    {
        try
        {
            if (string.IsNullOrEmpty(encoded) || encoded.Length > 90) throw new FormatException();
            return PublicKeyFactory.CreateKey(Convert.FromBase64String(encoded)) as Ed25519PublicKeyParameters
                ?? throw new FormatException();
        }
        catch (Exception error) when (error is FormatException or IOException or ArgumentException)
        {
            throw new InvalidDataException("An official Ed25519 public key is required.", error);
        }
    }

    public VerifiedUpdate Verify(byte[] manifest, byte[] signature, byte[]? delegation, byte[]? delegationSignature,
        DateTimeOffset now)
    {
        var signingKey = root;
        int epoch = 0;
        if (delegation is not null || delegationSignature is not null)
        {
            if (delegation is null || delegationSignature is null) throw new InvalidDataException("Incomplete delegation.");
            VerifySignature(root, delegation, delegationSignature, DelegationLimit);
            var value = Decode<SigningDelegation>(delegation);
            if (value.Schema != 1 || value.Repository != Repository || value.Epoch < 1 ||
                value.NotBefore > now || value.NotAfter <= now || value.NotAfter - value.NotBefore > TimeSpan.FromDays(366))
                throw new InvalidDataException("Invalid signing delegation.");
            signingKey = ReadKey(value.PublicKey);
            epoch = value.Epoch;
        }

        VerifySignature(signingKey, manifest, signature, ManifestLimit);
        var release = Decode<UpdateManifest>(manifest);
        var version = UpdateVersion.Parse(release.Version);
        if (release.Schema != 1 || release.Repository != Repository || release.Sequence < 1 || release.KeyEpoch != epoch ||
            release.Channel != (version.Beta.HasValue ? "beta" : "stable") ||
            release.IssuedAt > now.AddMinutes(5) || release.ExpiresAt <= now ||
            release.ExpiresAt <= release.IssuedAt || release.ExpiresAt - release.IssuedAt > TimeSpan.FromDays(180) ||
            release.Notes is null || release.Notes.Length > 12_000 ||
            release.Assets is not { Length: 3 } || release.Assets.Any(asset => asset is null ||
                asset.Size is < 1 or > PackageLimit || asset.Sha256?.Length != 64 || !asset.Sha256.All(char.IsAsciiHexDigit)))
            throw new InvalidDataException("Invalid signed update manifest.");

        RequireAsset(release, SetupFile, "win-x64");
        RequireAsset(release, AndroidFile, "android");
        return new(release, version, RequireAsset(release, PackageFile, "win-x64"),
            Convert.ToHexString(SHA256.HashData(manifest)));
    }

    public InstallAuthorization VerifyInstaller(byte[] manifest, byte[] signature)
    {
        VerifySignature(root, manifest, signature, DelegationLimit);
        var setup = Decode<InstallAuthorization>(manifest);
        _ = UpdateVersion.Parse(setup.Version);
        if (setup.Schema != 1 || setup.Repository != Repository || setup.Purpose != "install" ||
            setup.Package is not { Name: PackageFile, Platform: "win-x64", Size: > 0 and <= PackageLimit } ||
            setup.Package.Sha256?.Length != 64 || !setup.Package.Sha256.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("Incorrect signed installer authorization.");
        return setup;
    }

    private static ReleaseAsset RequireAsset(UpdateManifest release, string name, string platform)
    {
        var matches = release.Assets.Where(asset => asset.Name == name && asset.Platform == platform).ToArray();
        return matches.Length == 1 ? matches[0] : throw new InvalidDataException("Incorrect signed asset inventory.");
    }

    private static T Decode<T>(byte[] data)
    {
        try
        {
            using var document = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 8 });
            CheckUnique(document.RootElement);
            return document.Deserialize<T>(Json) ?? throw new JsonException();
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Invalid update JSON.", error);
        }
    }

    private static void CheckUnique(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (!keys.Add(property.Name)) throw new JsonException("Duplicate property.");
                CheckUnique(property.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray()) CheckUnique(item);
    }

    private static void VerifySignature(Ed25519PublicKeyParameters key, byte[] payload, byte[] signature, int maximum)
    {
        if (payload.Length == 0 || payload.Length > maximum || signature.Length != 64)
            throw new InvalidDataException("Invalid Ed25519 signature envelope.");
        var verifier = new Ed25519Signer();
        verifier.Init(false, key);
        verifier.BlockUpdate(payload, 0, payload.Length);
        if (!verifier.VerifySignature(signature)) throw new InvalidDataException("Incorrect Ed25519 signature.");
    }
}
