using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DeviceRepo.Updater;

/// <summary>
/// Makes an image file that is safe to load. The file comes from the server, which may have been broken into, and an image
/// file can bring any number of images under any name. One that calls itself like the image of the helper, or of another
/// program on the computer, would take its place. So only the parts of one image are copied, and every name is chosen here.
/// </summary>
public static class ServerImage
{
    private const long Most = 4L << 30;

    public static void Prepare(string source, string sha256, string target, string name, string version, string architecture)
    {
        var copy = target + ".gz";
        try
        {
            // First a copy, so that the file cannot change between the check and the use.
            using (var from = new FileStream(source, FileMode.Open, FileAccess.Read))
            using (var to = new FileStream(copy, FileMode.Create))
            {
                Copy(from, to, Most);
                to.Position = 0;
                if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(to)), sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The downloaded file is damaged.");
            }

            var small = new Dictionary<string, byte[]>();
            Read(copy, entry =>
            {
                // The descriptions are small. The layers are not needed yet.
                if (entry.Length > 1_000_000 || entry.DataStream is null) return;
                var buffer = new MemoryStream();
                entry.DataStream.CopyTo(buffer);
                small[entry.Name] = buffer.ToArray();
            });
            if (!small.TryGetValue("manifest.json", out var list) || JsonNode.Parse(list) is not JsonArray { Count: 1 } images) throw new InvalidDataException("The file does not hold exactly one image.");
            var configName = (string)images[0]!["Config"]!;
            var layers = images[0]!["Layers"]!.AsArray().Select(l => (string)l!).ToList();
            if (!small.TryGetValue(configName, out var config)) throw new InvalidDataException("The image has no description.");
            var made = (string?)JsonNode.Parse(config)!["architecture"];
            if (made != architecture) throw new InvalidDataException($"The new version is made for {made} processors, and this computer has {architecture}.");

            // New names for the parts as well: a layer called index.json would be read as a list of more images.
            var names = layers.Distinct().Select((layer, i) => (layer, Name: $"layer-{i}.tar")).ToDictionary(l => l.layer, l => l.Name);
            var wanted = names.Keys.ToHashSet();
            using var output = new FileStream(target, FileMode.Create);
            using var writer = new TarWriter(output, TarEntryFormat.Pax);
            Read(copy, entry =>
            {
                if (!wanted.Remove(entry.Name)) return;
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) throw new InvalidDataException("The image has a part that is not a file.");
                // Through a file, because the writer has to know the length before.
                using var part = new FileStream(target + ".part", new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.ReadWrite, Options = FileOptions.DeleteOnClose });
                entry.DataStream?.CopyTo(part);
                part.Position = 0;
                writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, names[entry.Name]) { DataStream = part });
            });
            if (wanted.Count > 0) throw new InvalidDataException("Parts of the image are missing.");
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "config.json") { DataStream = new MemoryStream(config) });
            var manifest = new JsonArray(new JsonObject { ["Config"] = "config.json", ["RepoTags"] = new JsonArray($"{name}:{version}"), ["Layers"] = new JsonArray([.. layers.Select(l => (JsonNode)names[l])]) });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "manifest.json") { DataStream = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(manifest)) });
        }
        catch (Exception ex) when (ex is JsonException or NullReferenceException or InvalidOperationException) { throw new InvalidDataException("The file is not a server image."); }
        finally { File.Delete(copy); }
    }

    private static void Read(string file, Action<TarEntry> each)
    {
        using var stream = File.OpenRead(file);
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using var reader = new TarReader(gzip);
        long total = 0;
        while (reader.GetNextEntry() is { } entry)
        {
            if ((total += entry.Length) > Most) throw new InvalidDataException("The image is too large.");
            each(entry);
        }
    }

    private static void Copy(Stream from, Stream to, long most)
    {
        var buffer = new byte[1 << 20];
        long total = 0;
        for (int read; (read = from.Read(buffer)) > 0;)
        {
            if ((total += read) > most) throw new InvalidDataException("The file is too large.");
            to.Write(buffer, 0, read);
        }
    }
}
