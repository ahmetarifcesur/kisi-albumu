using KisiAlbumu.Services;

namespace KisiAlbumu.Tests.Unit;

public sealed class FileOpsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"kisialbumu-fo-{Guid.NewGuid():N}");

    public FileOpsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Theory]
    [InlineData(@"C:\Fotolar\Tatil", @"C:\Fotolar", true)]
    [InlineData(@"C:\Fotolar", @"C:\Fotolar", true)]
    [InlineData(@"C:\Fotolar\", @"C:\Fotolar", true)]
    [InlineData(@"c:\FOTOLAR\tatil", @"C:\Fotolar", true)]       // Windows yolları büyük/küçük harf duyarsız
    [InlineData(@"C:\Fotolar2", @"C:\Fotolar", false)]           // sadece ön ek benzerliği "içinde" demek değil
    [InlineData(@"C:\Fotolar Yedek\a", @"C:\Fotolar", false)]
    [InlineData(@"D:\Fotolar", @"C:\Fotolar", false)]
    public void IsSameOrInside_klasor_iliskisini_dogru_bulur(string child, string parent, bool expected) =>
        Assert.Equal(expected, FileOps.IsSameOrInside(child, parent));

    [Theory]
    [InlineData("Ayşe Yılmaz", "Ayşe Yılmaz")]
    [InlineData("Ali/Veli", "Ali_Veli")]
    [InlineData("Ne?*:<>|", "Ne______")]
    [InlineData("  Mehmet.  ", "Mehmet")]                     // Windows sondaki nokta/boşluğa izin vermez
    [InlineData("...", "_")]
    [InlineData("", "_")]
    public void SafeFolderName_gecersiz_karakterleri_temizler(string input, string expected) =>
        Assert.Equal(expected, FileOps.SafeFolderName(input));

    [Fact]
    public void SafeFolderName_uzun_isimleri_kisaltir() =>
        Assert.Equal(80, FileOps.SafeFolderName(new string('a', 200)).Length);

    [Fact]
    public void Destination_bos_klasorde_ayni_adi_kullanir()
    {
        var src = Make("kaynak", "a.jpg", "123");
        var (path, already) = FileOps.Destination(Path.Combine(_dir, "hedef"), new FileInfo(src));
        Assert.Equal(Path.Combine(_dir, "hedef", "a.jpg"), path);
        Assert.False(already);
    }

    [Fact]
    public void Destination_birebir_ayni_dosya_varsa_zaten_var_der()
    {
        var src = Make("kaynak", "a.jpg", "123");
        var dst = Make("hedef", "a.jpg", "123");
        File.SetLastWriteTimeUtc(dst, File.GetLastWriteTimeUtc(src));

        var (path, already) = FileOps.Destination(Path.Combine(_dir, "hedef"), new FileInfo(src));
        Assert.Equal(dst, path);
        Assert.True(already);
    }

    [Fact]
    public void Destination_ayni_adda_farkli_dosyanin_uzerine_yazmaz_numara_verir()
    {
        var src = Make("kaynak", "a.jpg", "yeni içerik");
        Make("hedef", "a.jpg", "eski");
        Make("hedef", "a (2).jpg", "başka");

        var (path, already) = FileOps.Destination(Path.Combine(_dir, "hedef"), new FileInfo(src));
        Assert.Equal(Path.Combine(_dir, "hedef", "a (3).jpg"), path);
        Assert.False(already);
    }

    [Fact]
    public void IsEmptyOrMissing()
    {
        Assert.True(FileOps.IsEmptyOrMissing(Path.Combine(_dir, "yok")));
        Directory.CreateDirectory(Path.Combine(_dir, "bos"));
        Assert.True(FileOps.IsEmptyOrMissing(Path.Combine(_dir, "bos")));
        Make("dolu", "x.txt", "x");
        Assert.False(FileOps.IsEmptyOrMissing(Path.Combine(_dir, "dolu")));
    }

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1536, "1,5 KB")]
    [InlineData(5L * 1024 * 1024 * 1024, "5 GB")]
    public void FormatBytes(long bytes, string expected)
    {
        var old = Thread.CurrentThread.CurrentCulture;
        Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("tr-TR");
        try { Assert.Equal(expected, FileOps.FormatBytes(bytes)); }
        finally { Thread.CurrentThread.CurrentCulture = old; }
    }

    [Fact]
    public void NormalizeDir_tirnak_ve_sondaki_ayraci_temizler() =>
        Assert.Equal(@"C:\Fotolar\Tatil", FileOps.NormalizeDir(@"  ""C:\Fotolar\Tatil\""  "));

    [Fact]
    public void NormalizeDir_bos_yolu_reddeder() =>
        Assert.Throws<ArgumentException>(() => FileOps.NormalizeDir("   "));

    private string Make(string sub, string name, string content)
    {
        var dir = Path.Combine(_dir, sub);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, content);
        return path;
    }
}
