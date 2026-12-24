namespace UeLaunch.Core;

public enum ScanState { Queued, Running, Done, Cancelled, Failed }

public sealed class SizeScanJob(string directory)
{
    internal readonly CancellationTokenSource Cancellation = new();
    public string Directory { get; } = directory;
    public ScanProgress Progress { get; } = new();
    public ScanState State { get; internal set; }
    public SizeSnapshot? Result { get; internal set; }
    public string? Error { get; internal set; }
}

/// <summary>Measures one folder at a time with all workers, so scans do not compete for the disk.</summary>
public sealed class SizeScanQueue
{
    private readonly LinkedList<SizeScanJob> _queue = new();
    private SizeScanJob? _running;

    public bool Gentle { get; set; }

    /// <summary>Raised on a background thread or on the caller's thread.</summary>
    public event Action<SizeScanJob>? Changed;

    public SizeScanJob? Running { get { lock (_queue) return _running; } }
    public int Waiting { get { lock (_queue) return _queue.Count; } }

    /// <param name="urgent">Goes to the front of the queue. Use when the user asked for this folder.</param>
    public SizeScanJob Enqueue(string directory, bool urgent = false)
    {
        SizeScanJob job;
        var start = false;
        lock (_queue)
        {
            if (_running is { Cancellation.IsCancellationRequested: false } running && PathUtil.Same(running.Directory, directory))
                return running;
            var existing = _queue.FirstOrDefault(j => PathUtil.Same(j.Directory, directory));
            if (existing is not null)
            {
                if (urgent)
                {
                    _queue.Remove(existing);
                    _queue.AddFirst(existing);
                }
                return existing;
            }
            job = new SizeScanJob(directory);
            if (_running is null)
            {
                _running = job;
                start = true;
            }
            else if (urgent) _queue.AddFirst(job);
            else _queue.AddLast(job);
        }
        Changed?.Invoke(job);
        if (start) _ = Task.Run(() => RunAll(job));
        return job;
    }

    public void Cancel(SizeScanJob job)
    {
        bool wasQueued;
        lock (_queue) wasQueued = _queue.Remove(job);
        job.Cancellation.Cancel();
        if (!wasQueued) return;
        job.State = ScanState.Cancelled;
        Changed?.Invoke(job);
    }

    public void CancelAll()
    {
        SizeScanJob[] jobs;
        lock (_queue) jobs = _running is null ? [.. _queue] : [.. _queue, _running];
        foreach (var job in jobs) Cancel(job);
    }

    private async Task RunAll(SizeScanJob? job)
    {
        while (job is not null)
        {
            job.State = ScanState.Running;
            Changed?.Invoke(job);
            ScanState final;
            try
            {
                job.Result = await FolderSizeScanner.ScanAsync(job.Directory, job.Progress, Gentle, ct: job.Cancellation.Token).ConfigureAwait(false);
                final = ScanState.Done;
            }
            catch (OperationCanceledException) { final = ScanState.Cancelled; }
            catch (Exception e)
            {
                job.Error = e.Message;
                final = ScanState.Failed;
            }

            SizeScanJob? next;
            lock (_queue)
            {
                next = _queue.First?.Value;
                if (next is not null) _queue.RemoveFirst();
                _running = next;
            }
            job.State = final;
            Changed?.Invoke(job);
            job = next;
        }
    }
}
