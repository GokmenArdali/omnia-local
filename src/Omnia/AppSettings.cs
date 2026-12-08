using System.Text.Json;
using System.Text.Json.Nodes;
using Omnia.Jobs;

namespace Omnia;

public enum AppMode { Local, Server }

public static class AppPaths
{
    public static readonly string Root = AppContext.BaseDirectory;
    public static readonly string Tools = Path.Combine(Root, "tools");
    public static readonly string Temp = Path.Combine(Root, "temp");
    public static readonly string Logs = Path.Combine(Root, "logs");
    public static readonly string Data = Path.Combine(Root, "data");
    /// <summary>Server modunda iş sonuçları burada durur ve süresi dolunca silinir.</summary>
    public static readonly string Results = Path.Combine(Root, "results");
    public static readonly string UserSettingsFile = Path.Combine(Data, "settings.json");

    public static void EnsureCreated()
    {
        foreach (var dir in new[] { Tools, Temp, Logs, Data })
            Directory.CreateDirectory(dir);
    }

    public static void CleanTemp()
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(Temp))
            TryDelete(entry);
    }

    public static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            else if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

public sealed class ServerSettings
{
    /// <summary>PBKDF2 hash. "Omnia.exe --set-password" ile ayarlanır.</summary>
    public string PasswordHash { get; set; } = "";
    public int MaxUploadMb { get; set; } = 2048;
    public int ResultRetentionMinutes { get; set; } = 60;
}

/// <summary>
/// appsettings.json'daki "Omnia" bölümü + arayüzden kaydedilen data/settings.json.
/// Mode sadece appsettings.json'dan okunur; arayüz onu değiştirmez.
/// </summary>
public sealed class AppSettings
{
    public AppMode Mode { get; set; } = AppMode.Local;
    public int Port { get; set; } = 5791;
    public string OutputDir { get; set; } = "";
    public int MaxConcurrentJobs { get; set; } = 2;
    public int ProcessTimeoutMinutes { get; set; } = 120;
    /// <summary>yt-dlp --cookies-from-browser için tarayıcı (boş = kapalı).</summary>
    public string CookiesBrowser { get; set; } = "";
    /// <summary>tiny / base / small / medium / large-v3-turbo</summary>
    public string WhisperModel { get; set; } = "small";
    /// <summary>Windows sağ tık menüsü (sadece Local mod).</summary>
    public bool ContextMenu { get; set; }
    /// <summary>deepl / libretranslate</summary>
    public string TranslationProvider { get; set; } = "deepl";
    public string DeepLApiKey { get; set; } = "";
    public string LibreTranslateUrl { get; set; } = "";
    public string LibreTranslateApiKey { get; set; } = "";
    public DateTime? YtDlpCheckedAt { get; set; }
    public ServerSettings Server { get; set; } = new();

    public static readonly string[] WhisperModels = ["tiny", "base", "small", "medium", "large-v3-turbo"];
    public static readonly string[] CookieBrowsers = ["", "edge", "chrome", "firefox", "brave", "opera", "vivaldi", "chromium"];

    public string ResolvedOutputDir => string.IsNullOrWhiteSpace(OutputDir)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Omnia")
        : OutputDir;

    public static AppSettings Load()
    {
        var config = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppPaths.Root, "appsettings.json"), optional: true)
            .AddJsonFile(AppPaths.UserSettingsFile, optional: true)
            .Build();
        var settings = config.GetSection("Omnia").Get<AppSettings>() ?? new AppSettings();
        // Mode kullanıcı dosyasıyla ezilmesin.
        var baseConfig = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppPaths.Root, "appsettings.json"), optional: true)
            .Build();
        settings.Mode = baseConfig.GetValue("Omnia:Mode", AppMode.Local);
        return settings;
    }

    /// <summary>data/settings.json içindeki "Omnia" bölümünü düzenleyip kaydeder.</summary>
    public static void SaveOverrides(Action<JsonObject> edit)
    {
        var root = File.Exists(AppPaths.UserSettingsFile)
            ? JsonNode.Parse(File.ReadAllText(AppPaths.UserSettingsFile)) as JsonObject ?? new JsonObject()
            : new JsonObject();
        if (root["Omnia"] is not JsonObject omnia)
        {
            omnia = new JsonObject();
            root["Omnia"] = omnia;
        }
        edit(omnia);
        File.WriteAllText(AppPaths.UserSettingsFile, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
}

