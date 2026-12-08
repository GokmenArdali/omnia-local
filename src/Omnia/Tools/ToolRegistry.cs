using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Omnia.Jobs;

namespace Omnia.Tools;

public enum InstallMode { Auto, Manual, Later }

public sealed record ToolStatus(
    string Id, string Name, string Purpose, string Requirement, bool Required, bool Installed,
    string? Version, string? Path, bool Bundled, InstallMode InstallMode, string? HomeUrl, string? Note,
    string? InstallJobId);

/// <summary>
/// Harici araçların listesi, tespiti (tools/ → PATH → bilinen kurulum yolları) ve indirilmesi.
/// Yeni araç eklemek = Definitions'a bir kayıt eklemek.
/// </summary>
public sealed class ToolRegistry(JobQueue queue, ILogger<ToolRegistry> log)
{
    delegate Task Installer(JobContext ctx, string targetDir);

    sealed record ToolDef(
        string Id, string Name, string Purpose, string Requirement, bool Required, string[] Exes,
        string[] KnownDirs, Func<string, Task<string?>> GetVersion, InstallMode Mode,
        Installer? Install, string? HomeUrl, string? Note = null);

    sealed record Found(string? Path, bool Bundled, string? Version);

    static readonly string Pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    static readonly string Pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

    static readonly ToolDef[] Definitions =
    [
        new("yt-dlp", "yt-dlp", "Video ve ses indirme", "İndirme için gerekli", true,
            ["yt-dlp.exe"], [], VersionFrom(["--version"], @"(\d{4}\.\d{2}\.\d{2}(?:\.\d+)?)"),
            InstallMode.Auto, InstallYtDlpAsync, "https://github.com/yt-dlp/yt-dlp"),
        new("ffmpeg", "FFmpeg", "Video/ses dönüştürme, kesme, birleştirme", "Zorunlu", true,
            ["ffmpeg.exe", "ffprobe.exe"], [], VersionFrom(["-version"], @"version\s+n?(\d[\w.]*)"),
            InstallMode.Auto, InstallFfmpegAsync, "https://github.com/GyanD/codexffmpeg"),
        new("libreoffice", "LibreOffice", "Ofis belgeleri ve PDF dönüşümleri", "Belge dönüştürme için", false,
            ["soffice.exe"], [$@"{Pf}\LibreOffice\program", $@"{Pf86}\LibreOffice\program"], LibreOfficeVersion,
            InstallMode.Manual, null, "https://www.libreoffice.org/download/download-libreoffice/",
            "Kurulum dosyası olarak dağıtılıyor. Kurduktan sonra \"Yeniden tara\"ya basın."),
        new("qpdf", "qpdf", "PDF birleştirme, bölme, şifreleme, onarım", "PDF araçları için", false,
            ["qpdf.exe"], [], VersionFrom(["--version"], @"qpdf version ([\d.]+)"),
            InstallMode.Auto, InstallQpdfAsync, "https://github.com/qpdf/qpdf"),
        new("ghostscript", "Ghostscript", "PDF sıkıştırma, PDF/A, PDF'ten görsele", "PDF araçları için", false,
            ["gswin64c.exe"], [$@"{Pf}\gs\*\bin"], VersionFrom(["--version"], @"([\d.]+)"),
            InstallMode.Auto, InstallGhostscriptAsync, "https://ghostscript.com/releases/gsdnld.html"),
        new("tesseract", "Tesseract OCR", "Görselden yazıya (OCR)", "OCR için", false,
            ["tesseract.exe"], [$@"{Pf}\Tesseract-OCR", $@"{Pf86}\Tesseract-OCR"],
            VersionFrom(["--version"], @"tesseract v?([\d.]+)"),
            InstallMode.Auto, InstallTesseractAsync, "https://github.com/UB-Mannheim/tesseract/wiki",
            "Dil paketleri (tur, eng, rus, ukr, pol) OCR sayfasından indirilir."),
        new("calibre", "Calibre", "E-kitap dönüşümleri", "İsteğe bağlı", false,
            ["ebook-convert.exe"], [$@"{Pf}\Calibre2", $@"{Pf86}\Calibre2"],
            VersionFrom(["--version"], @"calibre ([\d.]+)"),
            InstallMode.Manual, null, "https://calibre-ebook.com/download_windows",
            "Kurulum dosyası olarak dağıtılıyor. Kurduktan sonra \"Yeniden tara\"ya basın."),
        new("7zip", "7-Zip", "Arşiv dönüşümleri (zip, 7z, rar açma, tar.gz)", "İsteğe bağlı", false,
            ["7z.exe"], [$@"{Pf}\7-Zip", $@"{Pf86}\7-Zip"], VersionFrom(["i"], @"7-Zip (?:\(\w\) )?([\d.]+)"),
            InstallMode.Auto, Install7ZipAsync, "https://www.7-zip.org/"),
        new("realesrgan", "Real-ESRGAN", "Görselleri yapay zekâ ile büyütme (ekran kartında)", "Görsel büyütme için", false,
            ["realesrgan-ncnn-vulkan.exe"], [], _ => Task.FromResult<string?>(RealEsrgan.Version),
            InstallMode.Auto, InstallRealEsrganAsync, "https://github.com/xinntao/Real-ESRGAN",
            "Fotoğraf ve çizim modelleriyle birlikte gelir. Vulkan destekli ekran kartı gerekir."),
    ];

    /// <summary>Real-ESRGAN son ncnn sürümü 2022'de yayınlandı; yayıncı hash vermediği için sabitlenmiştir.</summary>
    static class RealEsrgan
    {
        public const string Version = "0.2.5.0";
        public const string Url = "https://github.com/xinntao/Real-ESRGAN/releases/download/v0.2.5.0/realesrgan-ncnn-vulkan-20220424-windows.zip";
        public const string Sha256 = "abc02804e17982a3be33675e4d471e91ea374e65b70167abc09e31acb412802d";
    }

    static readonly HttpClient Http = CreateHttpClient();

    readonly SemaphoreSlim _scanLock = new(1, 1);
    readonly Dictionary<string, Job> _installJobs = [];
    Dictionary<string, Found> _found = [];
    Task? _firstScan;

    /// <summary>Modüller aracın tam yolunu buradan alır; yoksa null.</summary>
    public string? GetPath(string id) => _found.GetValueOrDefault(id)?.Path;

    /// <summary>Aracın yolu; yoksa kullanıcıya ne yapacağını söyleyen hata.</summary>
    public string Require(string id)
    {
        if (GetPath(id) is { } path) return path;
        var def = Definitions.First(d => d.Id == id);
        throw new JobFailedException(def.Mode == InstallMode.Auto
            ? $"{def.Name} bulunamadı. Araçlar sayfasından indirin."
            : $"{def.Name} bulunamadı. Araçlar sayfasındaki bağlantıdan kurup \"Yeniden tara\"ya basın.");
    }

    /// <summary>Aynı klasördeki yardımcı exe (ffmpeg → ffprobe.exe, libreoffice → soffice.com).</summary>
    public string Sibling(string id, string exeName) => Path.Combine(Path.GetDirectoryName(Require(id))!, exeName);

    public Task RefreshAsync()
    {
        var scan = ScanAsync();
        _firstScan ??= scan;
        return scan;
    }

    public async Task<List<ToolStatus>> GetStatusesAsync()
    {
        await (_firstScan ??= ScanAsync());
        lock (_installJobs)
        {
            return Definitions.Select(d =>
            {
                var found = _found.GetValueOrDefault(d.Id) ?? new Found(null, false, null);
                var job = _installJobs.GetValueOrDefault(d.Id);
                return new ToolStatus(d.Id, d.Name, d.Purpose, d.Requirement, d.Required, found.Path is not null,
                    found.Version, found.Path, found.Bundled, d.Mode, d.HomeUrl, d.Note,
                    job is { IsActive: true } ? job.Id : null);
            }).ToList();
        }
    }

    async Task ScanAsync()
    {
        await _scanLock.WaitAsync();
        try
        {
            var results = await Task.WhenAll(Definitions.Select(async d =>
            {
                var (path, bundled) = Locate(d);
                string? version = null;
                if (path is not null)
                {
                    try { version = await d.GetVersion(path); }
                    catch (Exception ex) { log.LogDebug(ex, "{Tool} sürümü okunamadı", d.Id); }
                }
                return (d.Id, Found: new Found(path, bundled, version));
            }));
            _found = results.ToDictionary(r => r.Id, r => r.Found);
        }
        finally
        {
            _scanLock.Release();
        }
    }

    /// <summary>İndirme/güncelleme işini kuyruğa ekler. Aynı araç zaten kuruluyorsa o işi döndürür.</summary>
    public Job? Install(string id)
    {
        var def = Definitions.FirstOrDefault(d => d.Id == id);
        if (def?.Install is null) return null;
        lock (_installJobs)
        {
            if (_installJobs.TryGetValue(id, out var existing) && existing.IsActive) return existing;
            var job = queue.Enqueue("tool-install", $"{def.Name} indiriliyor", async ctx =>
            {
                var staging = Path.Combine(ctx.TempDir, "install");
                Directory.CreateDirectory(staging);
                await def.Install(ctx, staging);

                ctx.Report(98, "Kuruluyor");
                var target = Path.Combine(AppPaths.Tools, def.Id);
                try
                {
                    if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
                    Directory.Move(staging, target);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new JobFailedException($"{def.Name} şu anda kullanımda. Çalışan işler bitince tekrar deneyin.", ex.Message);
                }
                await RefreshAsync();
                ctx.Report(100, "Kuruldu");
            });
            _installJobs[id] = job;
            return job;
        }
    }

    // ---- Tespit ----

    static (string? Path, bool Bundled) Locate(ToolDef d)
    {
        var own = Path.Combine(AppPaths.Tools, d.Id);
        if (Directory.Exists(own))
        {
            foreach (var exe in Directory.EnumerateFiles(own, d.Exes[0], SearchOption.AllDirectories))
                if (HasAll(Path.GetDirectoryName(exe)!, d)) return (exe, true);
        }
        var pathDirs = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Trim('"'));
        foreach (var dir in pathDirs.Concat(d.KnownDirs.SelectMany(ExpandWildcard)))
            if (HasAll(dir, d)) return (Path.Combine(dir, d.Exes[0]), false);
        return (null, false);
    }

    static bool HasAll(string dir, ToolDef d) => d.Exes.All(e => File.Exists(Path.Combine(dir, e)));

    /// <summary>"C:\Program Files\gs\*\bin" gibi tek joker içeren yolları açar (en yeni klasör önce).</summary>
    static IEnumerable<string> ExpandWildcard(string pattern)
    {
        var parts = pattern.Split('\\');
        var index = Array.FindIndex(parts, p => p.Contains('*'));
        if (index < 0) return [pattern];
        var parent = string.Join('\\', parts[..index]);
        var rest = string.Join('\\', parts[(index + 1)..]);
        if (!Directory.Exists(parent)) return [];
        return new DirectoryInfo(parent).GetDirectories(parts[index])
            .OrderByDescending(d => d.LastWriteTimeUtc)
            .Select(d => Path.Combine(d.FullName, rest));
    }

    static Func<string, Task<string?>> VersionFrom(string[] args, string pattern) => async exe =>
    {
        var lines = new List<string>();
        void Add(string line) { lock (lines) lines.Add(line); }
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await ProcessRunner.RunAsync(exe, args, cts.Token, onOutput: Add, onError: Add);
        var text = string.Join('\n', lines);
        var match = Regex.Match(text, pattern, RegexOptions.IgnoreCase);
        if (match.Success) return match.Groups[1].Value;
        var first = lines.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim();
        return first is { Length: > 40 } ? first[..40] : first;
    };

    static async Task<string?> LibreOfficeVersion(string exe)
    {
        // soffice.exe bir GUI uygulaması, --version konsola yazmaz; sürüm version.ini'de.
        var ini = Path.Combine(Path.GetDirectoryName(exe)!, "version.ini");
        if (!File.Exists(ini)) return null;
        foreach (var line in await File.ReadAllLinesAsync(ini))
            if (line.StartsWith("MsiProductVersion=", StringComparison.OrdinalIgnoreCase))
                return line.Split('=', 2)[1].Trim();
        return null;
    }

    // ---- Kurulum ----

    static async Task InstallYtDlpAsync(JobContext ctx, string dir)
    {
        const string baseUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/";
        var exe = Path.Combine(dir, "yt-dlp.exe");
        await DownloadAsync(baseUrl + "yt-dlp.exe", exe, ctx, 0, 90);
        var sums = await GetStringAsync(baseUrl + "SHA2-256SUMS", ctx.Token);
        var expected = sums.Split('\n')
            .Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .FirstOrDefault(p => p.Length == 2 && p[1] == "yt-dlp.exe")?[0];
        await VerifySha256Async(exe, expected, ctx);
    }

    static async Task InstallFfmpegAsync(JobContext ctx, string dir)
    {
        // gyan.dev derlemelerinin resmi GitHub aynası (gyan.dev sık sık 503 veriyor).
        var assets = await GitHubLatestAssetsAsync("GyanD/codexffmpeg", ctx.Token);
        var asset = assets.FirstOrDefault(a => a.Name.EndsWith("-essentials_build.zip", StringComparison.OrdinalIgnoreCase))
            ?? throw new JobFailedException("FFmpeg için uygun indirme dosyası bulunamadı.");
        var zip = Path.Combine(ctx.TempDir, asset.Name);
        await DownloadAsync(asset.Url, zip, ctx, 0, 85);
        await VerifySha256Async(zip, asset.Sha256, ctx);

        var bin = ExtractAndFind(zip, "ffmpeg.exe", ctx);
        foreach (var name in new[] { "ffmpeg.exe", "ffprobe.exe" })
            File.Copy(Path.Combine(bin, name), Path.Combine(dir, name));
    }

    static async Task InstallQpdfAsync(JobContext ctx, string dir)
    {
        var assets = await GitHubLatestAssetsAsync("qpdf/qpdf", ctx.Token);
        var asset = assets.FirstOrDefault(a => a.Name.EndsWith("-msvc64.zip", StringComparison.OrdinalIgnoreCase))
            ?? throw new JobFailedException("qpdf için uygun indirme dosyası bulunamadı.");
        var zip = Path.Combine(ctx.TempDir, asset.Name);
        await DownloadAsync(asset.Url, zip, ctx, 0, 85);
        await VerifySha256Async(zip, asset.Sha256, ctx);

        var bin = ExtractAndFind(zip, "qpdf.exe", ctx);
        foreach (var file in Directory.EnumerateFiles(bin))
            File.Copy(file, Path.Combine(dir, Path.GetFileName(file)));
    }

    static async Task Install7ZipAsync(JobContext ctx, string dir)
    {
        // 7zr.exe (bağımsız, küçük) ile tam 7-Zip kurulum paketini açıp 7z.exe + 7z.dll'i alıyoruz (rar desteği için).
        var assets = await GitHubLatestAssetsAsync("ip7z/7zip", ctx.Token);
        var sevenR = assets.FirstOrDefault(a => a.Name == "7zr.exe");
        var setup = assets.FirstOrDefault(a => Regex.IsMatch(a.Name, @"^7z\d+-x64\.exe$"));
        if (sevenR is null || setup is null)
            throw new JobFailedException("7-Zip için uygun indirme dosyası bulunamadı.");

        var sevenRPath = Path.Combine(ctx.TempDir, sevenR.Name);
        var setupPath = Path.Combine(ctx.TempDir, setup.Name);
        await DownloadAsync(sevenR.Url, sevenRPath, ctx, 0, 10);
        await VerifySha256Async(sevenRPath, sevenR.Sha256, ctx);
        await DownloadAsync(setup.Url, setupPath, ctx, 10, 85);
        await VerifySha256Async(setupPath, setup.Sha256, ctx);

        ctx.Report(88, "Arşiv açılıyor");
        var extracted = Path.Combine(ctx.TempDir, "x");
        (await ctx.RunProcessAsync(sevenRPath, ["x", setupPath, $"-o{extracted}", "-y"])).EnsureSuccess("7zr");
        foreach (var name in new[] { "7z.exe", "7z.dll", "License.txt" })
        {
            var source = Path.Combine(extracted, name);
            if (File.Exists(source)) File.Copy(source, Path.Combine(dir, name));
        }
        if (!File.Exists(Path.Combine(dir, "7z.exe")))
            throw new JobFailedException("7-Zip paketi beklenen dosyaları içermiyor.");
    }

    static async Task InstallRealEsrganAsync(JobContext ctx, string dir)
    {
        var zip = Path.Combine(ctx.TempDir, "realesrgan.zip");
        await DownloadAsync(RealEsrgan.Url, zip, ctx, 0, 85);
        await VerifySha256Async(zip, RealEsrgan.Sha256, ctx);

        var bin = ExtractAndFind(zip, "realesrgan-ncnn-vulkan.exe", ctx);
        foreach (var file in Directory.EnumerateFiles(bin, "*.*").Where(f => f.EndsWith(".exe") || f.EndsWith(".dll")))
            File.Copy(file, Path.Combine(dir, Path.GetFileName(file)));
        Directory.Move(Path.Combine(bin, "models"), Path.Combine(dir, "models")); // örnek görsel ve video alınmaz
    }

    static Task InstallGhostscriptAsync(JobContext ctx, string dir) =>
        InstallFromNsisAsync(ctx, dir, "ArtifexSoftware/ghostpdl-downloads", @"^gs\d+w64\.exe$", "Ghostscript");

    static Task InstallTesseractAsync(JobContext ctx, string dir) =>
        InstallFromNsisAsync(ctx, dir, "UB-Mannheim/tesseract", @"^tesseract-ocr-w64-setup-.*\.exe$", "Tesseract");

    /// <summary>
    /// NSIS kurulum dosyasını çalıştırmadan 7-Zip ile açar: sisteme kurulum yapılmaz, yönetici izni gerekmez.
    /// </summary>
    static async Task InstallFromNsisAsync(JobContext ctx, string dir, string repo, string assetPattern, string name)
    {
        var assets = await GitHubLatestAssetsAsync(repo, ctx.Token);
        var asset = assets.FirstOrDefault(a => Regex.IsMatch(a.Name, assetPattern, RegexOptions.IgnoreCase))
            ?? throw new JobFailedException($"{name} için uygun indirme dosyası bulunamadı.");
        var setup = Path.Combine(ctx.TempDir, asset.Name);
        await DownloadAsync(asset.Url, setup, ctx, 0, 80);
        await VerifySha256Async(setup, asset.Sha256, ctx);

        var sevenZip = await Find7zAsync(ctx);
        ctx.Report(85, "Kurulum paketi açılıyor");
        var extracted = Path.Combine(ctx.TempDir, "nsis");
        (await ctx.RunProcessAsync(sevenZip, ["x", setup, $"-o{extracted}", "-y"])).EnsureSuccess("7-Zip");
        foreach (var junk in Directory.EnumerateFileSystemEntries(extracted, "$*"))
            AppPaths.TryDelete(junk); // $PLUGINSDIR vb. kurulum yardımcıları
        foreach (var uninstall in Directory.EnumerateFiles(extracted, "uninstall*.exe", SearchOption.AllDirectories))
            AppPaths.TryDelete(uninstall);
        AppPaths.TryDelete(dir);
        Directory.Move(extracted, dir);
    }

    /// <summary>Tam 7-Zip (NSIS desteği olan); yoksa geçici olarak indirir.</summary>
    static async Task<string> Find7zAsync(JobContext ctx)
    {
        string[] candidates = [Path.Combine(AppPaths.Tools, "7zip", "7z.exe"), Path.Combine(Pf, "7-Zip", "7z.exe")];
        if (candidates.FirstOrDefault(File.Exists) is { } existing) return existing;
        var temp7z = Path.Combine(ctx.TempDir, "7zip");
        Directory.CreateDirectory(temp7z);
        await Install7ZipAsync(ctx, temp7z);
        return Path.Combine(temp7z, "7z.exe");
    }

    // ---- İndirme yardımcıları ----

    sealed record Asset(string Name, string Url, string? Sha256);

    static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Omnia", "1.0"));
        return client;
    }

    static async Task<List<Asset>> GitHubLatestAssetsAsync(string repo, CancellationToken ct)
    {
        var json = await GetStringAsync($"https://api.github.com/repos/{repo}/releases/latest", ct);
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("assets").EnumerateArray().Select(a =>
        {
            var digest = a.TryGetProperty("digest", out var d) ? d.GetString() : null;
            return new Asset(a.GetProperty("name").GetString()!, a.GetProperty("browser_download_url").GetString()!,
                digest is not null && digest.StartsWith("sha256:") ? digest[7..] : null);
        }).ToList();
    }

    static async Task<string> GetStringAsync(string url, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            return await Http.GetStringAsync(url, timeout.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new JobFailedException("Sunucuya bağlanılamadı. İnternet bağlantınızı kontrol edin.", $"{url}\n{ex.Message}");
        }
    }

    /// <summary>İlerlemeyi from..to aralığında bildirerek indirir. 60 sn veri gelmezse vazgeçer.</summary>
    public static async Task DownloadAsync(string url, string destination, JobContext ctx, double from, double to)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ctx.Token);
        try
        {
            stall.CancelAfter(TimeSpan.FromSeconds(60));
            using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, stall.Token);
            if (!response.IsSuccessStatusCode)
                throw new JobFailedException("İndirme başarısız oldu.", $"{url}\nHTTP {(int)response.StatusCode}");

            var total = response.Content.Headers.ContentLength;
            await using var source = await response.Content.ReadAsStreamAsync(stall.Token);
            await using var target = File.Create(destination);
            var buffer = new byte[128 * 1024];
            long received = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, stall.Token)) > 0)
            {
                stall.CancelAfter(TimeSpan.FromSeconds(60));
                await target.WriteAsync(buffer.AsMemory(0, read), stall.Token);
                received += read;
                var mb = $"{received / 1048576.0:0.0} MB";
                if (total > 0)
                    ctx.Report(from + (to - from) * received / total.Value, $"{mb} / {total.Value / 1048576.0:0.0} MB");
                else
                    ctx.Report(null, mb);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !ctx.Token.IsCancellationRequested))
        {
            throw new JobFailedException("İndirme yarıda kaldı. İnternet bağlantınızı kontrol edin.", $"{url}\n{ex.Message}");
        }
    }

    static async Task VerifySha256Async(string file, string? expected, JobContext ctx)
    {
        if (string.IsNullOrWhiteSpace(expected)) return; // yayıncı hash vermiyorsa atla
        ctx.Report(null, "Doğrulanıyor");
        await using var stream = File.OpenRead(file);
        var actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ctx.Token));
        if (!actual.Equals(expected.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new JobFailedException("İndirilen dosya doğrulanamadı (SHA-256 uyuşmuyor).", $"Beklenen: {expected}\nGelen: {actual}");
    }

    static string ExtractAndFind(string zip, string exeName, JobContext ctx)
    {
        ctx.Report(88, "Arşiv açılıyor");
        var extracted = Path.Combine(ctx.TempDir, "x");
        ZipFile.ExtractToDirectory(zip, extracted); // .NET, arşiv dışına çıkan girdileri reddeder
        var exe = Directory.EnumerateFiles(extracted, exeName, SearchOption.AllDirectories).FirstOrDefault()
            ?? throw new JobFailedException($"Arşivde {exeName} bulunamadı.");
        return Path.GetDirectoryName(exe)!;
    }
}

public static class ToolEndpoints
{
    public static void MapToolEndpoints(this WebApplication app)
    {
        app.MapGet("/api/tools", (ToolRegistry tools) => tools.GetStatusesAsync());

        app.MapPost("/api/tools/refresh", async (ToolRegistry tools) =>
        {
            await tools.RefreshAsync();
            return await tools.GetStatusesAsync();
        });

        app.MapPost("/api/tools/{id}/install", (string id, ToolRegistry tools) => tools.Install(id) is { } job
            ? Results.Ok(new { jobId = job.Id })
            : Results.BadRequest(new ApiError("Bu araç otomatik indirilemiyor.")));
    }
}
