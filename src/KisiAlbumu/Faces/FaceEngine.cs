using System.Runtime.InteropServices;
using OpenCvSharp;
using OpenCvSharp.Dnn;

namespace KisiAlbumu.Faces;

public sealed record DetectedFace(
    float X, float Y, float W, float H, float Score, float[] Embedding, byte[] ThumbJpeg);

/// <summary>
/// Bir fotoğraftaki yüzleri bulur ve her yüz için seçili tanıma modeliyle bir "yüz izi" (embedding) çıkarır.
/// Aynı kişinin yüz izleri birbirine yakındır (kosinüs benzerliği yüksek).
/// Bu sınıf iş parçacığı güvenli DEĞİLDİR: her işçi kendi örneğini kullanmalı.
/// </summary>
public sealed class FaceEngine : IDisposable
{
    public RecognizerInfo Recognizer { get; }

    /// <summary>Yüz bulucunun çalıştığı kare boyutu. Fotoğraf buna sığacak şekilde küçültülür.</summary>
    public const int DetectSize = 960;

    /// <summary>Bundan küçük yüzler (orijinal piksel cinsinden) kalitesiz olduğu için atlanır.</summary>
    public const int MinFacePixels = 40;

    /// <summary>
    /// Yüz bulucunun güven eşiği. Ölçüm: gözlüklü yüzler ~0.83, gözlük + başörtüsü ~0.55; yüz olmayan arka plan
    /// lekeleri ~0.60 civarında. 0.75, gözlüklü yüzleri güvenle yakalarken arka plan gürültüsünü dışarıda tutar.
    /// </summary>
    public const float DetectThreshold = 0.75f;

    // 112x112 hizalanmış yüzde gözler, burun ve ağız köşelerinin standart yerleri
    // (ArcFace şablonu; SFace de aynısını kullanır).
    private static readonly Point2f[] ReferenceLandmarks =
    [
        new(38.2946f, 51.6963f), new(73.5318f, 51.5014f), new(56.0252f, 71.7366f),
        new(41.5493f, 92.3655f), new(70.7299f, 92.2041f),
    ];

    private readonly FaceDetectorYN _detector;
    private readonly Net _recognizer;

    public FaceEngine(RecognizerInfo recognizer)
    {
        Recognizer = recognizer;
        _detector = FaceDetectorYN.Create(ModelManager.Detector.Path, "", new Size(DetectSize, DetectSize),
            scoreThreshold: DetectThreshold, nmsThreshold: 0.3f, topK: 500, Backend.OPENCV, Target.CPU);
        _recognizer = CvDnn.ReadNetFromOnnx(recognizer.Model.Path)
            ?? throw new InvalidOperationException($"{recognizer.Title} modeli yüklenemedi.");
    }

    /// <param name="withThumbs">false ise yüz küçük resmi üretilmez (yalnızca yeniden hesaplama için).</param>
    public List<DetectedFace> Analyze(Mat image, bool withThumbs = true)
    {
        var result = new List<DetectedFace>();
        double scale = Math.Min(1.0, (double)DetectSize / Math.Max(image.Width, image.Height));

        using var canvas = new Mat(DetectSize, DetectSize, MatType.CV_8UC3, Scalar.All(0));
        if (scale < 1.0)
        {
            using var resized = new Mat();
            Cv2.Resize(image, resized, new Size(
                Math.Max(1, (int)Math.Round(image.Width * scale)),
                Math.Max(1, (int)Math.Round(image.Height * scale))), 0, 0, InterpolationFlags.Area);
            using var roi = new Mat(canvas, new Rect(0, 0, resized.Width, resized.Height));
            resized.CopyTo(roi);
        }
        else
        {
            using var roi = new Mat(canvas, new Rect(0, 0, image.Width, image.Height));
            image.CopyTo(roi);
        }

        using var faces = new Mat();
        _detector.Detect(canvas, faces);
        if (faces.Empty()) return result;

        int rows = faces.Rows;
        for (int i = 0; i < rows; i++)
        {
            float Get(int c) => faces.At<float>(i, c) / (float)scale;
            float x = Get(0), y = Get(1), w = Get(2), h = Get(3);
            float score = faces.At<float>(i, 14);
            if (w < MinFacePixels || h < MinFacePixels) continue;

            var landmarks = new Point2f[5];
            for (int k = 0; k < 5; k++)
                landmarks[k] = new Point2f(Get(4 + 2 * k), Get(5 + 2 * k));

            var embedding = Embed(image, landmarks);
            var thumb = withThumbs ? CropThumb(image, x, y, w, h) : [];
            result.Add(new DetectedFace(x, y, w, h, score, embedding, thumb));
        }
        return result;
    }

    /// <summary>Verilen 5 noktaya (sağ göz, sol göz, burun, ağız sağ, ağız sol) göre hizalayıp yüz izini çıkarır.</summary>
    public float[] Embed(Mat image, Point2f[] landmarks)
    {
        using var m = SimilarityTransform(landmarks, ReferenceLandmarks);
        using var aligned = new Mat();
        Cv2.WarpAffine(image, aligned, m, new Size(112, 112), InterpolationFlags.Linear, BorderTypes.Constant);

        // Ayna görüntüsünün izini de ekleyip ortalamak tanımayı biraz daha kararlı yapar.
        var a = Forward(aligned);
        using var flipped = new Mat();
        Cv2.Flip(aligned, flipped, FlipMode.Y);
        var b = Forward(flipped);
        for (int i = 0; i < a.Length; i++) a[i] += b[i];
        return VectorMath.Normalize(a);
    }

    private float[] Forward(Mat aligned112)
    {
        // Her model girdiyi farklı ister: SFace ham 0-255, ArcFace (piksel-127.5)/127.5. İkisi de RGB.
        var m = Recognizer.InputMean;
        using var blob = CvDnn.BlobFromImage(aligned112, Recognizer.InputScale, new Size(112, 112),
            new Scalar(m, m, m), swapRB: true, crop: false);
        _recognizer.SetInput(blob);
        using var output = _recognizer.Forward();
        var v = new float[output.Total()];
        if (v.Length != Recognizer.Dimensions)
            throw new InvalidOperationException($"{Recognizer.Title} beklenmeyen boyutta çıktı verdi: {v.Length}");
        Marshal.Copy(output.Data, v, 0, v.Length);
        return v;
    }

    /// <summary>
    /// 5 noktayı referans noktalara en iyi taşıyan dönme+ölçek+öteleme matrisini (en küçük kareler) bulur.
    /// </summary>
    private static Mat SimilarityTransform(Point2f[] src, Point2f[] dst)
    {
        double msx = src.Average(p => p.X), msy = src.Average(p => p.Y);
        double mdx = dst.Average(p => p.X), mdy = dst.Average(p => p.Y);
        double num1 = 0, num2 = 0, den = 0;
        for (int i = 0; i < src.Length; i++)
        {
            double sx = src[i].X - msx, sy = src[i].Y - msy;
            double dx = dst[i].X - mdx, dy = dst[i].Y - mdy;
            num1 += sx * dx + sy * dy;
            num2 += sx * dy - sy * dx;
            den += sx * sx + sy * sy;
        }
        if (den < 1e-9) den = 1e-9;
        double a = num1 / den, b = num2 / den;
        double tx = mdx - (a * msx - b * msy);
        double ty = mdy - (b * msx + a * msy);

        var m = new Mat(2, 3, MatType.CV_64FC1);
        m.Set(0, 0, a); m.Set(0, 1, -b); m.Set(0, 2, tx);
        m.Set(1, 0, b); m.Set(1, 1, a); m.Set(1, 2, ty);
        return m;
    }

    private static byte[] CropThumb(Mat image, float x, float y, float w, float h)
    {
        float side = Math.Max(w, h) * 1.5f;
        float cx = x + w / 2, cy = y + h / 2;
        int x0 = (int)Math.Max(0, cx - side / 2), y0 = (int)Math.Max(0, cy - side / 2);
        int x1 = (int)Math.Min(image.Width, cx + side / 2), y1 = (int)Math.Min(image.Height, cy + side / 2);
        if (x1 - x0 < 2 || y1 - y0 < 2) return [];

        using var crop = new Mat(image, new Rect(x0, y0, x1 - x0, y1 - y0));
        using var thumb = new Mat();
        Cv2.Resize(crop, thumb, new Size(160, (int)Math.Round(160.0 * crop.Height / crop.Width)), 0, 0, InterpolationFlags.Area);
        Cv2.ImEncode(".jpg", thumb, out var bytes, new ImageEncodingParam(ImwriteFlags.JpegQuality, 88));
        return bytes;
    }

    public void Dispose()
    {
        _detector.Dispose();
        _recognizer.Dispose();
    }
}
