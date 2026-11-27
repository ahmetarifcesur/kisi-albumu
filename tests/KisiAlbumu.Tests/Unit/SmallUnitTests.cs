using KisiAlbumu.Data;
using KisiAlbumu.Faces;
using KisiAlbumu.Jobs;
using KisiAlbumu.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace KisiAlbumu.Tests.Unit;

public class VectorMathTests
{
    [Fact]
    public void Normalize_birim_uzunluk_yapar()
    {
        var v = VectorMath.Normalize([3f, 4f]);
        Assert.Equal(0.6f, v[0], 5);
        Assert.Equal(0.8f, v[1], 5);
    }

    [Fact]
    public void Normalize_sifir_vektoru_bozmaz()
    {
        var v = VectorMath.Normalize([0f, 0f]);
        Assert.All(v, x => Assert.Equal(0f, x));
    }

    [Fact]
    public void Dot_ayni_yonde_1_dik_yonde_0()
    {
        Assert.Equal(1f, VectorMath.Dot([1f, 0f], [1f, 0f]), 5);
        Assert.Equal(0f, VectorMath.Dot([1f, 0f], [0f, 1f]), 5);
        Assert.Equal(-1f, VectorMath.Dot([1f, 0f], [-1f, 0f]), 5);
    }

    [Fact]
    public void EmbeddingBlob_gidis_donus_ayni()
    {
        float[] v = [0.1f, -2.5f, 3.75f, float.Epsilon];
        Assert.Equal(v, EmbeddingBlob.FromBytes(EmbeddingBlob.ToBytes(v)));
    }
}

public class CleanNameTests
{
    [Theory]
    [InlineData("  Ahmet   Arif ", "Ahmet Arif")]
    [InlineData("Ayşe\tYılmaz", "Ayşe Yılmaz")]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void Bosluklari_duzenler(string? input, string? expected) =>
        Assert.Equal(expected, PeopleService.CleanName(input));

    [Theory]
    [InlineData("ELİF", "Elif")]
    [InlineData("IŞIK", "ışık")]
    [InlineData("ÇAĞLA ÖZGÜR", "çağla özgür")]
    [InlineData("Ali", "ALI")]
    public void NameKey_turkce_buyuk_kucuk_harfi_esler(string a, string b) =>
        Assert.Equal(PeopleService.NameKey(a), PeopleService.NameKey(b));

    [Fact]
    public void NameKey_farkli_isimleri_karistirmaz() =>
        Assert.NotEqual(PeopleService.NameKey("Ayşe"), PeopleService.NameKey("Ayse"));

    [Fact]
    public void Altmis_karakterle_sinirlar() =>
        Assert.Equal(60, PeopleService.CleanName(new string('x', 100))!.Length);
}

public class ImageIoTests
{
    [Theory]
    [InlineData("a.jpg", true)]
    [InlineData("a.JPEG", true)]
    [InlineData("a.webp", true)]
    [InlineData("a.png", true)]
    [InlineData("a.txt", false)]
    [InlineData("a.mp4", false)]
    [InlineData("a.heic", false)]
    public void IsImage(string name, bool expected) => Assert.Equal(expected, ImageIo.IsImage(name));

    [Fact]
    public void Turkce_karakterli_yoldaki_resmi_acar_ve_kucuk_resim_uretir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"kisialbumu-ğüşıöç-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "çiçek.png");
            using (var mat = new OpenCvSharp.Mat(300, 600, OpenCvSharp.MatType.CV_8UC3, OpenCvSharp.Scalar.All(128)))
            {
                OpenCvSharp.Cv2.ImEncode(".png", mat, out var bytes);
                File.WriteAllBytes(path, bytes);
            }

            using var img = ImageIo.Load(path);
            Assert.NotNull(img);
            Assert.Equal(600, img.Width);

            var thumb = ImageIo.Thumbnail(path, 120);
            Assert.NotNull(thumb);
            using var decoded = OpenCvSharp.Cv2.ImDecode(thumb, OpenCvSharp.ImreadModes.Color);
            Assert.Equal(120, decoded.Width);
            Assert.Equal(60, decoded.Height);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Bozuk_dosya_icin_null_doner()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bozuk-{Guid.NewGuid():N}.jpg");
        File.WriteAllText(path, "bu bir resim değil");
        try { Assert.Null(ImageIo.Load(path)); }
        finally { File.Delete(path); }
    }
}

public class JobRunnerTests
{
    [Fact]
    public async Task Ayni_anda_tek_is_calisir_ve_iptal_edilebilir()
    {
        var runner = new JobRunner(NullLogger<JobRunner>.Instance);
        var started = new TaskCompletionSource();

        Assert.True(runner.TryStart("a", "Uzun iş", async ctx =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, ctx.Token);
            return null;
        }, out _));
        await started.Task;

        Assert.False(runner.TryStart("b", "İkinci iş", _ => Task.FromResult<object?>(null), out var error));
        Assert.Contains("Uzun iş", error);

        runner.Cancel();
        await WaitUntil(() => !runner.IsBusy);
        Assert.True(runner.Current!.Cancelled);

        Assert.True(runner.TryStart("c", "Sonraki iş", _ => Task.FromResult<object?>(7), out _));
        await WaitUntil(() => !runner.IsBusy);
        Assert.Equal(7, runner.Current!.Result);
        Assert.Null(runner.Current.Error);
    }

    [Fact]
    public async Task Hata_mesaji_is_durumuna_yazilir()
    {
        var runner = new JobRunner(NullLogger<JobRunner>.Instance);
        runner.TryStart("x", "Bozuk iş", _ => throw new InvalidOperationException("olmadı"), out _);
        await WaitUntil(() => !runner.IsBusy);
        Assert.Equal("olmadı", runner.Current!.Error);
        Assert.NotNull(runner.Current.FinishedAt);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (int i = 0; i < 200 && !condition(); i++) await Task.Delay(25);
        Assert.True(condition());
    }
}
