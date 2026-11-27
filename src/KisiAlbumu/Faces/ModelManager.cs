using System.IO.Compression;

namespace KisiAlbumu.Faces;

/// <summary>
/// Yüz bulma ve tanıma model dosyalarını yönetir. Modeller yalnızca BİR KEZ indirilir; sonrasında uygulama
/// tamamen çevrimdışı çalışır ve hiçbir fotoğraf bilgisayardan çıkmaz.
///  - YuNet (yüz bulma) ve SFace (hızlı tanıma): OpenCV Zoo, MIT / Apache-2.0.
///  - ArcFace R50 (doğru tanıma): InsightFace "buffalo_l" paketi; lisans yalnızca ticari olmayan kullanım.
/// </summary>
public sealed class ModelManager
{
    /// <param name="ZipEntry">Dosya bir zip paketinin içindeyse, paketteki adı (yalnızca o dosya çıkarılır).</param>
    public sealed record ModelInfo(string Title, string FileName, long MinBytes, string[] Urls, string SizeText, string? ZipEntry = null)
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
        ],
        "0,2 MB");

    public static readonly ModelInfo SFace = new(
        "Yüz tanıma: SFace",
        "face_recognition_sface_2021dec.onnx",
        30_000_000,
        [
            "https://github.com/opencv/opencv_zoo/raw/main/models/face_recognition_sface/face_recognition_sface_2021dec.onnx",
            "https://huggingface.co/opencv/face_recognition_sface/resolve/main/face_recognition_sface_2021dec.onnx",
        ],
        "37 MB");

    public static readonly ModelInfo ArcFace = new(
        "Yüz tanıma: ArcFace R50",
        "arcface_w600k_r50.onnx",
        150_000_000,
        ["https://github.com/deepinsight/insightface/releases/download/v0.7/buffalo_l.zip"],
        "~290 MB indirilir, 174 MB yer kaplar",
        ZipEntry: "w600k_r50.onnx");

    public static IReadOnlyList<ModelInfo> All { get; } = [Detector, SFace, ArcFace];

    /// <summary>Seçili tanıma modeliyle tarama yapmak için gereken dosyalar.</summary>
    public static IReadOnlyList<ModelInfo> Required(RecognizerInfo recognizer) => [Detector, recognizer.Model];

    public static bool IsReady(RecognizerInfo recognizer) => Required(recognizer).All(m => m.Present);

    public async Task DownloadAsync(IEnumerable<ModelInfo> models, Action<long, long, string> progress, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("KisiAlbumu/1.0");

        foreach (var model in models.Where(m => !m.Present))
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
        var part = model.Path + (model.ZipEntry is null ? ".part" : ".zip.part");
        try
        {
            using (var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                var total = resp.Content.Headers.ContentLength ?? 0;
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using var dst = File.Create(part);
                var buffer = new byte[1 << 16];
                long done = 0;
                int read;
                while ((read = await src.ReadAsync(buffer, ct)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                    done += read;
                    progress(done, total, $"{model.Title} indiriliyor…");
                }
            }

            var final = model.Path + ".new";
            if (model.ZipEntry is { } entryName)
            {
                progress(0, 0, $"{model.Title} paketten çıkarılıyor…");
                using var zip = ZipFile.OpenRead(part);
                var entry = zip.Entries.FirstOrDefault(e => e.Name.Equals(entryName, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException($"Pakette {entryName} bulunamadı.");
                entry.ExtractToFile(final, overwrite: true);
            }
            else
            {
                File.Move(part, final, overwrite: true);
            }

            if (new FileInfo(final).Length < model.MinBytes)
            {
                File.Delete(final);
                throw new InvalidDataException("İnen dosya beklenenden küçük (bozuk ya da eksik).");
            }
            File.Move(final, model.Path, overwrite: true);
        }
        finally
        {
            if (File.Exists(part)) File.Delete(part);
        }
    }
}
