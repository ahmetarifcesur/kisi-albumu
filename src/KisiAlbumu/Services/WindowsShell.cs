using System.Diagnostics;
using System.Windows.Forms;

namespace KisiAlbumu.Services;

/// <summary>Windows'un kendi klasör seçme penceresi ve Gezgin'de gösterme.</summary>
public static class WindowsShell
{
    /// <summary>Masaüstü penceresi. Varsa klasör seçme penceresi onun önünde, ona bağlı (modal) açılır.</summary>
    public static Form? Owner { get; set; }

    public static Task<string?> PickFolderAsync(string? initial, string title)
    {
        if (Owner is { IsDisposed: false } owner)
        {
            // Pencerenin kendi arayüz iş parçacığında aç; istek, kullanıcı seçene kadar bekler.
            var path = (string?)owner.Invoke(() =>
            {
                using var dialog = CreateDialog(initial, title);
                return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.SelectedPath : null;
            });
            return Task.FromResult(path);
        }

        var tcs = new TaskCompletionSource<string?>();
        var thread = new Thread(() =>
        {
            try
            {
                using var owner = new Form { TopMost = true, ShowInTaskbar = false, StartPosition = FormStartPosition.CenterScreen };
                using var dialog = CreateDialog(initial, title);
                tcs.SetResult(dialog.ShowDialog(owner) == DialogResult.OK ? dialog.SelectedPath : null);
            }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return tcs.Task;
    }

    private static FolderBrowserDialog CreateDialog(string? initial, string title)
    {
        var dialog = new FolderBrowserDialog
        {
            Description = title,
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
        };
        if (!string.IsNullOrWhiteSpace(initial) && Directory.Exists(initial)) dialog.InitialDirectory = initial;
        return dialog;
    }

    public static void Reveal(string path)
    {
        if (File.Exists(path))
            Process.Start("explorer.exe", $"/select,\"{path}\"");
        else if (Directory.Exists(path))
            Process.Start("explorer.exe", $"\"{path}\"");
        else
            throw new FileNotFoundException("Dosya ya da klasör bulunamadı.", path);
    }

    public static void OpenUrl(string url) =>
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
}
