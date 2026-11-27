using System.Net;
using System.Net.Sockets;
using Dapper;
using KisiAlbumu;
using KisiAlbumu.Data;
using KisiAlbumu.Faces;
using KisiAlbumu.Jobs;
using KisiAlbumu.Services;

// Kişi Albümü — fotoğrafları içindeki kişilere göre düzenleyen, tamamen YEREL çalışan uygulama.
// Sunucu yalnızca bu bilgisayardan (localhost) erişilebilir; dışarıya hiçbir fotoğraf/veri gönderilmez.

var port = int.TryParse(Environment.GetEnvironmentVariable("KISIALBUMU_PORT"), out var p) ? p : 5317;
var url = $"http://localhost:{port}";
var openBrowser = Environment.GetEnvironmentVariable("KISIALBUMU_NO_BROWSER") != "1";

if (!PortIsFree(port))
{
    // Zaten açık: ikinci kopyayı başlatmak yerine mevcut pencereyi aç.
    Console.WriteLine($"Kişi Albümü zaten çalışıyor: {url}");
    if (openBrowser) WindowsShell.OpenUrl(url);
    return;
}

AppPaths.EnsureCreated();
DefaultTypeMap.MatchNamesWithUnderscores = true;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(url);
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);

builder.Services.AddSingleton<Db>();
builder.Services.AddSingleton<SettingsService>();
builder.Services.AddSingleton<ModelManager>();
builder.Services.AddSingleton<JobRunner>();
builder.Services.AddSingleton<ClusterService>();
builder.Services.AddSingleton<ScanService>();
builder.Services.AddSingleton<PeopleService>();
builder.Services.AddSingleton<BackupService>();
builder.Services.AddSingleton<OrganizeService>();

var app = builder.Build();
app.Services.GetRequiredService<Db>().Init();

// Güvenlik: yalnızca localhost adıyla gelen isteklere cevap ver (DNS rebinding'e karşı) ve
// değişiklik yapan isteklerde özel bir başlık iste. Böylece başka bir web sitesi tarayıcın
// üzerinden bu uygulamaya "dosyaları taşı" gibi istek gönderemez.
app.Use(async (ctx, next) =>
{
    var host = ctx.Request.Host.Host;
    if (host is not ("localhost" or "127.0.0.1" or "[::1]" or "::1"))
    {
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    if (ctx.Request.Path.StartsWithSegments("/api")
        && !HttpMethods.IsGet(ctx.Request.Method)
        && ctx.Request.Headers["X-Kisi-Albumu"] != "1")
    {
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = "no-cache",
});
app.MapApi();

app.Lifetime.ApplicationStarted.Register(() =>
{
    Console.WriteLine();
    Console.WriteLine($"  Kişi Albümü çalışıyor:  {url}");
    Console.WriteLine($"  Veriler:                {AppPaths.DataDir}");
    Console.WriteLine("  Kapatmak için bu pencereyi kapat ya da Ctrl+C'ye bas.");
    Console.WriteLine();
    if (openBrowser) WindowsShell.OpenUrl(url);
});

app.Run();

static bool PortIsFree(int port)
{
    try
    {
        var l = new TcpListener(IPAddress.Loopback, port);
        l.Start();
        l.Stop();
        return true;
    }
    catch (SocketException)
    {
        return false;
    }
}
public partial class Program;
