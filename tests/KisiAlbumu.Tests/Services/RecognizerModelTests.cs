using Dapper;
using KisiAlbumu.Data;
using KisiAlbumu.Faces;
using KisiAlbumu.Tests.Support;
using Microsoft.Data.Sqlite;

namespace KisiAlbumu.Tests.Services;

/// <summary>
/// Tanıma modeli değişimi: farklı modellerin yüz izleri (128 ve 512 boyutlu) aynı veritabanında
/// bir arada bulunabilir; hiçbir hesap ikisini birbirine karıştırmamalı.
/// </summary>
public sealed class RecognizerModelTests : IDisposable
{
    private readonly TestStore _s = new();
    private readonly long _folder;

    public RecognizerModelTests() => _folder = _s.AddFolder(Path.Combine(_s.Root, "Fotolar"));

    public void Dispose() => _s.Dispose();

    private List<long> Faces(float[] identity, int n)
    {
        var ids = new List<long>();
        for (int i = 0; i < n; i++)
        {
            var p = _s.AddPhoto(_folder, Path.Combine(_s.Root, "Fotolar", $"{Guid.NewGuid():N}.jpg"));
            ids.Add(_s.AddFace(p, _s.Variant(identity)));
        }
        return ids;
    }

    [Fact]
    public void Varsayilan_model_SFace_ve_secim_kalici()
    {
        Assert.Equal("sface", _s.Settings.Recognizer.Id);
        _s.Settings.SetRecognizer(Recognizers.ArcFace);
        Assert.Equal("arcface", new KisiAlbumu.Services.SettingsService(_s.Db).Recognizer.Id);
    }

    [Fact]
    public void Bilinmeyen_model_adi_SFace_sayilir() => Assert.Same(Recognizers.SFace, Recognizers.Get("yok-boyle-bir-model"));

    [Fact]
    public void ArcFace_seciliyken_yalnizca_ArcFace_yuzleri_gruplanir_eskiler_yerinde_kalir()
    {
        // Eski SFace yüzleri gruplanmış durumda.
        var eski = Faces(_s.RandomUnit(128), 3);
        _s.Cluster.Recluster();
        var eskiGrup = _s.PersonOf(eski[0]);
        Assert.NotNull(eskiGrup);

        // Model değişti; yeni taramada ArcFace (512 boyut) yüzleri geldi. Boyutlar karışırsa çökerdi.
        _s.Settings.SetRecognizer(Recognizers.ArcFace);
        var ayse = Faces(_s.RandomUnit(512), 4);
        var ali = Faces(_s.RandomUnit(512), 3);
        _s.Cluster.Recluster();

        Assert.Single(ayse.Select(_s.PersonOf).Distinct());
        Assert.Single(ali.Select(_s.PersonOf).Distinct());
        Assert.NotEqual(_s.PersonOf(ayse[0]), _s.PersonOf(ali[0]));
        Assert.All(eski, f => Assert.Equal(eskiGrup, _s.PersonOf(f))); // eski yüzlere dokunulmadı
        Assert.Equal(3, _s.Scans.StaleFaceCount());
    }

    [Fact]
    public void Referanslar_yuzun_modelini_tasir_ve_yalnizca_ayni_modelde_eslesir()
    {
        var kimlik = _s.RandomUnit(128);
        var sface = Faces(kimlik, 3);
        _s.Cluster.Recluster();
        var id = _s.PersonOf(sface[0])!.Value;
        _s.People.Rename(id, "Zeynep");
        Assert.Equal(3, _s.Count("SELECT COUNT(*) FROM person_refs WHERE person_id = @id AND model = 'sface'", new { id }));

        // ArcFace'e geçildi ama referanslar henüz yeniden hesaplanmadı: yeni yüz yanlışlıkla eşleşmemeli,
        // yeni bir isimsiz gruba gitmeli.
        _s.Settings.SetRecognizer(Recognizers.ArcFace);
        var yeni = Faces(_s.RandomUnit(512), 1);
        _s.Cluster.Recluster();
        Assert.NotEqual(id, _s.PersonOf(yeni[0]));
    }

    [Fact]
    public void Kisinin_yuz_listesi_karisik_modellerde_cokmez()
    {
        var person = _s.AddPerson("Karışık");
        var p = _s.AddPhoto(_folder, Path.Combine(_s.Root, "Fotolar", "k.jpg"));
        var kimlik = _s.RandomUnit(512);
        _s.AddFace(p, _s.RandomUnit(128), person);
        var a = _s.AddFace(p, _s.Variant(kimlik), person);
        var b = _s.AddFace(p, _s.Variant(kimlik), person);
        _s.Settings.SetRecognizer(Recognizers.ArcFace);

        var list = _s.People.Faces(person, _folder);

        Assert.Equal(3, list.Count);
        Assert.True(list.Single(f => f.Id == a).Similarity > 0.5);
        Assert.True(list.Single(f => f.Id == b).Similarity > 0.5);
        Assert.Equal(0, list[^1].Similarity); // eski modelin yüzü en sonda, benzerliği hesaplanmadı
    }

    [Fact]
    public async Task Model_indirilmemisken_yeniden_hesaplama_baslamaz()
    {
        _s.Settings.SetRecognizer(Recognizers.ArcFace);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => _s.Scans.ReembedAsync(TestStore.Job()));
        Assert.Contains("indirilmedi", ex.Message);
    }

    [Fact]
    public void Eski_surum_veritabani_acilista_guncellenir()
    {
        // İlk sürümün şeması: faces ve person_refs tablolarında "model" sütunu yok, settings tablosu yok.
        var path = Path.Combine(_s.Root, "eski.db");
        using (var c = new SqliteConnection($"Data Source={path}"))
        {
            c.Open();
            c.Execute("""
                CREATE TABLE photos (id INTEGER PRIMARY KEY, folder_id INTEGER, path TEXT, size INTEGER, mtime INTEGER);
                CREATE TABLE faces (id INTEGER PRIMARY KEY, photo_id INTEGER, x REAL, y REAL, w REAL, h REAL,
                    score REAL, embedding BLOB NOT NULL, person_id INTEGER, confirmed INTEGER NOT NULL DEFAULT 0);
                CREATE TABLE person_refs (id INTEGER PRIMARY KEY, person_id INTEGER, source_face_id INTEGER, embedding BLOB NOT NULL);
                INSERT INTO faces(photo_id, x, y, w, h, score, embedding) VALUES (1, 0, 0, 50, 50, 0.9, x'00');
                INSERT INTO person_refs(person_id, source_face_id, embedding) VALUES (1, 1, x'00');
                """);
        }
        SqliteConnection.ClearAllPools();

        var db = new Db(path);
        db.Init();
        db.Init(); // ikinci açılış da sorunsuz olmalı

        using var conn = db.Open();
        Assert.Equal("sface", conn.ExecuteScalar<string>("SELECT model FROM faces"));
        Assert.Equal("sface", conn.ExecuteScalar<string>("SELECT model FROM person_refs"));
        Assert.Equal(0, conn.ExecuteScalar<int>("SELECT COUNT(*) FROM settings"));
    }

    [Fact]
    public void Modellerin_esikleri_ve_boyutlari_tutarli()
    {
        foreach (var r in Recognizers.All)
        {
            Assert.InRange(r.MatchThreshold, 0.1f, 0.9f);
            Assert.True(r.ClusterThreshold < r.MergeThreshold, $"{r.Id}: grupları birleştirme eşiği, gruba katma eşiğinden yüksek olmalı");
            Assert.Contains(r.Model, ModelManager.All);
            Assert.Contains(ModelManager.Detector, ModelManager.Required(r));
        }
        Assert.Equal(128, Recognizers.SFace.Dimensions);
        Assert.Equal(512, Recognizers.ArcFace.Dimensions);
    }
}
