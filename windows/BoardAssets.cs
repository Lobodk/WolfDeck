using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace WolfDeck;

internal sealed class BoardAssets(string directory)
{
    internal const int Limit = 8 * 1024 * 1024;
    private static readonly Regex AssetId = new("^[0-9a-f]{64}\\.(png|jpg|webp|svg|gif|mp4|webm)$");
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";
    private static readonly string[] Elements = ["svg", "g", "path", "rect", "circle", "ellipse", "polygon", "polyline", "line"];
    private static readonly string[] Attributes = ["viewBox", "width", "height", "x", "y", "cx", "cy", "rx", "ry", "r",
        "x1", "y1", "x2", "y2", "d", "points", "fill", "stroke", "stroke-width", "opacity", "transform",
        "fill-opacity", "stroke-opacity", "fill-rule", "stroke-linecap", "stroke-linejoin"];

    internal static bool ValidId(string id) => AssetId.IsMatch(id);
    internal string? Find(string id)
    {
        if (!ValidId(id)) return null;
        var path = Path.Combine(directory, id);
        return File.Exists(path) ? path : null;
    }

    internal string ImportFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant().TrimStart('.');
        if (ext == "jpeg") ext = "jpg";
        using var source = File.OpenRead(path);
        return Add(ext, Read(source, source.Length));
    }

    internal string ImportPng(byte[] bytes) => Add("png", bytes);

    private string Add(string type, byte[] bytes)
    {
        var id = Convert.ToHexStringLower(SHA256.HashData(bytes)) + "." + type;
        if (!ValidId(id) || !Format(type, bytes)) throw new InvalidDataException("Invalid media format.");
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, id);
        if (!File.Exists(target))
        {
            long used = Directory.EnumerateFiles(directory).Where(p => ValidId(Path.GetFileName(p)))
                .Sum(p => new FileInfo(p).Length);
            if (used + bytes.Length > 256L * 1024 * 1024)
                throw new InvalidDataException("Local media storage limit reached.");
            var pending = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllBytes(pending, bytes); File.Move(pending, target, overwrite: true); }
            finally { File.Delete(pending); }
        }
        return id;
    }

    internal void Export(string path, DeckProfile profile)
    {
        var staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(staging, FileMode.CreateNew))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                using (var manifest = archive.CreateEntry("profile.json").Open())
                    JsonSerializer.Serialize(manifest, WithoutApprovals(profile), BoardStore.Json);
                long total = 0;
                foreach (var id in References(profile))
                {
                    if (Find(id) is not string source) throw new InvalidDataException("Missing profile asset.");
                    total += new FileInfo(source).Length;
                    if (total > 48L * 1024 * 1024) throw new InvalidDataException("Profile media exceeds its limit.");
                    archive.CreateEntryFromFile(source, "media/" + id, CompressionLevel.NoCompression);
                }
            }
            File.Move(staging, path, overwrite: true);
        }
        finally { File.Delete(staging); }
    }

    internal DeckProfile Import(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length is <= 0 or > 52L * 1024 * 1024) throw new InvalidDataException("Invalid profile package size.");
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var entries = archive.Entries;
        if (entries.Count is < 1 or > 129 || entries.Select(x => x.FullName).Distinct(StringComparer.Ordinal).Count() != entries.Count ||
            archive.GetEntry("profile.json") is not { } manifest || manifest.Length > BoardStore.MaxBytes)
            throw new InvalidDataException("Invalid profile manifest.");
        using var json = manifest.Open();
        var profile = JsonSerializer.Deserialize<DeckProfile>(Read(json, manifest.Length), BoardStore.Json)
            ?? throw new InvalidDataException("Missing profile.");
        BoardStore.ValidateProfile(profile);
        var expected = References(profile).ToHashSet(StringComparer.Ordinal);
        long total = 0;
        foreach (var entry in entries.Where(e => e.FullName != "profile.json"))
        {
            if (!entry.FullName.StartsWith("media/", StringComparison.Ordinal) || !expected.Remove(entry.FullName[6..]))
                throw new InvalidDataException("Unexpected profile entry.");
            total += entry.Length;
            if (total > 48L * 1024 * 1024) throw new InvalidDataException("Profile media exceeds its limit.");
            using var media = entry.Open();
            var id = entry.FullName[6..];
            var bytes = Read(media, entry.Length);
            if (!id.StartsWith(Convert.ToHexStringLower(SHA256.HashData(bytes)) + ".", StringComparison.Ordinal) ||
                Add(Path.GetExtension(id)[1..], bytes) != id)
                throw new InvalidDataException("Profile media integrity failure.");
        }
        if (expected.Count != 0) throw new InvalidDataException("Profile media is incomplete.");
        return WithoutApprovals(profile) with
        {
            Id = Guid.NewGuid(),
            ForegroundApp = ""
        };
    }

    internal static DeckProfile WithoutApprovals(DeckProfile profile) => profile with
    {
        Pages = profile.Pages.Select(p => p with { Buttons = p.Buttons.Select(b => b.WithoutApprovals()).ToArray(),
            AlternateButtons = p.AlternateButtons?.Select(b => b.WithoutApprovals()).ToArray() }).ToArray()
    };

    internal static System.Collections.Generic.IEnumerable<string> References(DeckProfile profile) =>
        profile.Pages.SelectMany(p => p.AllButtons).SelectMany(b => new[] { b.Art.Asset, b.ActiveArt?.Asset, b.AutoIcon })
            .OfType<string>().Distinct(StringComparer.Ordinal);

    private static byte[] Read(Stream source, long length)
    {
        if (length is <= 0 or > Limit) throw new InvalidDataException("Invalid asset size.");
        var bytes = new byte[(int)length];
        source.ReadExactly(bytes);
        if (source.ReadByte() != -1) throw new InvalidDataException("Unexpected asset data.");
        return bytes;
    }

    private static bool Format(string type, byte[] bytes) => type switch
    {
        "png" => bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
        "jpg" => bytes.AsSpan().StartsWith(new byte[] { 255, 216, 255 }),
        "gif" => bytes.AsSpan().StartsWith("GIF87a"u8) || bytes.AsSpan().StartsWith("GIF89a"u8),
        "webp" => bytes.Length >= 12 && bytes.AsSpan().StartsWith("RIFF"u8) && bytes.AsSpan(8, 4).SequenceEqual("WEBP"u8),
        "mp4" => bytes.Length >= 12 && bytes.AsSpan(4, 4).SequenceEqual("ftyp"u8),
        "webm" => bytes.AsSpan().StartsWith(new byte[] { 0x1A, 0x45, 0xDF, 0xA3 }) &&
            bytes.AsSpan(0, Math.Min(bytes.Length, 256)).IndexOf("webm"u8) >= 0,
        "svg" => SafeSvg(bytes),
        _ => false
    };

    internal static bool SafeSvg(byte[] bytes)
    {
        if (bytes.Length > 256 * 1024) return false;
        try
        {
            using var source = new MemoryStream(bytes);
            using var reader = XmlReader.Create(source, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 256 * 1024
            });
            var doc = XDocument.Load(reader);
            return doc.Root?.Name == Svg + "svg" && doc.Descendants().Count() <= 512 &&
                !doc.DescendantNodes().Any(n => n is XProcessingInstruction or XCData) &&
                doc.Descendants().All(e => e.Name.Namespace == Svg && Elements.Contains(e.Name.LocalName) &&
                    e.Attributes().All(a => a.IsNamespaceDeclaration ? a.Value == Svg.NamespaceName :
                        a.Name.Namespace == XNamespace.None && Attributes.Contains(a.Name.LocalName) &&
                        !a.Value.Contains("url", StringComparison.OrdinalIgnoreCase) &&
                        !a.Value.Contains('\\') && !a.Value.Contains(':')));
        }
        catch (XmlException) { return false; }
    }
}
