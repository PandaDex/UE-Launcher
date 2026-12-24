namespace UeLaunch.Core;

public enum Severity { Good, Info, Warning, Problem }

public sealed record HealthFinding(Severity Severity, string Title, string Detail);

public static class ProjectHealth
{
    private const long GB = 1L << 30;

    public static List<HealthFinding> Check(ProjectInfo project, EngineInstall? engine, SizeSnapshot? size)
    {
        var findings = new List<HealthFinding>();
        void Add(Severity severity, string title, string detail) => findings.Add(new(severity, title, detail));
        bool Has(string name) => Directory.Exists(Path.Combine(project.Directory, name));

        if (engine is null)
            Add(Severity.Problem, "Engine not installed", project.EngineAssociation.Length == 0
                ? "The project does not name an engine. Pick one with Switch engine."
                : $"The project needs \"{project.EngineAssociation}\". Install it, or pick another with Switch engine.");
        else if (engine.EditorPath is null)
            Add(Severity.Problem, "Engine not compiled", $"The source build in {engine.Root} has no editor yet.");
        else
            Add(Severity.Good, "Engine available", $"Unreal Engine {engine.Version}");

        if (!Has("Content")) Add(Severity.Problem, "No Content folder", "Assets are normally stored here.");
        if (!File.Exists(Path.Combine(project.Directory, "Config", "DefaultEngine.ini")))
            Add(Severity.Warning, "No Config/DefaultEngine.ini", "The project will open with engine default settings.");
        if (project.HasSource && !Has("Binaries"))
            Add(Severity.Info, "C++ code not compiled", "The editor will offer to compile it on the first launch.");

        var vcs = VersionControl(project.Directory);
        if (vcs is null) Add(Severity.Warning, "No version control", "Mistakes cannot be undone. Set up Git from the Git tab, or take snapshots.");
        else
        {
            Add(Severity.Good, $"Version control: {vcs}", "");
            if (vcs == "Git"
                && Path.Exists(Path.Combine(project.Directory, ".git"))
                && !File.Exists(Path.Combine(project.Directory, ".gitignore")))
                Add(Severity.Warning, "No .gitignore", "Intermediate and Saved files may end up in the repository.");
        }

        if (size is not null)
        {
            var cache = size.Folders.GetValueOrDefault("Intermediate") + size.Folders.GetValueOrDefault("DerivedDataCache");
            if (cache > 5 * GB)
                Add(Severity.Info, "Large cache folders", $"{ByteSize.Format(cache)} can be cleaned. The editor rebuilds it when needed.");
            if (size.Folders.GetValueOrDefault("Saved") is > 10 * GB and var saved)
                Add(Severity.Info, "Large Saved folder", $"{ByteSize.Format(saved)} of logs, autosaves, crash reports and cooked data.");
        }

        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(project.Directory)!);
            if (drive.AvailableFreeSpace < 20 * GB)
                Add(Severity.Warning, "Low disk space", $"{ByteSize.Format(drive.AvailableFreeSpace)} left on {drive.Name}");
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { }

        return [.. findings.OrderByDescending(f => f.Severity)];
    }

    /// <summary>Looks in parent folders too, since a project can sit inside a larger repository.</summary>
    private static string? VersionControl(string directory)
    {
        for (var dir = directory; dir is not null; dir = Path.GetDirectoryName(dir))
        {
            if (Path.Exists(Path.Combine(dir, ".git"))) return "Git";
            if (Directory.Exists(Path.Combine(dir, ".plastic"))) return "Unity Version Control (Plastic SCM)";
            if (Directory.Exists(Path.Combine(dir, ".svn"))) return "Subversion";
            if (File.Exists(Path.Combine(dir, ".p4config")) || File.Exists(Path.Combine(dir, ".p4config.txt"))) return "Perforce";
        }
        return null;
    }
}

public sealed record CleanTarget(string Folder, string Description, bool Recommended, long Bytes);
public sealed record CleanResult(long FreedBytes, List<string> Failures);

public static class ProjectCleaner
{
    private static readonly (string Folder, string Description, bool Recommended)[] Known =
    [
        ("Intermediate", "Build files. Recreated on the next compile or launch.", true),
        ("DerivedDataCache", "Converted assets. The next launch recompiles shaders.", true),
        ("Saved/Logs", "Old editor logs.", true),
        ("Saved/Crashes", "Crash reports.", true),
        ("Saved/Cooked", "Cooked content. Recreated when you package.", true),
        ("Saved/StagedBuilds", "Staged builds. Recreated when you package.", false),
        ("Saved/ShaderDebugInfo", "Shader debugging dumps.", true),
        ("Binaries", "Compiled C++ code. You must rebuild before the project opens.", false),
    ];

    public static async Task<List<CleanTarget>> FindAsync(ProjectInfo project, CancellationToken ct = default)
    {
        var targets = new List<CleanTarget>();
        foreach (var (folder, description, recommended) in Known)
        {
            // Without source code, Binaries cannot be rebuilt.
            if (folder == "Binaries" && !project.HasSource) continue;
            var path = Path.Combine(project.Directory, folder);
            if (!Directory.Exists(path) || IsLink(project.Directory, folder)) continue;
            var size = await FolderSizeScanner.ScanAsync(path, ct: ct).ConfigureAwait(false);
            if (size.TotalBytes > 0) targets.Add(new(folder, description, recommended, size.TotalBytes));
        }
        return targets;
    }

    public static async Task<CleanResult> CleanAsync(ProjectInfo project, IEnumerable<CleanTarget> targets, IProgress<string>? progress = null)
    {
        if (!File.Exists(project.Path)) throw new FileNotFoundException("The project no longer exists.", project.Path);
        if (await Task.Run(() => UnrealProcesses.IsEditing(project.Path)).ConfigureAwait(false))
            throw new InvalidOperationException("The project is open in the editor. Close it first.");

        long freed = 0;
        var failures = new List<string>();
        foreach (var target in targets)
        {
            if (!Known.Any(k => k.Folder == target.Folder) || IsLink(project.Directory, target.Folder)) continue;
            var path = Path.Combine(project.Directory, target.Folder);
            progress?.Report($"Deleting {target.Folder}");
            await Task.Run(() => Delete(new DirectoryInfo(path), failures)).ConfigureAwait(false);
            var left = Directory.Exists(path) ? (await FolderSizeScanner.ScanAsync(path).ConfigureAwait(false)).TotalBytes : 0;
            freed += Math.Max(0, target.Bytes - left);
        }
        return new(freed, failures);
    }

    /// <summary>True if any part of the relative path is a link, which could point outside the project.</summary>
    private static bool IsLink(string root, string relative)
    {
        foreach (var part in relative.Split('/'))
        {
            root = Path.Combine(root, part);
            if (new DirectoryInfo(root) is { Exists: true } info && (info.Attributes & FileAttributes.ReparsePoint) != 0) return true;
        }
        return false;
    }

    private static void Delete(DirectoryInfo directory, List<string> failures)
    {
        try
        {
            foreach (var entry in directory.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }))
            {
                if (entry is DirectoryInfo child && (child.Attributes & FileAttributes.ReparsePoint) == 0)
                {
                    Delete(child, failures);
                    continue;
                }
                try
                {
                    if ((entry.Attributes & FileAttributes.ReadOnly) != 0) entry.Attributes &= ~FileAttributes.ReadOnly;
                    entry.Delete(); // for a link this removes the link, not what it points to
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failures.Add(entry.FullName); }
            }
            if ((directory.Attributes & FileAttributes.ReadOnly) != 0) directory.Attributes &= ~FileAttributes.ReadOnly;
            if (!directory.EnumerateFileSystemInfos().Any()) directory.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failures.Add(directory.FullName); }
    }
}
