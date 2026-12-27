using System.Security.Cryptography;
using System.Text.Json;
using System.IO.Compression;

namespace WolfDeck.Updates;

public sealed class InstallLayout(string programRoot, string dataRoot)
{
    public const string ApplicationName = "WolfDeck.exe";
    public const string MaintenanceName = "WolfDeck.Maintenance.exe";
    public string ProgramRoot { get; } = Path.GetFullPath(programRoot);
    public string DataRoot { get; } = Path.GetFullPath(dataRoot);
    public string Current => Path.Combine(ProgramRoot, "current");
    public string Executable => Path.Combine(Current, ApplicationName);
    public string Maintenance => Path.Combine(ProgramRoot, MaintenanceName);
    public string Downloads => Path.Combine(DataRoot, "Updates");
    public string Download(Guid id) => Path.Combine(Downloads, id.ToString("N"));
    public string Health(Guid id) => Path.Combine(ProgramRoot, $"health-{id:N}");
    public bool IsInstalledProcess => string.Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), Current,
        StringComparison.OrdinalIgnoreCase);

    public static InstallLayout User()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(local)) throw new IOException("Missing Windows local application data path.");
        return new(Path.Combine(local, "Programs", "WolfDeck"), Path.Combine(local, "WolfDeckInstalled"));
    }

    public void Observe(VerifiedUpdate update, UpdateVersion installed)
    {
        if (update.Version.CompareTo(installed) <= 0) throw new InvalidDataException("Older or already installed version.");
        Directory.CreateDirectory(Downloads);
        RefuseLinks(Downloads);
        using var gate = new FileStream(Path.Combine(Downloads, "sequence.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        string path = Path.Combine(Downloads, "sequence.json");
        if (File.Exists(path))
        {
            RefuseLinks(path);
            var old = JsonSerializer.Deserialize<Seen>(ReadSmall(path, 1024)) ?? throw new InvalidDataException("Invalid update state.");
            if (old.Sequence < 1 || old.Epoch < 0 || old.Digest?.Length != 64 || !old.Digest.All(char.IsAsciiHexDigit))
                throw new InvalidDataException("Invalid update state.");
            if (update.Manifest.KeyEpoch < old.Epoch || update.Manifest.Sequence < old.Sequence ||
                update.Manifest.Sequence == old.Sequence && update.Digest != old.Digest)
                throw new InvalidDataException("Replayed or rolled-back update.");
            if (update.Digest == old.Digest) return;
        }
        WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(new Seen(update.Manifest.Sequence, update.Manifest.KeyEpoch, update.Digest)));
    }

    public static void WriteAtomic(string path, byte[] bytes)
    {
        string pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(pending, path, overwrite: true);
        }
        finally { File.Delete(pending); }
    }

    public static byte[] ReadSmall(string path, int maximum)
    {
        RefuseLinks(path);
        using var input = File.OpenRead(path);
        if (input.Length > maximum) throw new InvalidDataException("Update metadata too large.");
        byte[] bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new InvalidDataException("Update metadata changed.");
        return bytes;
    }

    public static void RefuseLinks(string path)
    {
        for (string? item = Path.GetFullPath(path); item is not null; item = Path.GetDirectoryName(item))
            if ((Directory.Exists(item) || File.Exists(item)) && (File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Unexpected link in WolfDeck storage.");
    }

    private sealed record Seen(long Sequence, int Epoch, string Digest);
}

public sealed class InstallTransaction(InstallLayout layout)
{
    private string Journal => Path.Combine(layout.ProgramRoot, "install.pending");
    private string Previous => Path.Combine(layout.ProgramRoot, "previous");
    private string Stage => Path.Combine(layout.ProgramRoot, "staging");

    public FileStream Lock()
    {
        InstallLayout.RefuseLinks(layout.ProgramRoot);
        Directory.CreateDirectory(layout.ProgramRoot);
        var path = Path.Combine(layout.ProgramRoot, "install.lock");
        InstallLayout.RefuseLinks(path);
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    // The caller holds Lock for recover, apply and removal.
    public void Recover()
    {
        InstallLayout.RefuseLinks(layout.Current);
        InstallLayout.RefuseLinks(Previous);
        InstallLayout.RefuseLinks(Stage);
        if (File.Exists(Journal))
        {
            byte[] marker = InstallLayout.ReadSmall(Journal, 1);
            if (marker.Length != 1 || marker[0] > 1) throw new InvalidDataException("Invalid installation journal.");
            if (Directory.Exists(Previous))
            {
                DeleteTree(layout.Current);
                Directory.Move(Previous, layout.Current);
            }
            else if (marker[0] == 0) DeleteTree(layout.Current);
            else if (!Directory.Exists(layout.Current)) throw new IOException("Previous installation unavailable.");
            File.Delete(Journal);
        }
        DeleteTree(Previous);
        DeleteTree(Stage);
    }

    public void Apply(Stream archive, UpdateVersion version, Func<string, bool> startAndConfirm)
    {
        Recover();
        bool existing = Directory.Exists(layout.Current);
        if (existing && version.CompareTo(UpdateVersion.FromFile(layout.Executable)) <= 0)
            throw new InvalidDataException("Cannot replace the installed version with this package.");
        try
        {
            Directory.CreateDirectory(Stage);
            Extract(archive, Stage);
            if (UpdateVersion.FromFile(Path.Combine(Stage, InstallLayout.ApplicationName)) != version)
                throw new InvalidDataException("Package executable does not have the signed version.");

            InstallLayout.WriteAtomic(Journal, [existing ? (byte)1 : (byte)0]);
            if (existing) Directory.Move(layout.Current, Previous);
            Directory.Move(Stage, layout.Current);
            if (!startAndConfirm(layout.Executable)) throw new IOException("Updated application could not start.");
            File.Delete(Journal);
        }
        catch
        {
            Recover();
            throw;
        }
        // A locked backup does not undo a successful update. Launch/recovery retries its cleanup.
        try { DeleteTree(Previous); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void RemoveProgram()
    {
        Recover();
        DeleteTree(layout.Current);
    }

    public static void DeleteTree(string path)
    {
        InstallLayout.RefuseLinks(path);
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
    }

    public static FileStream OpenVerifiedPackage(string file, ReleaseAsset asset)
    {
        InstallLayout.RefuseLinks(file);
        var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (stream.Length != asset.Size || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(stream),
                Convert.FromHexString(asset.Sha256))) throw new InvalidDataException("Package no longer matches the signature.");
            stream.Position = 0;
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static void Extract(Stream source, string destination)
    {
        using var zip = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count is < 1 or > 3000) throw new InvalidDataException("Unexpected package entry count.");
        long remaining = 1024L * 1024 * 1024;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            string path = entry.FullName;
            bool directory = path.EndsWith('/');
            var segments = path.TrimEnd('/').Split('/');
            if (segments.Any(InvalidSegment) || !seen.Add(string.Join('/', segments)) ||
                (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 ||
                ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000 || entry.Length > remaining)
                throw new InvalidDataException("Invalid Windows package entry.");
            remaining -= entry.Length;
            string target = Path.Combine(destination, Path.Combine(segments));
            if (directory)
            {
                if (entry.Length != 0) throw new InvalidDataException("Invalid Windows package directory.");
                Directory.CreateDirectory(target);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input = entry.Open();
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var buffer = new byte[65536];
            long written = 0;
            int count;
            while ((count = input.Read(buffer)) != 0)
            {
                written += count;
                if (written > entry.Length) throw new InvalidDataException("Invalid package expansion.");
                output.Write(buffer, 0, count);
            }
            if (written != entry.Length) throw new InvalidDataException("Incomplete package entry.");
        }
    }

    private static bool InvalidSegment(string part)
    {
        if (part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') ||
            part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.Contains('\\')) return true;
        string stem = part.Split('.')[0].ToUpperInvariant();
        return stem is "CON" or "NUL" or "PRN" or "AUX" or "CONIN$" or "CONOUT$" ||
            stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
            && "123456789¹²³".Contains(stem[3]);
    }
}
