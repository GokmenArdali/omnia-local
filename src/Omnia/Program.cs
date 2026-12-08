using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.Features;
using Omnia;
using Omnia.Conversion;
using Omnia.Download;
using Omnia.Ocr;
using Omnia.Pdf;
using Omnia.Transcribe;
using Omnia.Translate;
using Omnia.Jobs;
using Omnia.Tools;
using Serilog;
using Serilog.Events;

AppPaths.EnsureCreated();

if (args.FirstOrDefault() == "--set-password")
    return Security.SetPasswordFromCommandLine(args);

var settings = AppSettings.Load();
var isLocal = settings.Mode == AppMode.Local;

// Local modda tek örnek: zaten çalışıyorsa argümanları ona iletip kapan.
using var instance = isLocal ? SingleInstance.TryAcquire() : null;
if (isLocal && instance is null)
{
    await SingleInstance.SendToRunningAsync(args);
    return 0;
}

AppPaths.CleanTemp();

var port = isLocal ? PickPort(settings.Port) : settings.Port;
var url = $"http://127.0.0.1:{port}";

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});

builder.Host.UseSerilog((_, log) => log
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
    .MinimumLevel.Override("Microsoft.Hosting.Lifetime", LogEventLevel.Information)
    .WriteTo.File(Path.Combine(AppPaths.Logs, "omnia-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14));

builder.WebHost.ConfigureKestrel(k =>
{
    if (isLocal) k.Listen(IPAddress.Loopback, port);
    else k.ListenAnyIP(port);
    k.Limits.MaxRequestBodySize = isLocal ? null : settings.Server.MaxUploadMb * 1024L * 1024L;
});
builder.Services.Configure<FormOptions>(o =>
    o.MultipartBodyLengthLimit = isLocal ? long.MaxValue : settings.Server.MaxUploadMb * 1024L * 1024L);

// DNS rebinding'e karşı Local modda sadece yerel host adları kabul edilir.
builder.Configuration["AllowedHosts"] = isLocal ? "localhost;127.0.0.1" : "*";

builder.Services.AddSingleton(settings);
builder.Services.AddSingleton<JobQueue>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<JobQueue>());
builder.Services.AddSingleton<ToolRegistry>();
builder.Services.AddSingleton<UploadStore>();
builder.Services.AddSingleton<Converter>();
builder.Services.AddSingleton<ShellCommands>();
builder.Services.AddSingleton<WhisperService>();
builder.Services.AddSingleton<OcrService>();
builder.Services.AddSingleton<PdfModule.Ctx>();
builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(10));

if (!isLocal)
{
    builder.Host.UseWindowsService(o => o.ServiceName = "Omnia");
    builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
    {
        o.Cookie.Name = "omnia";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Strict;
        o.ExpireTimeSpan = TimeSpan.FromDays(30);
        o.SlidingExpiration = true;
        o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
    });
}

var app = builder.Build();

app.UseExceptionHandler(e => e.Run(ctx =>
{
    ctx.Response.StatusCode = 500;
    return ctx.Response.WriteAsJsonAsync(new ApiError("Beklenmeyen bir hata oluştu."));
}));
app.UseDefaultFiles();
// Vite çıktısındaki dosya adları içerik özetli: uzun süre önbelleklenebilir. index.html ise her seferinde
// doğrulanmalı, yoksa güncellemeden sonra tarayıcı eski arayüzü açar.
var noCache = new StaticFileOptions
{
    OnPrepareResponse = c => c.Context.Response.Headers.CacheControl =
        c.Context.Request.Path.StartsWithSegments("/assets") ? "public, max-age=31536000, immutable" : "no-cache",
};
app.UseStaticFiles(noCache);
if (!isLocal) app.UseAuthentication();
app.Use(Security.ApiGuard(settings));

app.MapAuthEndpoints(settings);
app.MapSettingsEndpoints(port);
app.MapJobEndpoints();
app.MapToolEndpoints();
app.MapUploadEndpoints();
app.MapDownloadEndpoints();
app.MapConvertEndpoints();
app.MapPdfEndpoints();
app.MapOcrEndpoints();
app.MapTranscribeEndpoints();
app.MapTranslateEndpoints();
app.Map("/api/{**rest}", () => Results.NotFound(new ApiError("Bulunamadı.")));
app.MapFallbackToFile("index.html", noCache);

var lifetime = app.Lifetime;
lifetime.ApplicationStarted.Register(() =>
{
    Log.Information("Omnia {Mode} modda başladı, port {Port}", settings.Mode, port);
    var tools = app.Services.GetRequiredService<ToolRegistry>();
    _ = DownloadModule.CheckForUpdateAsync(tools, settings, app.Logger);
    var uploads = app.Services.GetRequiredService<UploadStore>();
    _ = new Timer(_ => uploads.Cleanup(), null, TimeSpan.FromHours(1), TimeSpan.FromHours(1));
    if (!isLocal) return;

    try { ContextMenu.Refresh(settings.ContextMenu); }
    catch (Exception ex) { Log.Warning(ex, "Sağ tık menüsü güncellenemedi"); }
    instance!.StartServer(HandleArgs);
    if (ShellCommands.HasCommand(args)) HandleArgs(args);
    else if (!args.Contains("--no-browser")) Shell.OpenUrl(url);
    TrayIcon.Start(url, () => settings.ResolvedOutputDir, lifetime.StopApplication);
});
lifetime.ApplicationStopping.Register(TrayIcon.Stop);

await app.RunAsync();
AppPaths.CleanTemp();
await Log.CloseAndFlushAsync();
return 0;

// İkinci kez açılan exe'den veya sağ tık menüsünden gelen argümanlar.
void HandleArgs(string[] received)
{
    Log.Information("Komut alındı: {Args}", received);
    if (ShellCommands.HasCommand(received))
        app.Services.GetRequiredService<ShellCommands>().Handle(received, path => Shell.OpenUrl(url + path));
    else
        Shell.OpenUrl(url);
}

// Ayardaki port boşsa onu, doluysa işletim sisteminin verdiği boş bir portu kullanır.
static int PickPort(int preferred)
{
    try
    {
        var probe = new TcpListener(IPAddress.Loopback, preferred);
        probe.Start();
        probe.Stop();
        return preferred;
    }
    catch (SocketException)
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var free = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return free;
    }
}

public record ApiError(string Error, string? Detail = null);
