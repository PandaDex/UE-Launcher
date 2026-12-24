using System.IO.Enumeration;
using System.Runtime.InteropServices;

namespace UeLaunch.Core;

/// <summary>Live counters. Workers add to them; the UI reads them on a timer, so a scan never posts work to the UI.</summary>
public sealed class ScanProgress
{
    internal long BytesValue;
    internal long FilesValue;
    public long Bytes => Interlocked.Read(ref BytesValue);
    public long Files => Interlocked.Read(ref FilesValue);
}

public static partial class FolderSizeScanner
{
    public static int DefaultWorkers { get; } = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);

    /// <summary>
    /// Adds up every file under <paramref name="root"/> on dedicated low-priority threads.
    /// Directory listings already contain file sizes, so no file is opened. Links are not followed.
    /// </summary>
    public static Task<SizeSnapshot> ScanAsync(
        string root, ScanProgress? progress = null, bool gentle = false, int workers = 0, CancellationToken ct = default)
    {
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"Folder not found: {root}");
        ct.ThrowIfCancellationRequested();
        return new Scan(root, progress ?? new ScanProgress(), gentle, workers > 0 ? workers : gentle ? 1 : DefaultWorkers, ct).Run();
    }

    private readonly record struct Pending(string Path, int Bucket);

    private sealed class Scan(string root, ScanProgress progress, bool gentle, int workers, CancellationToken ct)
    {
        private readonly Stack<Pending> _pending = new();
        private readonly List<string> _bucketNames = [""];
        private readonly TaskCompletionSource<SizeSnapshot> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private long[] _bucketBytes = [];
        private int _active;
        private int _running;
        private int _unreadable;
        private Exception? _failure;

        public Task<SizeSnapshot> Run()
        {
            _running = workers;
            _pending.Push(new Pending(root, -1));
            for (var i = 0; i < workers; i++)
            {
                new Thread(Work, maxStackSize: 256 * 1024)
                {
                    IsBackground = true,
                    Priority = ThreadPriority.BelowNormal,
                    Name = "Size scan",
                }.Start();
            }
            return _done.Task;
        }

        private void Work()
        {
            try
            {
                if (gentle && OperatingSystem.IsWindows()) SetThreadPriority(GetCurrentThread(), ThreadModeBackgroundBegin);
                var children = new List<string>();
                while (Take(out var item))
                {
                    try { Measure(item, children); }
                    finally { Finish(); }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                lock (_pending)
                {
                    _failure ??= e;
                    Monitor.PulseAll(_pending);
                }
            }
            if (Interlocked.Decrement(ref _running) == 0) Complete();
        }

        private bool Take(out Pending item)
        {
            lock (_pending)
            {
                while (true)
                {
                    if (!ct.IsCancellationRequested && _failure is null)
                    {
                        if (_pending.TryPop(out item))
                        {
                            _active++;
                            return true;
                        }
                        if (_active > 0)
                        {
                            Monitor.Wait(_pending);
                            continue;
                        }
                    }
                    item = default;
                    return false;
                }
            }
        }

        private void Finish()
        {
            lock (_pending)
            {
                _active--;
                // Wakes idle workers for new folders, or to exit when nothing is left or the scan was cancelled.
                Monitor.PulseAll(_pending);
            }
        }

        private void Measure(Pending item, List<string> children)
        {
            children.Clear();
            long bytes = 0;
            try
            {
                using var entries = new SizeEnumerator(item.Path, children, progress, ct);
                try { entries.MoveNext(); }
                finally { bytes = entries.Bytes; }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Interlocked.Increment(ref _unreadable);
            }

            lock (_pending)
            {
                if (item.Bucket < 0)
                {
                    foreach (var child in children)
                    {
                        _pending.Push(new Pending(child, _bucketNames.Count));
                        _bucketNames.Add(Path.GetFileName(child));
                    }
                    _bucketBytes = new long[_bucketNames.Count];
                    _bucketBytes[0] = bytes;
                }
                else
                {
                    _bucketBytes[item.Bucket] += bytes;
                    foreach (var child in children) _pending.Push(new Pending(child, item.Bucket));
                }
            }
        }

        private void Complete()
        {
            if (_failure is not null) _done.SetException(_failure);
            else if (ct.IsCancellationRequested) _done.SetCanceled(ct);
            else
            {
                var result = new SizeSnapshot
                {
                    FileCount = progress.Files,
                    UnreadableFolders = _unreadable,
                    ScannedAtUtc = DateTime.UtcNow,
                };
                for (var i = 0; i < _bucketBytes.Length; i++)
                {
                    result.TotalBytes += _bucketBytes[i];
                    if (_bucketBytes[i] > 0) result.Folders[_bucketNames[i]] = _bucketBytes[i];
                }
                _done.SetResult(result);
            }
        }
    }

    /// <summary>Reads one folder. Files are summed inside the filter, so nothing is allocated per file.</summary>
    private sealed class SizeEnumerator(string directory, List<string> children, ScanProgress progress, CancellationToken ct)
        : FileSystemEnumerator<bool>(directory, new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false, BufferSize = 64 * 1024 })
    {
        private const int ReportEvery = 512;
        private long _unreportedBytes;
        private int _unreportedFiles;

        public long Bytes { get; private set; }

        protected override bool ShouldIncludeEntry(ref FileSystemEntry entry)
        {
            ct.ThrowIfCancellationRequested(); // only reads a flag, so it is cheap enough for every entry
            if (entry.IsDirectory)
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) == 0) children.Add(entry.ToFullPath());
                return false;
            }
            var length = entry.Length;
            Bytes += length;
            _unreportedBytes += length;
            if (++_unreportedFiles == ReportEvery) Report();
            return false;
        }

        protected override bool TransformEntry(ref FileSystemEntry entry) => false;

        protected override void OnDirectoryFinished(ReadOnlySpan<char> directory) => Report();

        private void Report()
        {
            Interlocked.Add(ref progress.BytesValue, _unreportedBytes);
            Interlocked.Add(ref progress.FilesValue, _unreportedFiles);
            _unreportedBytes = 0;
            _unreportedFiles = 0;
        }
    }

    // Also lowers disk and memory priority. Ends with the thread, so it needs no matching call.
    private const int ThreadModeBackgroundBegin = 0x00010000;

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentThread();

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetThreadPriority(nint thread, int priority);
}
