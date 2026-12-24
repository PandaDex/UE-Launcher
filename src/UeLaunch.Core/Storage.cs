using System.Text.Json;
using System.Text.Json.Serialization;

namespace UeLaunch.Core;

public sealed class SizeSnapshot
{
    public long TotalBytes { get; set; }
    public long FileCount { get; set; }
    public int UnreadableFolders { get; set; }
    public DateTime ScannedAtUtc { get; set; }

    /// <summary>Bytes per top-level folder. Loose files in the root use the empty key.</summary>
    public Dictionary<string, long> Folders { get; set; } = [];
}

public sealed class ProjectRecord
{
    public string Path { get; set; } = "";
    public bool Favorite { get; set; }
    public bool Hidden { get; set; }
    public DateTime? LaunchedAtUtc { get; set; }
    public SizeSnapshot? Size { get; set; }
}

public sealed class EngineRecord
{
    public string Path { get; set; } = "";
    public string? Nickname { get; set; }
    public bool Hidden { get; set; }
    public bool Manual { get; set; }
    public DateTime? LaunchedAtUtc { get; set; }
    public SizeSnapshot? Size { get; set; }
}

public sealed class LaunchProfile
{
    public string Name { get; set; } = "";
    public string Arguments { get; set; } = "";
}

public sealed class AppSettings
{
    public List<string> ScanFolders { get; set; } = [];
    public bool MeasureAutomatically { get; set; } = true;
    public bool CheckForUpdates { get; set; } = true;
    public bool GentleScanning { get; set; }
    public bool CloseAfterLaunch { get; set; }
    public string? SnapshotFolder { get; set; }
    public string? VaultFolder { get; set; }
    public string Theme { get; set; } = "Launchpad";
    /// <summary>Empty for the theme's own accent.</summary>
    public string Accent { get; set; } = "";
    public bool UseGraphicsCard { get; set; }
    public double UiScale { get; set; } = 1;
    public bool ListView { get; set; }
    public string Sort { get; set; } = "Opened";
    public double WindowWidth { get; set; } = 1240;
    public double WindowHeight { get; set; } = 800;
}

public sealed class AppState
{
    public AppSettings Settings { get; set; } = new();
    public List<ProjectRecord> Projects { get; set; } = [];
    public List<EngineRecord> Engines { get; set; } = [];
    public List<LaunchProfile> Profiles { get; set; } =
    [
        new() { Name = "Standalone game", Arguments = "-game -windowed -ResX=1280 -ResY=720 -log" },
        new() { Name = "DirectX 11", Arguments = "-dx11" },
        new() { Name = "Dedicated server", Arguments = "-server -log" },
    ];
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AppState))]
internal sealed partial class StateJson : JsonSerializerContext;

/// <summary>Owns the saved state. Use from the UI thread; disk writes happen in the background.</summary>
public sealed class StateStore
{
    private readonly string _file;
    private readonly Lock _writeLock = new();
    private long _version;
    private long _written;

    public StateStore(string directory)
    {
        _file = Path.Combine(directory, "state.json");
        State = Load();
    }

    public static string DefaultDirectory =>
        FindDirectory(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));

    /// <summary>Moves the data saved under the app's first name, so nothing is lost by the rename.</summary>
    internal static string FindDirectory(string appData)
    {
        var current = Path.Combine(appData, "UE Launcher");
        var old = Path.Combine(appData, "UeLaunch");
        if (Directory.Exists(current) || !Directory.Exists(old)) return current;
        try { Directory.Move(old, current); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return old; }
        return current;
    }

    public AppState State { get; }
    public string FilePath => _file;

    /// <summary>Raised on a background thread when saving fails.</summary>
    public event Action<Exception>? SaveFailed;

    public ProjectRecord Project(string path)
    {
        var record = State.Projects.Find(p => PathUtil.Same(p.Path, path));
        if (record is null) State.Projects.Add(record = new ProjectRecord { Path = path });
        return record;
    }

    public EngineRecord Engine(string path)
    {
        var record = State.Engines.Find(e => PathUtil.Same(e.Path, path));
        if (record is null) State.Engines.Add(record = new EngineRecord { Path = path });
        return record;
    }

    public void Save()
    {
        var (bytes, version) = Capture();
        _ = Task.Run(() => Write(bytes, version));
    }

    public void SaveNow()
    {
        var (bytes, version) = Capture();
        Write(bytes, version);
    }

    private (byte[], long) Capture() =>
        (JsonSerializer.SerializeToUtf8Bytes(State, StateJson.Default.AppState), Interlocked.Increment(ref _version));

    private void Write(byte[] bytes, long version)
    {
        lock (_writeLock)
        {
            if (version <= _written) return; // a newer state is already on disk
            try
            {
                AtomicFile.Write(_file, s => s.Write(bytes));
                _written = version;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                SaveFailed?.Invoke(e);
            }
        }
    }

    private AppState Load()
    {
        if (!File.Exists(_file)) return new AppState();
        try
        {
            using var stream = File.OpenRead(_file);
            return JsonSerializer.Deserialize(stream, StateJson.Default.AppState) ?? new AppState();
        }
        catch (JsonException)
        {
            // Keep the damaged file so nothing is lost for good.
            File.Copy(_file, _file + ".corrupt", overwrite: true);
            return new AppState();
        }
    }
}
