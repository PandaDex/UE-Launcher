using System.Buffers;
using System.IO.Enumeration;
using System.IO.Hashing;

namespace UeLaunch.Core;

public sealed record AssetFile(string RelativePath, long Bytes);
public sealed record AssetGroup(string Extension, int Count, long Bytes);
public sealed record DuplicateSet(long BytesEach, List<string> Paths)
{
    public long Wasted => BytesEach * (Paths.Count - 1);
}
public sealed record AssetReport(int Count, long Bytes, List<AssetGroup> Groups, List<AssetFile> Largest, List<DuplicateSet> Duplicates);

public static class AssetAnalyzer
{
    private const int LargestCount = 100;
    private const int HeadBytes = 64 * 1024;
    private const long SmallestDuplicate = 16 * 1024;

    public static Task<AssetReport> AnalyzeAsync(string projectDirectory, IProgress<string>? progress = null, CancellationToken ct = default) =>
        Task.Factory.StartNew(() => Analyze(Path.Combine(projectDirectory, "Content"), progress, ct),
            ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static AssetReport Analyze(string content, IProgress<string>? progress, CancellationToken ct)
    {
        if (!Directory.Exists(content)) return new(0, 0, [], [], []);
        progress?.Report("Listing files");
        var files = new List<AssetFile>();
        foreach (var file in new FileSystemEnumerable<AssetFile>(content,
                     (ref FileSystemEntry e) => new AssetFile(Path.GetRelativePath(content, e.ToFullPath()), e.Length),
                     new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })
                 { ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory })
        {
            ct.ThrowIfCancellationRequested();
            files.Add(file);
        }

        var groups = files.GroupBy(f => Path.GetExtension(f.RelativePath).ToLowerInvariant())
            .Select(g => new AssetGroup(g.Key.Length == 0 ? "(none)" : g.Key, g.Count(), g.Sum(f => f.Bytes)))
            .OrderByDescending(g => g.Bytes).ToList();
        var total = files.Sum(f => f.Bytes);
        files.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
        return new(files.Count, total, groups, files.Take(LargestCount).ToList(), FindDuplicates(content, files, progress, ct));
    }

    /// <summary>Only files of equal size are read: first their start, then the whole file if the starts match.</summary>
    private static List<DuplicateSet> FindDuplicates(string content, List<AssetFile> files, IProgress<string>? progress, CancellationToken ct)
    {
        var candidates = files.Where(f => f.Bytes >= SmallestDuplicate).GroupBy(f => f.Bytes).Where(g => g.Count() > 1).ToList();
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 20);
        var result = new List<DuplicateSet>();
        try
        {
            for (var i = 0; i < candidates.Count; i++)
            {
                if (i % 20 == 0) progress?.Report($"Comparing files, {i * 100 / candidates.Count}%");
                foreach (var sameStart in Split(candidates[i], HeadBytes))
                {
                    var identical = sameStart[0].Bytes <= HeadBytes ? [sameStart] : Split(sameStart, long.MaxValue);
                    result.AddRange(identical.Select(set => new DuplicateSet(set[0].Bytes, [.. set.Select(f => f.RelativePath)])));
                }
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
        return [.. result.OrderByDescending(d => d.Wasted)];

        List<List<AssetFile>> Split(IEnumerable<AssetFile> group, long limit)
        {
            var byHash = new Dictionary<UInt128, List<AssetFile>>();
            foreach (var file in group)
            {
                if (Hash(Path.Combine(content, file.RelativePath), limit) is not { } hash) continue;
                if (!byHash.TryGetValue(hash, out var list)) byHash[hash] = list = [];
                list.Add(file);
            }
            return [.. byHash.Values.Where(l => l.Count > 1)];
        }

        UInt128? Hash(string path, long limit)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 0);
                var hash = new XxHash128();
                while (limit > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    var read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, limit));
                    if (read == 0) break;
                    hash.Append(buffer.AsSpan(0, read));
                    limit -= read;
                }
                return hash.GetCurrentHashAsUInt128();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }
    }
}
