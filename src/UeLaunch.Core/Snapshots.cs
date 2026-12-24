using System.Buffers;
using System.Globalization;
using System.IO.Compression;

namespace UeLaunch.Core;

public sealed record SnapshotInfo(string Path, DateTime CreatedAt, long Bytes);
public sealed record CopyProgress(long Done, long Total)
{
    public double Percent => Total == 0 ? 100 : Math.Min(100, Done * 100.0 / Total);
}

/// <summary>Zip backups of the folders that cannot be regenerated.</summary>
public static class Snapshots
{
    private static readonly string[] Folders = ["Config", "Content", "Source", "Plugins"];
    private static readonly HashSet<string> Generated = new(StringComparer.OrdinalIgnoreCase) { "Binaries", "Intermediate" };

    public static string FolderFor(ProjectInfo project, string? configured)
    {
        var parent = Path.GetDirectoryName(project.Directory) ?? project.Directory;
        var name = Path.GetFileName(project.Directory);
        var beforeRename = Path.Combine(parent, "UeLaunch Snapshots", name); // the app's first name
        if (configured is null && Directory.Exists(beforeRename)) return beforeRename;
        return Path.Combine(configured ?? Path.Combine(parent, "UE Launcher Snapshots"), name);
    }

    public static List<SnapshotInfo> List(string folder)
    {
        try
        {
            return !Directory.Exists(folder) ? [] :
            [
                .. new DirectoryInfo(folder).EnumerateFiles("*.zip")
                    .Select(f => new SnapshotInfo(f.FullName, f.CreationTime, f.Length)).OrderByDescending(s => s.CreatedAt),
            ];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    public static Task<string> CreateAsync(ProjectInfo project, string folder, IProgress<CopyProgress>? progress = null, CancellationToken ct = default) =>
        Task.Factory.StartNew(() => Create(project, folder, progress, ct), ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static string Create(ProjectInfo project, string folder, IProgress<CopyProgress>? progress, CancellationToken ct)
    {
        var files = new List<FileInfo> { new(project.Path) };
        foreach (var name in Folders)
        {
            var directory = new DirectoryInfo(Path.Combine(project.Directory, name));
            if (directory.Exists) Collect(directory, name == "Plugins", files, ct);
        }
        var total = files.Sum(f => f.Length);

        Directory.CreateDirectory(folder);
        var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace;
        if (free < total)
            throw new IOException($"Not enough space. The snapshot may need up to {ByteSize.Format(total)}, but {ByteSize.Format(free)} is free in {folder}.");

        var fileName = $"{project.Name} {DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture)}.zip";
        var target = Path.Combine(folder, fileName);
        var temp = target + ".partial";
        try
        {
            using (var zip = new ZipArchive(new FileStream(temp, FileMode.Create), ZipArchiveMode.Create))
            {
                long done = 0;
                foreach (var file in files)
                {
                    var entry = zip.CreateEntry(Path.GetRelativePath(project.Directory, file.FullName).Replace('\\', '/'), CompressionLevel.Fastest);
                    entry.LastWriteTime = file.LastWriteTime.Year is >= 1980 and <= 2107 ? file.LastWriteTime : DateTime.Now;
                    using var source = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var destination = entry.Open();
                    Copy(source, destination, ref done, total, progress, ct);
                }
            }
            File.Move(temp, target);
            return target;
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }

    /// <summary>Unpacks into a new folder. The original project is never overwritten.</summary>
    public static Task RestoreAsync(string snapshot, string newFolder, IProgress<CopyProgress>? progress = null, CancellationToken ct = default) =>
        Task.Factory.StartNew(() =>
        {
            if (Path.Exists(newFolder)) throw new IOException($"{newFolder} already exists.");
            var root = PathUtil.Normalize(newFolder);
            using var zip = ZipFile.OpenRead(snapshot);
            var total = zip.Entries.Sum(e => e.Length);
            var free = new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace;
            if (free < total) throw new IOException($"Not enough space. Restoring needs {ByteSize.Format(total)}, but {ByteSize.Format(free)} is free.");
            try
            {
                long done = 0;
                foreach (var entry in zip.Entries)
                {
                    var path = Path.GetFullPath(Path.Combine(root, entry.FullName));
                    if (!PathUtil.IsInside(path, root)) throw new InvalidDataException("The snapshot contains a path outside its folder.");
                    if (entry.FullName.EndsWith('/')) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using (var source = entry.Open())
                    using (var destination = new FileStream(path, FileMode.CreateNew))
                        Copy(source, destination, ref done, total, progress, ct);
                    File.SetLastWriteTime(path, entry.LastWriteTime.DateTime);
                }
            }
            catch
            {
                // This folder did not exist before, so everything in it came from the snapshot.
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
                throw;
            }
        }, ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static void Collect(DirectoryInfo directory, bool skipGenerated, List<FileInfo> files, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        foreach (var entry in directory.EnumerateFileSystemInfos())
        {
            if (entry is FileInfo file) files.Add(file);
            else if (entry is DirectoryInfo child && (child.Attributes & FileAttributes.ReparsePoint) == 0
                     && !(skipGenerated && Generated.Contains(child.Name))) Collect(child, skipGenerated, files, ct);
        }
    }

    private static void Copy(Stream source, Stream destination, ref long done, long total, IProgress<CopyProgress>? progress, CancellationToken ct)
    {
        const long reportEvery = 16 << 20;
        var buffer = ArrayPool<byte>.Shared.Rent(256 * 1024);
        try
        {
            int read;
            while ((read = source.Read(buffer)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                destination.Write(buffer, 0, read);
                var before = done;
                done += read;
                if (done / reportEvery != before / reportEvery) progress?.Report(new(done, total));
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
}
