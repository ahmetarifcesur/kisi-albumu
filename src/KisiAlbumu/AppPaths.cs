namespace KisiAlbumu;

/// <summary>
/// Uygulamanın kendi verilerini (veritabanı, modeller, küçük resimler, işlem kayıtları)
/// tuttuğu yerler. Fotoğrafların kendisine asla burada dokunulmaz.
/// Varsayılan: %LOCALAPPDATA%\KisiAlbumu — KISIALBUMU_DATA ortam değişkeniyle değiştirilebilir.
/// </summary>
public static class AppPaths
{
    public static string DataDir { get; } =
        Environment.GetEnvironmentVariable("KISIALBUMU_DATA") is { Length: > 0 } custom
            ? Path.GetFullPath(custom)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KisiAlbumu");

    public static string Database => Path.Combine(DataDir, "kisialbumu.db");
    public static string Models => Path.Combine(DataDir, "models");
    public static string FaceThumbs => Path.Combine(DataDir, "thumbs", "faces");
    public static string PhotoThumbs => Path.Combine(DataDir, "thumbs", "photos");
    public static string Operations => Path.Combine(DataDir, "operations");

    public static string DefaultBackupDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Kişi Albümü Yedekleri");

    public static void EnsureCreated()
    {
        foreach (var dir in new[] { DataDir, Models, FaceThumbs, PhotoThumbs, Operations })
            Directory.CreateDirectory(dir);
    }

    public static string FaceThumb(long faceId) => Path.Combine(FaceThumbs, $"{faceId}.jpg");
    public static string PhotoThumb(long photoId) => Path.Combine(PhotoThumbs, $"{photoId}.jpg");
}
