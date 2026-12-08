using System.Runtime.InteropServices;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Omnia;

public static class Security
{
    const int Iterations = 210_000;

    record LoginRequest(string Password);

    public static string HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2-sha256${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool VerifyPassword(string password, string stored)
    {
        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != "pbkdf2-sha256" || !int.TryParse(parts[1], out var iterations))
            return false;
        var salt = Convert.FromBase64String(parts[2]);
        var expected = Convert.FromBase64String(parts[3]);
        var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    /// <summary>Omnia.exe --set-password &lt;şifre&gt;</summary>
    public static int SetPasswordFromCommandLine(string[] args)
    {
        AttachConsole(-1); // WinExe olduğu için çağıran konsola yaz.
        if (args.Length < 2 || args[1].Length < 6)
        {
            Console.WriteLine("Kullanım: Omnia.exe --set-password <yeni-şifre>   (en az 6 karakter)");
            return 1;
        }
        AppSettings.SaveOverrides(o =>
        {
            if (o["Server"] is not JsonObject server)
            {
                server = new JsonObject();
                o["Server"] = server;
            }
            server["PasswordHash"] = HashPassword(args[1]);
        });
        Console.WriteLine("Şifre kaydedildi. Geçerli olması için Omnia'yı (servisi) yeniden başlatın.");
        return 0;
    }

    /// <summary>
    /// /api isteklerini korur: değişiklik yapan isteklerde X-Omnia başlığı şart (başka sitelerin
    /// tarayıcı üzerinden istek atmasını engeller), Server modunda oturum zorunlu.
    /// </summary>
    public static Func<HttpContext, RequestDelegate, Task> ApiGuard(AppSettings settings) => async (ctx, next) =>
    {
        var path = ctx.Request.Path;
        if (!path.StartsWithSegments("/api"))
        {
            await next(ctx);
            return;
        }
        if (!HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method)
            && ctx.Request.Headers["X-Omnia"] != "1")
        {
            ctx.Response.StatusCode = 403;
            await ctx.Response.WriteAsJsonAsync(new ApiError("İstek reddedildi."));
            return;
        }
        if (settings.Mode == AppMode.Server && !path.StartsWithSegments("/api/auth")
            && ctx.User.Identity?.IsAuthenticated != true)
        {
            ctx.Response.StatusCode = 401;
            await ctx.Response.WriteAsJsonAsync(new ApiError("Oturum açmanız gerekiyor."));
            return;
        }
        await next(ctx);
    };

    public static void MapAuthEndpoints(this WebApplication app, AppSettings settings)
    {
        app.MapGet("/api/auth/status", (HttpContext ctx) => new
        {
            mode = settings.Mode,
            required = settings.Mode == AppMode.Server,
            authenticated = settings.Mode == AppMode.Local || ctx.User.Identity?.IsAuthenticated == true,
        });

        app.MapPost("/api/auth/login", async (LoginRequest req, HttpContext ctx) =>
        {
            if (settings.Mode == AppMode.Local) return Results.Ok();
            if (string.IsNullOrEmpty(settings.Server.PasswordHash))
                return Results.BadRequest(new ApiError(
                    "Sunucu şifresi ayarlanmamış. Sunucuda 'Omnia.exe --set-password <şifre>' komutunu çalıştırın."));
            if (!VerifyPassword(req.Password ?? "", settings.Server.PasswordHash))
            {
                await Task.Delay(1000); // deneme-yanılmayı yavaşlat
                return Results.Json(new ApiError("Şifre hatalı."), statusCode: 401);
            }
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "omnia")], CookieAuthenticationDefaults.AuthenticationScheme);
            await ctx.SignInAsync(new ClaimsPrincipal(identity), new AuthenticationProperties { IsPersistent = true });
            return Results.Ok();
        });

        app.MapPost("/api/auth/logout", async (HttpContext ctx) =>
        {
            if (settings.Mode == AppMode.Server) await ctx.SignOutAsync();
            return Results.Ok();
        });
    }

    [DllImport("kernel32.dll")]
    static extern bool AttachConsole(int processId);
}
