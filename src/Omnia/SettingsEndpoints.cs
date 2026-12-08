using Omnia.Conversion;
using Omnia.Jobs;

namespace Omnia;

public static class SettingsEndpoints
{
    record SettingsInfo(AppMode Mode, string Version, int Port, int ActivePort, string OutputDir,
        string ResolvedOutputDir, int MaxConcurrentJobs, int ProcessTimeoutMinutes, string CookiesBrowser,
        bool CookiesFile, string WhisperModel, bool ContextMenu, string TranslationProvider, bool DeepLApiKeySet,
        string LibreTranslateUrl, bool LibreTranslateApiKeySet);

    /// <summary>Boş (null) alanlar değiştirilmez. Anahtarlarda "" = sil.</summary>
    record SettingsUpdate(int? Port, string? OutputDir, int? MaxConcurrentJobs, int? ProcessTimeoutMinutes,
        string? CookiesBrowser, string? WhisperModel, bool? ContextMenu, string? TranslationProvider,
        string? DeepLApiKey, string? LibreTranslateUrl, string? LibreTranslateApiKey);

    public static void MapSettingsEndpoints(this WebApplication app, int activePort)
    {
        var version = typeof(AppSettings).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        SettingsInfo Info(AppSettings s) => new(s.Mode, version, s.Port, activePort, s.OutputDir,
            s.ResolvedOutputDir, s.MaxConcurrentJobs, s.ProcessTimeoutMinutes, s.CookiesBrowser,
            File.Exists(Download.DownloadModule.CookiesFile), s.WhisperModel, s.ContextMenu, s.TranslationProvider,
            s.DeepLApiKey.Length > 0, s.LibreTranslateUrl, s.LibreTranslateApiKey.Length > 0);

        app.MapGet("/api/settings", (AppSettings s) => Info(s));

        app.MapPut("/api/settings", (SettingsUpdate u, AppSettings s, JobQueue queue) =>
        {
            var outputDir = u.OutputDir?.Trim();
            var libreUrl = u.LibreTranslateUrl?.Trim().TrimEnd('/');
            string? error = null;
            if (u.Port is < 1024 or > 65535) error = "Port 1024 ile 65535 arasında olmalı.";
            else if (u.MaxConcurrentJobs is < 1 or > 8) error = "Eşzamanlı iş sayısı 1 ile 8 arasında olmalı.";
            else if (u.ProcessTimeoutMinutes is < 1 or > 1440) error = "Zaman aşımı 1 ile 1440 dakika arasında olmalı.";
            else if (outputDir is { Length: > 0 } && !Path.IsPathFullyQualified(outputDir))
                error = "Çıktı klasörü tam bir yol olmalı (örn. D:\\Omnia).";
            else if (u.CookiesBrowser is not null && !AppSettings.CookieBrowsers.Contains(u.CookiesBrowser))
                error = "Bilinmeyen tarayıcı.";
            else if (u.WhisperModel is not null && !AppSettings.WhisperModels.Contains(u.WhisperModel))
                error = "Bilinmeyen Whisper modeli.";
            else if (u.TranslationProvider is not null and not ("deepl" or "libretranslate"))
                error = "Bilinmeyen çeviri sağlayıcısı.";
            else if (libreUrl is { Length: > 0 } && !Uri.TryCreate(libreUrl, UriKind.Absolute, out _))
                error = "LibreTranslate adresi geçerli bir adres olmalı (örn. http://localhost:5000).";
            if (error is not null) return Results.BadRequest(new ApiError(error));

            if (u.ContextMenu is { } menu && menu != s.ContextMenu)
            {
                if (s.Mode != AppMode.Local) return Results.BadRequest(new ApiError("Sağ tık menüsü sadece yerel modda kullanılabilir."));
                try { ContextMenu.Apply(menu); }
                catch (Exception ex) { return Results.BadRequest(new ApiError("Sağ tık menüsü ayarlanamadı.", ex.Message)); }
            }

            s.Port = u.Port ?? s.Port;
            s.OutputDir = outputDir ?? s.OutputDir;
            s.MaxConcurrentJobs = u.MaxConcurrentJobs ?? s.MaxConcurrentJobs;
            s.ProcessTimeoutMinutes = u.ProcessTimeoutMinutes ?? s.ProcessTimeoutMinutes;
            s.CookiesBrowser = u.CookiesBrowser ?? s.CookiesBrowser;
            s.WhisperModel = u.WhisperModel ?? s.WhisperModel;
            s.ContextMenu = u.ContextMenu ?? s.ContextMenu;
            s.TranslationProvider = u.TranslationProvider ?? s.TranslationProvider;
            s.DeepLApiKey = u.DeepLApiKey?.Trim() ?? s.DeepLApiKey;
            s.LibreTranslateUrl = libreUrl ?? s.LibreTranslateUrl;
            s.LibreTranslateApiKey = u.LibreTranslateApiKey?.Trim() ?? s.LibreTranslateApiKey;
            AppSettings.SaveOverrides(o =>
            {
                o["Port"] = s.Port;
                o["OutputDir"] = s.OutputDir;
                o["MaxConcurrentJobs"] = s.MaxConcurrentJobs;
                o["ProcessTimeoutMinutes"] = s.ProcessTimeoutMinutes;
                o["CookiesBrowser"] = s.CookiesBrowser;
                o["WhisperModel"] = s.WhisperModel;
                o["ContextMenu"] = s.ContextMenu;
                o["TranslationProvider"] = s.TranslationProvider;
                o["DeepLApiKey"] = s.DeepLApiKey;
                o["LibreTranslateUrl"] = s.LibreTranslateUrl;
                o["LibreTranslateApiKey"] = s.LibreTranslateApiKey;
            });
            queue.ConcurrencyChanged();
            return Results.Ok(Info(s));
        });

        app.MapPost("/api/system/open-output", (AppSettings s) =>
        {
            if (s.Mode != AppMode.Local) return Results.NotFound();
            Directory.CreateDirectory(s.ResolvedOutputDir);
            Shell.OpenPath(s.ResolvedOutputDir);
            return Results.Ok();
        });

        // PDF düzenleyici için sistem yazı tipleri (Türkçe karakterler için gömülebilir TTF).
        app.MapGet("/api/fonts", () => SystemFonts.Where(f => File.Exists(FontPath(f.Regular))).Select(f => f.Name));
        app.MapGet("/api/fonts/{name}", (string name, bool? bold) =>
        {
            var font = SystemFonts.FirstOrDefault(f => f.Name == name);
            if (font is null) return Results.NotFound();
            var path = FontPath(bold == true && File.Exists(FontPath(font.Bold)) ? font.Bold : font.Regular);
            return File.Exists(path) ? Results.File(path, "font/ttf") : Results.NotFound();
        });
    }

    sealed record FontFile(string Name, string Regular, string Bold);

    static readonly FontFile[] SystemFonts =
    [
        new("Arial", "arial.ttf", "arialbd.ttf"),
        new("Calibri", "calibri.ttf", "calibrib.ttf"),
        new("Segoe UI", "segoeui.ttf", "segoeuib.ttf"),
        new("Times New Roman", "times.ttf", "timesbd.ttf"),
        new("Georgia", "georgia.ttf", "georgiab.ttf"),
        new("Verdana", "verdana.ttf", "verdanab.ttf"),
        new("Tahoma", "tahoma.ttf", "tahomabd.ttf"),
        new("Courier New", "cour.ttf", "courbd.ttf"),
    ];

    static string FontPath(string file) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), file);
}
