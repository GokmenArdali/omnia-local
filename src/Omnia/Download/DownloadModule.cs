using System.Globalization;
using System.Text;
using System.Text.Json;
using Omnia.Jobs;
using Omnia.Tools;

namespace Omnia.Download;

/// <summary>yt-dlp ile video/ses indirme.</summary>
public static class DownloadModule
{
    public static readonly string CookiesFile = Path.Combine(AppPaths.Data, "cookies.txt");

    public sealed record FormatInfo(string Id, string Ext, string Label, int? Height, bool HasVideo, bool HasAudio,
        long? Size, bool Watermark);

    public sealed record EntryInfo(string? Title, string? Url, double? Duration);

    public sealed record AnalyzeResult(string Url, string Title, string? Thumbnail, double? Duration, string? Uploader,
        string? Platform, bool IsPlaylist, List<EntryInfo> Entries, List<FormatInfo> Formats, List<string> Subtitles);

    record AnalyzeRequest(string Url);

    record DownloadRequest(string[] Urls, string Mode, int? Height, string? AudioFormat, string? FormatId,
        bool FormatHasAudio, bool Subtitles, string? SubLangs, bool Playlist);

    public static void MapDownloadEndpoints(this WebApplication app)
    {
        app.MapPost("/api/download/analyze", async (AnalyzeRequest req, ToolRegistry tools, AppSettings settings, CancellationToken ct) =>
        {
            if (!IsUrl(req.Url)) return Results.BadRequest(new ApiError("Geçerli bir link girin (https://…)."));
            try
            {
                return Results.Ok(await AnalyzeAsync(req.Url.Trim(), tools, settings, ct));
            }
            catch (JobFailedException ex)
            {
                return Results.BadRequest(new ApiError(ex.Message, ex.Detail));
            }
        });

        app.MapPost("/api/download", (DownloadRequest req, JobQueue queue, ToolRegistry tools, AppSettings settings) =>
        {
            var urls = req.Urls.Select(u => u.Trim()).Where(u => u.Length > 0).Distinct().ToList();
            if (urls.Count == 0) return Results.BadRequest(new ApiError("En az bir link girin."));
            if (urls.FirstOrDefault(u => !IsUrl(u)) is { } bad) return Results.BadRequest(new ApiError($"Geçersiz link: {bad}"));
            var jobs = urls.Select(url => queue.Enqueue("download", url,
                ctx => DownloadAsync(ctx, url, req, tools, settings)).Id).ToList();
            return Results.Ok(new { jobIds = jobs });
        });

        app.MapPost("/api/download/cookies", async (HttpRequest request, CancellationToken ct) =>
        {
            if (!request.HasFormContentType) return Results.BadRequest(new ApiError("Dosya gönderilmedi."));
            var form = await request.ReadFormAsync(ct);
            var file = form.Files.FirstOrDefault();
            if (file is null || file.Length > 5 * 1024 * 1024) return Results.BadRequest(new ApiError("cookies.txt bulunamadı veya çok büyük."));
            using var reader = new StreamReader(file.OpenReadStream());
            var text = await reader.ReadToEndAsync(ct);
            if (!text.Contains("# Netscape HTTP Cookie File") && !text.Contains("# HTTP Cookie File") && !text.Contains('\t'))
                return Results.BadRequest(new ApiError("Bu dosya Netscape biçiminde bir cookies.txt gibi görünmüyor."));
            await File.WriteAllTextAsync(CookiesFile, text, ct);
            return Results.Ok();
        }).DisableAntiforgery();

        app.MapDelete("/api/download/cookies", () =>
        {
            AppPaths.TryDelete(CookiesFile);
            return Results.Ok();
        });
    }

    static bool IsUrl(string? text) =>
        Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    static List<string> CommonArgs(ToolRegistry tools, AppSettings settings)
    {
        var args = new List<string> { "--encoding", "utf-8", "--ignore-config", "--no-colors" };
        if (tools.GetPath("ffmpeg") is { } ffmpeg) args.AddRange(["--ffmpeg-location", Path.GetDirectoryName(ffmpeg)!]);
        if (File.Exists(CookiesFile)) args.AddRange(["--cookies", CookiesFile]);
        else if (settings.CookiesBrowser.Length > 0) args.AddRange(["--cookies-from-browser", settings.CookiesBrowser]);
        return args;
    }

    static async Task<AnalyzeResult> AnalyzeAsync(string url, ToolRegistry tools, AppSettings settings, CancellationToken ct)
    {
        var ytdlp = tools.Require("yt-dlp");
        var json = new StringBuilder();
        var args = CommonArgs(tools, settings);
        args.AddRange(["-J", "--flat-playlist", "--no-warnings", url]);
        var result = await ProcessRunner.RunAsync(ytdlp, args, ct, TimeSpan.FromSeconds(90), line => json.AppendLine(line));
        if (result.ExitCode != 0) throw new JobFailedException(FriendlyError(result.OutputTail), result.OutputTail);

        using var doc = JsonDocument.Parse(json.ToString());
        var root = doc.RootElement;
        string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        double? Num(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

        var isPlaylist = Str(root, "_type") == "playlist";
        var entries = new List<EntryInfo>();
        if (isPlaylist && root.TryGetProperty("entries", out var list))
            foreach (var e in list.EnumerateArray())
                entries.Add(new EntryInfo(Str(e, "title"), Str(e, "url") ?? Str(e, "webpage_url"), Num(e, "duration")));

        var formats = new List<FormatInfo>();
        if (root.TryGetProperty("formats", out var fmts))
        {
            foreach (var f in fmts.EnumerateArray())
            {
                var vcodec = Str(f, "vcodec") ?? "none";
                var acodec = Str(f, "acodec") ?? "none";
                var ext = Str(f, "ext") ?? "";
                if ((vcodec == "none" && acodec == "none") || ext == "mhtml") continue; // önizleme kareleri
                var note = Str(f, "format_note") ?? "";
                var id = Str(f, "format_id") ?? "";
                var height = (int?)Num(f, "height");
                var size = (long?)(Num(f, "filesize") ?? Num(f, "filesize_approx"));
                var watermark = note.Contains("watermark", StringComparison.OrdinalIgnoreCase)
                    || id.Contains("watermark", StringComparison.OrdinalIgnoreCase);
                var kind = vcodec == "none" ? "sadece ses" : acodec == "none" ? "sadece görüntü" : "görüntü + ses";
                var res = height is > 0 ? $"{height}p" : vcodec == "none" ? "" : Str(f, "resolution") ?? "";
                var codec = vcodec != "none" ? CodecName(vcodec) : CodecName(acodec);
                var fps = Num(f, "fps") is > 30 and var v ? $"{v:0}fps" : "";
                // format_note çoğu zaman çözünürlüğü tekrarlar; sadece ek bilgi taşıyorsa göster.
                if (note.Equals(res, StringComparison.OrdinalIgnoreCase) || note.Length == 0 || char.IsDigit(note[0])) note = "";
                var label = string.Join(" · ", new[] { res, fps, ext.ToUpperInvariant(), codec, kind, note }.Where(s => s.Length > 0));
                formats.Add(new FormatInfo(id, ext, label, height, vcodec != "none", acodec != "none", size, watermark));
            }
        }
        // Filigranlı formatlar en sona, sonra çözünürlük ve ses+görüntü önceliği.
        formats = formats
            .OrderBy(f => f.Watermark)
            .ThenByDescending(f => f.HasVideo)
            .ThenByDescending(f => f.Height ?? 0)
            .ThenByDescending(f => f.HasAudio)
            .ThenByDescending(f => f.Size ?? 0)
            .ToList();

        var subtitles = root.TryGetProperty("subtitles", out var subs) && subs.ValueKind == JsonValueKind.Object
            ? subs.EnumerateObject().Select(p => p.Name).Where(n => n != "live_chat").ToList()
            : [];

        var thumbnail = Str(root, "thumbnail");
        if (thumbnail is null && root.TryGetProperty("thumbnails", out var thumbs) && thumbs.GetArrayLength() > 0)
            thumbnail = Str(thumbs[thumbs.GetArrayLength() - 1], "url");

        return new AnalyzeResult(url, Str(root, "title") ?? url, thumbnail, Num(root, "duration"),
            Str(root, "uploader") ?? Str(root, "channel"), Str(root, "extractor_key"), isPlaylist, entries, formats, subtitles);
    }

    static string CodecName(string codec) => codec.Split('.')[0] switch
    {
        "avc1" or "h264" => "H.264",
        "hev1" or "hvc1" or "h265" => "H.265",
        "vp09" or "vp9" => "VP9",
        "av01" => "AV1",
        "mp4a" => "AAC",
        "opus" => "Opus",
        "none" => "",
        var other => other,
    };

    static async Task DownloadAsync(JobContext ctx, string url, DownloadRequest req, ToolRegistry tools, AppSettings settings)
    {
        var ytdlp = tools.Require("yt-dlp");
        if (req.Mode != "audio" && tools.GetPath("ffmpeg") is null)
            ctx.Report(null, "Uyarı: FFmpeg yok; en iyi kalite için görüntü ve ses birleştirilemeyebilir");

        const string single = "%(title).150B [%(extractor_key)s].%(ext)s";
        const string inList = "%(playlist_title,playlist_id|Liste).80B/%(playlist_index)03d - %(title).120B [%(extractor_key)s].%(ext)s";

        var args = CommonArgs(tools, settings);
        args.AddRange([
            "--newline", "--progress", "--windows-filenames",
            "-P", ctx.OutputDir, "-P", $"temp:{ctx.TempDir}",
            "-o", req.Playlist ? inList : single,
            req.Playlist ? "--yes-playlist" : "--no-playlist",
            "--progress-template",
            "download:[omnia-progress] %(progress.downloaded_bytes)s|%(progress.total_bytes)s|%(progress.total_bytes_estimate)s|%(progress.speed)s|%(progress.eta)s|%(info.playlist_index)s|%(info.n_entries)s",
            "--print", "before_dl:[omnia-title] %(title)s",
            "--print", "after_move:[omnia-file] %(filepath)s",
        ]);

        // TikTok vb.: filigranlı format varsa en son tercih edilir.
        const string noWm = "[format_note!*=?watermark]";
        const string sort = "res,fps,vcodec:h264,acodec:m4a";
        switch (req.Mode)
        {
            case "audio":
                var audio = req.AudioFormat == "m4a" ? "m4a" : "mp3";
                args.AddRange(["-f", "ba/b", "-x", "--audio-format", audio, "--audio-quality", "0"]);
                break;
            case "height" when req.Height is > 0:
                var h = $"[height<=?{req.Height}]";
                args.AddRange(["-f", $"bv*{h}{noWm}+ba/b{h}{noWm}/bv*{h}+ba/b{h}", "-S", sort, "--merge-output-format", "mp4"]);
                break;
            case "format" when !string.IsNullOrWhiteSpace(req.FormatId):
                args.AddRange(["-f", req.FormatHasAudio ? req.FormatId : $"{req.FormatId}+ba/{req.FormatId}", "--merge-output-format", "mp4"]);
                break;
            default:
                args.AddRange(["-f", $"bv*{noWm}+ba/b{noWm}/bv*+ba/b", "-S", sort, "--merge-output-format", "mp4"]);
                break;
        }
        if (req.Subtitles)
        {
            var langs = string.IsNullOrWhiteSpace(req.SubLangs) ? "tr,en" : req.SubLangs;
            args.AddRange(["--write-subs", "--write-auto-subs", "--sub-langs", langs, "--convert-subs", "srt"]);
        }
        args.Add("--");
        args.Add(url);

        var started = DateTime.Now;
        var files = new List<string>();
        ctx.Report(null, "Bağlanılıyor");
        var result = await ctx.RunProcessAsync(ytdlp, args, line =>
        {
            if (line.StartsWith("[omnia-title] ")) ctx.SetTitle(line[14..].Trim());
            else if (line.StartsWith("[omnia-file] ")) files.Add(line[13..].Trim());
            else if (line.StartsWith("[omnia-progress] ")) ReportProgress(ctx, line[17..]);
        });
        if (result.ExitCode != 0 && files.Count == 0)
            throw new JobFailedException(FriendlyError(result.OutputTail), result.OutputTail);

        foreach (var file in files.Where(File.Exists)) ctx.AddOutput(file);
        if (req.Subtitles)
        {
            // Altyazı dosyaları ana dosyayla aynı adla başlar.
            foreach (var file in files)
            {
                var dir = Path.GetDirectoryName(file)!;
                var stem = Path.GetFileNameWithoutExtension(file);
                foreach (var sub in Directory.EnumerateFiles(dir, stem + ".*.srt").Where(s => File.GetLastWriteTime(s) >= started))
                    ctx.AddOutput(sub);
            }
        }
        if (result.ExitCode != 0)
            ctx.Report(100, "Bazı öğeler indirilemedi (listede hata olabilir)");
    }

    static void ReportProgress(JobContext ctx, string data)
    {
        var p = data.Split('|');
        if (p.Length < 7) return;
        double? D(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
        var done = D(p[0]) ?? 0;
        var total = D(p[1]) ?? D(p[2]);
        var speed = D(p[3]);
        var eta = D(p[4]);
        var index = D(p[5]);
        var count = D(p[6]);

        double? fraction = total > 0 ? Math.Clamp(done / total.Value, 0, 1) : null;
        double? percent = fraction * 100;
        if (fraction is not null && index is > 0 && count is > 1)
            percent = ((index.Value - 1) + fraction.Value) / count.Value * 100;

        var parts = new List<string>();
        if (index is > 0 && count is > 1) parts.Add($"{index}/{count}");
        if (speed > 0) parts.Add($"{speed.Value / 1048576:0.0} MB/sn");
        if (eta > 0) parts.Add($"kalan {TimeSpan.FromSeconds(eta.Value):m\\:ss}");
        if (fraction >= 1) parts.Add("işleniyor");
        ctx.Report(percent, parts.Count > 0 ? string.Join(" · ", parts) : "İndiriliyor");
    }

    static string FriendlyError(string tail)
    {
        bool Has(string s) => tail.Contains(s, StringComparison.OrdinalIgnoreCase);
        if (Has("Unsupported URL")) return "Bu link desteklenmiyor.";
        if (Has("Sign in") || Has("login") || Has("cookies") || Has("rate-limit") || Has("Private"))
            return "Bu içerik giriş gerektiriyor. Ayarlar'dan tarayıcı çerezlerini açın veya cookies.txt yükleyin.";
        if (Has("could not copy") && Has("cookie"))
            return "Tarayıcı çerezleri okunamadı. Tarayıcıyı kapatıp tekrar deneyin veya cookies.txt kullanın.";
        if (Has("HTTP Error 404") || Has("not found")) return "İçerik bulunamadı (silinmiş olabilir).";
        if (Has("Video unavailable") || Has("not available")) return "Video kullanılamıyor (bölge kısıtlı veya kaldırılmış olabilir).";
        if (Has("Requested format is not available")) return "Seçilen kalite bu içerik için yok. Başka bir seçenek deneyin.";
        if (Has("ffmpeg") && Has("not found")) return "FFmpeg bulunamadı. Araçlar sayfasından indirin.";
        if (Has("Unable to download") || Has("getaddrinfo") || Has("timed out")) return "Bağlantı hatası. İnternet bağlantınızı kontrol edin.";
        return "İndirme başarısız oldu.";
    }

    /// <summary>Günde en fazla bir kez, Omnia'nın indirdiği yt-dlp'yi günceller (arka planda, sessiz).</summary>
    public static async Task CheckForUpdateAsync(ToolRegistry tools, AppSettings settings, ILogger log)
    {
        try
        {
            await tools.RefreshAsync();
            var ytdlp = tools.GetPath("yt-dlp");
            if (ytdlp is null || !ytdlp.StartsWith(AppPaths.Tools, StringComparison.OrdinalIgnoreCase)) return;
            if (settings.YtDlpCheckedAt is { } last && DateTime.UtcNow - last < TimeSpan.FromHours(24)) return;

            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var output = new StringBuilder();
            var result = await ProcessRunner.RunAsync(ytdlp, ["-U"], cts.Token, onOutput: l => output.AppendLine(l), onError: l => output.AppendLine(l));
            settings.YtDlpCheckedAt = DateTime.UtcNow;
            AppSettings.SaveOverrides(o => o["YtDlpCheckedAt"] = settings.YtDlpCheckedAt);
            log.LogInformation("yt-dlp güncelleme kontrolü (kod {Code}): {Output}", result.ExitCode, output.ToString().Trim());
            await tools.RefreshAsync();
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "yt-dlp güncelleme kontrolü başarısız");
        }
    }
}
