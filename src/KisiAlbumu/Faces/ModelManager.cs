namespace KisiAlbumu.Faces;

/// <summary>
/// Yüz bulma (YuNet) ve yüz tanıma (SFace) modellerini yönetir. Modeller OpenCV'nin açık kaynak
/// model deposundan (opencv_zoo, Apache-2.0) yalnızca BİR KEZ indirilir; sonrasında uygulama
/// tamamen çevrimdışı çalışır ve hiçbir fotoğraf bilgisayardan çıkmaz.
/// </summary>
public sealed class ModelManager
{
    public sealed record ModelInfo(string Title, string FileName, long MinBytes, string[] Urls)
    {
        public string Path => System.IO.Path.Combine(AppPaths.Models, FileName);
        public bool Present => File.Exists(Path) && new FileInfo(Path).Length >= MinBytes;
    }

    public static readonly ModelInfo Detector = new(
        "Yüz bulma (YuNet)",
        "face_detection_yunet_2023mar.onnx",
        100_000,
        [
            "https://github.com/opencv/opencv_zoo/raw/main/models/face_detection_yunet/face_detection_yunet_2023mar.onnx",
            "https://huggingface.co/opencv/face_detection_yunet/resolve/main/face_detection_yunet_2023mar.onnx",
        ]);

    public static readonly ModelInfo Recognizer = new(
        "Yüz tanıma (SFace)",
        "face_recognition_sface_2021dec.onnx",
        30_000_000,
        [
            "https://github.com/opencv/opencv_zoo/raw/main/models/face_recognition_sface/face_recognition_sface_2021dec.onnx",
            "https://huggingface.co/opencv/face_recognition_sface/resolve/main/face_recognition_sface_2021dec.onnx",
        ]);

    public static IReadOnlyList<ModelInfo> All { get; } = [Detector, Recognizer];

    public bool Ready => All.All(m => m.Present);

    public async Task DownloadMissingAsync(Action<long, long, string> progress, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("KisiAlbumu/1.0");

        foreach (var model in All.Where(m => !m.Present))
        {
            Exception? last = null;
            foreach (var url in model.Urls)
            {
                try
                {
                    await DownloadOneAsync(http, model, url, progress, ct);
                    last = null;
                    break;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { last = ex; }
            }
            if (last is not null)
                throw new InvalidOperationException($"{model.Title} indirilemedi: {last.Message}", last);
        }
    }

    private static async Task DownloadOneAsync(HttpClient http, ModelInfo model, string url,
        Action<long, long, string> progress, CancellationToken ct)
    {
        var part = model.Path + ".part";
        using (var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? 0;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(part);
            var buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await src.ReadAsync(buffer, ct)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                done += read;
                progress(done, total, $"{model.Title} indiriliyor…");
            }
        }

        if (new FileInfo(part).Length < model.MinBytes)
        {
            File.Delete(part);
            throw new InvalidDataException("İnen dosya beklenenden küçük (bozuk ya da eksik).");
        }
        File.Move(part, model.Path, overwrite: true);
    }
}
