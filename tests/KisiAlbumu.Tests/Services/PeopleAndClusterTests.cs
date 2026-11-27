using KisiAlbumu.Tests.Support;

namespace KisiAlbumu.Tests.Services;

/// <summary>Yüzlerin kişilere ayrılması ve kullanıcının düzeltmelerinin kalıcı olması.</summary>
public sealed class PeopleAndClusterTests : IDisposable
{
    private readonly TestStore _s = new();
    private readonly long _folder;

    public PeopleAndClusterTests() => _folder = _s.AddFolder(Path.Combine(_s.Root, "Fotolar"));

    public void Dispose() => _s.Dispose();

    /// <summary>Bir kişinin n fotoğrafını (her birinde tek yüz) ekler, yüz kimliklerini döndürür.</summary>
    private List<long> Faces(float[] identity, int n, string prefix, long? folder = null)
    {
        var ids = new List<long>();
        for (int i = 0; i < n; i++)
        {
            var photo = _s.AddPhoto(folder ?? _folder, Path.Combine(_s.Root, "Fotolar", $"{prefix}_{i}_{Guid.NewGuid():N}.jpg"));
            ids.Add(_s.AddFace(photo, _s.Variant(identity)));
        }
        return ids;
    }

    [Fact]
    public void Iki_farkli_kisinin_yuzleri_iki_ayri_gruba_ayrilir()
    {
        var ayse = Faces(_s.RandomUnit(), 6, "ayse");
        var mehmet = Faces(_s.RandomUnit(), 5, "mehmet");

        _s.Cluster.Recluster();

        var ayseGroups = ayse.Select(_s.PersonOf).Distinct().ToList();
        var mehmetGroups = mehmet.Select(_s.PersonOf).Distinct().ToList();
        Assert.Single(ayseGroups);
        Assert.Single(mehmetGroups);
        Assert.NotNull(ayseGroups[0]);
        Assert.NotEqual(ayseGroups[0], mehmetGroups[0]);
        Assert.Equal(2, _s.People.List(_folder).Count);
    }

    [Fact]
    public void Yeniden_gruplama_onaylanmis_yuze_dokunmaz()
    {
        var identity = _s.RandomUnit();
        Faces(identity, 4, "a");
        var baskasi = _s.AddPerson("Başkası");
        var photo = _s.AddPhoto(_folder, Path.Combine(_s.Root, "Fotolar", "elle.jpg"));
        // Kullanıcı bu yüzü bilerek "Başkası"na vermiş; yüz A'ya çok benzese bile yerinde kalmalı.
        var face = _s.AddFace(photo, _s.Variant(identity), baskasi, confirmed: true);

        _s.Cluster.Recluster();
        _s.Cluster.Recluster();

        Assert.Equal(baskasi, _s.PersonOf(face));
    }

    [Fact]
    public void Isim_verilen_kisi_baska_klasorde_otomatik_taninir()
    {
        var zeynep = _s.RandomUnit();
        var ilk = Faces(zeynep, 5, "z");
        _s.Cluster.Recluster();
        var personId = _s.PersonOf(ilk[0])!.Value;
        _s.People.Rename(personId, "Zeynep");

        // Yeni klasör: Zeynep'in iki yeni fotoğrafı ve hiç görülmemiş bir yabancı.
        var yeniKlasor = _s.AddFolder(Path.Combine(_s.Root, "Bayram"));
        var yeni = Faces(zeynep, 2, "z2", yeniKlasor);
        var yabanci = Faces(_s.RandomUnit(), 1, "y", yeniKlasor);
        _s.Cluster.Recluster();

        Assert.All(yeni, f => Assert.Equal(personId, _s.PersonOf(f)));
        Assert.NotEqual(personId, _s.PersonOf(yabanci[0]));
        Assert.NotNull(_s.PersonOf(yabanci[0]));
        Assert.False(_s.IsConfirmed(yeni[0])); // otomatik atandı, kullanıcı henüz onaylamadı
    }

    [Fact]
    public void Kisi_fotograflari_silinse_de_referanslari_sayesinde_taninir()
    {
        var ali = _s.RandomUnit();
        var faces = Faces(ali, 4, "ali");
        _s.Cluster.Recluster();
        var aliId = _s.PersonOf(faces[0])!.Value;
        _s.People.Rename(aliId, "Ali");

        _s.Scans.RemoveFolder(_folder); // tüm fotoğraf kayıtları gider
        Assert.True(_s.Count("SELECT COUNT(*) FROM person_refs WHERE person_id = @aliId", new { aliId }) > 0);

        var yeni = _s.AddFolder(Path.Combine(_s.Root, "Yeni"));
        var f = Faces(ali, 1, "ali2", yeni);
        _s.Cluster.Recluster();
        Assert.Equal(aliId, _s.PersonOf(f[0]));
    }

    [Fact]
    public void Ayni_isim_verilen_iki_grup_birlesir()
    {
        var a = _s.AddPerson(null);
        var b = _s.AddPerson("Ayşe");
        var photo = _s.AddPhoto(_folder, Path.Combine(_s.Root, "Fotolar", "x.jpg"));
        var face = _s.AddFace(photo, _s.RandomUnit(), a);

        var result = _s.People.Rename(a, "  ayşe ");

        Assert.Equal(b, result);
        Assert.Equal(b, _s.PersonOf(face));
        Assert.True(_s.IsConfirmed(face));
        Assert.Null(_s.People.Get(a));
    }

    [Fact]
    public void Isim_vermek_yuzleri_onaylar_ve_referans_ekler()
    {
        var faces = Faces(_s.RandomUnit(), 3, "k");
        _s.Cluster.Recluster();
        var id = _s.PersonOf(faces[0])!.Value;

        _s.People.Rename(id, "Kemal");

        Assert.All(faces, f => Assert.True(_s.IsConfirmed(f)));
        Assert.Equal(3, _s.Count("SELECT COUNT(*) FROM person_refs WHERE person_id = @id", new { id }));
        Assert.Equal("Kemal", _s.People.Get(id)!.Name);
    }

    [Fact]
    public void Bu_kisi_degil_denen_yuz_bir_daha_otomatik_atanmaz()
    {
        var faces = Faces(_s.RandomUnit(), 4, "c");
        _s.Cluster.Recluster();
        var id = _s.PersonOf(faces[0])!.Value;
        _s.People.Rename(id, "Can");

        _s.People.AssignFaces([faces[3]], targetId: null, newPerson: false, newName: null);
        _s.Cluster.Recluster();

        Assert.Null(_s.PersonOf(faces[3]));
        Assert.True(_s.IsConfirmed(faces[3]));
        Assert.Equal(0, _s.Count("SELECT COUNT(*) FROM person_refs WHERE source_face_id = @f", new { f = faces[3] }));
    }

    [Fact]
    public void Yuzler_yeni_isimli_kisiye_tasinir()
    {
        var faces = Faces(_s.RandomUnit(), 3, "t");
        _s.Cluster.Recluster();

        var newId = _s.People.AssignFaces([faces[0], faces[1]], null, newPerson: true, newName: "Elif");

        Assert.NotNull(newId);
        Assert.Equal("Elif", _s.People.Get(newId!.Value)!.Name);
        Assert.Equal(newId, _s.PersonOf(faces[0]));
        Assert.Equal(newId, _s.PersonOf(faces[1]));
    }

    [Fact]
    public void Var_olan_isimle_yeni_kisi_olusturmak_mevcut_kisiye_ekler()
    {
        var elif = _s.AddPerson("Elif");
        var faces = Faces(_s.RandomUnit(), 1, "e");
        var id = _s.People.AssignFaces([faces[0]], null, newPerson: true, newName: "ELİF");
        Assert.Equal(elif, id);
    }

    [Fact]
    public void Birlestirme_isimsiz_hedefe_kaynagin_ismini_tasir()
    {
        var named = _s.AddPerson("Burak");
        var unnamed = _s.AddPerson(null);
        var p = _s.AddPhoto(_folder, Path.Combine(_s.Root, "Fotolar", "m.jpg"));
        var f1 = _s.AddFace(p, _s.RandomUnit(), named);
        var f2 = _s.AddFace(p, _s.RandomUnit(), unnamed);

        _s.People.Merge(named, unnamed);

        Assert.Equal("Burak", _s.People.Get(unnamed)!.Name);
        Assert.Equal(unnamed, _s.PersonOf(f1));
        Assert.Equal(unnamed, _s.PersonOf(f2));
        Assert.Null(_s.People.Get(named));
    }

    [Fact]
    public void Unutulan_kisinin_yuzleri_yeniden_gruplanir()
    {
        var faces = Faces(_s.RandomUnit(), 3, "u");
        _s.Cluster.Recluster();
        var id = _s.PersonOf(faces[0])!.Value;
        _s.People.Rename(id, "Unutulacak");

        _s.People.Forget(id);

        Assert.Null(_s.People.Get(id));
        var group = _s.PersonOf(faces[0]);
        Assert.NotNull(group);
        Assert.Null(_s.People.Get(group!.Value)!.Name);
        Assert.False(_s.IsConfirmed(faces[0]));
        Assert.DoesNotContain(_s.People.Named(), p => p.Name == "Unutulacak");
    }

    [Fact]
    public void Gizlenen_kisi_listede_gizli_isaretlenir()
    {
        var faces = Faces(_s.RandomUnit(), 2, "g");
        _s.Cluster.Recluster();
        var id = _s.PersonOf(faces[0])!.Value;

        _s.People.SetHidden(id, true);

        Assert.True(_s.People.List(_folder).Single(p => p.Id == id).Hidden);
        Assert.True(_s.IsConfirmed(faces[0]));
    }

    [Fact]
    public void Kisi_yuzleri_benzerlige_gore_siralanir_suphe_en_sonda()
    {
        var identity = _s.RandomUnit();
        var faces = Faces(identity, 5, "s");
        var person = _s.AddPerson("Selin");
        var p = _s.AddPhoto(_folder, Path.Combine(_s.Root, "Fotolar", "yanlis.jpg"));
        var wrong = _s.AddFace(p, _s.RandomUnit(), person, confirmed: true);
        foreach (var f in faces) _s.People.AssignFaces([f], person, false, null);

        var list = _s.People.Faces(person, _folder);

        Assert.Equal(6, list.Count);
        Assert.Equal(wrong, list[^1].Id);
        Assert.True(list[0].Similarity > list[^1].Similarity);
    }

    [Fact]
    public void Kisi_listesi_sadece_secili_klasoru_sayar()
    {
        var other = _s.AddFolder(Path.Combine(_s.Root, "Diger"));
        var identity = _s.RandomUnit();
        Faces(identity, 3, "k1");
        Faces(identity, 2, "k2", other);
        _s.Cluster.Recluster();

        Assert.Equal(3, _s.People.List(_folder).Single().PhotoCount);
        Assert.Equal(2, _s.People.List(other).Single().PhotoCount);
        Assert.Equal(5, _s.People.List(null).Single().PhotoCount);
    }

    [Fact]
    public void Referans_sayisi_kisi_basina_sinirlidir()
    {
        var person = _s.AddPerson("Kalabalık");
        var identity = _s.RandomUnit();
        var p = _s.AddPhoto(_folder, Path.Combine(_s.Root, "Fotolar", "cok.jpg"));
        var ids = Enumerable.Range(0, 80).Select(_ => _s.AddFace(p, _s.Variant(identity), person)).ToArray();

        _s.People.AssignFaces(ids, person, false, null);

        Assert.Equal(KisiAlbumu.Services.ClusterService.MaxRefsPerPerson,
            _s.Count("SELECT COUNT(*) FROM person_refs WHERE person_id = @person", new { person }));
    }
}
