using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Omnia.Jobs;
using Omnia.Tools;
using Omnia.Transcribe;

namespace Omnia.Translate;

/// <summary>Çeviri sağlayıcısı. Projedeki tek soyutlama.</summary>
public interface ITranslator
{
    string Name { get; }
    /// <param name="source">null = otomatik tespit</param>
    Task<List<string>> TranslateAsync(IReadOnlyList<string> texts, string? source, string target, CancellationToken ct);
}

public static class Translators
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    /// <summary>Ayarlara göre sağlayıcı; yoksa neden kullanılamadığı.</summary>
    public static (ITranslator? Translator, string? Reason) Create(AppSettings s) => s.TranslationProvider switch
    {
        "libretranslate" when s.LibreTranslateUrl.Length > 0 => (new LibreTranslator(Http, s.LibreTranslateUrl, s.LibreTranslateApiKey), null),
        "libretranslate" => (null, "LibreTranslate adresi girilmemiş (Ayarlar → Çeviri)."),
        _ when s.DeepLApiKey.Length > 0 => (new DeepLTranslator(Http, s.DeepLApiKey), null),
        _ => (null, "DeepL API anahtarı girilmemiş (Ayarlar → Çeviri)."),
    };

    public static ITranslator Require(AppSettings s) => Create(s) is ({ } t, _) ? t : throw new JobFailedException(Create(s).Reason!);

    public static async Task<List<string>> TranslateBatchedAsync(ITranslator translator, IReadOnlyList<string> texts,
        string? source, string target, JobContext ctx, double from, double to)
    {
        const int batch = 40;
        var result = new List<string>(texts.Count);
        for (var i = 0; i < texts.Count; i += batch)
        {
            ctx.Report(from + (to - from) * i / texts.Count, $"Çevriliyor ({translator.Name})");
            result.AddRange(await translator.TranslateAsync(texts.Skip(i).Take(batch).ToList(), source, target, ctx.Token));
        }
        return result;
    }
}

public sealed class DeepLTranslator(HttpClient http, string key) : ITranslator
{
    public string Name => "DeepL";

    public async Task<List<string>> TranslateAsync(IReadOnlyList<string> texts, string? source, string target, CancellationToken ct)
    {
        var host = key.EndsWith(":fx") ? "api-free.deepl.com" : "api.deepl.com"; // ücretsiz anahtarlar ":fx" ile biter
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{host}/v2/translate")
        {
            Content = JsonContent.Create(new Dictionary<string, object?>
            {
                ["text"] = texts,
                ["target_lang"] = target switch { "en" => "EN-US", "pt" => "PT-PT", _ => target.ToUpperInvariant() },
                ["source_lang"] = source?.ToUpperInvariant(),
            }.Where(kv => kv.Value is not null).ToDictionary()),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("DeepL-Auth-Key", key);
        HttpResponseMessage response;
        try { response = await http.SendAsync(request, ct); }
        catch (HttpRequestException ex) { throw new JobFailedException("DeepL'e bağlanılamadı.", ex.Message); }
        using (response)
        {
            if ((int)response.StatusCode == 403) throw new JobFailedException("DeepL API anahtarı geçersiz.");
            if ((int)response.StatusCode == 456) throw new JobFailedException("DeepL aylık kotası doldu.");
            if (!response.IsSuccessStatusCode)
                throw new JobFailedException("DeepL çeviri yapamadı.", $"HTTP {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(ct)}");
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return doc.RootElement.GetProperty("translations").EnumerateArray().Select(t => t.GetProperty("text").GetString() ?? "").ToList();
        }
    }
}

public sealed class LibreTranslator(HttpClient http, string url, string apiKey) : ITranslator
{
    public string Name => "LibreTranslate";

    public async Task<List<string>> TranslateAsync(IReadOnlyList<string> texts, string? source, string target, CancellationToken ct)
    {
        var body = new Dictionary<string, object> { ["q"] = texts, ["source"] = source ?? "auto", ["target"] = target, ["format"] = "text" };
        if (apiKey.Length > 0) body["api_key"] = apiKey;
        HttpResponseMessage response;
        try { response = await http.PostAsJsonAsync(url.TrimEnd('/') + "/translate", body, ct); }
        catch (HttpRequestException ex) { throw new JobFailedException($"LibreTranslate'e bağlanılamadı ({url}).", ex.Message); }
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode) throw new JobFailedException("LibreTranslate çeviri yapamadı.", $"HTTP {(int)response.StatusCode}: {text}");
            using var doc = JsonDocument.Parse(text);
            var translated = doc.RootElement.GetProperty("translatedText");
            return translated.ValueKind == JsonValueKind.Array
                ? translated.EnumerateArray().Select(t => t.GetString() ?? "").ToList()
                : [translated.GetString() ?? ""];
        }
    }
}

public static class TranslateEndpoints
{
    record TextRequest(string Text, string? Source, string Target);
    record VideoRequest(string? UploadId, string? Url, string? Source, string Target, bool UseWhisper, bool Burn, string? Model);

    public static void MapTranslateEndpoints(this WebApplication app)
    {
        app.MapGet("/api/translate/status", (AppSettings s) =>
        {
            var (translator, reason) = Translators.Create(s);
            return new { available = translator is not null, provider = translator?.Name, reason };
        });

        app.MapPost("/api/translate/text", async (TextRequest r, AppSettings s, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(r.Text)) return Results.BadRequest(new ApiError("Çevrilecek metin yok."));
            try
            {
                var translator = Translators.Require(s);
                // Paragraf paragraf gönder: sağlayıcı sınırlarına takılmasın, düzen korunsun.
                var paragraphs = r.Text.Replace("\r\n", "\n").Split("\n\n");
                var translated = new List<string>();
                foreach (var chunk in paragraphs.Chunk(40))
                    translated.AddRange(await translator.TranslateAsync(chunk, NullIfAuto(r.Source), r.Target, ct));
                return Results.Ok(new { text = string.Join("\n\n", translated), provider = translator.Name });
            }
            catch (JobFailedException ex)
            {
                return Results.BadRequest(new ApiError(ex.Message, ex.Detail));
            }
        });

        app.MapPost("/api/translate/video", (VideoRequest r, WhisperService whisper, ToolRegistry tools, AppSettings s, JobQueue queue) =>
        {
            if (string.IsNullOrWhiteSpace(r.UploadId) && string.IsNullOrWhiteSpace(r.Url))
                return Results.BadRequest(new ApiError("Dosya seçin veya link girin."));
            var whisperOnly = r.UseWhisper && r.Target == "en";
            if (!whisperOnly && Translators.Create(s) is (null, var reason)) return Results.BadRequest(new ApiError(reason!));
            var model = WhisperService.Models.Any(m => m.Name == r.Model) ? r.Model! : s.WhisperModel;

            var job = queue.Enqueue("translate", "Video çevirisi", async ctx =>
            {
                var ffmpeg = tools.Require("ffmpeg");
                var ffprobe = tools.Sibling("ffmpeg", "ffprobe.exe");
                var (input, name) = await whisper.ResolveInputAsync(ctx, r.UploadId, r.Url, r.Burn);
                ctx.SetTitle($"Çeviri: {name}");
                var stem = Files.StripExtension(name, out _);
                var wav = await Media.ToWhisperWavAsync(ctx, ffmpeg, ffprobe, input, 10, 15);

                List<Segment> translated;
                if (whisperOnly)
                    translated = await whisper.TranscribeAsync(ctx, wav, NullIfAuto(r.Source), translate: true, model, 15, 80);
                else
                {
                    var original = await whisper.TranscribeAsync(ctx, wav, NullIfAuto(r.Source), translate: false, model, 15, 65);
                    var srt = Files.UniquePath(ctx.OutputDir, Files.SafeName(stem + " (orijinal).srt"));
                    await File.WriteAllTextAsync(srt, Subtitles.ToSrt(original), new System.Text.UTF8Encoding(true), ctx.Token);
                    ctx.AddOutput(srt);
                    var texts = await Translators.TranslateBatchedAsync(Translators.Require(s), original.Select(x => x.Text).ToList(),
                        NullIfAuto(r.Source), r.Target, ctx, 65, 80);
                    translated = original.Select((x, i) => x with { Text = i < texts.Count ? texts[i] : x.Text }).ToList();
                }
                var paths = await Subtitles.WriteAllAsync(ctx, translated, stem, r.Target);
                if (r.Burn) await TranscribeEndpoints.BurnAsync(ctx, ffmpeg, ffprobe, input, paths[0], $"{stem} ({r.Target})", 80, 100);
            });
            return Results.Ok(new { jobIds = new[] { job.Id } });
        });
    }

    static string? NullIfAuto(string? lang) => string.IsNullOrWhiteSpace(lang) || lang == "auto" ? null : lang;
}
