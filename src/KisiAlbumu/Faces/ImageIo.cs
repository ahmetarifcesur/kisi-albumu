using OpenCvSharp;

namespace KisiAlbumu.Faces;

public static class ImageIo
{
    public static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jfif", ".png", ".bmp", ".webp", ".tif", ".tiff",
    };

    public static bool IsImage(string path) => Extensions.Contains(Path.GetExtension(path));

    /// <summary>
    /// Dosyayı bayt olarak okuyup çözer. cv2.imread Türkçe karakterli (ş, ğ, ı…) yolları
    /// Windows'ta açamadığı için bu yol kullanılır. EXIF yönü otomatik uygulanır.
    /// </summary>
    public static Mat? Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var mat = Cv2.ImDecode(bytes, ImreadModes.Color);
        if (mat.Empty())
        {
            mat.Dispose();
            return null;
        }
        return mat;
    }

    public static byte[]? Thumbnail(string path, int maxSide, int quality = 85)
    {
        using var img = Load(path);
        if (img is null) return null;
        double scale = Math.Min(1.0, (double)maxSide / Math.Max(img.Width, img.Height));
        using var resized = new Mat();
        if (scale < 1.0)
            Cv2.Resize(img, resized, new Size(Math.Max(1, (int)(img.Width * scale)), Math.Max(1, (int)(img.Height * scale))),
                0, 0, InterpolationFlags.Area);
        else
            img.CopyTo(resized);
        Cv2.ImEncode(".jpg", resized, out var bytes, new ImageEncodingParam(ImwriteFlags.JpegQuality, quality));
        return bytes;
    }
}
