using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;
using KisiAlbumu.Jobs;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace KisiAlbumu.Desktop;

/// <summary>
/// Uygulamanın ana penceresi. Arayüzü (wwwroot) uygulamanın kendi içindeki sunucudan WebView2 ile gösterir
/// ve masaüstüne özgü işleri üstlenir: klasör sürükle-bırak, iş bitince Windows bildirimi, görev çubuğunda
/// ilerleme, iş sürerken kapatma uyarısı, pencere boyutunu hatırlama.
/// </summary>
public sealed class MainForm : Form
{
    private readonly string _url;
    private readonly JobRunner _jobs;
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(18, 21, 28) };
    private readonly NotifyIcon _notify = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 700 };
    private readonly TaskbarProgress _taskbar = new();
    private string? _pendingOpen;
    private bool _pageReady;
    private int? _watchedJob;

    private static string WindowFile => Path.Combine(AppPaths.DataDir, "pencere.json");

    private sealed record SavedWindow(int X, int Y, int Width, int Height, bool Maximized);

    public MainForm(string url, IServiceProvider services, string? openPath)
    {
        _url = url.TrimEnd('/');
        _jobs = services.GetRequiredService<JobRunner>();
        _pendingOpen = openPath;

        Text = "Kişi Albümü";
        Icon = LoadIcon();
        MinimumSize = new Size(760, 520);
        Size = new Size(1280, 860);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(18, 21, 28);
        Controls.Add(_web);
        RestoreWindow();

        _notify.Icon = Icon;
        _notify.Text = "Kişi Albümü";
        _notify.BalloonTipClicked += (_, _) => BringToFrontAndOpen(null);
        _notify.BalloonTipClosed += (_, _) => _notify.Visible = false;

        _timer.Tick += (_, _) => WatchJob();
        Services.WindowsShell.Owner = this;
    }

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(AppPaths.DataDir, "webview"));
            await _web.EnsureCoreWebView2Async(env);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            var answer = MessageBox.Show(this,
                "Bu uygulama Microsoft Edge WebView2 bileşenine ihtiyaç duyuyor ama bilgisayarında bulunamadı.\n\n" +
                "İndirme sayfası açılsın mı? (Ücretsiz, Microsoft'un resmi sayfası)",
                "Kişi Albümü", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (answer == DialogResult.Yes) OpenExternal("https://developer.microsoft.com/microsoft-edge/webview2/");
            Close();
            return;
        }

        var core = _web.CoreWebView2;
        var s = core.Settings;
        s.AreDevToolsEnabled = Debugger.IsAttached;
        s.IsStatusBarEnabled = false;
        s.AreDefaultContextMenusEnabled = true; // metin kopyala/yapıştır için
        s.IsGeneralAutofillEnabled = false;
        s.IsPasswordAutosaveEnabled = false;

        // Uygulamanın dışına çıkan her bağlantı varsayılan tarayıcıda açılır; pencere hep uygulamada kalır.
        core.NewWindowRequested += (_, a) => { a.Handled = true; OpenExternal(a.Uri); };
        core.NavigationStarting += (_, a) =>
        {
            if (!a.Uri.StartsWith(_url, StringComparison.OrdinalIgnoreCase)) { a.Cancel = true; OpenExternal(a.Uri); }
        };
        core.NavigationCompleted += (_, _) =>
        {
            _pageReady = true;
            if (_pendingOpen is { } path) { _pendingOpen = null; SendOpenFolder(path); }
        };
        core.WebMessageReceived += OnWebMessage;

        _web.Source = new Uri(_url);
        _timer.Start();
    }

    /// <summary>Sayfadaki sürükle-bırak: tarayıcı güvenliği dosya yolunu vermez, WebView2 üzerinden alınır.</summary>
    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string? message;
        try { message = e.TryGetWebMessageAsString(); } catch { return; }
        if (message != "drop" || e.AdditionalObjects is null) return;

        var paths = e.AdditionalObjects.OfType<CoreWebView2File>().Select(f => f.Path).ToList();
        var folder = paths.FirstOrDefault(Directory.Exists)
                     ?? paths.Where(File.Exists).Select(Path.GetDirectoryName).FirstOrDefault();
        if (folder is not null) SendOpenFolder(folder);
    }

    private void SendOpenFolder(string path)
    {
        var folder = File.Exists(path) ? Path.GetDirectoryName(path)! : path;
        if (!_pageReady || _web.CoreWebView2 is null) { _pendingOpen = folder; return; }
        _ = _web.CoreWebView2.ExecuteScriptAsync($"window.kisiAlbumu && window.kisiAlbumu.openFolder({JsonSerializer.Serialize(folder)})");
    }

    /// <summary>İkinci kez açılmaya çalışılınca (ya da bildirime tıklanınca) pencereyi öne getirir.</summary>
    public void BringToFrontAndOpen(string? path)
    {
        if (InvokeRequired) { BeginInvoke(() => BringToFrontAndOpen(path)); return; }
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Show();
        Activate();
        TopMost = true;   // Windows bazen arka plandaki uygulamanın öne gelmesini engeller; kısa bir hile
        TopMost = false;
        if (path is not null) SendOpenFolder(path);
    }

    // ---------- iş takibi: görev çubuğu ilerlemesi ve bitiş bildirimi ----------

    private void WatchJob()
    {
        var job = _jobs.Current;
        if (job is null) return;

        if (job.Running)
        {
            _watchedJob = job.Id;
            _taskbar.Set(Handle, job.Total > 0 ? TaskbarProgress.State.Normal : TaskbarProgress.State.Indeterminate,
                job.Done, job.Total);
            return;
        }

        if (_watchedJob != job.Id) return;
        _watchedJob = null;
        _taskbar.Set(Handle, TaskbarProgress.State.None);

        // Kullanıcı başka bir pencereye geçtiyse (ya da küçülttüyse) iş bitince haber ver.
        if (ContainsFocus && WindowState != FormWindowState.Minimized) return;
        if (job.Cancelled) return;
        _notify.Visible = true;
        if (job.Error is { } err)
            _notify.ShowBalloonTip(8000, $"{job.Title}: hata", err, ToolTipIcon.Error);
        else
            _notify.ShowBalloonTip(6000, "Kişi Albümü", $"{job.Title} tamamlandı.", ToolTipIcon.Info);
        FlashTaskbar();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_jobs.IsBusy && e.CloseReason == CloseReason.UserClosing)
        {
            var answer = MessageBox.Show(this,
                $"Şu an bir iş sürüyor: {_jobs.Current!.Title}\n\nKapatırsan iş yarıda kesilir. O ana kadar yapılanlar " +
                "kaydedilir; düzenleme yapılıyorsa \"Geri al\" ile geri alınabilir.\n\nYine de kapatılsın mı?",
                "Kişi Albümü", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) { e.Cancel = true; return; }
            _jobs.Cancel();
            // İşin iptali algılayıp kaydını yazması için kısa bir süre tanı.
            for (int i = 0; i < 50 && _jobs.IsBusy; i++) Thread.Sleep(100);
        }
        SaveWindow();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _notify.Visible = false;
            _notify.Dispose();
            _web.Dispose();
        }
        base.Dispose(disposing);
    }

    // ---------- yardımcılar ----------

    private static Icon LoadIcon()
    {
        using var stream = typeof(MainForm).Assembly.GetManifestResourceStream("app.ico");
        return stream is null ? SystemIcons.Application : new Icon(stream);
    }

    private static void OpenExternal(string url)
    {
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private void RestoreWindow()
    {
        try
        {
            if (!File.Exists(WindowFile)) return;
            var w = JsonSerializer.Deserialize<SavedWindow>(File.ReadAllText(WindowFile));
            if (w is null || w.Width < MinimumSize.Width || w.Height < MinimumSize.Height) return;
            var rect = new Rectangle(w.X, w.Y, w.Width, w.Height);
            // Ekran düzeni değiştiyse (ikinci monitör çıkarıldıysa) pencere görünmez bir yerde açılmasın.
            if (!Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(rect))) return;
            StartPosition = FormStartPosition.Manual;
            Bounds = rect;
            if (w.Maximized) WindowState = FormWindowState.Maximized;
        }
        catch { /* bozuk dosya: varsayılan boyutla aç */ }
    }

    private void SaveWindow()
    {
        try
        {
            var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            File.WriteAllText(WindowFile, JsonSerializer.Serialize(
                new SavedWindow(b.X, b.Y, b.Width, b.Height, WindowState == FormWindowState.Maximized)));
        }
        catch { }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FLASHWINFO info);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct FLASHWINFO { public uint cbSize; public IntPtr hwnd; public uint dwFlags; public uint uCount; public uint dwTimeout; }

    /// <summary>Görev çubuğundaki simgeyi, kullanıcı pencereye dönene kadar turuncu yakıp söndürür.</summary>
    private void FlashTaskbar()
    {
        var info = new FLASHWINFO
        {
            cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<FLASHWINFO>(),
            hwnd = Handle,
            dwFlags = 0x2 | 0xC, // FLASHW_TRAY | FLASHW_TIMERNOFG
        };
        FlashWindowEx(ref info);
    }
}
