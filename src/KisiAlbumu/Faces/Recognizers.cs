namespace KisiAlbumu.Faces;

/// <summary>
/// Yüz tanıma modelinin tarifi: hangi dosya, girdiyi nasıl hazırlamalı, kaç boyutlu yüz izi üretir ve
/// "aynı kişi" demek için hangi benzerlik eşiklerini kullanmalı. Modeller farklı ölçeklerde çalıştığı için
/// eşikler modele özeldir. Farklı modellerin yüz izleri birbiriyle KARŞILAŞTIRILAMAZ.
/// </summary>
public sealed record RecognizerInfo(
    string Id,
    string Title,
    string Description,
    ModelManager.ModelInfo Model,
    int Dimensions,
    double InputScale,
    double InputMean,
    float MatchThreshold,
    float ClusterThreshold,
    float MergeThreshold,
    int MaxWorkers);

public static class Recognizers
{
    /// <summary>OpenCV SFace: küçük ve hızlı. Gözlük, başörtüsü gibi değişikliklere karşı daha hassas.</summary>
    public static readonly RecognizerInfo SFace = new(
        Id: "sface",
        Title: "Hızlı (SFace)",
        Description: "Küçük ve hızlı model. Gözlük, başörtüsü, saç değişikliği ve kötü ışıkta aynı kişiyi bazen ayrı gruplara böler.",
        Model: ModelManager.SFace,
        Dimensions: 128,
        InputScale: 1.0,          // ham 0-255 piksel
        InputMean: 0,
        MatchThreshold: 0.40f,
        ClusterThreshold: 0.42f,
        MergeThreshold: 0.55f,
        MaxWorkers: 6);

    /// <summary>
    /// InsightFace ArcFace (ResNet-50, WebFace600K ile eğitilmiş): çok daha büyük ve sağlam bir model.
    /// Girdi (piksel - 127.5) / 127.5 aralığına çekilir; 512 boyutlu yüz izi üretir.
    /// </summary>
    public static readonly RecognizerInfo ArcFace = new(
        Id: "arcface",
        Title: "Doğru (ArcFace R50)",
        Description: "Daha büyük ve daha sağlam model: gözlük, başörtüsü, saç modeli, yaş ve ışık farklarında aynı kişiyi çok daha iyi tanır. Tarama 2-3 kat yavaştır. InsightFace lisansı yalnızca ticari olmayan kullanıma izin verir (kişisel kullanım uygundur).",
        Model: ModelManager.ArcFace,
        Dimensions: 512,
        InputScale: 1.0 / 127.5,
        InputMean: 127.5,
        MatchThreshold: 0.33f,
        ClusterThreshold: 0.36f,
        MergeThreshold: 0.50f,
        MaxWorkers: 3);           // model büyük (~170 MB); her işçi kendi kopyasını yükler

    public static IReadOnlyList<RecognizerInfo> All { get; } = [SFace, ArcFace];

    public static RecognizerInfo Get(string? id) => All.FirstOrDefault(r => r.Id == id) ?? SFace;
}
