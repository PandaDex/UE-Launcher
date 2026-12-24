using System.Reflection;
using System.Runtime.InteropServices;

namespace UeLaunch.App.Services;

/// <summary>What this copy of the app is and where it runs. The commit is written into the app by a build step in the project file.</summary>
public static class BuildInfo
{
    private static readonly Assembly App = typeof(BuildInfo).Assembly;

    public static string Version { get; } = App.GetName().Version?.ToString(3) ?? "unknown";
    public static string Platform { get; } = $"{SystemName()}, {ArchitectureName()}";

    public static string Commit { get; } = Metadata("GitCommit") is not { Length: > 0 } commit ? "Not built from a Git commit"
        : Metadata("GitModified") == "true" ? commit + ", with uncommitted changes" : commit;

    public const string Disclaimer =
        "UE Launcher is an independent project. It is not affiliated with, endorsed by or sponsored by Epic Games, Inc. "
        + "Unreal, Unreal Engine, Fab and Epic Games are trademarks or registered trademarks of Epic Games, Inc. in the United States and elsewhere.";

    private static string? Metadata(string key) =>
        App.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value;

    private static string SystemName()
    {
        var version = Environment.OSVersion.Version;
        if (OperatingSystem.IsWindows()) return $"Windows {(version.Build >= 22000 ? "11" : "10")} (build {version.Build})";
        return OperatingSystem.IsMacOS() ? $"macOS {version}" : RuntimeInformation.OSDescription;
    }

    private static string ArchitectureName()
    {
        static string Name(Architecture a) => a switch
        {
            Architecture.X64 => "x64", Architecture.X86 => "x86", Architecture.Arm64 => "ARM64", _ => a.ToString(),
        };
        var (app, system) = (RuntimeInformation.ProcessArchitecture, RuntimeInformation.OSArchitecture);
        return app == system ? Name(app) : $"{Name(app)} app on {Name(system)}";
    }
}
