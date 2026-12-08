using Microsoft.Win32;
using Omnia.Jobs;

namespace Omnia.Conversion;

/// <summary>
/// Windows sağ tık menüsü: HKCU\Software\Classes\SystemFileAssociations\.uzantı\shell\Omnia
/// (yönetici izni gerekmez). Menü öğeleri dönüşüm tablosundaki hedeflerden seçilir.
/// </summary>
public static class ContextMenu
{
    const string KeyName = "Omnia";
    const string Root = @"Software\Classes\SystemFileAssociations";

    /// <summary>Kategori başına menüde gösterilecek hedefler (sırasıyla). "compress" aynı formata sıkıştırmadır.</summary>
    static readonly Dictionary<string, string[]> MenuTargets = new()
    {
        ["image"] = ["jpg", "png", "webp", "pdf"],
        ["video"] = ["mp4", "mp3", "gif", "compress"],
        ["audio"] = ["mp3", "m4a", "wav", "flac"],
        ["document"] = ["pdf", "docx"],
        ["pdf"] = ["docx", "txt", "png"],
        ["ebook"] = ["epub", "pdf"],
        ["archive"] = ["zip", "7z"],
    };

    public static void Apply(bool enabled)
    {
        Unregister();
        if (enabled) Register();
    }

    /// <summary>Exe taşındıysa yolu güncellemek için açılışta çağrılır.</summary>
    public static void Refresh(bool enabled)
    {
        if (enabled) Apply(true);
    }

    static void Register()
    {
        var exe = Environment.ProcessPath!;
        foreach (var format in Formats.InCategory("image").Concat(Formats.InCategory("video")).Concat(Formats.InCategory("audio"))
                     .Concat(Formats.InCategory("document")).Concat(Formats.InCategory("pdf")).Concat(Formats.InCategory("ebook"))
                     .Concat(Formats.InCategory("archive")))
        {
            var items = MenuTargets[format.Category]
                .Where(t => t == "compress" || (t != format.Key && ConversionTable.Find(format.Key, t) is not null))
                .ToList();
            if (items.Count == 0) continue;

            foreach (var ext in format.Extensions.Where(e => e != ".tar.gz"))
            {
                using var menu = Registry.CurrentUser.CreateSubKey($@"{Root}\{ext}\shell\{KeyName}");
                menu.SetValue("MUIVerb", "Omnia ile dönüştür");
                menu.SetValue("Icon", $"\"{exe}\",0");
                menu.SetValue("SubCommands", "");
                var order = 1;
                foreach (var target in items)
                {
                    var label = target == "compress" ? "Sıkıştır" : $"{target.ToUpperInvariant()} formatına çevir";
                    if (format.Category == "video" && target == "mp3") label = "Sesi çıkar (MP3)";
                    AddVerb(menu, $"{order++:00}{target}", label, $"\"{exe}\" --convert \"%1\" --to {target}");
                }
                AddVerb(menu, "99open", "Omnia'da aç…", $"\"{exe}\" --open \"%1\"");
            }
        }
    }

    static void AddVerb(RegistryKey menu, string name, string label, string command)
    {
        using var verb = menu.CreateSubKey($@"shell\{name}");
        verb.SetValue("MUIVerb", label);
        verb.SetValue("MultiSelectModel", "Player");
        using var cmd = verb.CreateSubKey("command");
        cmd.SetValue("", command);
    }

    static void Unregister()
    {
        using var root = Registry.CurrentUser.OpenSubKey(Root, writable: true);
        if (root is null) return;
        foreach (var ext in root.GetSubKeyNames())
        {
            using var shell = root.OpenSubKey($@"{ext}\shell", writable: true);
            if (shell?.GetSubKeyNames().Contains(KeyName) == true)
                shell.DeleteSubKeyTree(KeyName, throwOnMissingSubKey: false);
        }
    }
}

/// <summary>
/// Explorer her seçili dosya için ayrı bir Omnia.exe başlatır; bunlar argümanlarını çalışan örneğe iletir.
/// Burada kısa bir süre toplanıp tek seferde işlenir.
/// </summary>
public sealed class ShellCommands(Converter converter, UploadStore uploads, JobQueue queue, ILogger<ShellCommands> log)
{
    readonly Lock _lock = new();
    readonly List<(string Path, string Target)> _converts = [];
    readonly List<string> _opens = [];
    Timer? _timer;
    Action<string>? _openUrl;

    public static bool HasCommand(string[] args) => args.Contains("--convert") || args.Contains("--open");

    public void Handle(string[] args, Action<string> openUrl)
    {
        _openUrl = openUrl;
        lock (_lock)
        {
            for (var i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "--convert" && File.Exists(args[i + 1]))
                {
                    var target = i + 3 < args.Length && args[i + 2] == "--to" ? args[i + 3] : "pdf";
                    _converts.Add((Path.GetFullPath(args[i + 1]), target));
                }
                else if (args[i] == "--open" && File.Exists(args[i + 1]))
                    _opens.Add(Path.GetFullPath(args[i + 1]));
            }
            _timer?.Dispose();
            _timer = new Timer(_ => Flush(), null, 700, Timeout.Infinite);
        }
    }

    void Flush()
    {
        List<(string Path, string Target)> converts;
        List<string> opens;
        lock (_lock)
        {
            converts = [.. _converts];
            opens = [.. _opens];
            _converts.Clear();
            _opens.Clear();
        }
        if (opens.Count > 0)
            _openUrl?.Invoke($"/convert?pending={uploads.AddPending(opens.Distinct())}");
        if (converts.Count > 0)
            _ = RunConvertsAsync(converts.Distinct().ToList());
    }

    async Task RunConvertsAsync(List<(string Path, string Target)> items)
    {
        var jobs = new List<Job>();
        var errors = new List<string>();
        foreach (var (path, target) in items)
        {
            try
            {
                var upload = uploads.AddExternal(path);
                var (format, options) = target == "compress"
                    ? (upload.Format!, new ConvertOptions(VideoQuality: "low", MaxHeight: 1080))
                    : (target, new ConvertOptions());
                // Çıktı kaynak dosyanın yanına yazılır.
                jobs.Add(converter.Enqueue(queue, upload, format, options, Path.GetDirectoryName(path)));
            }
            catch (JobFailedException ex)
            {
                errors.Add($"{Path.GetFileName(path)}: {ex.Message}");
            }
        }
        await Task.WhenAll(jobs.Select(j => j.Done.Task));
        var ok = jobs.Count(j => j.Status == JobStatus.Completed);
        var failed = jobs.Where(j => j.Status == JobStatus.Failed).Select(j => $"{j.Title}: {j.Error}").Concat(errors).ToList();
        log.LogInformation("Sağ tık dönüşümü: {Ok} başarılı, {Failed} hatalı", ok, failed.Count);
        var text = failed.Count == 0
            ? $"{ok} dosya dönüştürüldü."
            : $"{ok} başarılı, {failed.Count} hatalı. {failed[0]}";
        var folder = Path.GetDirectoryName(items[0].Path)!;
        TrayIcon.Notify("Omnia", text, () => Shell.OpenPath(folder));
    }
}
