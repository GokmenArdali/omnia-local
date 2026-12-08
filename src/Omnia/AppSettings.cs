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
    public ServerSettings Server { get; set; } = new();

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

public static class SettingsEndpoints
{
    record SettingsInfo(AppMode Mode, string Version, int Port, int ActivePort, string OutputDir,
        string ResolvedOutputDir, int MaxConcurrentJobs, int ProcessTimeoutMinutes);

    record SettingsUpdate(int Port, string? OutputDir, int MaxConcurrentJobs, int ProcessTimeoutMinutes);

    public static void MapSettingsEndpoints(this WebApplication app, int activePort)
    {
        var version = typeof(AppSettings).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        SettingsInfo Info(AppSettings s) => new(s.Mode, version, s.Port, activePort, s.OutputDir,
            s.ResolvedOutputDir, s.MaxConcurrentJobs, s.ProcessTimeoutMinutes);

        app.MapGet("/api/settings", (AppSettings s) => Info(s));

        app.MapPut("/api/settings", (SettingsUpdate u, AppSettings s, JobQueue queue) =>
        {
            var outputDir = u.OutputDir?.Trim() ?? "";
            if (u.Port is < 1024 or > 65535)
                return Results.BadRequest(new ApiError("Port 1024 ile 65535 arasında olmalı."));
            if (u.MaxConcurrentJobs is < 1 or > 8)
                return Results.BadRequest(new ApiError("Eşzamanlı iş sayısı 1 ile 8 arasında olmalı."));
            if (u.ProcessTimeoutMinutes is < 1 or > 1440)
                return Results.BadRequest(new ApiError("Zaman aşımı 1 ile 1440 dakika arasında olmalı."));
            if (outputDir.Length > 0 && !Path.IsPathFullyQualified(outputDir))
                return Results.BadRequest(new ApiError("Çıktı klasörü tam bir yol olmalı (örn. D:\\Omnia)."));

            s.Port = u.Port;
            s.OutputDir = outputDir;
            s.MaxConcurrentJobs = u.MaxConcurrentJobs;
            s.ProcessTimeoutMinutes = u.ProcessTimeoutMinutes;
            AppSettings.SaveOverrides(o =>
            {
                o["Port"] = s.Port;
                o["OutputDir"] = s.OutputDir;
                o["MaxConcurrentJobs"] = s.MaxConcurrentJobs;
                o["ProcessTimeoutMinutes"] = s.ProcessTimeoutMinutes;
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
    }
}
