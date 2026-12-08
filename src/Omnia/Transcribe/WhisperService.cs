using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Omnia.Conversion;
using Omnia.Jobs;
using Omnia.Tools;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace Omnia.Transcribe;

public sealed record Segment(TimeSpan Start, TimeSpan End, string Text);

/// <summary>
/// Whisper.net (whisper.cpp). Önce Vulkan (AMD/Intel/NVIDIA ekran kartı), olmazsa CPU.
/// Aynı anda tek transkript çalışır; model her iş sonunda bellekten atılır.
/// </summary>
public sealed class WhisperService(ToolRegistry tools, UploadStore uploads, AppSettings settings, ILogger<WhisperService> log)
{
    public static readonly string ModelDir = Path.Combine(AppPaths.Tools, "whisper-models");

    public static readonly (string Name, string File, string Size)[] Models =
    [
        ("tiny", "ggml-tiny.bin", "75 MB"),
        ("base", "ggml-base.bin", "142 MB"),
        ("small", "ggml-small.bin", "466 MB"),
        ("medium", "ggml-medium-q5_0.bin", "514 MB"),
        ("large-v3-turbo", "ggml-large-v3-turbo-q5_0.bin", "547 MB"),
    ];

    public static readonly (string Code, string Name)[] Languages =
    [
        ("tr", "Türkçe"), ("en", "İngilizce"), ("ru", "Rusça"), ("uk", "Ukraynaca"), ("pl", "Lehçe"),
        ("de", "Almanca"), ("fr", "Fransızca"), ("es", "İspanyolca"), ("ar", "Arapça"),
    ];

    static readonly SemaphoreSlim OneAtATime = new(1, 1);

    static WhisperService()
    {
        RuntimeOptions.RuntimeLibraryOrder = [RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu, RuntimeLibrary.CpuNoAvx];
    }

    public static string ModelPath(string name) =>
        Path.Combine(ModelDir, (Models.FirstOrDefault(m => m.Name == name).File ?? Models[2].File));

    public static async Task EnsureModelAsync(JobContext ctx, string name, double from, double to)
    {
        var path = ModelPath(name);
        if (File.Exists(path)) return;
        Directory.CreateDirectory(ModelDir);
        var temp = Path.Combine(ctx.TempDir, Path.GetFileName(path));
        ctx.Report(from, $"{name} modeli indiriliyor (ilk kullanım)");
        await ToolRegistry.DownloadAsync($"https://huggingface.co/ggerganov/whisper.cpp/resolve/main/{Path.GetFileName(path)}", temp, ctx, from, to);
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Yüklenen dosyanın yolunu ya da linkten indirilen medyayı döndürür.</summary>
    public async Task<(string Path, string Name)> ResolveInputAsync(JobContext ctx, string? uploadId, string? url, bool needVideo)
    {
        if (!string.IsNullOrWhiteSpace(uploadId))
        {
            var upload = uploads.Require(uploadId);
            return (upload.Path, upload.Name);
        }
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new JobFailedException("Dosya seçin veya geçerli bir link girin.");

        var ytdlp = tools.Require("yt-dlp");
        string? file = null, title = null;
        var args = new List<string> { "--encoding", "utf-8", "--ignore-config", "--no-playlist", "--newline", "--progress",
            "-f", needVideo ? "bv*[height<=?1080]+ba/b" : "ba/b", "-P", ctx.TempDir, "-o", "source.%(ext)s",
            "--print", "before_dl:[omnia-title] %(title)s", "--print", "after_move:[omnia-file] %(filepath)s",
            "--progress-template", "download:[omnia-progress] %(progress._percent_str)s" };
        if (needVideo) args.AddRange(["--merge-output-format", "mp4"]);
        if (tools.GetPath("ffmpeg") is { } ffmpeg) args.AddRange(["--ffmpeg-location", Path.GetDirectoryName(ffmpeg)!]);
        if (File.Exists(Download.DownloadModule.CookiesFile)) args.AddRange(["--cookies", Download.DownloadModule.CookiesFile]);
        else if (settings.CookiesBrowser.Length > 0) args.AddRange(["--cookies-from-browser", settings.CookiesBrowser]);
        args.AddRange(["--", uri.ToString()]);

        var result = await ctx.RunProcessAsync(ytdlp, args, line =>
        {
            if (line.StartsWith("[omnia-title] ")) { title = line[14..].Trim(); ctx.SetTitle($"Transkript: {title}"); }
            else if (line.StartsWith("[omnia-file] ")) file = line[13..].Trim();
            else if (line.StartsWith("[omnia-progress] ") && double.TryParse(line[17..].Trim().TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var p))
                ctx.Report(p * 0.1, "Linkten indiriliyor");
        });
        if (file is null || !File.Exists(file))
            throw new JobFailedException("Linkten indirilemedi.", result.OutputTail);
        return (file, Files.SafeName((title ?? "Transkript") + Path.GetExtension(file)));
    }

    public async Task<List<Segment>> TranscribeAsync(JobContext ctx, string wav, string? language, bool translate, string model, double from, double to)
    {
        await EnsureModelAsync(ctx, model, from, from + (to - from) * 0.15);
        from += (to - from) * 0.15;
        ctx.Report(from, "Sırada (aynı anda tek transkript)");
        await OneAtATime.WaitAsync(ctx.Token);
        try
        {
            using var factory = WhisperFactory.FromPath(ModelPath(model));
            var device = RuntimeOptions.LoadedLibrary?.ToString() ?? "?";
            log.LogInformation("Whisper çalışma ortamı: {Runtime}, model {Model}", device, model);
            var builder = factory.CreateBuilder()
                .WithLanguage(string.IsNullOrWhiteSpace(language) ? "auto" : language)
                .WithProgressHandler(p => ctx.Report(from + (to - from) * p / 100.0, $"Yazıya dökülüyor ({DeviceName(device)})"));
            if (translate) builder = builder.WithTranslate();
            using var processor = builder.Build();

            var segments = new List<Segment>();
            await using var stream = File.OpenRead(wav);
            await foreach (var s in processor.ProcessAsync(stream, ctx.Token))
            {
                var text = s.Text.Trim();
                if (text.Length > 0) segments.Add(new Segment(s.Start, s.End, text));
            }
            if (segments.Count == 0) throw new JobFailedException("Konuşma bulunamadı.");
            return segments;
        }
        catch (Exception ex) when (ex is not (JobFailedException or OperationCanceledException))
        {
            throw new JobFailedException("Transkript oluşturulamadı.", ex.Message);
        }
        finally
        {
            OneAtATime.Release();
        }
    }

    static string DeviceName(string runtime) => runtime switch
    {
        "Vulkan" => "ekran kartı / Vulkan",
        "Cpu" or "CpuNoAvx" => "işlemci",
        _ => runtime,
    };
}

/// <summary>Altyazı biçimleri.</summary>
public static class Subtitles
{
    static string Time(TimeSpan t, char sep) => $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}{sep}{t.Milliseconds:000}";

    public static string ToSrt(IReadOnlyList<Segment> segments)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < segments.Count; i++)
        {
            sb.AppendLine((i + 1).ToString());
            sb.AppendLine($"{Time(segments[i].Start, ',')} --> {Time(segments[i].End, ',')}");
            sb.AppendLine(segments[i].Text);
            sb.AppendLine();
        }
        return sb.ToString();
    }

    public static string ToVtt(IReadOnlyList<Segment> segments)
    {
        var sb = new StringBuilder("WEBVTT\n\n");
        foreach (var s in segments)
        {
            sb.AppendLine($"{Time(s.Start, '.')} --> {Time(s.End, '.')}");
            sb.AppendLine(s.Text);
            sb.AppendLine();
        }
        return sb.ToString();
    }

    public static string ToTimestamped(IReadOnlyList<Segment> segments) =>
        string.Join('\n', segments.Select(s => $"[{(int)s.Start.TotalHours:00}:{s.Start.Minutes:00}:{s.Start.Seconds:00}] {s.Text}"));

    public static string ToPlain(IReadOnlyList<Segment> segments)
    {
        // Cümle sonlarında satır atla, gerisini birleştir.
        var sb = new StringBuilder();
        foreach (var s in segments)
        {
            sb.Append(s.Text).Append(' ');
            if (Regex.IsMatch(s.Text, @"[.!?…]$")) sb.AppendLine();
        }
        return Regex.Replace(sb.ToString(), @" +\n", "\n").Trim();
    }

    /// <summary>Transkript çıktılarını yazar; yolları döndürür (srt ilk sırada).</summary>
    public static async Task<List<string>> WriteAllAsync(JobContext ctx, IReadOnlyList<Segment> segments, string stem, string? suffix = null)
    {
        var name = Files.SafeName(stem + (suffix is null ? "" : $" ({suffix})"), 140);
        var utf8 = new UTF8Encoding(true);
        var files = new (string Ext, string Content)[]
        {
            (".srt", ToSrt(segments)),
            (".vtt", ToVtt(segments)),
            (".txt", ToPlain(segments)),
            (" (zaman damgalı).txt", ToTimestamped(segments)),
        };
        var paths = new List<string>();
        foreach (var (ext, content) in files)
        {
            var path = Files.UniquePath(ctx.OutputDir, name + ext);
            await File.WriteAllTextAsync(path, content, utf8, ctx.Token);
            ctx.AddOutput(path);
            paths.Add(path);
        }
        return paths;
    }
}

public static class TranscribeEndpoints
{
    record TranscribeRequest(string? UploadId, string? Url, string? Language, string? Model, bool Translate, bool Burn);

    public static void MapTranscribeEndpoints(this WebApplication app)
    {
        app.MapGet("/api/transcribe/models", (AppSettings s) => new
        {
            current = s.WhisperModel,
            models = WhisperService.Models.Select(m => new { name = m.Name, size = m.Size, installed = File.Exists(WhisperService.ModelPath(m.Name)) }),
            languages = WhisperService.Languages.Select(l => new { code = l.Code, name = l.Name }),
        });

        app.MapPost("/api/transcribe/models/{name}", (string name, JobQueue queue) =>
            WhisperService.Models.Any(m => m.Name == name)
                ? Results.Ok(new { jobId = queue.Enqueue("transcribe", $"Whisper {name} modeli indiriliyor", ctx => WhisperService.EnsureModelAsync(ctx, name, 0, 100)).Id })
                : Results.BadRequest(new ApiError("Bilinmeyen model.")));

        app.MapPost("/api/transcribe", (TranscribeRequest r, WhisperService whisper, ToolRegistry tools, AppSettings settings, JobQueue queue) =>
        {
            if (string.IsNullOrWhiteSpace(r.UploadId) && string.IsNullOrWhiteSpace(r.Url))
                return Results.BadRequest(new ApiError("Dosya seçin veya link girin."));
            var model = WhisperService.Models.Any(m => m.Name == r.Model) ? r.Model! : settings.WhisperModel;
            var job = queue.Enqueue("transcribe", "Transkript", async ctx =>
            {
                var ffmpeg = tools.Require("ffmpeg");
                var ffprobe = tools.Sibling("ffmpeg", "ffprobe.exe");
                var (input, name) = await whisper.ResolveInputAsync(ctx, r.UploadId, r.Url, r.Burn);
                ctx.SetTitle($"Transkript: {name}");
                var wav = await Media.ToWhisperWavAsync(ctx, ffmpeg, ffprobe, input, 10, 15);
                var segments = await whisper.TranscribeAsync(ctx, wav, r.Language, r.Translate, model, 15, r.Burn ? 85 : 99);
                var stem = Files.StripExtension(name, out _);
                var paths = await Subtitles.WriteAllAsync(ctx, segments, stem, r.Translate ? "en" : null);
                if (r.Burn) await BurnAsync(ctx, ffmpeg, ffprobe, input, paths[0], stem, 85, 100);
            });
            return Results.Ok(new { jobIds = new[] { job.Id } });
        });
    }

    /// <summary>Girdi videoysa altyazıyı yakıp "(altyazılı).mp4" olarak kaydeder.</summary>
    public static async Task BurnAsync(JobContext ctx, string ffmpeg, string ffprobe, string input, string srt, string stem, double from, double to)
    {
        var info = await Media.ProbeAsync(ctx, ffprobe, input);
        if (!info.HasVideo)
        {
            ctx.Report(to, "Girdi video olmadığı için altyazı gömülmedi");
            return;
        }
        var temp = Path.Combine(ctx.TempDir, "burned.mp4");
        await Media.BurnSubtitlesAsync(ctx, ffmpeg, input, srt, temp, info.Duration, from, to);
        var output = Files.UniquePath(ctx.OutputDir, Files.SafeName(stem + " (altyazılı).mp4"));
        File.Move(temp, output);
        ctx.AddOutput(output);
    }
}
