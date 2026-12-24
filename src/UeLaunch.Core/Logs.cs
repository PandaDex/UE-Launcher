using System.Text;

namespace UeLaunch.Core;

public enum LogLevel { Normal, Warning, Error }
public sealed record LogLine(string Text, LogLevel Level);

public static class LogReader
{
    private const int TailBytes = 512 * 1024;

    public static string? Latest(string projectDirectory)
    {
        var folder = new DirectoryInfo(Path.Combine(projectDirectory, "Saved", "Logs"));
        try { return folder.Exists ? folder.EnumerateFiles("*.log").MaxBy(f => f.LastWriteTimeUtc)?.FullName : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Reads only the end of the file; editor logs can reach hundreds of MB.</summary>
    public static List<LogLine> Tail(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var skipFirst = stream.Length > TailBytes;
        if (skipFirst) stream.Seek(-TailBytes, SeekOrigin.End);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        if (skipFirst) reader.ReadLine();
        var lines = new List<LogLine>();
        while (reader.ReadLine() is { } line) lines.Add(new(line, LevelOf(line)));
        return lines;
    }

    internal static LogLevel LevelOf(string line) =>
        line.Contains(": Error: ", StringComparison.Ordinal) || line.Contains("Fatal error", StringComparison.OrdinalIgnoreCase) ? LogLevel.Error
        : line.Contains(": Warning: ", StringComparison.Ordinal) ? LogLevel.Warning
        : LogLevel.Normal;
}
