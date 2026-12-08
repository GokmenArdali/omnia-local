namespace Omnia.Jobs;

public static class JobEndpoints
{
    public static void MapJobEndpoints(this WebApplication app)
    {
        var jobs = app.MapGroup("/api/jobs");

        jobs.MapGet("", (JobQueue queue) => queue.List());

        // SSE: önce "snapshot" (tüm işler), sonra her değişiklikte "job".
        jobs.MapGet("stream", (JobQueue queue, HttpContext ctx, IHostApplicationLifetime lifetime) =>
        {
            // Uygulama kapanırken açık akışlar kapanışı bekletmesin.
            var cts = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, lifetime.ApplicationStopping);
            ctx.Response.RegisterForDispose(cts);
            return TypedResults.ServerSentEvents(queue.StreamAsync(cts.Token));
        });

        jobs.MapPost("{id}/cancel", (string id, JobQueue queue) => queue.Cancel(id)
            ? Results.Ok()
            : Results.NotFound(new ApiError("İş bulunamadı veya zaten bitmiş.")));

        jobs.MapPost("clear", (JobQueue queue) =>
        {
            queue.ClearFinished();
            return Results.Ok();
        });

        jobs.MapGet("{id}/files/{index:int}", (string id, int index, JobQueue queue) =>
            queue.GetOutputPath(id, index) is { } path && File.Exists(path)
                ? Results.File(path, "application/octet-stream", Path.GetFileName(path), enableRangeProcessing: true)
                : FileMissing());

        // Birden çok işin çıktılarını tek zip olarak akıtır (diskte ara dosya yok).
        jobs.MapGet("zip", async (string ids, JobQueue queue, HttpContext ctx) =>
        {
            var paths = ids.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .SelectMany(id => Enumerable.Range(0, 1000).Select(i => queue.GetOutputPath(id, i)).TakeWhile(p => p is not null))
                .OfType<string>().Where(File.Exists).Distinct().ToList();
            if (paths.Count == 0) return Results.NotFound(new ApiError("İndirilecek dosya yok."));
            // ZipArchive kapanırken senkron yazar.
            ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpBodyControlFeature>()!.AllowSynchronousIO = true;
            return Results.Stream(async stream =>
            {
                using var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create);
                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var path in paths)
                {
                    var name = Path.GetFileName(path);
                    for (var i = 1; !used.Add(name); i++)
                        name = $"{Path.GetFileNameWithoutExtension(path)} ({i}){Path.GetExtension(path)}";
                    var entry = zip.CreateEntry(name, System.IO.Compression.CompressionLevel.Fastest);
                    await using var target = entry.Open();
                    await using var source = File.OpenRead(path);
                    await source.CopyToAsync(target, ctx.RequestAborted);
                }
            }, "application/zip", $"Omnia-{DateTime.Now:yyyyMMdd-HHmm}.zip");
        });

        // Local mod: dosyayı aç / klasörde göster. Sadece işin kendi çıktıları açılabilir.
        jobs.MapPost("{id}/files/{index:int}/open", (string id, int index, JobQueue queue, AppSettings s) =>
            LocalFileAction(s, queue.GetOutputPath(id, index), Shell.OpenPath));
        jobs.MapPost("{id}/files/{index:int}/reveal", (string id, int index, JobQueue queue, AppSettings s) =>
            LocalFileAction(s, queue.GetOutputPath(id, index), Shell.RevealFile));

        // Kuyruğu ve iptali denemek için: 10 saniye süren, gerçek bir süreç çalıştıran iş.
        jobs.MapPost("test", (JobQueue queue) => queue.Enqueue("test", "Test işi", TestJobAsync).Snapshot());
    }

    static IResult FileMissing() =>
        Results.NotFound(new ApiError("Dosya bulunamadı. Silinmiş veya süresi dolmuş olabilir."));

    static IResult LocalFileAction(AppSettings settings, string? path, Action<string> action)
    {
        if (settings.Mode != AppMode.Local) return Results.NotFound();
        if (path is null || !File.Exists(path)) return FileMissing();
        action(path);
        return Results.Ok();
    }

    static async Task TestJobAsync(JobContext ctx)
    {
        const int steps = 10;
        var done = 0;
        ctx.Report(0, "Başlıyor");
        // ping her saniye bir satır yazar; "TTL=" içeren satırlar dilden bağımsızdır.
        var result = await ctx.RunProcessAsync("ping", ["-n", (steps + 1).ToString(), "127.0.0.1"], line =>
        {
            if (line.Contains("TTL=", StringComparison.OrdinalIgnoreCase))
            {
                var n = Interlocked.Increment(ref done);
                ctx.Report(Math.Min(n, steps) * 100.0 / steps, $"Adım {Math.Min(n, steps)}/{steps}");
            }
        });
        result.EnsureSuccess("ping");

        var file = Path.Combine(ctx.OutputDir, "Omnia test.txt");
        await File.WriteAllTextAsync(file, $"Omnia test işi tamamlandı: {DateTime.Now:G}", ctx.Token);
        ctx.AddOutput(file);
    }
}
