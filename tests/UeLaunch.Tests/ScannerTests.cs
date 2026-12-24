using UeLaunch.Core;

namespace UeLaunch.Tests;

public class ScannerTests
{
    [Fact]
    public async Task Counts_everything_by_top_level_folder()
    {
        using var temp = new TempFolder();
        temp.File("Game.uproject", 10);
        temp.File("Content/a.uasset", 100);
        temp.File("Content/deep/er/b.uasset", 200);
        temp.File(".git/objects/pack", 50);
        temp.File("Plugins/dist/c", 7);
        Directory.CreateDirectory(temp.At("Empty"));
        var progress = new ScanProgress();

        var size = await FolderSizeScanner.ScanAsync(temp.Root, progress);

        Assert.Equal(367, size.TotalBytes);
        Assert.Equal(5, size.FileCount);
        Assert.Equal(300, size.Folders["Content"]);
        Assert.Equal(50, size.Folders[".git"]);
        Assert.Equal(10, size.Folders[""]);
        Assert.Equal(367, progress.Bytes);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    public async Task Same_result_with_any_worker_count(int workers)
    {
        using var temp = new TempFolder();
        for (var i = 0; i < 300; i++) temp.File($"d{i % 7}/s{i % 31}/f{i}", i);
        for (var run = 0; run < 20; run++)
            Assert.Equal(300 * 299 / 2, (await FolderSizeScanner.ScanAsync(temp.Root, workers: workers)).TotalBytes);
    }

    [Fact]
    public async Task Cancel_stops_a_running_scan()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!Directory.Exists(root)) return;
        using var cancel = new CancellationTokenSource();
        var progress = new ScanProgress();
        const int workers = 4;
        var scan = FolderSizeScanner.ScanAsync(root, progress, workers: workers, ct: cancel.Token);
        while (progress.Files == 0) await Task.Delay(1);
        cancel.Cancel();
        var counted = progress.Files;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scan.WaitAsync(TimeSpan.FromSeconds(30)));
        // Counts work instead of time, which depends on the machine. Each worker may still report the files it had already read.
        Assert.InRange(progress.Files - counted, 0, workers * 512);
    }

    [Fact]
    public async Task Missing_folder_is_an_error() =>
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => FolderSizeScanner.ScanAsync(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())));

    [Fact]
    public async Task Queue_runs_all_jobs_survives_failures_and_reuses_waiting_jobs()
    {
        using var temp = new TempFolder();
        for (var i = 0; i < 20; i++) temp.File($"p{i}/f", i + 1);
        var queue = new SizeScanQueue();
        var finished = 0;
        var all = new TaskCompletionSource();
        queue.Changed += j =>
        {
            if (j.State is ScanState.Done or ScanState.Failed && Interlocked.Increment(ref finished) == 21) all.TrySetResult();
        };
        var missing = queue.Enqueue(temp.At("missing"));
        var jobs = Enumerable.Range(0, 20).Select(i => queue.Enqueue(temp.At($"p{i}"))).ToList();
        await all.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(ScanState.Failed, missing.State);
        Assert.All(jobs, (j, i) => Assert.Equal(i + 1, j.Result!.TotalBytes));
        Assert.Null(queue.Running);
    }
}
