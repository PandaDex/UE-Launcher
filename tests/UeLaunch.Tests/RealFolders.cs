using System.Diagnostics;
using UeLaunch.Core;
using Xunit.Abstractions;

namespace UeLaunch.Tests;

/// <summary>Read-only measurements. Set UELAUNCH_MEASURE to folders separated by ';' to run them.</summary>
public class RealFolders(ITestOutputHelper output)
{
    [Fact]
    public async Task Measure()
    {
        foreach (var folder in (Environment.GetEnvironmentVariable("UELAUNCH_MEASURE") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var before = GC.GetTotalAllocatedBytes();
            var watch = Stopwatch.StartNew();
            var size = await FolderSizeScanner.ScanAsync(folder);
            output.WriteLine($"{folder}: {ByteSize.Format(size.TotalBytes)}, {size.FileCount:N0} files, {watch.ElapsedMilliseconds:N0} ms, "
                + $"allocated {ByteSize.Format(GC.GetTotalAllocatedBytes() - before)}, unreadable {size.UnreadableFolders}");
        }
        if (Environment.GetEnvironmentVariable("UELAUNCH_MEASURE") is null) return;
        var time = Stopwatch.StartNew();
        var engines = EngineDiscovery.Find([]);
        output.WriteLine($"engines in {time.ElapsedMilliseconds} ms");
        foreach (var e in engines) output.WriteLine($"  {e.Version} {e.Root} source={e.IsSourceBuild} editor={e.EditorPath is not null} [{string.Join(", ", e.Associations)}]");
        time.Restart();
        var projects = ProjectDiscovery.Find([], []);
        output.WriteLine($"projects in {time.ElapsedMilliseconds} ms");
        foreach (var p in projects)
            output.WriteLine($"  {p.Name} [{p.EngineAssociation}] -> {EngineDiscovery.Resolve(p.EngineAssociation, p.Directory, engines)?.Root ?? "MISSING"} opened {p.OpenedUtc:u} thumb={p.Thumbnail is not null} {p.Path}");
        foreach (var v in FabVault.Find(FabVault.DefaultFolder)) output.WriteLine($"  vault: {v.Title} | {v.Type} | {v.Engines} | {v.Thumbnail is not null}");
    }
}
