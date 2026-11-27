using System.IO.Compression;
using Dapper;
using KisiAlbumu.Tests.Support;

namespace KisiAlbumu.Tests.Services;

public sealed class BackupTests : IDisposable
{
    private readonly TestStore _s = new();
    private readonly string _src;
    private readonly string _backupDir;

    public BackupTests()
    {
        _src = Path.Combine(_s.Root, "Fotoğraflarım");
        _backupDir = Path.Combine(_s.Root, "Yedekler");
        Write(@"ayşe.jpg", "jpg-verisi");
        Write(@"notlar.txt", "resim olmayan dosyalar da yedeklenmeli");
        Write(@"2025\Yaz\çocuklar.png", new string('x', 5000));
        Write(@"2025\boş-değil.dat", "1");
    }

    public void Dispose() => _s.Dispose();

    private void Write(string rel, string content)
    {
        var path = Path.Combine(_src, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static Dictionary<string, string> Snapshot(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f), File.ReadAllText);

    [Theory]
    [InlineData("zip")]
    [InlineData("folder")]
    public void Yedek_dogrulanir_ve_birebir_geri_yuklenir(string kind)
    {
        var r = _s.Backups.Create(_src, _backupDir, kind, TestStore.Job());

        Assert.True(TestStore.Field<bool>(r, "verified"));
        Assert.Equal(4, TestStore.Field<int>(r, "files"));
        var info = Assert.Single(_s.Backups.List());
        Assert.True(info.Exists);
        Assert.Equal(kind, info.Kind);
        Assert.StartsWith("Fotoğraflarım_yedek_", Path.GetFileName(info.Path));

        var restored = Path.Combine(_s.Root, "Geri");
        _s.Backups.Restore(info.Id, restored, TestStore.Job());

        Assert.Equal(Snapshot(_src), Snapshot(restored));
    }

    [Fact]
    public void Zip_sikistirilmis_resimleri_tekrar_sikistirmaz()
    {
        var r = _s.Backups.Create(_src, _backupDir, "zip", TestStore.Job());
        using var zip = ZipFile.OpenRead(TestStore.Field<string>(r, "path"));
        var jpg = zip.GetEntry("ayşe.jpg")!;
        Assert.Equal(jpg.Length, jpg.CompressedLength);
        var txt = zip.GetEntry("2025/Yaz/çocuklar.png")!;
        Assert.Equal(txt.Length, txt.CompressedLength);
    }

    [Fact]
    public void Yedek_yedeklenen_klasorun_icine_konamaz()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            _s.Backups.Create(_src, Path.Combine(_src, "yedek"), "zip", TestStore.Job()));
        Assert.Contains("içine konamaz", ex.Message);
    }

    [Fact]
    public void Olmayan_klasor_yedeklenemez() =>
        Assert.Throws<DirectoryNotFoundException>(() =>
            _s.Backups.Create(Path.Combine(_s.Root, "yok"), _backupDir, "zip", TestStore.Job()));

    [Fact]
    public void Dolu_klasore_geri_yukleme_reddedilir_hicbir_sey_ezilmez()
    {
        _s.Backups.Create(_src, _backupDir, "zip", TestStore.Job());
        var id = _s.Backups.List()[0].Id;
        File.WriteAllText(Path.Combine(_src, "ayşe.jpg"), "değişti");

        var ex = Assert.Throws<InvalidOperationException>(() => _s.Backups.Restore(id, _src, TestStore.Job()));

        Assert.Contains("boş", ex.Message);
        Assert.Equal("değişti", File.ReadAllText(Path.Combine(_src, "ayşe.jpg")));
    }

    [Fact]
    public void Iptal_edilen_yedekten_yarim_dosya_kalmaz()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => _s.Backups.Create(_src, _backupDir, "zip", TestStore.Job(cts.Token)));
        Assert.ThrowsAny<OperationCanceledException>(() => _s.Backups.Create(_src, _backupDir, "folder", TestStore.Job(cts.Token)));

        Assert.Empty(Directory.EnumerateFileSystemEntries(_backupDir));
        Assert.Empty(_s.Backups.List());
    }

    [Fact]
    public void Zararli_zip_klasor_disina_dosya_yazamaz()
    {
        // Elle hazırlanmış, içinde "../" ile dışarı çıkmaya çalışan bir giriş olan zip.
        Directory.CreateDirectory(_backupDir);
        var zipPath = Path.Combine(_backupDir, "kotu.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(zip.CreateEntry("../disari.txt").Open())) w.Write("x");
            using (var w = new StreamWriter(zip.CreateEntry("icerde.txt").Open())) w.Write("y");
        }
        using (var c = _s.Open())
            c.Execute("""
                INSERT INTO backups(source, path, kind, file_count, total_bytes, created_at, verified)
                VALUES ('x', @zipPath, 'zip', 2, 2, '2026-01-01', 1)
                """, new { zipPath });

        var target = Path.Combine(_s.Root, "Hedef");
        _s.Backups.Restore(_s.Backups.List()[0].Id, target, TestStore.Job());

        Assert.True(File.Exists(Path.Combine(target, "icerde.txt")));
        Assert.False(File.Exists(Path.Combine(_s.Root, "disari.txt")));
    }

    [Fact]
    public void Onerilen_geri_yukleme_yeri_dolu_klasorun_ustune_yazmaz()
    {
        _s.Backups.Create(_src, _backupDir, "zip", TestStore.Job());
        var info = _s.Backups.List()[0];

        Assert.NotEqual(_src, _s.Backups.SuggestRestoreTarget(info));     // kaynak hâlâ dolu
        Directory.Delete(_src, recursive: true);
        Assert.Equal(_src, _s.Backups.SuggestRestoreTarget(info));        // kaynak silindiyse yerine geri koy
    }
}
