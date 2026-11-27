using System.Security.Cryptography;
using System.Text;

namespace KisiAlbumu.Desktop;

/// <summary>
/// Uygulamanın aynı anda tek kopya çalışmasını sağlar. İkinci kez açılınca yeni pencere açılmaz;
/// çalışan kopyaya "öne gel" sinyali gönderilir (komut satırında bir klasör verildiyse o da iletilir).
/// Ad, veri klasörüne bağlıdır: testler ya da farklı veri klasörüyle açılan kopyalar birbirini engellemez.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private static readonly string Key = "KisiAlbumu-" + Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(AppPaths.DataDir.ToLowerInvariant())))[..16];

    private static string RequestFile => Path.Combine(AppPaths.DataDir, "acilacak-klasor.txt");

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _signal;
    private volatile bool _disposed;

    private SingleInstance(Mutex mutex, EventWaitHandle signal)
    {
        _mutex = mutex;
        _signal = signal;
    }

    /// <summary>İlk kopyaysak sahiplenir; başka bir kopya zaten çalışıyorsa null döner.</summary>
    public static SingleInstance? TryAcquire()
    {
        var mutex = new Mutex(initiallyOwned: true, Key + "-tek", out bool created);
        if (!created)
        {
            mutex.Dispose();
            return null;
        }
        return new SingleInstance(mutex, new EventWaitHandle(false, EventResetMode.AutoReset, Key + "-goster"));
    }

    public static void ActivateExisting(string? openPath)
    {
        try
        {
            if (openPath is not null) File.WriteAllText(RequestFile, openPath);
            using var signal = EventWaitHandle.OpenExisting(Key + "-goster");
            signal.Set();
        }
        catch { /* çalışan kopya tam o anda kapanıyorsa yapılacak bir şey yok */ }
    }

    /// <summary>Başka bir kopya sinyal gönderdiğinde (arka plan iş parçacığında) onActivate çağrılır.</summary>
    public void Listen(Action<string?> onActivate)
    {
        var thread = new Thread(() =>
        {
            while (true)
            {
                _signal.WaitOne();
                if (_disposed) return;
                string? path = null;
                try
                {
                    if (File.Exists(RequestFile))
                    {
                        path = File.ReadAllText(RequestFile).Trim();
                        File.Delete(RequestFile);
                    }
                }
                catch { }
                onActivate(path);
            }
        }) { IsBackground = true, Name = "TekKopyaDinleyici" };
        thread.Start();
    }

    public void Dispose()
    {
        _disposed = true;
        _signal.Set();
        _signal.Dispose();
        try { _mutex.ReleaseMutex(); } catch { }
        _mutex.Dispose();
    }
}
