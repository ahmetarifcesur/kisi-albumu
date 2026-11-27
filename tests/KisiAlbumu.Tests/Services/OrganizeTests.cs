using KisiAlbumu.Services;
using KisiAlbumu.Tests.Support;

namespace KisiAlbumu.Tests.Services;

/// <summary>
/// Gerçek dosyalarla klasörleme ve geri alma. Örnek albüm:
///   ayse1.jpg, ayse2.jpg → Ayşe | grup.jpg → Ayşe + Ali/Veli | yabanci.jpg → isimsiz grup
///   gizli.jpg → gizlenmiş kişi | manzara.jpg → yüz yok | Alt\ayse3.jpg → Ayşe (alt klasör)
/// </summary>
public sealed class OrganizeTests : IDisposable
{
    private readonly TestStore _s = new();
    private readonly string _src;
    private readonly string _target;
    private readonly long _folder;
    private readonly long _ayse, _ali, _unnamed;
    private readonly Dictionary<string, long> _photos = [];

    public OrganizeTests()
    {
        _src = Path.Combine(_s.Root, "Albüm");
        _target = Path.Combine(_s.Root, "Kişilere Göre");
        _folder = _s.AddFolder(_src);
        _ayse = _s.AddPerson("Ayşe");
        _ali = _s.AddPerson("Ali/Veli");          // klasör adında geçersiz karakter
        _unnamed = _s.AddPerson(null);
        var hidden = _s.AddPerson("Yabancı", hidden: true);

        Photo("ayse1.jpg", (_ayse, 120));
        Photo("ayse2.jpg", (_ayse, 120));
        Photo("grup.jpg", (_ayse, 80), (_ali, 150));   // Ali'nin yüzü daha büyük → taşımada ana klasör onun
        Photo("yabanci.jpg", (_unnamed, 100));
        Photo("gizli.jpg", (hidden, 100));
        Photo("manzara.jpg");
        Photo(Path.Combine("Alt", "ayse3.jpg"), (_ayse, 100));
    }

    public void Dispose() => _s.Dispose();

    private void Photo(string rel, params (long Person, float Size)[] faces)
    {
        var id = _s.AddPhoto(_folder, Path.Combine(_src, rel));
        foreach (var (person, size) in faces) _s.AddFace(id, _s.RandomUnit(), person, confirmed: true, w: size);
        _photos[rel] = id;
    }

    private OrganizeOptions Options(Action<OrganizeOptions>? edit = null)
    {
        var o = new OrganizeOptions { FolderId = _folder, Target = _target };
        edit?.Invoke(o);
        return o;
    }

    private object Run(OrganizeOptions o) => _s.Organizer.Execute(o, TestStore.Job());

    private List<string> TargetFiles() => Directory.Exists(_target)
        ? Directory.EnumerateFiles(_target, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(_target, f)).Order().ToList()
        : [];

    private List<string> SourceFiles() => Directory.EnumerateFiles(_src, "*", SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(_src, f)).Order().ToList();

    [Fact]
    public void Kopyalama_her_kisiyi_kendi_klasorune_koyar_orijinallere_dokunmaz()
    {
        var before = SourceFiles();
        var r = Run(Options());

        Assert.Equal(
        [
            @"Ali_Veli\grup.jpg",
            @"Ayşe\ayse1.jpg",
            @"Ayşe\ayse2.jpg",
            @"Ayşe\ayse3.jpg",
            @"Ayşe\grup.jpg",
            @"Kişi Yok\manzara.jpg",
        ], TargetFiles());
        Assert.Equal(before, SourceFiles());
        Assert.Equal(6, TestStore.Field<int>(r, "copied"));
        Assert.Equal(File.ReadAllText(Path.Combine(_src, "grup.jpg")), File.ReadAllText(Path.Combine(_target, "Ayşe", "grup.jpg")));
    }

    [Fact]
    public void Isimsiz_gruplar_istenirse_dahil_edilir_gizliler_asla()
    {
        Run(Options(o => o.IncludeUnnamed = true));
        var files = TargetFiles();
        Assert.Contains($@"İsimsiz Kişi {_unnamed}\yabanci.jpg", files);
        Assert.DoesNotContain(files, f => f.EndsWith("gizli.jpg"));
    }

    [Fact]
    public void Grup_secenegi_cok_kisili_fotograflari_ortak_klasore_koyar()
    {
        Run(Options(o => o.Multi = "group"));
        var files = TargetFiles();
        Assert.Contains($@"{OrganizeService.GroupFolderName}\grup.jpg", files);
        Assert.Single(files, f => f.EndsWith("grup.jpg"));
    }

    [Fact]
    public void Kisi_filtresi_sadece_secilenleri_ve_kisisizleri_haric_tutar()
    {
        Run(Options(o => o.PersonIds = [_ali]));
        Assert.Equal([@"Ali_Veli\grup.jpg"], TargetFiles());
    }

    [Fact]
    public void Kisisiz_klasoru_kapatilabilir()
    {
        Run(Options(o => o.NoFaceFolder = false));
        Assert.DoesNotContain(TargetFiles(), f => f.Contains("manzara"));
    }

    [Fact]
    public void Tekrar_calistirmak_kopya_cogaltmaz()
    {
        Run(Options());
        var r = Run(Options());
        Assert.Equal(0, TestStore.Field<int>(r, "copied"));
        Assert.Equal(6, TestStore.Field<int>(r, "skipped"));
        Assert.Equal(6, TargetFiles().Count);
    }

    [Fact]
    public void Hedefte_ayni_adda_farkli_dosya_varsa_uzerine_yazilmaz()
    {
        var existing = Path.Combine(_target, "Ayşe", "ayse1.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(existing)!);
        File.WriteAllText(existing, "kullanıcının başka bir dosyası");

        Run(Options());

        Assert.Equal("kullanıcının başka bir dosyası", File.ReadAllText(existing));
        Assert.True(File.Exists(Path.Combine(_target, "Ayşe", "ayse1 (2).jpg")));
    }

    [Fact]
    public void Geri_alma_kopyalari_siler_ve_bos_klasorleri_kaldirir()
    {
        var r = Run(Options());
        var undo = _s.Organizer.Undo(TestStore.Field<long>(r, "operationId"), TestStore.Job());

        Assert.Equal(6, TestStore.Field<int>(undo, "removedCopies"));
        Assert.False(Directory.Exists(_target));
        Assert.Equal(7, SourceFiles().Count);
    }

    [Fact]
    public void Geri_alma_sonradan_degistirilen_kopyaya_dokunmaz()
    {
        var r = Run(Options());
        var edited = Path.Combine(_target, "Ayşe", "ayse1.jpg");
        File.WriteAllText(edited, "kullanıcı bu kopyayı düzenledi, artık boyutu farklı");

        var undo = _s.Organizer.Undo(TestStore.Field<long>(r, "operationId"), TestStore.Job());

        Assert.Equal(1, TestStore.Field<int>(undo, "kept"));
        Assert.True(File.Exists(edited));
        Assert.Equal([@"Ayşe\ayse1.jpg"], TargetFiles());
    }

    [Fact]
    public void Bir_islem_iki_kez_geri_alinamaz()
    {
        var id = TestStore.Field<long>(Run(Options()), "operationId");
        _s.Organizer.Undo(id, TestStore.Job());
        var ex = Assert.Throws<InvalidOperationException>(() => _s.Organizer.Undo(id, TestStore.Job()));
        Assert.Contains("zaten", ex.Message);
    }

    [Fact]
    public void Tasima_ve_geri_alma_dosyalari_ve_kayitlari_eski_haline_getirir()
    {
        var original = SourceFiles();
        var r = Run(Options(o => o.Mode = "move"));

        // Kişili ve kişisiz fotoğraflar taşındı; isimsiz ve gizli kişilerinkiler yerinde kaldı.
        Assert.Equal(["gizli.jpg", "yabanci.jpg"], SourceFiles());
        Assert.Equal(5, TestStore.Field<int>(r, "moved"));
        Assert.Equal(1, TestStore.Field<int>(r, "copied")); // grup.jpg'nin ikinci kişisi için kopya
        Assert.Contains(@"Ali_Veli\grup.jpg", TargetFiles());   // en büyük yüz Ali'de → orijinal oraya taşındı
        Assert.Contains(@"Ayşe\grup.jpg", TargetFiles());
        Assert.Equal(Path.Combine(_target, "Ali_Veli", "grup.jpg"), _s.PhotoPath(_photos["grup.jpg"]));

        _s.Organizer.Undo(TestStore.Field<long>(r, "operationId"), TestStore.Job());

        Assert.Equal(original, SourceFiles());
        Assert.False(Directory.Exists(_target));
        Assert.Equal(Path.Combine(_src, "grup.jpg"), _s.PhotoPath(_photos["grup.jpg"]));
        Assert.Equal(Path.Combine(_src, "Alt", "ayse3.jpg"), _s.PhotoPath(_photos[Path.Combine("Alt", "ayse3.jpg")]));
    }

    [Fact]
    public void Tasimadan_once_yedek_alinabilir()
    {
        var backupDir = Path.Combine(_s.Root, "Yedekler");
        var r = Run(Options(o => { o.Mode = "move"; o.BackupFirst = true; o.BackupDir = backupDir; }));

        var backup = TestStore.Field<object>(r, "backup");
        Assert.True(TestStore.Field<bool>(backup, "verified"));
        Assert.Equal(7, TestStore.Field<int>(backup, "files"));
        Assert.Single(Directory.GetFiles(backupDir, "*.zip"));
    }

    [Fact]
    public void Iptal_edilen_duzenleme_de_geri_alinabilir()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => _s.Organizer.Execute(Options(), TestStore.Job(cts.Token)));

        var op = Assert.Single(_s.Organizer.Operations(_folder));
        Assert.False(op.Undone);
        _s.Organizer.Undo(op.Id, TestStore.Job());
    }

    [Fact]
    public void Onizleme_klasor_sayilarini_ve_uyarilari_verir()
    {
        var p = _s.Organizer.Preview(Options());
        Assert.Equal(5, TestStore.Field<int>(p, "photos"));   // ayse1, ayse2, grup, Alt\ayse3, manzara
        Assert.Equal(6, TestStore.Field<int>(p, "fileOps"));  // grup.jpg iki kişinin klasörüne → +1
        Assert.Equal(2, TestStore.Field<int>(p, "unplaced")); // isimsiz ve gizli kişininkiler
        Assert.Empty(TestStore.Field<List<string>>(p, "warnings"));

        var inside = _s.Organizer.Preview(Options(o => o.Target = Path.Combine(_src, "Kişiler")));
        Assert.Contains("taranan klasörün içinde", string.Join(" ", TestStore.Field<List<string>>(inside, "warnings")));
    }

    [Fact]
    public void Varsayilan_hedef_kaynagin_yaninda_olusur() =>
        Assert.Equal(Path.Combine(_s.Root, "Albüm - Kişilere Göre"), _s.Organizer.DefaultTarget(_src));

    [Fact]
    public void Kaybolan_dosya_hata_sayilir_islem_durmaz()
    {
        File.Delete(Path.Combine(_src, "ayse1.jpg"));
        var r = Run(Options());
        Assert.Equal(1, TestStore.Field<int>(r, "errors"));
        Assert.Equal(5, TestStore.Field<int>(r, "copied"));
    }
}
