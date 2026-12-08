using System.Text;
using ImageMagick;
using Omnia.Conversion;
using Omnia.Jobs;
using Omnia.Tools;

namespace Omnia.Ocr;

/// <summary>Tesseract ile OCR. Dil paketleri tools/tessdata altında tutulur.</summary>
public sealed class OcrService(ToolRegistry tools, Converter converter)
{
    public static readonly string TessdataDir = Path.Combine(AppPaths.Tools, "tessdata");

    public static readonly (string Code, string Name)[] Languages =
    [
        ("tur", "Türkçe"), ("eng", "İngilizce"), ("rus", "Rusça"), ("ukr", "Ukraynaca"), ("pol", "Lehçe"),
        ("deu", "Almanca"), ("fra", "Fransızca"), ("spa", "İspanyolca"), ("ara", "Arapça"),
    ];

    public sealed record Options(bool Grayscale, bool Contrast, bool Deskew);

    public static bool IsInstalled(string code) => File.Exists(Path.Combine(TessdataDir, code + ".traineddata"));

    static List<string> Validate(IEnumerable<string> langs)
    {
        // Tesseract'ta ilk dil birincil sayılır; seçim sırası yerine sabit sıra (Türkçe önce) daha iyi sonuç verir.
        var set = langs.ToHashSet();
        var list = Languages.Select(x => x.Code).Where(set.Contains).ToList();
        if (list.Count == 0) throw new JobFailedException("En az bir dil seçin.");
        return list;
    }

    /// <summary>
    /// Aranabilir PDF için Tesseract'ın metin katmanı yazı tipi (pdf.ttf) tessdata klasöründe olmalı.
    /// Tesseract'ın kendi kurulumundan kopyalanır, yoksa indirilir.
    /// </summary>
    static async Task EnsurePdfFontAsync(JobContext ctx, string tesseract)
    {
        var target = Path.Combine(TessdataDir, "pdf.ttf");
        if (File.Exists(target)) return;
        Directory.CreateDirectory(TessdataDir);
        var bundled = Path.Combine(Path.GetDirectoryName(tesseract)!, "tessdata", "pdf.ttf");
        if (File.Exists(bundled))
        {
            File.Copy(bundled, target, overwrite: true);
            return;
        }
        var temp = Path.Combine(ctx.TempDir, "pdf.ttf");
        await ToolRegistry.DownloadAsync("https://github.com/tesseract-ocr/tesseract/raw/main/tessdata/pdf.ttf", temp, ctx, 0, 0);
        File.Move(temp, target, overwrite: true);
    }

    /// <summary>Eksik dil paketlerini indirir (iş içinde).</summary>
    public static async Task EnsureLangsAsync(JobContext ctx, IEnumerable<string> langs, double from = 0, double to = 100)
    {
        Directory.CreateDirectory(TessdataDir);
        var missing = langs.Where(l => !IsInstalled(l)).ToList();
        for (var i = 0; i < missing.Count; i++)
        {
            var code = missing[i];
            var temp = Path.Combine(ctx.TempDir, code + ".traineddata");
            var step = (to - from) / missing.Count;
            ctx.Report(from + step * i, $"{code} dil paketi indiriliyor");
            await ToolRegistry.DownloadAsync($"https://github.com/tesseract-ocr/tessdata/raw/main/{code}.traineddata", temp, ctx,
                from + step * i, from + step * (i + 1));
            File.Move(temp, Path.Combine(TessdataDir, code + ".traineddata"), overwrite: true);
        }
    }

    /// <summary>Girdiyi (görsel, çok sayfalı TIFF veya PDF) OCR'a uygun PNG sayfalarına çevirir.</summary>
    async Task<List<string>> PagesAsync(JobContext ctx, string input, Options options, double from, double to)
    {
        var format = FileType.Detect(input);
        var dir = Path.Combine(ctx.TempDir, "ocr-pages");
        Directory.CreateDirectory(dir);
        List<string> pages;
        if (format == "pdf")
            pages = await converter.PdfToImagesAsync(ctx, input, "png", 300, from, to);
        else
        {
            pages = [];
            await Task.Run(() =>
            {
                using var frames = new MagickImageCollection();
                var read = new MagickReadSettings();
                if (format == "svg") read.Density = new Density(200);
                frames.Read(input, read);
                if (format is "gif" or "webp") while (frames.Count > 1) frames.RemoveAt(frames.Count - 1);
                for (var i = 0; i < frames.Count; i++)
                {
                    var path = Path.Combine(dir, $"{i + 1:000}.png");
                    frames[i].Write(path, MagickFormat.Png);
                    pages.Add(path);
                }
            }, ctx.Token);
        }
        if (options.Grayscale || options.Contrast || options.Deskew)
        {
            ctx.Report(null, "Ön işleme");
            await Task.Run(() =>
            {
                foreach (var page in pages)
                {
                    using var image = new MagickImage(page);
                    if (options.Grayscale) image.Grayscale();
                    if (options.Contrast) { image.Normalize(); image.Contrast(); }
                    if (options.Deskew) image.Deskew(new Percentage(40));
                    image.Write(page, MagickFormat.Png);
                }
            }, ctx.Token);
        }
        return pages;
    }

    public async Task<string> RecognizeAsync(JobContext ctx, string input, IEnumerable<string> langs, Options options)
    {
        var tesseract = tools.Require("tesseract");
        var list = Validate(langs);
        await EnsureLangsAsync(ctx, list, 0, 20);
        ctx.Report(20, "Sayfalar hazırlanıyor");
        var pages = await PagesAsync(ctx, input, options, 20, 35);
        var text = new StringBuilder();
        for (var i = 0; i < pages.Count; i++)
        {
            ctx.Report(35 + 65.0 * i / pages.Count, pages.Count > 1 ? $"Sayfa {i + 1}/{pages.Count}" : "Metin tanınıyor");
            var page = new StringBuilder();
            var result = await ctx.RunProcessAsync(tesseract, [pages[i], "stdout", "--tessdata-dir", TessdataDir,
                "-l", string.Join('+', list), "--psm", "3"], line => page.AppendLine(line));
            if (result.ExitCode != 0) throw new JobFailedException("Metin tanınamadı.", result.OutputTail);
            if (pages.Count > 1) text.AppendLine($"--- Sayfa {i + 1} ---");
            text.AppendLine(page.ToString().TrimEnd());
            text.AppendLine();
        }
        return text.ToString().Trim();
    }

    /// <summary>
    /// Taranmış PDF'i aranabilir yapar: sadece metin katmanlı PDF üretilip orijinalin üzerine bindirilir,
    /// böylece görüntü kalitesi bozulmaz.
    /// </summary>
    public async Task SearchablePdfAsync(JobContext ctx, string input, IEnumerable<string> langs, string output)
    {
        var tesseract = tools.Require("tesseract");
        var qpdf = tools.Require("qpdf");
        var list = Validate(langs);
        await EnsureLangsAsync(ctx, list, 0, 10);
        await EnsurePdfFontAsync(ctx, tesseract);
        var pages = await converter.PdfToImagesAsync(ctx, input, "png", 300, 10, 30);
        var textPdfs = new List<string>();
        for (var i = 0; i < pages.Count; i++)
        {
            ctx.Report(30 + 65.0 * i / pages.Count, $"Sayfa {i + 1}/{pages.Count}");
            var outBase = Path.Combine(ctx.TempDir, $"text-{i + 1:000}");
            (await ctx.RunProcessAsync(tesseract, [pages[i], outBase, "--tessdata-dir", TessdataDir, "-l", string.Join('+', list),
                "--dpi", "300", "-c", "tessedit_create_pdf=1", "-c", "tessedit_create_txt=0", "-c", "textonly_pdf=1"]))
                .EnsureSuccess("Tesseract");
            if (!File.Exists(outBase + ".pdf")) throw new JobFailedException("Tesseract metin katmanı üretmedi.");
            textPdfs.Add(outBase + ".pdf");
        }
        ctx.Report(96, "Birleştiriliyor");
        var textLayer = Path.Combine(ctx.TempDir, "textlayer.pdf");
        var merge = await ctx.RunProcessAsync(qpdf, ["--empty", "--pages", .. textPdfs, "--", textLayer]);
        if (merge.ExitCode is not (0 or 3)) throw new JobFailedException("Metin katmanı birleştirilemedi.", merge.OutputTail);
        var overlay = await ctx.RunProcessAsync(qpdf, [input, "--overlay", textLayer, "--", output]);
        if (overlay.ExitCode is not (0 or 3)) throw new JobFailedException("Metin katmanı eklenemedi.", overlay.OutputTail);
    }
}

public static class OcrEndpoints
{
    record LangsRequest(List<string> Langs);
    record OcrRequest(List<string> UploadIds, List<string> Langs, bool Grayscale, bool Contrast, bool Deskew);

    public static void MapOcrEndpoints(this WebApplication app)
    {
        app.MapGet("/api/ocr/langs", () => OcrService.Languages.Select(l => new { code = l.Code, name = l.Name, installed = OcrService.IsInstalled(l.Code) }));

        app.MapPost("/api/ocr/langs", (LangsRequest r, JobQueue queue) =>
            Results.Ok(new { jobId = queue.Enqueue("ocr", "OCR dil paketleri indiriliyor", ctx => OcrService.EnsureLangsAsync(ctx, r.Langs)).Id }));

        app.MapPost("/api/ocr", (OcrRequest r, OcrService ocr, UploadStore uploads, JobQueue queue) =>
        {
            try
            {
                var files = r.UploadIds.Select(uploads.Require).ToList();
                if (files.FirstOrDefault(f => Formats.Get(f.Format)?.Category is not ("image" or "pdf")) is { } bad)
                    return Results.BadRequest(new ApiError($"{bad.Name} bir görsel veya PDF değil."));
                var options = new OcrService.Options(r.Grayscale, r.Contrast, r.Deskew);
                var ids = files.Select(f => queue.Enqueue("ocr", $"OCR: {f.Name}", async ctx =>
                {
                    var text = await ocr.RecognizeAsync(ctx, f.Path, r.Langs, options);
                    var output = Files.UniquePath(ctx.OutputDir, Files.SafeName(Files.StripExtension(f.Name, out _) + " (metin).txt"));
                    await File.WriteAllTextAsync(output, text, new UTF8Encoding(true), ctx.Token);
                    ctx.AddOutput(output);
                }).Id).ToList();
                return Results.Ok(new { jobIds = ids });
            }
            catch (JobFailedException ex)
            {
                return Results.BadRequest(new ApiError(ex.Message));
            }
        });
    }
}
