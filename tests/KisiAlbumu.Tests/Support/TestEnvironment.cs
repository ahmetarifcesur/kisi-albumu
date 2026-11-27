using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Dapper;

// Testler aynı uygulama verisi klasörünü (AppPaths) paylaşır; sırayla çalışmaları sonuçları kararlı yapar.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace KisiAlbumu.Tests.Support;

/// <summary>
/// Test derlemesi yüklenir yüklenmez (herhangi bir test ya da AppPaths kodu çalışmadan önce) çalışır.
/// Uygulamayı kullanıcının gerçek verisinden ayırır: geçici veri klasörü, boş bir port, tarayıcı açma yok.
/// </summary>
internal static class TestEnvironment
{
    public static string DataDir { get; } = Path.Combine(Path.GetTempPath(), $"kisialbumu-test-{Guid.NewGuid():N}");

    [ModuleInitializer]
    internal static void Init()
    {
        Environment.SetEnvironmentVariable("KISIALBUMU_DATA", DataDir);
        Environment.SetEnvironmentVariable("KISIALBUMU_NO_BROWSER", "1");
        Environment.SetEnvironmentVariable("KISIALBUMU_PORT", FreePort().ToString());
        DefaultTypeMap.MatchNamesWithUnderscores = true;
        AppPaths.EnsureCreated();
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(DataDir, recursive: true); } catch { /* geçici klasör; silinemezse Windows temizler */ }
        };
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }
}
