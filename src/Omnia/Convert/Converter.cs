using System.Globalization;
using System.Text.RegularExpressions;
using ImageMagick;
using ImageMagick.Drawing;
using Omnia.Jobs;
using Omnia.Tools;

namespace Omnia.Conversion;

/// <summary>Dönüştürme seçenekleri. Kategoriye uymayanlar yok sayılır.</summary>
public sealed record ConvertOptions(
    int? Width = null, int? Height = null, int? Quality = null, bool StripMetadata = false, string? Background = null,
    int? MaxHeight = null, string? VideoQuality = null, double? TargetSizeMb = null, string? TrimStart = null,
    string? TrimEnd = null, bool RemoveAudio = false, string? SubtitleUploadId = null, bool BurnSubtitles = true,
    int? AudioBitrate = null, bool Normalize = false, int? Dpi = null, int? Upscale = null, string? UpscaleModel = null);

public sealed class Converter(ToolRegistry tools, UploadStore uploads)
{
    public sealed record ConvertItem(string UploadId, string Target);
    public sealed record ConvertRequest(List<ConvertItem> Items, ConvertOptions? Options);
    public sealed record ImagesToPdfRequest(List<string> UploadIds, string? Name);

    public Job Enqueue(JobQueue queue, UploadStore.Upload upload, string target, ConvertOptions options, string? outputDir = null)
    {
        var conversion = ConversionTable.Find(upload.Format, target)
            ?? throw new JobFailedException($"{upload.Name} için {target.ToUpperInvariant()} dönüşümü desteklenmiyor.");
        var title = $"{upload.Name} → {target.ToUpperInvariant()}";
        return queue.Enqueue("convert", title, ctx => RunAsync(ctx, upload, conversion, options, outputDir ?? ctx.OutputDir));
    }

    async Task RunAsync(JobContext ctx, UploadStore.Upload upload, ConversionTable.Conversion c, ConvertOptions o, string outputDir)
    {
        if (!File.Exists(upload.Path)) throw new JobFailedException("Kaynak dosya bulunamadı.");
        var stem = Files.StripExtension(upload.Name, out _);
        var ext = Formats.Get(c.To)!.Extension;
        if (c.From == c.To) stem += " (yeni)";
        var output = Files.UniquePath(outputDir, Files.SafeName(stem + ext));
        var temp = Path.Combine(ctx.TempDir, "out" + ext); // yarım dosya çıktı klasöründe kalmasın

        switch (c.Engine)
        {
            case Engine.Image:
                if (o.Upscale is >= 2 and <= 4)
                {
                    var upscaled = await UpscaleAsync(ctx, upload.Path, o.Upscale.Value, o.UpscaleModel);
                    await Task.Run(() => ConvertImage(ctx, upscaled, c with { From = "png" }, o, temp), ctx.Token);
                }
                else await Task.Run(() => ConvertImage(ctx, upload.Path, c, o, temp), ctx.Token);
                break;
            case Engine.Video: await ConvertVideoAsync(ctx, upload.Path, c, o, temp); break;
            case Engine.Audio: await ConvertAudioAsync(ctx, upload.Path, c, o, temp); break;
            case Engine.Office: await ConvertOfficeAsync(ctx, upload.Path, c, temp); break;
            case Engine.Markdown: await File.WriteAllTextAsync(temp, MarkdownToHtml(await File.ReadAllTextAsync(upload.Path, ctx.Token), stem), ctx.Token); break;
            case Engine.Html: await HtmlToPdfAsync(ctx, upload.Path, c.From, stem, temp); break;
            case Engine.PdfText: await PdfToTextAsync(ctx, upload.Path, temp); break;
            case Engine.Ebook: await ConvertEbookAsync(ctx, upload.Path, temp); break;
            case Engine.Archive: await ConvertArchiveAsync(ctx, upload.Path, c, temp); break;
            case Engine.Subtitle:
                (await ctx.RunProcessAsync(tools.Require("ffmpeg"), ["-hide_banner", "-y", "-i", upload.Path, "-f", c.To == "srt" ? "srt" : "webvtt", temp]))
                    .EnsureSuccess("FFmpeg");
                break;
            case Engine.PdfImage:
                foreach (var page in await PdfToImagesAsync(ctx, upload.Path, c.To, o.Dpi ?? 150))
                {
                    var name = Files.UniquePath(outputDir, Files.SafeName($"{stem}-{Path.GetFileName(page)}"));
                    File.Move(page, name);
                    ctx.AddOutput(name);
                }
                return;
        }
        if (!File.Exists(temp)) throw new JobFailedException("Dönüştürme çıktı üretmedi.");
        File.Move(temp, output);
        ctx.AddOutput(output);
    }

    // ---- Görsel (Magick.NET) ----

    static readonly Dictionary<string, MagickFormat> ImageFormats = new()
    {
        ["jpg"] = MagickFormat.Jpeg, ["png"] = MagickFormat.Png, ["webp"] = MagickFormat.WebP, ["heic"] = MagickFormat.Heic,
        ["avif"] = MagickFormat.Avif, ["gif"] = MagickFormat.Gif, ["bmp"] = MagickFormat.Bmp, ["tiff"] = MagickFormat.Tiff,
        ["ico"] = MagickFormat.Ico, ["pdf"] = MagickFormat.Pdf,
    };

    static void ConvertImage(JobContext ctx, string input, ConversionTable.Conversion c, ConvertOptions o, string output)
    {
        ctx.Report(null, "Görsel işleniyor");
        try
        {
            using var images = new MagickImageCollection();
            var read = new MagickReadSettings();
            if (c.From == "svg") { read.Density = new Density(144); read.BackgroundColor = MagickColors.Transparent; }
            images.Read(input, read);

            var animated = images.Count > 1 && c.From is "gif" or "webp" && c.To is "gif" or "webp";
            if (animated) images.Coalesce();
            else while (images.Count > 1) images.RemoveAt(images.Count - 1);

            var flatten = c.To is "jpg" or "bmp" or "pdf" || !string.IsNullOrWhiteSpace(o.Background);
            foreach (var image in images)
            {
                ctx.Token.ThrowIfCancellationRequested();
                image.AutoOrient();
                if (o.Width is > 0 || o.Height is > 0)
                    image.Resize(new MagickGeometry((uint)(o.Width ?? 0), (uint)(o.Height ?? 0)));
                if (c.To == "ico" && (image.Width > 256 || image.Height > 256))
                    image.Resize(new MagickGeometry(256, 256));
                if (o.StripMetadata) image.Strip();
                if (flatten)
                {
                    image.BackgroundColor = new MagickColor(string.IsNullOrWhiteSpace(o.Background) ? "#ffffff" : o.Background);
                    image.Alpha(AlphaAction.Remove);
                }
                if (o.Quality is >= 1 and <= 100) image.Quality = (uint)o.Quality.Value;
                if (c.To == "pdf") SetPdfPageDensity(image);
            }
            if (animated) images.Write(output, ImageFormats[c.To]);
            else images[0].Write(output, ImageFormats[c.To]);
        }
        catch (MagickException ex)
        {
            throw new JobFailedException("Görsel dönüştürülemedi.", ex.Message);
        }
    }

    // Real-ESRGAN modelleri 4× çalışır; 2× ve 3× için sonuç Lanczos ile küçültülür. 4× ara görüntü bu sınırı aşmamalı.
    const long MaxUpscalePixels = 100_000_000;

    /// <summary>Görseli Real-ESRGAN ile büyütür; geçici klasördeki PNG'nin yolunu döndürür.</summary>
    async Task<string> UpscaleAsync(JobContext ctx, string input, int scale, string? model)
    {
        var exe = tools.Require("realesrgan");
        var prepared = Path.Combine(ctx.TempDir, "upscale-in.png");
        var result = Path.Combine(ctx.TempDir, "upscale-out.png");
        uint width, height;
        ctx.Report(0, "Görsel hazırlanıyor");
        try
        {
            // HEIC, GIF, TIFF vb. Real-ESRGAN'ın okuyamadığı biçimler PNG'ye çevrilir (animasyonda ilk kare).
            using var image = new MagickImage(input);
            image.AutoOrient();
            (width, height) = (image.Width, image.Height);
            if ((long)width * height * 16 > MaxUpscalePixels)
                throw new JobFailedException(
                    $"Görsel büyütmek için fazla büyük ({width}×{height}). Büyütme, küçük ve düşük çözünürlüklü görseller içindir (en fazla ~6 megapiksel).");
            image.Write(prepared, MagickFormat.Png);
        }
        catch (MagickException ex)
        {
            throw new JobFailedException("Görsel okunamadı.", ex.Message);
        }

        var name = model == "anime" ? "realesrgan-x4plus-anime" : "realesrgan-x4plus";
        var run = await ctx.RunProcessAsync(exe,
            ["-i", prepared, "-o", result, "-n", name, "-s", "4", "-f", "png", "-m", Path.Combine(Path.GetDirectoryName(exe)!, "models")],
            onError: line =>
            {
                var m = Regex.Match(line, @"^(\d+(?:[.,]\d+)?)%");
                if (m.Success) ctx.Report(double.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture) * 0.9, "Büyütülüyor");
            });
        if (run.ExitCode != 0 || !File.Exists(result))
            throw new JobFailedException("Görsel büyütülemedi. Ekran kartı Vulkan'ı desteklemiyor veya sürücüsü eski olabilir.", run.OutputTail);

        if (scale < 4)
        {
            ctx.Report(92, "Boyutlandırılıyor");
            await Task.Run(() =>
            {
                using var image = new MagickImage(result);
                image.Resize(new MagickGeometry(width * (uint)scale, height * (uint)scale) { IgnoreAspectRatio = true });
                image.Write(result, MagickFormat.Png);
            }, ctx.Token);
        }
        return result;
    }

    /// <summary>
    /// PDF sayfa boyutu = piksel / DPI. Dosyadaki DPI güvenilmez (çoğu PNG'de yok veya 1); küçük görseller
    /// 72 DPI ile gerçek boyutunda, büyükler uzun kenarı A4 (11,69 inç) olacak şekilde yerleşir.
    /// </summary>
    static void SetPdfPageDensity(IMagickImage image)
    {
        var dpi = Math.Max(72, Math.Max(image.Width, image.Height) / 11.69);
        image.Density = new Density(dpi, dpi, DensityUnit.PixelsPerInch);
    }

    public Job EnqueueImagesToPdf(JobQueue queue, List<UploadStore.Upload> images, string? name) =>
        queue.Enqueue("convert", $"{images.Count} görsel → PDF", ctx => Task.Run(() =>
        {
            var output = Files.UniquePath(ctx.OutputDir, Files.SafeName((string.IsNullOrWhiteSpace(name) ? "Görseller" : name) + ".pdf"));
            var temp = Path.Combine(ctx.TempDir, "out.pdf");
            try
            {
                using var collection = new MagickImageCollection();
                for (var i = 0; i < images.Count; i++)
                {
                    ctx.Token.ThrowIfCancellationRequested();
                    ctx.Report(i * 90.0 / images.Count, $"{i + 1}/{images.Count}");
                    var image = new MagickImage(images[i].Path);
                    image.AutoOrient();
                    image.BackgroundColor = MagickColors.White;
                    image.Alpha(AlphaAction.Remove);
                    image.Settings.Compression = CompressionMethod.JPEG;
                    image.Quality = 90;
                    SetPdfPageDensity(image);
                    collection.Add(image);
                }
                ctx.Report(95, "PDF yazılıyor");
                collection.Write(temp, MagickFormat.Pdf);
            }
            catch (MagickException ex)
            {
                throw new JobFailedException("PDF oluşturulamadı.", ex.Message);
            }
            File.Move(temp, output);
            ctx.AddOutput(output);
        }, ctx.Token));

    // ---- Video / ses (ffmpeg) ----

    static readonly Dictionary<string, (string[] Video, string[] Audio)> Containers = new()
    {
        ["mp4"] = (["h264", "hevc", "av1", "mpeg4"], ["aac", "mp3", "alac", "ac3", "opus"]),
        ["m4v"] = (["h264", "hevc", "mpeg4"], ["aac", "mp3", "ac3"]),
        ["mov"] = (["h264", "hevc", "prores", "mpeg4"], ["aac", "mp3", "alac", "pcm_s16le"]),
        ["mkv"] = (["*"], ["*"]),
        ["webm"] = (["vp8", "vp9", "av1"], ["opus", "vorbis"]),
    };

    async Task ConvertVideoAsync(JobContext ctx, string input, ConversionTable.Conversion c, ConvertOptions o, string output)
    {
        var ffmpeg = tools.Require("ffmpeg");
        var info = await Media.ProbeAsync(ctx, tools.Sibling("ffmpeg", "ffprobe.exe"), input);
        var start = Files.ParseTime(o.TrimStart) ?? 0;
        var end = Files.ParseTime(o.TrimEnd);
        if (end is not null && end <= start) throw new JobFailedException("Bitiş zamanı başlangıçtan sonra olmalı.");
        var duration = (end ?? info.Duration) - start;

        var input_ = new List<string>();
        if (start > 0) input_.AddRange(["-ss", Sec(start)]);
        input_.AddRange(["-i", input]);
        if (end is not null) input_.AddRange(["-t", Sec(end.Value - start)]);

        var subtitle = uploads.Get(o.SubtitleUploadId);
        var filters = new List<string>();
        if (o.MaxHeight is > 0) filters.Add($"scale=-2:'min(ih,{o.MaxHeight})'");
        if (subtitle is not null && o.BurnSubtitles)
        {
            File.Copy(subtitle.Path, Path.Combine(ctx.TempDir, "sub" + Path.GetExtension(subtitle.Path)), true);
            filters.Add($"subtitles=sub{Path.GetExtension(subtitle.Path)}");
        }

        if (c.To == "gif")
        {
            var scale = o.MaxHeight is > 0 ? $"scale=-2:'min(ih,{o.MaxHeight})':flags=lanczos" : "scale='min(iw,480)':-2:flags=lanczos";
            await Media.RunFfmpegAsync(ctx, ffmpeg, [.. input_, "-vf",
                $"fps=12,{scale},split[a][b];[a]palettegen=stats_mode=diff[p];[b][p]paletteuse=dither=bayer:bayer_scale=4",
                "-loop", "0", output], duration);
            return;
        }

        var noOptions = start == 0 && end is null && filters.Count == 0 && o.VideoQuality is null && o.TargetSizeMb is null
            && !o.RemoveAudio && subtitle is null;
        if (noOptions && c.From != c.To && Containers.TryGetValue(c.To, out var allowed)
            && (allowed.Video[0] == "*" || allowed.Video.Contains(info.VideoCodec))
            && (!info.HasAudio || allowed.Audio[0] == "*" || allowed.Audio.Contains(info.AudioCodec)))
        {
            // Kodekler hedef kapsayıcıya uygun: yeniden kodlamadan, kayıpsız ve çok hızlı.
            await Media.RunFfmpegAsync(ctx, ffmpeg, [.. input_, "-map", "0:v:0", "-map", "0:a?", "-c", "copy",
                .. (c.To is "mp4" or "m4v" or "mov" ? new[] { "-movflags", "+faststart" } : []), output], duration);
            return;
        }

        var crf = o.VideoQuality switch { "high" => 20, "low" => 28, _ => 23 };
        var (vcodec, acodec) = c.To switch
        {
            "webm" => (new[] { "-c:v", "libvpx-vp9", "-row-mt", "1", "-deadline", "good", "-cpu-used", "4" }, new[] { "-c:a", "libopus", "-b:a", "128k" }),
            "avi" => (["-c:v", "mpeg4", "-vtag", "xvid"], ["-c:a", "libmp3lame", "-b:a", "192k"]),
            "wmv" => (["-c:v", "wmv2"], ["-c:a", "wmav2", "-b:a", "192k"]),
            _ => (["-c:v", "libx264", "-preset", "medium", "-pix_fmt", "yuv420p"], ["-c:a", "aac", "-b:a", "160k"]),
        };

        var common = new List<string>(input_);
        if (subtitle is not null && !o.BurnSubtitles) common.AddRange(["-i", subtitle.Path]);
        common.AddRange(["-map", "0:v:0"]);
        if (!o.RemoveAudio) common.AddRange(["-map", "0:a?"]);
        if (subtitle is not null && !o.BurnSubtitles) common.AddRange(["-map", "1:0", "-c:s", c.To switch { "mkv" => "srt", "webm" => "webvtt", _ => "mov_text" }]);
        if (filters.Count > 0) common.AddRange(["-vf", string.Join(',', filters)]);
        common.AddRange(vcodec);
        if (o.RemoveAudio) common.Add("-an");
        else common.AddRange(acodec);
        if (c.To is "mp4" or "m4v" or "mov") common.AddRange(["-movflags", "+faststart"]);

        if (o.TargetSizeMb is > 0)
        {
            if (duration <= 0) throw new JobFailedException("Video süresi okunamadı; hedef boyut hesaplanamıyor.");
            var audioKbps = o.RemoveAudio ? 0 : 160;
            var videoKbps = (int)(o.TargetSizeMb.Value * 8192 / duration) - audioKbps;
            if (videoKbps < 100) throw new JobFailedException("Hedef boyut bu süre için çok küçük. Daha büyük bir değer girin veya videoyu kesin.");
            var passLog = Path.Combine(ctx.TempDir, "pass");
            var bitrate = new[] { "-b:v", $"{videoKbps}k", "-maxrate", $"{videoKbps * 3 / 2}k", "-bufsize", $"{videoKbps * 2}k", "-passlogfile", passLog };
            await Media.RunFfmpegAsync(ctx, ffmpeg, [.. common.Where(a => a != "-movflags" && a != "+faststart"), .. bitrate, "-pass", "1", "-an", "-f", "null", "NUL"],
                duration, 0, 50, "1. geçiş");
            await Media.RunFfmpegAsync(ctx, ffmpeg, [.. common, .. bitrate, "-pass", "2", output], duration, 50, 100, "2. geçiş");
        }
        else
        {
            var quality = c.To switch
            {
                "webm" => new[] { "-crf", (crf + 8).ToString(), "-b:v", "0" },
                "avi" or "wmv" => ["-q:v", o.VideoQuality == "low" ? "8" : o.VideoQuality == "high" ? "2" : "4"],
                _ => ["-crf", crf.ToString()],
            };
            await Media.RunFfmpegAsync(ctx, ffmpeg, [.. common, .. quality, output], duration);
        }
    }

    async Task ConvertAudioAsync(JobContext ctx, string input, ConversionTable.Conversion c, ConvertOptions o, string output)
    {
        var ffmpeg = tools.Require("ffmpeg");
        var info = await Media.ProbeAsync(ctx, tools.Sibling("ffmpeg", "ffprobe.exe"), input);
        if (!info.HasAudio) throw new JobFailedException("Dosyada ses bulunamadı.");
        var start = Files.ParseTime(o.TrimStart) ?? 0;
        var end = Files.ParseTime(o.TrimEnd);
        if (end is not null && end <= start) throw new JobFailedException("Bitiş zamanı başlangıçtan sonra olmalı.");
        var duration = (end ?? info.Duration) - start;

        var args = new List<string>();
        if (start > 0) args.AddRange(["-ss", Sec(start)]);
        args.AddRange(["-i", input]);
        if (end is not null) args.AddRange(["-t", Sec(end.Value - start)]);
        args.AddRange(["-vn", "-map", "0:a:0"]);
        if (o.Normalize) args.AddRange(["-af", "loudnorm=I=-16:TP=-1.5:LRA=11"]);
        var kbps = $"{Math.Clamp(o.AudioBitrate ?? 192, 32, 320)}k";
        args.AddRange(c.To switch
        {
            "mp3" => ["-c:a", "libmp3lame", "-b:a", kbps],
            "wav" => ["-c:a", "pcm_s16le"],
            "flac" => ["-c:a", "flac"],
            "ogg" => ["-c:a", "libvorbis", "-b:a", kbps],
            "opus" => ["-c:a", "libopus", "-b:a", kbps],
            "wma" => ["-c:a", "wmav2", "-b:a", kbps],
            "aac" => ["-c:a", "aac", "-b:a", kbps, "-f", "adts"],
            _ => new[] { "-c:a", "aac", "-b:a", kbps }, // m4a
        });
        args.Add(output);
        await Media.RunFfmpegAsync(ctx, ffmpeg, args, duration);
    }

    static string Sec(double seconds) => seconds.ToString("0.###", CultureInfo.InvariantCulture);

    // ---- Belge (LibreOffice / Edge / Markdig) ----

    static readonly Dictionary<string, string> OfficeFilters = new()
    {
        ["pdf"] = "pdf",
        ["docx"] = "docx:MS Word 2007 XML",
        ["odt"] = "odt",
        ["rtf"] = "rtf",
        ["txt"] = "txt:Text (encoded):UTF8",
        ["xlsx"] = "xlsx:Calc MS Excel 2007 XML",
        ["xls"] = "xls:MS Excel 97",
        ["ods"] = "ods",
        ["csv"] = "csv:Text - txt - csv (StarCalc):44,34,76,1",
        ["pptx"] = "pptx:Impress MS PowerPoint 2007 XML",
    };

    async Task ConvertOfficeAsync(JobContext ctx, string input, ConversionTable.Conversion c, string output)
    {
        tools.Require("libreoffice");
        var soffice = tools.Sibling("libreoffice", "soffice.com"); // konsol sürümü işin bitmesini bekler
        if (!File.Exists(soffice)) soffice = tools.Require("libreoffice");
        var outDir = Path.Combine(ctx.TempDir, "lo-out");
        // Her işe ayrı profil: aynı anda birden çok dönüşüm birbirini kilitlemesin.
        var profile = new Uri(Path.Combine(ctx.TempDir, "lo-profile")).AbsoluteUri;
        var args = new List<string> { "--headless", "--norestore", "--nolockcheck", $"-env:UserInstallation={profile}" };
        if (c.From == "pdf") args.Add("--infilter=writer_pdf_import");
        args.AddRange(["--convert-to", OfficeFilters[c.To], "--outdir", outDir, input]);
        ctx.Report(null, "LibreOffice ile dönüştürülüyor");
        var result = await ctx.RunProcessAsync(soffice, args);
        var produced = Directory.Exists(outDir) ? Directory.EnumerateFiles(outDir).FirstOrDefault() : null;
        if (produced is null)
            throw new JobFailedException("LibreOffice dönüştüremedi. Dosya parolalı veya bozuk olabilir.", result.OutputTail);
        File.Move(produced, output);
    }

    static string MarkdownToHtml(string markdown, string title)
    {
        var pipeline = Markdig.MarkdownExtensions.UseAdvancedExtensions(new Markdig.MarkdownPipelineBuilder()).Build();
        var body = Markdig.Markdown.ToHtml(markdown, pipeline);
        return $$"""
            <!doctype html>
            <html lang="tr"><head><meta charset="utf-8"><title>{{System.Net.WebUtility.HtmlEncode(title)}}</title>
            <style>
              body { font-family: "Segoe UI", Arial, sans-serif; max-width: 800px; margin: 40px auto; padding: 0 20px; line-height: 1.6; color: #1d1d24; }
              pre, code { font-family: Consolas, monospace; background: #f3f3f6; border-radius: 4px; }
              pre { padding: 12px; overflow: auto; } code { padding: 1px 4px; }
              table { border-collapse: collapse; } td, th { border: 1px solid #ddd; padding: 6px 10px; }
              img { max-width: 100%; } blockquote { border-left: 3px solid #ccc; margin: 0; padding-left: 14px; color: #555; }
            </style></head><body>
            {{body}}
            </body></html>
            """;
    }

    static string? FindEdge()
    {
        string[] roots = [Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)];
        return roots.Select(r => Path.Combine(r, "Microsoft", "Edge", "Application", "msedge.exe")).FirstOrDefault(File.Exists);
    }

    async Task HtmlToPdfAsync(JobContext ctx, string input, string from, string title, string output)
    {
        var html = input;
        if (from == "md")
        {
            html = Path.Combine(ctx.TempDir, "doc.html");
            await File.WriteAllTextAsync(html, MarkdownToHtml(await File.ReadAllTextAsync(input, ctx.Token), title), ctx.Token);
        }
        ctx.Report(null, "PDF oluşturuluyor");
        if (FindEdge() is { } edge)
        {
            // Edge (Chromium) HTML'i tarayıcıdaki gibi çizer; ayrı ve geçici bir profille çalışır.
            await ctx.RunProcessAsync(edge, ["--headless", "--disable-gpu", "--no-pdf-header-footer", "--no-first-run",
                $"--user-data-dir={Path.Combine(ctx.TempDir, "edge")}", $"--print-to-pdf={output}", new Uri(html).AbsoluteUri]);
            if (File.Exists(output)) return;
        }
        await ConvertOfficeAsync(ctx, html, new ConversionTable.Conversion("html", "pdf", Engine.Office), output);
    }

    // ---- PDF (Ghostscript) ----

    async Task PdfToTextAsync(JobContext ctx, string input, string output)
    {
        var gs = tools.Require("ghostscript");
        ctx.Report(null, "Metin çıkarılıyor");
        (await ctx.RunProcessAsync(gs, ["-q", "-dNOPAUSE", "-dBATCH", "-dSAFER", "-sDEVICE=txtwrite", $"-sOutputFile={output}", input]))
            .EnsureSuccess("Ghostscript");
    }

    /// <summary>PDF sayfalarını görsele çevirir; oluşan dosyaların yollarını döndürür (geçici klasörde).</summary>
    public async Task<List<string>> PdfToImagesAsync(JobContext ctx, string input, string format, int dpi, double from = 0, double to = 100)
    {
        var gs = tools.Require("ghostscript");
        var dir = Path.Combine(ctx.TempDir, "pages-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        var pages = await PageCountAsync(ctx, input);
        var device = format == "jpg" ? new[] { "-sDEVICE=jpeg", "-dJPEGQ=92" } : ["-sDEVICE=png16m"];
        var done = 0;
        var result = await ctx.RunProcessAsync(gs, ["-dNOPAUSE", "-dBATCH", "-dSAFER", .. device,
            $"-r{Math.Clamp(dpi, 36, 600)}", "-dTextAlphaBits=4", "-dGraphicsAlphaBits=4",
            $"-sOutputFile={Path.Combine(dir, "%03d." + format)}", input], line =>
        {
            if (line.StartsWith("Page ") && pages > 0)
                ctx.Report(from + (to - from) * ++done / pages.Value, $"Sayfa {done}/{pages}");
        });
        result.EnsureSuccess("Ghostscript");
        return Directory.EnumerateFiles(dir).Order().ToList();
    }

    /// <summary>qpdf varsa sayfa sayısı; yoksa null.</summary>
    public async Task<int?> PageCountAsync(JobContext ctx, string pdf)
    {
        if (tools.GetPath("qpdf") is not { } qpdf) return null;
        var text = "";
        await ctx.RunProcessAsync(qpdf, ["--show-npages", pdf], l => text += l);
        return int.TryParse(text.Trim(), out var n) ? n : null;
    }

    // ---- E-kitap (Calibre) ----

    async Task ConvertEbookAsync(JobContext ctx, string input, string output)
    {
        var calibre = tools.Require("calibre");
        // ebook-convert kaynak türünü uzantıdan anlar; uzantısı yanlış dosyalar için doğru uzantıyla kopyala.
        var source = Path.Combine(ctx.TempDir, "in" + Formats.Get(FileType.Detect(input))?.Extension);
        File.Copy(input, source, true);
        var result = await ctx.RunProcessAsync(calibre, [source, output], line =>
        {
            var m = Regex.Match(line, @"^(\d+)%\s*(.*)");
            if (m.Success) ctx.Report(double.Parse(m.Groups[1].Value), "Dönüştürülüyor");
        });
        if (result.ExitCode != 0 || !File.Exists(output))
            throw new JobFailedException("E-kitap dönüştürülemedi. DRM korumalı olabilir.", result.OutputTail);
    }

    // ---- Arşiv (7-Zip) ----

    async Task ConvertArchiveAsync(JobContext ctx, string input, ConversionTable.Conversion c, string output)
    {
        var sevenZip = tools.Require("7zip");
        var extracted = Path.Combine(ctx.TempDir, "x");
        ctx.Report(null, "Arşiv açılıyor");
        var source = input;
        if (c.From == "targz")
        {
            var tarDir = Path.Combine(ctx.TempDir, "tar");
            (await ctx.RunProcessAsync(sevenZip, ["x", input, $"-o{tarDir}", "-y"])).EnsureSuccess("7-Zip");
            source = Directory.EnumerateFiles(tarDir).First();
        }
        var result = await ctx.RunProcessAsync(sevenZip, ["x", source, $"-o{extracted}", "-y", "-p"]);
        if (result.ExitCode != 0)
            throw new JobFailedException(result.OutputTail.Contains("password", StringComparison.OrdinalIgnoreCase)
                ? "Arşiv parolalı; parolalı arşivler desteklenmiyor." : "Arşiv açılamadı.", result.OutputTail);

        ctx.Report(null, "Yeni arşiv oluşturuluyor");
        var all = Path.Combine(extracted, "*");
        if (c.To == "targz")
        {
            var tar = Path.Combine(ctx.TempDir, "archive.tar");
            (await ctx.RunProcessAsync(sevenZip, ["a", "-ttar", tar, all])).EnsureSuccess("7-Zip");
            (await ctx.RunProcessAsync(sevenZip, ["a", "-tgzip", output, tar])).EnsureSuccess("7-Zip");
        }
        else
            (await ctx.RunProcessAsync(sevenZip, ["a", c.To == "7z" ? "-t7z" : "-tzip", output, all])).EnsureSuccess("7-Zip");
    }
}

public static class ConvertEndpoints
{
    public static void MapConvertEndpoints(this WebApplication app)
    {
        app.MapPost("/api/convert", (Converter.ConvertRequest req, Converter converter, UploadStore uploads, JobQueue queue) =>
        {
            try
            {
                var ids = req.Items.Select(i => converter.Enqueue(queue, uploads.Require(i.UploadId), i.Target, req.Options ?? new()).Id).ToList();
                return Results.Ok(new { jobIds = ids });
            }
            catch (JobFailedException ex)
            {
                return Results.BadRequest(new ApiError(ex.Message));
            }
        });

        app.MapPost("/api/convert/images-to-pdf", (Converter.ImagesToPdfRequest req, Converter converter, UploadStore uploads, JobQueue queue) =>
        {
            try
            {
                var images = req.UploadIds.Select(uploads.Require).ToList();
                if (images.Count == 0 || images.Any(i => Formats.Get(i.Format)?.Category != "image"))
                    return Results.BadRequest(new ApiError("Sadece görseller PDF'te birleştirilebilir."));
                return Results.Ok(new { jobIds = new[] { converter.EnqueueImagesToPdf(queue, images, req.Name).Id } });
            }
            catch (JobFailedException ex)
            {
                return Results.BadRequest(new ApiError(ex.Message));
            }
        });
    }
}
