using System.Collections.Concurrent;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Omnia.Tools;

namespace Omnia.Jobs;

public enum JobStatus { Queued, Running, Completed, Failed, Canceled }

public sealed record OutputFileInfo(string Name, long Size);

/// <summary>İşin arayüze giden anlık görüntüsü.</summary>
public sealed record JobInfo(
    string Id, string Type, string Title, JobStatus Status, double? Progress, string? Message,
    string? Error, string? ErrorDetail, DateTimeOffset CreatedAt, DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt, OutputFileInfo[] Files);

/// <summary>Kullanıcıya gösterilecek Türkçe hata. Detail, "Detay" altında gösterilir.</summary>
public sealed class JobFailedException(string message, string? detail = null) : Exception(message)
{
    public string? Detail { get; } = detail;
}

public sealed class Job
{
    public required string Id { get; init; }
    public required string Type { get; init; }
    public required string Title { get; set; }
    public JobStatus Status { get; set; } = JobStatus.Queued;
    public double? Progress { get; set; }
    public string? Message { get; set; }
    public string? Error { get; set; }
    public string? ErrorDetail { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.Now;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public List<string> OutputPaths { get; init; } = [];

    internal Func<JobContext, Task>? Work { get; init; }
    internal CancellationTokenSource Cts { get; } = new();
    /// <summary>İş herhangi bir şekilde bittiğinde tamamlanır.</summary>
    public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal DateTime LastPublished { get; set; }

    public bool IsActive => Status is JobStatus.Queued or JobStatus.Running;

    public JobInfo Snapshot()
    {
        lock (this)
        {
            var files = OutputPaths.Select(p => new OutputFileInfo(
                Path.GetFileName(p), File.Exists(p) ? new FileInfo(p).Length : -1)).ToArray();
            return new(Id, Type, Title, Status, Progress, Message, Error, ErrorDetail,
                CreatedAt, StartedAt, FinishedAt, files);
        }
    }
}

/// <summary>Bir işin çalışırken kullandığı her şey: iptal, geçici klasör, ilerleme bildirimi.</summary>
public sealed class JobContext(Job job, JobQueue queue, AppSettings settings, string tempDir, string outputDir, CancellationToken token)
{
    public string JobId => job.Id;
    public CancellationToken Token => token;
    /// <summary>temp/&lt;işId&gt;/ — iş bitince silinir.</summary>
    public string TempDir => tempDir;
    /// <summary>Local: kullanıcının çıktı klasörü. Server: results/&lt;işId&gt;/ (süresi dolunca silinir).</summary>
    public string OutputDir => outputDir;
    public AppSettings Settings => settings;

    /// <summary>progress: 0-100, null = belirsiz.</summary>
    public void Report(double? progress, string? message = null) => queue.Update(job, progress, message);

    public void SetTitle(string title) => queue.Update(job, j => j.Title = title);

    public void AddOutput(string path) => queue.Update(job, j => j.OutputPaths.Add(path));

    public Task<ProcessResult> RunProcessAsync(string fileName, IEnumerable<string> arguments,
        Action<string>? onOutput = null, Action<string>? onError = null) =>
        ProcessRunner.RunAsync(fileName, arguments, token, TimeSpan.FromMinutes(settings.ProcessTimeoutMinutes),
            onOutput, onError, tempDir);
}

/// <summary>
/// Channel tabanlı iş kuyruğu. Aynı anda en fazla MaxConcurrentJobs iş çalışır (ayar anında uygulanır).
/// Durum değişiklikleri SSE aboneliklerine yayınlanır; bitmiş işler data/jobs.json'da kısa bir geçmiş olarak tutulur.
/// </summary>
public sealed class JobQueue(AppSettings settings, ILogger<JobQueue> log) : BackgroundService
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    const int HistoryLimit = 200;
    static readonly string HistoryFile = Path.Combine(AppPaths.Data, "jobs.json");

    readonly Channel<Job> _pending = Channel.CreateUnbounded<Job>();
    readonly ConcurrentDictionary<string, Job> _jobs = new();
    readonly ConcurrentDictionary<Guid, Channel<SseItem<string>>> _subscribers = new();
    readonly SemaphoreSlim _slotChanged = new(0);
    readonly Lock _historyLock = new();
    int _running;

    sealed record PersistedJob(JobInfo Info, List<string> Paths);

    public Job Enqueue(string type, string title, Func<JobContext, Task> work)
    {
        var job = new Job { Id = Guid.NewGuid().ToString("N")[..12], Type = type, Title = title, Work = work };
        _jobs[job.Id] = job;
        Publish(job);
        _pending.Writer.TryWrite(job);
        return job;
    }

    public IEnumerable<JobInfo> List() =>
        _jobs.Values.Select(j => j.Snapshot()).OrderByDescending(j => j.CreatedAt);

    public Job? Get(string id) => _jobs.GetValueOrDefault(id);

    public string? GetOutputPath(string id, int index)
    {
        if (!_jobs.TryGetValue(id, out var job)) return null;
        lock (job) return index >= 0 && index < job.OutputPaths.Count ? job.OutputPaths[index] : null;
    }

    public bool Cancel(string id)
    {
        if (!_jobs.TryGetValue(id, out var job)) return false;
        lock (job)
        {
            if (job.Status == JobStatus.Queued)
            {
                job.Status = JobStatus.Canceled;
                job.FinishedAt = DateTimeOffset.Now;
                job.Message = "İş iptal edildi.";
                job.Done.TrySetResult();
            }
            else if (job.Status == JobStatus.Running)
            {
                job.Message = "İptal ediliyor…";
                job.Cts.Cancel();
            }
            else return false;
        }
        Publish(job);
        return true;
    }

    public void ClearFinished()
    {
        foreach (var job in _jobs.Values.Where(j => !j.IsActive))
            _jobs.TryRemove(job.Id, out _);
        SaveHistory();
        Broadcast(new SseItem<string>(JsonSerializer.Serialize(List(), Json), "snapshot"));
    }

    public void ConcurrencyChanged() => _slotChanged.Release();

    internal void Update(Job job, double? progress, string? message)
    {
        bool significant;
        lock (job)
        {
            significant = message != job.Message || (progress is null) != (job.Progress is null)
                || Math.Abs((progress ?? 0) - (job.Progress ?? 0)) >= 1
                || (DateTime.UtcNow - job.LastPublished).TotalMilliseconds >= 300;
            job.Progress = progress is null ? null : Math.Clamp(progress.Value, 0, 100);
            if (message is not null) job.Message = message;
        }
        if (significant) Publish(job); // yüksek frekanslı ilerlemeyi seyrelt
    }

    internal void Update(Job job, Action<Job> change)
    {
        lock (job) change(job);
        Publish(job);
    }

    public async IAsyncEnumerable<SseItem<string>> StreamAsync([EnumeratorCancellation] CancellationToken ct)
    {
        var channel = Channel.CreateBounded<SseItem<string>>(
            new BoundedChannelOptions(500) { FullMode = BoundedChannelFullMode.DropOldest });
        var id = Guid.NewGuid();
        _subscribers[id] = channel;
        try
        {
            yield return new SseItem<string>(JsonSerializer.Serialize(List(), Json), "snapshot");
            await foreach (var item in channel.Reader.ReadAllAsync(ct))
                yield return item;
        }
        finally
        {
            _subscribers.TryRemove(id, out _);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LoadHistory();
        if (settings.Mode == AppMode.Server)
            _ = CleanupResultsLoopAsync(stoppingToken);

        try
        {
            await foreach (var job in _pending.Reader.ReadAllAsync(stoppingToken))
            {
                while (Volatile.Read(ref _running) >= Math.Max(1, settings.MaxConcurrentJobs))
                    await _slotChanged.WaitAsync(stoppingToken);
                if (job.Status != JobStatus.Queued) continue; // beklerken iptal edildi

                Interlocked.Increment(ref _running);
                _ = Task.Run(() => RunAsync(job, stoppingToken), CancellationToken.None);
            }
        }
        catch (OperationCanceledException) { }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        foreach (var job in _jobs.Values.Where(j => j.IsActive))
            Cancel(job.Id);
        await base.StopAsync(cancellationToken);
        // Çalışan işlerin süreçlerini öldürüp temizlik yapması için kısa süre bekle.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (Volatile.Read(ref _running) > 0 && DateTime.UtcNow < deadline)
            await Task.Delay(100, CancellationToken.None);
    }

    async Task RunAsync(Job job, CancellationToken stoppingToken)
    {
        var tempDir = Path.Combine(AppPaths.Temp, job.Id);
        var outputDir = settings.Mode == AppMode.Local
            ? settings.ResolvedOutputDir
            : Path.Combine(AppPaths.Results, job.Id);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(job.Cts.Token, stoppingToken);
        try
        {
            lock (job)
            {
                if (job.Status != JobStatus.Queued) return;
                job.Status = JobStatus.Running;
                job.StartedAt = DateTimeOffset.Now;
            }
            Publish(job);
            Directory.CreateDirectory(tempDir);
            Directory.CreateDirectory(outputDir);

            await job.Work!(new JobContext(job, this, settings, tempDir, outputDir, linked.Token));
            linked.Token.ThrowIfCancellationRequested();
            Finish(job, JobStatus.Completed, null, null);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            Finish(job, JobStatus.Canceled, "İş iptal edildi.", null);
        }
        catch (JobFailedException ex)
        {
            Finish(job, JobStatus.Failed, ex.Message, ex.Detail);
        }
        catch (Exception ex)
        {
            log.LogError(ex, "İş başarısız: {Id} {Type}", job.Id, job.Type);
            Finish(job, JobStatus.Failed, "Beklenmeyen bir hata oluştu.", ex.Message);
        }
        finally
        {
            AppPaths.TryDelete(tempDir);
            if (settings.Mode == AppMode.Server && job.Status != JobStatus.Completed)
                AppPaths.TryDelete(outputDir);
            Interlocked.Decrement(ref _running);
            _slotChanged.Release();
            SaveHistory();
        }
    }

    void Finish(Job job, JobStatus status, string? error, string? detail)
    {
        lock (job)
        {
            job.Status = status;
            job.FinishedAt = DateTimeOffset.Now;
            if (status == JobStatus.Completed)
            {
                job.Progress = 100;
                job.Message = null;
            }
            else if (status == JobStatus.Canceled)
            {
                job.Message = error;
            }
            else
            {
                job.Error = error;
                job.ErrorDetail = detail;
                job.Message = null;
            }
        }
        Publish(job);
        job.Done.TrySetResult();
        if (status == JobStatus.Failed)
            log.LogWarning("İş hata ile bitti: {Id} {Title}: {Error} {Detail}", job.Id, job.Title, error, detail);
    }

    void Publish(Job job)
    {
        job.LastPublished = DateTime.UtcNow;
        Broadcast(new SseItem<string>(JsonSerializer.Serialize(job.Snapshot(), Json), "job"));
    }

    void Broadcast(SseItem<string> item)
    {
        foreach (var channel in _subscribers.Values)
            channel.Writer.TryWrite(item);
    }

    void SaveHistory()
    {
        lock (_historyLock)
        {
            try
            {
                var finished = _jobs.Values.Where(j => !j.IsActive)
                    .OrderByDescending(j => j.CreatedAt).Take(HistoryLimit)
                    .Select(j => { lock (j) return new PersistedJob(j.Snapshot(), [.. j.OutputPaths]); })
                    .ToList();
                var tmp = HistoryFile + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(finished, Json));
                File.Move(tmp, HistoryFile, overwrite: true);
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "İş geçmişi kaydedilemedi");
            }
        }
    }

    void LoadHistory()
    {
        try
        {
            if (!File.Exists(HistoryFile)) return;
            var items = JsonSerializer.Deserialize<List<PersistedJob>>(File.ReadAllText(HistoryFile), Json) ?? [];
            foreach (var (info, paths) in items)
            {
                _jobs.TryAdd(info.Id, new Job
                {
                    Id = info.Id, Type = info.Type, Title = info.Title, Status = info.Status,
                    Progress = info.Progress, Message = info.Message, Error = info.Error,
                    ErrorDetail = info.ErrorDetail, CreatedAt = info.CreatedAt, StartedAt = info.StartedAt,
                    FinishedAt = info.FinishedAt, OutputPaths = paths,
                });
            }
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "İş geçmişi okunamadı, sıfırdan başlanıyor");
        }
    }

    /// <summary>Server modu: süresi dolan sonuç dosyalarını siler.</summary>
    async Task CleanupResultsLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        do
        {
            var limit = DateTimeOffset.Now.AddMinutes(-settings.Server.ResultRetentionMinutes);
            if (Directory.Exists(AppPaths.Results))
            {
                foreach (var dir in Directory.EnumerateDirectories(AppPaths.Results))
                {
                    var id = Path.GetFileName(dir);
                    var job = Get(id);
                    if (job is { IsActive: true }) continue;
                    if (job?.FinishedAt is { } finished ? finished < limit : Directory.GetCreationTime(dir) < limit.LocalDateTime)
                    {
                        AppPaths.TryDelete(dir);
                        if (job is not null) Update(job, j => j.OutputPaths.Clear());
                    }
                }
            }
        }
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
    }
}
