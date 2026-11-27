using System.Windows.Forms;
using Dapper;
using KisiAlbumu;
using KisiAlbumu.Data;
using KisiAlbumu.Desktop;
using KisiAlbumu.Faces;
using KisiAlbumu.Jobs;
using KisiAlbumu.Services;

/// <summary>
/// Kişi Albümü — fotoğrafları içindeki kişilere göre düzenleyen, tamamen YEREL çalışan masaüstü uygulaması.
///
/// Yapı: Uygulamanın içinde küçük bir sunucu (ASP.NET Core) çalışır ve yalnızca bu bilgisayardan, rastgele
/// bir portta dinler. Pencere (WinForms + WebView2) arayüzü bu sunucudan gösterir. Dışarıya hiçbir veri gitmez.
///
/// Çalışma biçimleri:
///  - Normal: kendi penceresiyle açılır, tek kopya çalışır (ikinci açılış mevcut pencereyi öne getirir).
///  - KISIALBUMU_HEADLESS=1: pencere yok, sabit portta (KISIALBUMU_PORT, varsayılan 5317) yalnızca sunucu.
///    Geliştirme, otomatik test ve tarayıcıdan deneme için.
/// </summary>
public partial class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Arayüz dosyaları (wwwroot) exe'nin yanında; uygulama kısayoldan ya da başka bir klasörden
        // başlatılsa bile onları bulsun.
        Directory.SetCurrentDirectory(AppContext.BaseDirectory);

        var headless = Environment.GetEnvironmentVariable("KISIALBUMU_HEADLESS") == "1";
        var openPath = args.FirstOrDefault(a => Directory.Exists(a) || File.Exists(a));

        using var instance = headless ? null : SingleInstance.TryAcquire();
        if (!headless && instance is null)
        {
            // Zaten açık: ikinci pencere açmak yerine mevcut olanı öne getir (varsa klasörü de ilet).
            SingleInstance.ActivateExisting(openPath);
            return 0;
        }

        AppPaths.EnsureCreated();
        DefaultTypeMap.MatchNamesWithUnderscores = true;

        var url = headless
            ? $"http://localhost:{(int.TryParse(Environment.GetEnvironmentVariable("KISIALBUMU_PORT"), out var p) ? p : 5317)}"
            : "http://127.0.0.1:0"; // 0: işletim sistemi boş bir port seçer, başka programlarla çakışmaz

        var app = BuildApp(args, url);

        if (headless)
        {
            app.Lifetime.ApplicationStarted.Register(() =>
                Console.WriteLine($"Kişi Albümü (penceresiz) çalışıyor: {string.Join(", ", app.Urls)}  Veriler: {AppPaths.DataDir}"));
            app.Run();
            return 0;
        }

        try
        {
            app.Start();
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            using var form = new MainForm(app.Urls.First(), app.Services, openPath);
            instance!.Listen(path => form.BringToFrontAndOpen(path));
            Application.Run(form);
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Kişi Albümü başlatılamadı:\n\n{ex.Message}", "Kişi Albümü",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
        finally
        {
            app.StopAsync().Wait(TimeSpan.FromSeconds(5));
        }
    }

    public static WebApplication BuildApp(string[] args, string url)
    {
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
        return app;
    }
}
