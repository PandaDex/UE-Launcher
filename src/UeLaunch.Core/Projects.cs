using System.Globalization;
using System.IO.Enumeration;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UeLaunch.Core;

public sealed record ProjectInfo
{
    public required string Path { get; init; }
    public required string Name { get; init; }
    public required string EngineAssociation { get; init; }
    public required bool HasSource { get; init; }
    public required DateTime CreatedUtc { get; init; }
    public required DateTime? OpenedUtc { get; init; }
    public required string? Thumbnail { get; init; }
    public required string? Branch { get; init; }
    public string Directory => System.IO.Path.GetDirectoryName(Path)!;
}

public sealed record EditorHistory(Dictionary<string, DateTime?> RecentProjects, HashSet<string> ProjectFolders);

public static partial class ProjectDiscovery
{
    private const int MaxDepth = 4;

    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "Binaries", "Intermediate", "DerivedDataCache", "Saved", "Content", "Source", "Config",
        "$RECYCLE.BIN", "System Volume Information", "Windows",
    };

    public static List<ProjectInfo> Find(IEnumerable<string> scanFolders, IEnumerable<string> knownProjects, CancellationToken ct = default)
    {
        var history = ReadEditorHistory(EditorSettingsRoot);
        var paths = new HashSet<string>(PathUtil.Comparer);

        foreach (var known in knownProjects)
        {
            if (File.Exists(known)) paths.Add(known);
        }
        foreach (var recent in history.RecentProjects.Keys)
        {
            // The editor also remembers tools shipped inside the engine, such as LiveLinkHub.
            if (File.Exists(recent) && !IsEngineTool(recent)) paths.Add(recent);
        }
        foreach (var root in scanFolders.Concat(history.ProjectFolders).Select(PathUtil.TryNormalize).OfType<string>().Distinct(PathUtil.Comparer))
        {
            if (Directory.Exists(root)) Walk(root, 0, paths, ct);
        }

        var projects = new List<ProjectInfo>(paths.Count);
        foreach (var path in paths)
        {
            ct.ThrowIfCancellationRequested();
            history.RecentProjects.TryGetValue(path, out var opened);
            if (Read(path, opened) is { } project) projects.Add(project);
        }
        return projects;
    }

    private static string EditorSettingsRoot => OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UnrealEngine")
        : OperatingSystem.IsMacOS()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library/Application Support/Epic/UnrealEngine")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config/Epic/UnrealEngine");

    /// <summary>Every editor version keeps its recent projects and project folders in EditorSettings.ini.</summary>
    internal static EditorHistory ReadEditorHistory(string settingsRoot)
    {
        var recent = new Dictionary<string, DateTime?>(PathUtil.Comparer);
        var folders = new HashSet<string>(PathUtil.Comparer);
        try
        {
            if (!Directory.Exists(settingsRoot)) return new(recent, folders);
            foreach (var version in Directory.EnumerateDirectories(settingsRoot))
            {
                var config = Path.Combine(version, "Saved", "Config");
                if (!Directory.Exists(config)) continue;
                foreach (var platform in Directory.EnumerateDirectories(config))
                {
                    var file = Path.Combine(platform, "EditorSettings.ini");
                    if (File.Exists(file)) ReadEditorSettings(file, recent, folders);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return new(recent, folders);
    }

    private static void ReadEditorSettings(string file, Dictionary<string, DateTime?> recent, HashSet<string> folders)
    {
        const string recentKey = "RecentlyOpenedProjectFiles=";
        const string folderKey = "CreatedProjectPaths=";
        foreach (var line in File.ReadLines(file))
        {
            if (line.StartsWith(folderKey, StringComparison.Ordinal))
            {
                if (PathUtil.TryNormalize(line[folderKey.Length..]) is { } folder) folders.Add(folder);
            }
            else if (line.StartsWith(recentKey, StringComparison.Ordinal))
            {
                var value = line[recentKey.Length..];
                DateTime? opened = null;
                if (RecentEntry().Match(value) is { Success: true } match) // UE5 format; UE4 stores only the path
                {
                    value = match.Groups[1].Value;
                    if (DateTime.TryParseExact(match.Groups[2].Value, "yyyy.MM.dd-HH.mm.ss", CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time)) opened = time;
                }
                if (PathUtil.TryNormalize(value) is not { } path) continue;
                if (!recent.TryGetValue(path, out var previous) || previous is null || opened > previous) recent[path] = opened ?? previous;
            }
        }
    }

    [GeneratedRegex("""ProjectName="([^"]+)"(?:,LastOpenTime=([\d.\-]+))?""")]
    private static partial Regex RecentEntry();

    private static bool IsEngineTool(string project)
    {
        for (var dir = Path.GetDirectoryName(project); dir is not null; dir = Path.GetDirectoryName(dir))
        {
            if (Path.GetFileName(dir).Equals("Engine", StringComparison.OrdinalIgnoreCase)
                && File.Exists(Path.Combine(dir, "Build", "Build.version"))) return true;
        }
        return false;
    }

    private static void Walk(string directory, int depth, HashSet<string> found, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var children = new List<string>();
        var isProject = false;
        try
        {
            foreach (var (path, isDirectory) in new FileSystemEnumerable<(string, bool)>(
                         directory, (ref FileSystemEntry e) => (e.ToFullPath(), e.IsDirectory),
                         new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true })
                     {
                         ShouldIncludePredicate = (ref FileSystemEntry e) =>
                             e.IsDirectory || e.FileName.EndsWith(".uproject", StringComparison.OrdinalIgnoreCase),
                     })
            {
                if (!isDirectory)
                {
                    found.Add(path);
                    isProject = true;
                }
                else children.Add(path);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }

        if (isProject || depth >= MaxDepth) return;
        var isEngine = EngineDiscovery.IsEngineRoot(directory);
        foreach (var child in children)
        {
            var name = Path.GetFileName(child);
            if (name.StartsWith('.') || SkippedFolders.Contains(name)) continue;
            if (isEngine && name is "Engine" or "Templates" or "Samples" or "FeaturePacks") continue;
            Walk(child, depth + 1, found, ct);
        }
    }

    public static ProjectInfo? Read(string path, DateTime? openedUtc = null)
    {
        try
        {
            var directory = Path.GetDirectoryName(path)!;
            var name = Path.GetFileNameWithoutExtension(path);
            var association = "";
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllBytes(path), UprojectFile.ReadOptions);
                if (json.RootElement.ValueKind == JsonValueKind.Object
                    && json.RootElement.TryGetProperty("EngineAssociation", out var value)
                    && value.ValueKind == JsonValueKind.String) association = value.GetString()!;
            }
            catch (JsonException) { }

            string[] thumbnails = [Path.Combine(directory, name + ".png"), Path.Combine(directory, "Saved", "AutoScreenshot.png")];
            var log = new FileInfo(Path.Combine(directory, "Saved", "Logs", name + ".log"));
            if (log.Exists && (openedUtc is null || log.LastWriteTimeUtc > openedUtc)) openedUtc = log.LastWriteTimeUtc;

            return new ProjectInfo
            {
                Path = path,
                Name = name,
                EngineAssociation = association,
                HasSource = Directory.Exists(Path.Combine(directory, "Source")),
                CreatedUtc = File.GetCreationTimeUtc(path),
                OpenedUtc = openedUtc,
                Thumbnail = thumbnails.FirstOrDefault(File.Exists),
                Branch = Git.ReadBranch(directory),
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>Edits a .uproject in place, keeping fields this app does not know about.</summary>
public static class UprojectFile
{
    internal static readonly JsonDocumentOptions ReadOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    public static void SetEngine(string path, string association) =>
        Edit(path, root => root["EngineAssociation"] = JsonValue.Create(association));

    public static void SetPlugin(string path, string plugin, bool enabled) => Edit(path, root =>
    {
        if (root["Plugins"] is not JsonArray plugins) root["Plugins"] = plugins = [];
        var entry = plugins.OfType<JsonObject>().FirstOrDefault(p =>
            string.Equals((string?)p["Name"], plugin, StringComparison.OrdinalIgnoreCase));
        if (entry is null) plugins.Add((JsonNode)new JsonObject { ["Name"] = JsonValue.Create(plugin), ["Enabled"] = JsonValue.Create(enabled) });
        else entry["Enabled"] = JsonValue.Create(enabled);
    });

    private static void Edit(string path, Action<JsonObject> change)
    {
        var root = JsonNode.Parse(File.ReadAllBytes(path), documentOptions: ReadOptions) as JsonObject
                   ?? throw new JsonException("The .uproject file is not a JSON object.");
        change(root);
        AtomicFile.Write(path, stream =>
        {
            using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
            {
                Indented = true, IndentCharacter = '\t', IndentSize = 1, NewLine = "\r\n",
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            });
            root.WriteTo(writer);
        });
    }
}
