using System.Collections.Concurrent;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using Omnia.Conversion;
using Omnia.Tools;

namespace Omnia;

/// <summary>Dosya adı ve yol yardımcıları (path traversal'a karşı tek nokta).</summary>
public static class Files
{
    static readonly HashSet<char> Invalid = [.. Path.GetInvalidFileNameChars()];
    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>Kullanıcıdan gelen adı tek bir güvenli dosya adına çevirir (klasör kısmı atılır).</summary>
    public static string SafeName(string? name, int maxLength = 150)
    {
        name = Path.GetFileName((name ?? "").Replace('/', '\\'));
        var sb = new StringBuilder(name.Length);
        foreach (var c in name) sb.Append(Invalid.Contains(c) || char.IsControl(c) ? '_' : c);
        var result = sb.ToString().Trim().TrimEnd('.', ' ');
        if (result.Length == 0) result = "dosya";
        if (Reserved.Contains(Path.GetFileNameWithoutExtension(result))) result = "_" + result;
        if (result.Length > maxLength)
        {
            var ext = Path.GetExtension(result);
            result = result[..(maxLength - ext.Length)] + ext;
        }
        return result;
    }

    /// <summary>Klasörde aynı adda dosya varsa "ad (1).uzantı" gibi boş bir ad bulur.</summary>
    public static string UniquePath(string dir, string fileName)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, fileName);
        var name = StripExtension(fileName, out var ext);
        for (var i = 1; File.Exists(path) || Directory.Exists(path); i++)
            path = Path.Combine(dir, $"{name} ({i}){ext}");
        return path;
    }

    /// <summary>".tar.gz" gibi çift uzantıları da tanır.</summary>
    public static string StripExtension(string fileName, out string extension)
    {
        if (fileName.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
        {
            extension = fileName[^7..];
            return fileName[..^7];
        }
        extension = Path.GetExtension(fileName);
        return Path.GetFileNameWithoutExtension(fileName);
    }

    /// <summary>"90", "1:30", "00:01:30.5" → saniye.</summary>
    public static double? ParseTime(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        double total = 0;
        foreach (var part in text.Trim().Replace(',', '.').Split(':'))
        {
            if (!double.TryParse(part, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v))
                throw new Jobs.JobFailedException($"Zaman biçimi anlaşılamadı: {text} (örn. 1:30 veya 90)");
            total = total * 60 + v;
        }
        return total;
    }
}

/// <summary>
/// Yüklenen dosyalar temp/uploads/&lt;id&gt;/ altında tutulur. Sağ tık menüsünden gelen dosyalar
/// kopyalanmaz, yerinde kullanılır (Owned = false, asla silinmez).
/// </summary>
public sealed class UploadStore
{
    public sealed record Upload(string Id, string Path, string Name, long Size, string? Format, bool Owned, DateTime Created);

    static readonly string Root = Path.Combine(AppPaths.Temp, "uploads");
    readonly ConcurrentDictionary<string, Upload> _items = new();
    readonly ConcurrentDictionary<string, string[]> _pending = new();

    public Upload? Get(string? id) => id is not null && _items.TryGetValue(id, out var u) ? u : null;

    public Upload Require(string? id) => Get(id)
        ?? throw new Jobs.JobFailedException("Yüklenen dosya bulunamadı. Lütfen dosyayı tekrar ekleyin.");

    public Upload AddExternal(string path)
    {
        var info = new FileInfo(path);
        var upload = new Upload(NewId(), info.FullName, info.Name, info.Length, FileType.Detect(info.FullName), false, DateTime.UtcNow);
        _items[upload.Id] = upload;
        return upload;
    }

    /// <summary>Sağ tık "Omnia'da aç" için: dosyaları kaydedip tarayıcıya verilecek bir kimlik döndürür.</summary>
    public string AddPending(IEnumerable<string> paths)
    {
        var id = NewId();
        _pending[id] = paths.Where(File.Exists).Select(p => AddExternal(p).Id).ToArray();
        return id;
    }

    public IEnumerable<Upload> TakePending(string id) =>
        _pending.TryRemove(id, out var ids) ? ids.Select(Get).OfType<Upload>() : [];

    public void Remove(string id)
    {
        if (_items.TryRemove(id, out var upload) && upload.Owned)
            AppPaths.TryDelete(System.IO.Path.GetDirectoryName(upload.Path)!);
    }

    /// <summary>6 saatten eski yüklemeleri temizler.</summary>
    public void Cleanup()
    {
        foreach (var upload in _items.Values.Where(u => DateTime.UtcNow - u.Created > TimeSpan.FromHours(6)))
            Remove(upload.Id);
    }

    /// <summary>multipart isteği diske doğrudan akıtır (büyük videolar belleğe/ara dosyaya alınmaz).</summary>
    public async Task<List<Upload>> SaveMultipartAsync(HttpRequest request, CancellationToken ct)
    {
        var boundary = HeaderUtilities.RemoveQuotes(MediaTypeHeaderValue.Parse(request.ContentType).Boundary).Value
            ?? throw new Jobs.JobFailedException("Geçersiz yükleme isteği.");
        var reader = new MultipartReader(boundary, request.Body);
        var saved = new List<Upload>();
        while (await reader.ReadNextSectionAsync(ct) is { } section)
        {
            if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition)
                || !disposition.IsFileDisposition()) continue;
            var name = Files.SafeName(disposition.FileNameStar.Value ?? disposition.FileName.Value);
            var id = NewId();
            var dir = System.IO.Path.Combine(Root, id);
            Directory.CreateDirectory(dir);
            var path = System.IO.Path.Combine(dir, name);
            try
            {
                await using (var target = File.Create(path))
                    await section.Body.CopyToAsync(target, 1 << 20, ct);
            }
            catch
            {
                AppPaths.TryDelete(dir);
                throw;
            }
            var upload = new Upload(id, path, name, new FileInfo(path).Length, FileType.Detect(path), true, DateTime.UtcNow);
            _items[id] = upload;
            saved.Add(upload);
        }
        return saved;
    }

    static string NewId() => Guid.NewGuid().ToString("N")[..12];
}

public static class UploadEndpoints
{
    public sealed record UploadInfo(string Id, string Name, long Size, string? Format, string FormatLabel,
        string Category, List<ConversionTable.TargetInfo> Targets);

    public static UploadInfo Describe(UploadStore.Upload u, ToolRegistry tools)
    {
        var format = Formats.Get(u.Format);
        return new(u.Id, u.Name, u.Size, u.Format, format?.Label ?? "Bilinmeyen tür", format?.Category ?? "unknown",
            ConversionTable.TargetsFor(u.Format, tools));
    }

    public static void MapUploadEndpoints(this WebApplication app)
    {
        app.MapPost("/api/uploads", async (HttpRequest request, UploadStore store, ToolRegistry tools, CancellationToken ct) =>
        {
            if (!request.HasFormContentType) return Results.BadRequest(new ApiError("Dosya gönderilmedi."));
            var saved = await store.SaveMultipartAsync(request, ct);
            return Results.Ok(saved.Select(u => Describe(u, tools)));
        }).DisableAntiforgery();

        app.MapDelete("/api/uploads/{id}", (string id, UploadStore store) =>
        {
            store.Remove(id);
            return Results.Ok();
        });

        app.MapGet("/api/uploads/pending/{id}", (string id, UploadStore store, ToolRegistry tools) =>
            store.TakePending(id).Select(u => Describe(u, tools)));

        // Yüklenen dosyanın kendisi (PDF düzenleyici ve önizleme için).
        app.MapGet("/api/uploads/{id}/content", (string id, UploadStore store) =>
            store.Get(id) is { } u && File.Exists(u.Path)
                ? Results.File(u.Path, Formats.Get(u.Format)?.Mime ?? "application/octet-stream", enableRangeProcessing: true)
                : Results.NotFound(new ApiError("Dosya bulunamadı.")));
    }
}
