using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace UeLaunch.Core;

public static class Launcher
{
    public static void Open(EngineInstall engine, string? project = null, string arguments = "")
    {
        if (engine.EditorPath is null)
            throw new InvalidOperationException($"The editor in {engine.Root} has not been compiled yet. Build it first.");
        var info = new ProcessStartInfo(engine.EditorPath)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(engine.EditorPath)!,
        };
        if (project is not null) info.ArgumentList.Add(project);
        foreach (var argument in SplitArguments(arguments)) info.ArgumentList.Add(argument);
        using var process = Process.Start(info);
    }

    /// <summary>Splits on spaces, except inside double quotes.</summary>
    public static List<string> SplitArguments(string text)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        bool quoted = false, any = false;
        foreach (var c in text)
        {
            if (c == '"')
            {
                quoted = !quoted;
                any = true;
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (any) result.Add(current.ToString());
                current.Clear();
                any = false;
            }
            else
            {
                current.Append(c);
                any = true;
            }
        }
        if (any) result.Add(current.ToString());
        return result;
    }
}

public sealed record UnrealProcess(int Id, string Name, string Kind, long MemoryBytes, DateTime? StartedAt, string? Project);

public static partial class UnrealProcesses
{
    private static readonly (string Prefix, string Kind)[] Known =
    [
        ("UnrealEditor", "Editor"), ("UE4Editor", "Editor"), ("ShaderCompileWorker", "Shader compiler"),
        ("UnrealBuildTool", "Build"), ("AutomationTool", "Build"), ("UnrealHeaderTool", "Build"), ("UnrealPak", "Build"),
        ("UnrealLightmass", "Lighting"), ("SwarmAgent", "Lighting"), ("CrashReportClient", "Crash reporter"),
        ("LiveCodingConsole", "Live coding"), ("UnrealInsights", "Profiler"), ("UnrealTraceServer", "Profiler"),
        ("zenserver", "Cache server"), ("EpicWebHelper", "Web helper"),
    ];

    public static List<UnrealProcess> List()
    {
        var result = new List<UnrealProcess>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    var name = process.ProcessName;
                    var kind = Known.FirstOrDefault(k => name.StartsWith(k.Prefix, StringComparison.OrdinalIgnoreCase)).Kind;
                    if (kind is null) continue;
                    DateTime? started = null;
                    string? project = null;
                    try
                    {
                        started = process.StartTime;
                        project = FindProject(CommandLine(process.Id));
                    }
                    catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { } // elevated process
                    result.Add(new UnrealProcess(process.Id, name, kind, process.WorkingSet64, started, project));
                }
                catch (InvalidOperationException) { } // exited meanwhile
            }
        }
        return result;
    }

    public static bool IsEditing(string projectPath) =>
        List().Any(p => p.Kind == "Editor" && p.Project is not null && PathUtil.Same(p.Project, projectPath));

    /// <summary>Ends the process only if it is still the one that was listed; Windows reuses ids.</summary>
    public static void Kill(UnrealProcess target)
    {
        try
        {
            using var process = Process.GetProcessById(target.Id);
            if (process.ProcessName == target.Name && (target.StartedAt is null || process.StartTime == target.StartedAt)) process.Kill();
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { } // already gone
    }

    internal static string? FindProject(string? commandLine)
    {
        const string extension = ".uproject";
        if (commandLine is null) return null;
        var end = commandLine.IndexOf(extension, StringComparison.OrdinalIgnoreCase);
        if (end < 0) return null;
        end += extension.Length;
        // A quote just after the path means it was quoted, so it may contain spaces.
        var opening = end < commandLine.Length && commandLine[end] == '"' ? '"' : ' ';
        var start = commandLine.LastIndexOf(opening, end - 1) + 1;
        var path = commandLine[start..end];
        var equals = path.IndexOf('=');
        if (path.StartsWith('-') && equals > 0) path = path[(equals + 1)..];
        return PathUtil.TryNormalize(path);
    }

    private static string? CommandLine(int id)
    {
        if (OperatingSystem.IsWindows()) return WindowsCommandLine(id);
        if (!OperatingSystem.IsLinux()) return null;
        var parts = File.ReadAllText($"/proc/{id}/cmdline").Split('\0', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', parts.Select(p => $"\"{p}\""));
    }

    [SupportedOSPlatform("windows")]
    private static unsafe string? WindowsCommandLine(int id)
    {
        const int queryLimitedInformation = 0x1000, commandLineInformation = 60;
        var handle = OpenProcess(queryLimitedInformation, false, id);
        if (handle == 0) return null;
        try
        {
            _ = NtQueryInformationProcess(handle, commandLineInformation, null, 0, out var size);
            if (size is <= 0 or > 1 << 20) return null;
            var buffer = new byte[size];
            fixed (byte* p = buffer)
            {
                if (NtQueryInformationProcess(handle, commandLineInformation, p, size, out _) != 0) return null;
                var text = (UnicodeString*)p;
                return text->Buffer is null ? null : new string(text->Buffer, 0, text->Length / 2);
            }
        }
        finally { CloseHandle(handle); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public char* Buffer;
    }

    [LibraryImport("ntdll.dll")]
    private static unsafe partial int NtQueryInformationProcess(nint process, int infoClass, byte* info, int length, out int returned);

    [LibraryImport("kernel32.dll")]
    private static partial nint OpenProcess(int access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int id);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
