namespace UeLaunch.Tests;

public sealed class TempFolder : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("uelaunch-test-").FullName;
    public string At(string relative) => Path.GetFullPath(Path.Combine(Root, relative));

    public string File(string relative, int bytes) => File(relative, new string('x', bytes));

    public string File(string relative, string text)
    {
        var path = At(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, text);
        return path;
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);
}
