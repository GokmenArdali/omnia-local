using System.Text.Json;
using ImageMagick;
using ImageMagick.Drawing;
using Omnia.Conversion;
using Omnia.Jobs;
using Omnia.Ocr;
using Omnia.Tools;

namespace Omnia.Pdf;

/// <summary>PDF sayfa/dosya işlemleri (qpdf + Ghostscript) ve düzenleyicinin sunucu tarafı (karartma, kaydetme).</summary>
public static class PdfModule
{
    record MergeRequest(List<string> UploadIds, string? Name);
    record SplitRequest(string UploadId, string Mode, string? Ranges, int? Every);
    record PageSpec(int Page, int Rotate);
    record PagesRequest(string UploadId, List<PageSpec> Pages, string? Suffix);
    record SimpleRequest(string UploadId, string? Level, string? Password, List<string>? Langs);
    record RedactRect(int Page, double X, double Y, double W, double H);

    public static void MapPdfEndpoints(this WebApplication app)
    {
        var pdf = app.MapGroup("/api/pdf");

        pdf.MapPost("merge", (MergeRequest r, Ctx c) => c.Start(r.UploadIds.Count < 2 ? null : "PDF birleştiriliyor", r.UploadIds, async (ctx, files) =>
        {
            var output = c.Output(ctx, string.IsNullOrWhiteSpace(r.Name) ? "Birleştirilmiş" : r.Name);
            var args = new List<string> { "--empty", "--pages" };
            args.AddRange(files.Select(f => f.Path));
            args.AddRange(["--", output.Temp]);
            await c.Qpdf(ctx, args);
            output.Commit(ctx);
        }, "En az iki PDF seçin."));

        pdf.MapPost("split", (SplitRequest r, Ctx c) => c.Start("PDF bölünüyor", [r.UploadId], async (ctx, files) =>
        {
            var file = files[0];
            var stem = Files.StripExtension(file.Name, out _);
            var dir = Path.Combine(ctx.TempDir, "split");
            Directory.CreateDirectory(dir);
            if (r.Mode == "ranges")
            {
                var ranges = (r.Ranges ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (ranges.Length == 0) throw new JobFailedException("Sayfa aralığı girin (örn. 1-3, 5, 8-10).");
                foreach (var range in ranges)
                {
                    if (!System.Text.RegularExpressions.Regex.IsMatch(range, @"^\d+(-(\d+|z))?$"))
                        throw new JobFailedException($"Aralık anlaşılamadı: {range}");
                    await c.Qpdf(ctx, [file.Path, "--pages", file.Path, range, "--", Path.Combine(dir, $"{stem} ({range}).pdf")]);
                }
            }
            else
            {
                var n = r.Mode == "every" ? Math.Max(1, r.Every ?? 1) : 1;
                await c.Qpdf(ctx, [$"--split-pages={n}", file.Path, Path.Combine(dir, $"{stem}.pdf")]);
            }
            foreach (var part in Directory.EnumerateFiles(dir).Order())
            {
                var target = Files.UniquePath(ctx.OutputDir, Path.GetFileName(part));
                File.Move(part, target);
                ctx.AddOutput(target);
            }
        }));

        // Sıralama, silme, çıkarma, döndürme: Pages = çıktıdaki sayfalar (kaynak sayfa no + döndürme).
        pdf.MapPost("pages", (PagesRequest r, Ctx c) => c.Start(r.Pages.Count == 0 ? null : "Sayfalar düzenleniyor", [r.UploadId], async (ctx, files) =>
        {
            var file = files[0];
            var output = c.Output(ctx, Files.StripExtension(file.Name, out _) + " " + (r.Suffix ?? "(düzenlendi)"));
            var ordered = Path.Combine(ctx.TempDir, "ordered.pdf");
            await c.Qpdf(ctx, [file.Path, "--pages", file.Path, string.Join(',', r.Pages.Select(p => p.Page)), "--", ordered]);
            var rotations = r.Pages.Select((p, i) => (p.Rotate, Index: i + 1)).Where(p => ((p.Rotate % 360) + 360) % 360 != 0).ToList();
            if (rotations.Count == 0) File.Move(ordered, output.Temp);
            else await c.Qpdf(ctx, [.. rotations.Select(p => $"--rotate=+{((p.Rotate % 360) + 360) % 360}:{p.Index}"), ordered, output.Temp]);
            output.Commit(ctx);
        }, "En az bir sayfa kalmalı."));

        pdf.MapPost("compress", (SimpleRequest r, Ctx c) => c.Start("PDF sıkıştırılıyor", [r.UploadId], async (ctx, files) =>
        {
            var file = files[0];
            var setting = r.Level switch { "high" => "/screen", "low" => "/printer", _ => "/ebook" };
            var output = c.Output(ctx, Files.StripExtension(file.Name, out _) + " (sıkıştırılmış)");
            (await ctx.RunProcessAsync(c.Tools.Require("ghostscript"), ["-q", "-dNOPAUSE", "-dBATCH", "-dSAFER", "-sDEVICE=pdfwrite",
                "-dCompatibilityLevel=1.6", $"-dPDFSETTINGS={setting}", "-dDetectDuplicateImages=true",
                $"-sOutputFile={output.Temp}", file.Path])).EnsureSuccess("Ghostscript");
            var before = new FileInfo(file.Path).Length;
            var after = new FileInfo(output.Temp).Length;
            output.Commit(ctx);
            ctx.Report(100, after < before
                ? $"%{(1 - (double)after / before) * 100:0} küçüldü"
                : "Dosya zaten sıkıştırılmış; boyut azalmadı");
        }));

        pdf.MapPost("protect", (SimpleRequest r, Ctx c) => c.Start(string.IsNullOrEmpty(r.Password) ? null : "PDF şifreleniyor", [r.UploadId], async (ctx, files) =>
        {
            var output = c.Output(ctx, Files.StripExtension(files[0].Name, out _) + " (şifreli)");
            // Şifre komut satırında görünmesin diye argüman dosyasıyla verilir.
            await c.QpdfWithArgFile(ctx, ["--encrypt", r.Password!, r.Password!, "256", "--", files[0].Path, output.Temp]);
            output.Commit(ctx);
        }, "Şifre girin."));

        pdf.MapPost("unlock", (SimpleRequest r, Ctx c) => c.Start("PDF şifresi kaldırılıyor", [r.UploadId], async (ctx, files) =>
        {
            var output = c.Output(ctx, Files.StripExtension(files[0].Name, out _) + " (şifresiz)");
            await c.QpdfWithArgFile(ctx, [$"--password={r.Password ?? ""}", "--decrypt", files[0].Path, output.Temp]);
            output.Commit(ctx);
        }));

        pdf.MapPost("ocr", (SimpleRequest r, Ctx c, OcrService ocr) => c.Start("Aranabilir PDF yapılıyor", [r.UploadId], async (ctx, files) =>
        {
            var output = c.Output(ctx, Files.StripExtension(files[0].Name, out _) + " (aranabilir)");
            await ocr.SearchablePdfAsync(ctx, files[0].Path, r.Langs ?? ["tur", "eng"], output.Temp);
            output.Commit(ctx);
        }));

        pdf.MapPost("pdfa", (SimpleRequest r, Ctx c) => c.Start("PDF/A'ya çevriliyor", [r.UploadId], async (ctx, files) =>
        {
            var gs = c.Tools.Require("ghostscript");
            var output = c.Output(ctx, Files.StripExtension(files[0].Name, out _) + " (PDF-A)");
            var args = new List<string> { "-dPDFA=2", "-dBATCH", "-dNOPAUSE", "-dSAFER", "-sColorConversionStrategy=RGB",
                "-sDEVICE=pdfwrite", "-dPDFACompatibilityPolicy=1", $"-sOutputFile={output.Temp}" };
            var def = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(gs)!, "..", "lib", "PDFA_def.ps"));
            if (File.Exists(def)) args.AddRange([$"--permit-file-read={Path.GetDirectoryName(def)}\\", def]);
            args.Add(files[0].Path);
            (await ctx.RunProcessAsync(gs, args)).EnsureSuccess("Ghostscript");
            output.Commit(ctx);
        }));

        pdf.MapPost("repair", (SimpleRequest r, Ctx c) => c.Start("PDF onarılıyor", [r.UploadId], async (ctx, files) =>
        {
            var output = c.Output(ctx, Files.StripExtension(files[0].Name, out _) + " (onarıldı)");
            try
            {
                await c.Qpdf(ctx, [files[0].Path, output.Temp]);
            }
            catch (JobFailedException) when (c.Tools.GetPath("ghostscript") is { } gs)
            {
                ctx.Report(null, "qpdf onaramadı, Ghostscript ile yeniden oluşturuluyor");
                (await ctx.RunProcessAsync(gs, ["-q", "-dNOPAUSE", "-dBATCH", "-dSAFER", "-sDEVICE=pdfwrite", $"-sOutputFile={output.Temp}", files[0].Path]))
                    .EnsureSuccess("Ghostscript");
            }
            output.Commit(ctx);
        }));

        // Düzenleyicide oluşturulan PDF'i çıktı klasörüne kaydeder (İşler'de görünür).
        pdf.MapPost("save", async (HttpRequest request, UploadStore uploads, JobQueue queue, CancellationToken ct) =>
        {
            var saved = await uploads.SaveMultipartAsync(request, ct);
            if (saved.Count != 1 || saved[0].Format != "pdf") return Results.BadRequest(new ApiError("Geçerli bir PDF gönderilmedi."));
            var upload = saved[0];
            var job = queue.Enqueue("pdf", $"{upload.Name} kaydedildi", ctx =>
            {
                var target = Files.UniquePath(ctx.OutputDir, upload.Name);
                File.Copy(upload.Path, target);
                uploads.Remove(upload.Id);
                ctx.AddOutput(target);
                return Task.CompletedTask;
            });
            return Results.Ok(new { jobId = job.Id });
        }).DisableAntiforgery();

        // Gerçek karartma: seçilen sayfalar görüntüye çevrilir, alanlar siyaha boyanır, sayfa yerine konur.
        // Böylece kutunun altındaki metin ve çizimler dosyada kalmaz.
        pdf.MapPost("redact", async (HttpRequest request, UploadStore uploads, ToolRegistry tools, AppSettings settings, CancellationToken ct) =>
        {
            var form = await request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file");
            var rects = JsonSerializer.Deserialize<List<RedactRect>>(form["rects"].ToString(), JobQueue.Json) ?? [];
            if (file is null || rects.Count == 0) return Results.BadRequest(new ApiError("Karartılacak alan yok."));
            var dir = Path.Combine(AppPaths.Temp, "redact-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(dir);
            try
            {
                var input = Path.Combine(dir, "in.pdf");
                await using (var fs = File.Create(input)) await file.CopyToAsync(fs, ct);
                var output = await RedactAsync(input, rects, dir, tools, ct, TimeSpan.FromMinutes(settings.ProcessTimeoutMinutes));
                var bytes = await File.ReadAllBytesAsync(output, ct);
                return Results.File(bytes, "application/pdf");
            }
            catch (JobFailedException ex)
            {
                return Results.BadRequest(new ApiError(ex.Message, ex.Detail));
            }
            finally
            {
                AppPaths.TryDelete(dir);
            }
        }).DisableAntiforgery();
    }

    const int RedactDpi = 200;

    static async Task<string> RedactAsync(string input, List<RedactRect> rects, string dir, ToolRegistry tools, CancellationToken ct, TimeSpan timeout)
    {
        var gs = tools.Require("ghostscript");
        var qpdf = tools.Require("qpdf");
        var current = input;
        foreach (var group in rects.GroupBy(r => r.Page).OrderBy(g => g.Key))
        {
            var page = group.Key;
            var png = Path.Combine(dir, $"p{page}.png");
            (await ProcessRunner.RunAsync(gs, ["-q", "-dNOPAUSE", "-dBATCH", "-dSAFER", "-sDEVICE=png16m", $"-r{RedactDpi}",
                $"-dFirstPage={page}", $"-dLastPage={page}", "-dUseCropBox", "-dTextAlphaBits=4", "-dGraphicsAlphaBits=4",
                $"-sOutputFile={png}", current], ct, timeout)).EnsureSuccess("Ghostscript");

            var pagePdf = Path.Combine(dir, $"p{page}.pdf");
            using (var image = new MagickImage(png))
            {
                var scale = RedactDpi / 72.0;
                var draw = new Drawables().FillColor(MagickColors.Black).StrokeColor(MagickColors.Black);
                foreach (var r in group)
                {
                    // İstemci koordinatları: sayfanın ekranda göründüğü hali (döndürme uygulanmış, kırpma kutusu),
                    // puan cinsinden, orijin sol üst. Ghostscript de sayfayı aynı şekilde çizer.
                    var x = r.X * scale;
                    var y = r.Y * scale;
                    draw.Rectangle(x - 1, y - 1, x + r.W * scale + 1, y + r.H * scale + 1);
                }
                draw.Draw(image);
                image.Density = new Density(RedactDpi, DensityUnit.PixelsPerInch);
                image.Settings.Compression = CompressionMethod.JPEG;
                image.Quality = 92;
                image.Write(pagePdf, MagickFormat.Pdf);
            }

            var next = Path.Combine(dir, $"r{page}.pdf");
            var pages = new List<string> { current, "--pages" };
            if (page > 1) pages.AddRange([current, $"1-{page - 1}"]);
            pages.AddRange([pagePdf, "1"]);
            pages.AddRange([current, $"{page + 1}-z"]);
            var result = await ProcessRunner.RunAsync(qpdf, [.. pages, "--", next], ct, timeout);
            if (result.ExitCode is not (0 or 3))
            {
                // Son sayfaysa "page+1-z" aralığı geçersizdir; onsuz dene.
                pages.RemoveRange(pages.Count - 2, 2);
                result = await ProcessRunner.RunAsync(qpdf, [.. pages, "--", next], ct, timeout);
                if (result.ExitCode is not (0 or 3)) throw new JobFailedException("Karartma uygulanamadı.", result.OutputTail);
            }
            current = next;
        }
        return current;
    }

    /// <summary>PDF işleri için ortak yardımcılar (DI ile gelir).</summary>
    public sealed class Ctx(JobQueue queue, UploadStore uploads, ToolRegistry tools)
    {
        public ToolRegistry Tools => tools;

        public IResult Start(string? title, List<string> uploadIds, Func<JobContext, List<UploadStore.Upload>, Task> work, string? invalid = null)
        {
            if (title is null) return Results.BadRequest(new ApiError(invalid ?? "Geçersiz istek."));
            try
            {
                var files = uploadIds.Select(uploads.Require).ToList();
                if (files.FirstOrDefault(f => f.Format != "pdf") is { } bad)
                    return Results.BadRequest(new ApiError($"{bad.Name} bir PDF değil."));
                var name = files.Count == 1 ? $"{title}: {files[0].Name}" : title;
                return Results.Ok(new { jobIds = new[] { queue.Enqueue("pdf", name, ctx => work(ctx, files)).Id } });
            }
            catch (JobFailedException ex)
            {
                return Results.BadRequest(new ApiError(ex.Message));
            }
        }

        public sealed record PendingOutput(string Temp, string Final)
        {
            public void Commit(JobContext ctx)
            {
                if (!File.Exists(Temp)) throw new JobFailedException("İşlem çıktı üretmedi.");
                File.Move(Temp, Final);
                ctx.AddOutput(Final);
            }
        }

        public PendingOutput Output(JobContext ctx, string stem) =>
            new(Path.Combine(ctx.TempDir, "result.pdf"), Files.UniquePath(ctx.OutputDir, Files.SafeName(stem + ".pdf")));

        public async Task Qpdf(JobContext ctx, IEnumerable<string> args)
        {
            ctx.Report(null, "İşleniyor");
            var result = await ctx.RunProcessAsync(tools.Require("qpdf"), args);
            if (result.ExitCode is 0 or 3) return; // 3 = uyarılarla başarılı
            var tail = result.OutputTail;
            if (tail.Contains("invalid password", StringComparison.OrdinalIgnoreCase))
                throw new JobFailedException("PDF parolalı veya parola yanlış.", tail);
            if (tail.Contains("not a PDF", StringComparison.OrdinalIgnoreCase) || tail.Contains("can't find startxref", StringComparison.OrdinalIgnoreCase))
                throw new JobFailedException("Dosya bozuk görünüyor. Önce \"Onar\" ile deneyin.", tail);
            if (tail.Contains("range", StringComparison.OrdinalIgnoreCase))
                throw new JobFailedException("Sayfa aralığı PDF'teki sayfa sayısını aşıyor.", tail);
            throw new JobFailedException("PDF işlenemedi.", tail);
        }

        public async Task QpdfWithArgFile(JobContext ctx, IEnumerable<string> args)
        {
            var argFile = Path.Combine(ctx.TempDir, "args.txt");
            await File.WriteAllLinesAsync(argFile, args, ctx.Token);
            try { await Qpdf(ctx, [$"@{argFile}"]); }
            finally { AppPaths.TryDelete(argFile); }
        }
    }
}
