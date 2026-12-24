using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Win32;

namespace UeLaunch.Core;

public sealed class EngineInstall
{
    public required string Root { get; init; }
    public required string Version { get; init; }
    public required bool IsSourceBuild { get; init; }

    /// <summary>Null when a source build has not been compiled yet.</summary>
    public required string? EditorPath { get; init; }

    /// <summary>Names a .uproject can use in EngineAssociation to mean this engine.</summary>
    public HashSet<string> Associations { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string ShortVersion => string.Join('.', Version.Split('.').Take(2));
}

public static class EngineDiscovery
{
    private static readonly string Platform =
        OperatingSystem.IsWindows() ? "Win64" : OperatingSystem.IsMacOS() ? "Mac" : "Linux";

    public static List<EngineInstall> Find(IEnumerable<string> manualFolders)
    {
        var engines = new Dictionary<string, EngineInstall>(PathUtil.Comparer);

        void Add(string? path, string? association)
        {
            if (PathUtil.TryNormalize(path) is not { } root) return;
            if (!engines.TryGetValue(root, out var engine))
            {
                engine = Read(root);
                if (engine is null) return;
                engines[root] = engine;
            }
            if (!string.IsNullOrEmpty(association)) engine.Associations.Add(association);
        }

        if (OperatingSystem.IsWindows())
        {
            foreach (var (path, association) in FromRegistry()) Add(path, association);
            var installed = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Epic", "UnrealEngineLauncher", "LauncherInstalled.dat");
            foreach (var (path, association) in FromLauncherFile(installed)) Add(path, association);
        }
        foreach (var folder in manualFolders) Add(folder, null);

        foreach (var engine in engines.Values)
        {
            if (!engine.IsSourceBuild) engine.Associations.Add(engine.ShortVersion);
        }
        return [.. engines.Values.OrderByDescending(e => System.Version.TryParse(e.Version, out var v) ? v : new Version())];
    }

    public static bool IsEngineRoot(string directory) =>
        File.Exists(Path.Combine(directory, "Engine", "Build", "Build.version"));

    public static EngineInstall? Read(string root)
    {
        if (!IsEngineRoot(root)) return null;
        string version;
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "Engine", "Build", "Build.version")));
            version = $"{json.RootElement.GetProperty("MajorVersion").GetInt32()}." +
                      $"{json.RootElement.GetProperty("MinorVersion").GetInt32()}." +
                      $"{json.RootElement.GetProperty("PatchVersion").GetInt32()}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException
                                      or InvalidOperationException or FormatException)
        {
            return null;
        }

        var binaries = Path.Combine(root, "Engine", "Binaries", Platform);
        string[] names = OperatingSystem.IsWindows() ? ["UnrealEditor.exe", "UE4Editor.exe"]
            : OperatingSystem.IsMacOS() ? ["UnrealEditor.app/Contents/MacOS/UnrealEditor", "UE4Editor.app/Contents/MacOS/UE4Editor"]
            : ["UnrealEditor", "UE4Editor"];
        var editor = names.Select(n => Path.Combine(binaries, n)).FirstOrDefault(File.Exists);
        var isSource = !File.Exists(Path.Combine(root, "Engine", "Build", "InstalledBuild.txt"));
        if (editor is null && !isSource) return null; // leftovers of an uninstalled engine

        return new EngineInstall { Root = root, Version = version, EditorPath = editor, IsSourceBuild = isSource };
    }

    /// <summary>Follows the editor's own rules: an empty association means the engine that contains the project.</summary>
    public static EngineInstall? Resolve(string association, string projectDirectory, IReadOnlyList<EngineInstall> engines) =>
        association.Length == 0
            ? engines.FirstOrDefault(e => PathUtil.IsInside(projectDirectory, e.Root))
            : engines.FirstOrDefault(e => e.Associations.Contains(association));

    internal static List<(string Path, string Association)> FromLauncherFile(string file)
    {
        var found = new List<(string, string)>();
        try
        {
            if (!File.Exists(file)) return found;
            using var json = JsonDocument.Parse(File.ReadAllBytes(file));
            foreach (var item in json.RootElement.GetProperty("InstallationList").EnumerateArray())
            {
                // Plugins installed into an engine are listed too, with the engine's folder.
                var name = item.GetProperty("AppName").GetString();
                var path = item.GetProperty("InstallLocation").GetString();
                if (path is not null && name?.StartsWith("UE_", StringComparison.Ordinal) == true) found.Add((path, name[3..]));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException) { }
        return found;
    }

    [SupportedOSPlatform("windows")]
    private static List<(string Path, string Association)> FromRegistry()
    {
        var found = new List<(string, string)>();
        try
        {
            using (var installed = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\EpicGames\Unreal Engine"))
            {
                foreach (var name in installed?.GetSubKeyNames() ?? [])
                {
                    using var key = installed!.OpenSubKey(name);
                    if (key?.GetValue("InstalledDirectory") is string path) found.Add((path, name));
                }
            }
            using var builds = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Epic Games\Unreal Engine\Builds");
            foreach (var name in builds?.GetValueNames() ?? [])
            {
                if (builds!.GetValue(name) is string path) found.Add((path, name));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return found;
    }
}
