
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace UeLaunch.Core;

public sealed record VaultItem(string Title, string Type, string Category, string Engines, string? Url, string? Thumbnail, string Directory);

public static class FabVault
{
    private const int TailBytes = 64 * 1024;
    private const uint BinaryMagic = 0x44BEC00C;

    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "VaultCache");

    public static List<VaultItem> Find(string folder)
    {
        var items = new List<VaultItem>();
        try
        {
            if (!Directory.Exists(folder)) return items;
            foreach (var directory in Directory.EnumerateDirectories(folder))
            {
                var manifest = Path.Combine(directory, "manifest");
                if (File.Exists(manifest) && Read(directory, manifest) is { } item) items.Add(item);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return [.. items.OrderBy(i => i.Title, StringComparer.OrdinalIgnoreCase)];
    }

    private static VaultItem? Read(string directory, string manifest)
    {
        try
        {
            var fields = ReadCustomFields(manifest);
            string Get(string key) => fields.GetValueOrDefault(key, "");
            var title = Get("Vault.TitleText");
            var data = Path.Combine(directory, "data");
            var url = Get("Vault.ActionURL");
            return new(
                title.Length > 0 ? title : Path.GetFileName(directory),
                Get("Vault.Type") switch { "AssetPack" or "ContentPack" => "Content pack", "Project" => "Project", "Plugin" => "Plugin", "" => "Asset", var t => t },
                Get("Vault.Filters"),
                EngineRange(Get("CompatibleApps")),
                url.StartsWith("https://", StringComparison.Ordinal) ? url : null,
                Directory.Exists(data) ? Directory.EnumerateFiles(data, "*.png").FirstOrDefault() : null,
                directory);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { return null; }
    }

    /// <summary>The file list in a manifest can take many MB. The useful fields come last, so only the end is read.</summary>
    internal static Dictionary<string, string> ReadCustomFields(string manifest)
    {
        var result = new Dictionary<string, string>();
        using var stream = File.OpenRead(manifest);
        Span<byte> magic = stackalloc byte[4];
        if (stream.ReadAtLeast(magic, 4, throwOnEndOfStream: false) == 4 && BinaryPrimitives.ReadUInt32LittleEndian(magic) == BinaryMagic)
            return ReadBinaryFields(stream);
        var tail = new byte[Math.Min(TailBytes, stream.Length)];
        stream.Seek(-tail.Length, SeekOrigin.End);
        stream.ReadExactly(tail);
        var key = "\"CustomFields\""u8;
        var start = tail.AsSpan().LastIndexOf(key);
        if (start < 0) return result;
        start += key.Length;
        var brace = tail.AsSpan(start).IndexOf((byte)'{');
        if (brace < 0) return result;
        var reader = new Utf8JsonReader(tail.AsSpan(start + brace));
        using var json = JsonDocument.ParseValue(ref reader);
        foreach (var field in json.RootElement.EnumerateObject())
        {
            if (field.Value.ValueKind == JsonValueKind.String) result[field.Name] = field.Value.GetString()!;
        }
        return result;
    }

    /// <summary>
    /// Epic's binary manifest: a header, then sections that each start with their own size.
    /// Custom fields are the fourth section, so the large chunk and file lists can be skipped.
    /// </summary>
    private static Dictionary<string, string> ReadBinaryFields(FileStream file)
    {
        const int storedCompressed = 1, sectionsBefore = 3, maxFields = 1000;
        using var header = new BinaryReader(file, Encoding.UTF8, leaveOpen: true);
        var headerSize = header.ReadInt32();
        file.Seek(8 + 8 + 20, SeekOrigin.Begin); // magic, header size, two data sizes, SHA-1
        var compressed = (header.ReadByte() & storedCompressed) != 0;
        file.Seek(headerSize, SeekOrigin.Begin);

        using Stream body = compressed ? new BufferedStream(new ZLibStream(file, CompressionMode.Decompress)) : file;
        using var reader = new BinaryReader(body);
        for (var i = 0; i < sectionsBefore; i++) Skip(reader, reader.ReadInt32() - 4);
        reader.ReadInt32(); // section size
        reader.ReadByte(); // section version
        var count = reader.ReadInt32();
        if (count is < 0 or > maxFields) throw new InvalidDataException("Unexpected manifest layout.");
        var keys = new string[count];
        for (var i = 0; i < count; i++) keys[i] = ReadString(reader);
        var result = new Dictionary<string, string>(count);
        foreach (var key in keys) result[key] = ReadString(reader);
        return result;
    }

    private static void Skip(BinaryReader reader, int bytes)
    {
        if (bytes < 0) throw new InvalidDataException("Unexpected manifest layout.");
        if (reader.BaseStream.CanSeek)
        {
            reader.BaseStream.Seek(bytes, SeekOrigin.Current);
            return;
        }
        Span<byte> buffer = stackalloc byte[4096];
        while (bytes > 0)
        {
            var read = reader.Read(buffer[..Math.Min(buffer.Length, bytes)]);
            if (read == 0) throw new EndOfStreamException();
            bytes -= read;
        }
    }

    /// <summary>Unreal's string format: a positive length means single bytes, a negative one UTF-16. Both end with a zero.</summary>
    private static string ReadString(BinaryReader reader)
    {
        const int maxLength = 1 << 16;
        var length = reader.ReadInt32();
        if (length is < -maxLength or > maxLength) throw new InvalidDataException("Unexpected manifest layout.");
        var text = length < 0 ? Encoding.Unicode.GetString(reader.ReadBytes(-length * 2)) : Encoding.UTF8.GetString(reader.ReadBytes(length));
        return text.TrimEnd('\0');
    }

    internal static string EngineRange(string compatibleApps)
    {
        var versions = compatibleApps.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(a => a.Replace("UE_", "")).Select(a => Version.TryParse(a, out var v) ? v : null).OfType<Version>().Order().ToList();
        return versions.Count switch { 0 => "", 1 => $"UE {versions[0]}", _ => $"UE {versions[0]} to {versions[^1]}" };
    }
}
