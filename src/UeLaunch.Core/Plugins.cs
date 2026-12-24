using System.Text.Json;

namespace UeLaunch.Core;

public sealed record PluginInfo(string Name, string Title, string Description, string Version, string Author, string Directory, bool? Enabled);

public static class PluginReader
{
    /// <summary>Plugins stored in the project, plus engine plugins the project switches on or off.</summary>
    public static List<PluginInfo> ForProject(ProjectInfo project)
    {
        var states = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllBytes(project.Path), UprojectFile.ReadOptions);
            if (json.RootElement.TryGetProperty("Plugins", out var plugins) && plugins.ValueKind == JsonValueKind.Array)
            {
                foreach (var plugin in plugins.EnumerateArray())
                {
                    if (Text(plugin, "Name") is { Length: > 0 } name)
                        states[name] = !plugin.TryGetProperty("Enabled", out var enabled) || enabled.ValueKind != JsonValueKind.False;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }

        var result = new List<PluginInfo>();
        foreach (var plugin in In(Path.Combine(project.Directory, "Plugins")))
        {
            result.Add(plugin with { Enabled = states.Remove(plugin.Name, out var enabled) ? enabled : plugin.Enabled ?? true });
        }
        result.AddRange(states.Select(s => new PluginInfo(s.Key, s.Key, "Engine plugin", "", "", "", s.Value)));
        return [.. result.OrderBy(p => p.Directory.Length == 0).ThenBy(p => p.Title, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Plugins added to an engine from Fab or the old marketplace.</summary>
    public static List<PluginInfo> ForEngine(EngineInstall engine) =>
        [.. In(Path.Combine(engine.Root, "Engine", "Plugins", "Marketplace")).OrderBy(p => p.Title, StringComparer.OrdinalIgnoreCase)];

    private static IEnumerable<PluginInfo> In(string root)
    {
        var pending = new Stack<(string Path, int Depth)>();
        pending.Push((root, 0));
        while (pending.TryPop(out var item))
        {
            string[] files, folders;
            try
            {
                if (!Directory.Exists(item.Path)) continue;
                files = Directory.GetFiles(item.Path, "*.uplugin");
                folders = files.Length > 0 || item.Depth >= 4 ? [] : Directory.GetDirectories(item.Path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var file in files) yield return Read(file);
            foreach (var folder in folders) pending.Push((folder, item.Depth + 1));
        }
    }

    private static PluginInfo Read(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        var directory = Path.GetDirectoryName(file)!;
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllBytes(file), UprojectFile.ReadOptions);
            var root = json.RootElement;
            bool? enabled = root.TryGetProperty("EnabledByDefault", out var e) && e.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? e.ValueKind == JsonValueKind.True : null;
            return new(name, Text(root, "FriendlyName") is { Length: > 0 } title ? title : name,
                Text(root, "Description"), Text(root, "VersionName"), Text(root, "CreatedBy"), directory, enabled);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return new(name, name, "The .uplugin file could not be read", "", "", directory, null);
        }
    }

    private static string Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
}
