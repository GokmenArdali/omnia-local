using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace Omnia;

/// <summary>Windows kabuğu ile ilgili küçük yardımcılar (Local mod).</summary>
public static class Shell
{
    public static void OpenUrl(string url) => OpenPath(url);

    /// <summary>Dosyayı varsayılan programla, klasörü Gezgin'de, adresi tarayıcıda açar.</summary>
    public static void OpenPath(string path) =>
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();

    public static void RevealFile(string path)
    {
        // explorer.exe /select,"yol" biçimini bekler; ArgumentList tüm argümanı tırnaklar ve explorer
        // bunu anlamaz. Yol işin kendi çıktısıdır ve Windows yollarında " karakteri olamaz.
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\""))?.Dispose();
    }
}

/// <summary>Sistem tepsisi ikonu. Ayrı bir STA iş parçacığında WinForms döngüsüyle çalışır.</summary>
public static class TrayIcon
{
    static SynchronizationContext? _ui;
    static ApplicationContext? _context;
    static NotifyIcon? _icon;

    public static void Start(string url, Func<string> outputDir, Action exit)
    {
        var thread = new Thread(() =>
        {
            Application.EnableVisualStyles();
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);

            var menu = new ContextMenuStrip();
            menu.Items.Add("Aç", null, (_, _) => Shell.OpenUrl(url));
            menu.Items.Add("Çıktı klasörünü aç", null, (_, _) =>
            {
                Directory.CreateDirectory(outputDir());
                Shell.OpenPath(outputDir());
            });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Çıkış", null, (_, _) => exit());

            _icon = new NotifyIcon
            {
                Icon = LoadIcon(),
                Text = "Omnia",
                ContextMenuStrip = menu,
                Visible = true,
            };
            _icon.DoubleClick += (_, _) => Shell.OpenUrl(url);

            _ui = SynchronizationContext.Current;
            _context = new ApplicationContext();
            Application.Run(_context);

            _icon.Visible = false;
            _icon.Dispose();
        })
        {
            IsBackground = true,
            Name = "Tray",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    public static void Stop() => _ui?.Post(_ => _context?.ExitThread(), null);

    public static void Notify(string title, string text) =>
        _ui?.Post(_ => _icon?.ShowBalloonTip(5000, title, text, ToolTipIcon.Info), null);

    static Icon LoadIcon()
    {
        using var stream = typeof(TrayIcon).Assembly.GetManifestResourceStream("Omnia.omnia.ico");
        return stream is null ? SystemIcons.Application : new Icon(stream, SystemInformation.SmallIconSize);
    }
}
