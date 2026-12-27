using System.Buffers.Binary;
using System.Security.Cryptography;
using WolfDeck.Updates;

namespace WolfDeck.Setup;

internal sealed class InstallerPayload : IDisposable
{
    private readonly FileStream source;
    private readonly long packageStart;
    private readonly long packageSize;
    internal InstallAuthorization Authorization { get; }
    internal long StubLength => packageStart;

    private InstallerPayload(FileStream source, long packageStart, long packageSize, InstallAuthorization authorization)
    {
        this.source = source;
        this.packageStart = packageStart;
        this.packageSize = packageSize;
        Authorization = authorization;
    }

    internal static InstallerPayload Open(string path, UpdateTrust trust)
    {
        var stream = File.OpenRead(path);
        try
        {
            Span<byte> footer = stackalloc byte[24];
            stream.Seek(-footer.Length, SeekOrigin.End);
            stream.ReadExactly(footer);
            if (!footer[16..].SequenceEqual("WDSETUP1"u8)) throw new InvalidDataException("Incorrect installer capsule.");
            long package = BinaryPrimitives.ReadInt64LittleEndian(footer);
            int metadata = BinaryPrimitives.ReadInt32LittleEndian(footer[8..]);
            int signature = BinaryPrimitives.ReadInt32LittleEndian(footer[12..]);
            if (package is < 1 or > UpdateTrust.PackageLimit || metadata is < 1 or > UpdateTrust.DelegationLimit || signature != 64)
                throw new InvalidDataException("Invalid installer capsule lengths.");
            long start = stream.Length - footer.Length - metadata - signature - package;
            if (start <= 0) throw new InvalidDataException("Incomplete installer capsule.");
            stream.Position = start + package;
            byte[] authorization = new byte[metadata], signed = new byte[signature];
            stream.ReadExactly(authorization);
            stream.ReadExactly(signed);
            var verified = trust.VerifyInstaller(authorization, signed);
            if (verified.Package.Size != package) throw new InvalidDataException("Installer payload length differs from signature.");
            return new(stream, start, package, verified);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    internal void WriteVerifiedPackage(string path)
    {
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        VerifyPackage(output);
    }

    internal void VerifyPackage(Stream output)
    {
        source.Position = packageStart;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        CopyBytes(output, packageSize, hash);
        if (!CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), Convert.FromHexString(Authorization.Package.Sha256)))
            throw new InvalidDataException("Installer payload hash differs from signature.");
    }

    internal void WriteMaintenance(string path)
    {
        source.Position = 0;
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        CopyBytes(output, StubLength, null);
    }

    private void CopyBytes(Stream output, long remaining, IncrementalHash? hash)
    {
        var buffer = new byte[65536];
        while (remaining > 0)
        {
            int read = source.Read(buffer, 0, (int)Math.Min(remaining, buffer.Length));
            if (read == 0) throw new InvalidDataException("Incomplete installer capsule.");
            output.Write(buffer, 0, read);
            hash?.AppendData(buffer, 0, read);
            remaining -= read;
        }
    }

    public void Dispose() => source.Dispose();
}
