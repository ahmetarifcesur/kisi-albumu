using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace KisiAlbumu.Tests.Api;

/// <summary>
/// Uygulamanın kendisi (Program.cs) bellekte çalıştırılır. Veriler TestEnvironment'taki
/// geçici klasöre yazılır; kullanıcının gerçek verisine dokunulmaz.
/// </summary>
public sealed class ApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _app;

    public ApiTests(WebApplicationFactory<Program> app) => _app = app;

    /// <summary>Arayüzün yaptığı gibi özel başlıkla istek gönderen istemci.</summary>
    private HttpClient Client()
    {
        var c = _app.CreateClient();
        c.DefaultRequestHeaders.Add("X-Kisi-Albumu", "1");
        return c;
    }

    [Fact]
    public async Task Arayuz_sunulur()
    {
        var html = await _app.CreateClient().GetStringAsync("/");
        Assert.Contains("Kişi Albümü", html);
        Assert.Contains("app.js", html);
    }

    [Fact]
    public async Task Durum_ucu_modellerin_eksik_oldugunu_bildirir()
    {
        var s = await _app.CreateClient().GetFromJsonAsync<JsonElement>("/api/status");
        Assert.False(s.GetProperty("modelsReady").GetBoolean());
        Assert.Equal(2, s.GetProperty("models").GetArrayLength());
        Assert.StartsWith(Support.TestEnvironment.DataDir, s.GetProperty("dataDir").GetString());
    }

    [Fact]
    public async Task Ozel_baslik_olmadan_degisiklik_istegi_reddedilir()
    {
        // Başka bir web sitesinin tarayıcı üzerinden göndereceği istek bu başlığı taşıyamaz.
        var raw = _app.CreateClient();
        var r = await raw.PostAsJsonAsync("/api/recluster", new { });
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);

        var ok = await Client().PostAsJsonAsync("/api/recluster", new { });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [Fact]
    public async Task Localhost_disindaki_host_adi_reddedilir()
    {
        // DNS rebinding: kötü niyetli bir alan adı 127.0.0.1'e yönlendirilse bile cevap verilmez.
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/status");
        req.Headers.Host = "kotu-site.example";
        var r = await _app.CreateClient().SendAsync(req);
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
    }

    [Fact]
    public async Task Modeller_yokken_tarama_baslamaz()
    {
        var r = await Client().PostAsJsonAsync("/api/scan", new { path = Path.GetTempPath(), recursive = false });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        var body = await r.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("model", body.GetProperty("error").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Olmayan_kayitlar_404_doner()
    {
        var c = Client();
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/folders/999999")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/people/999999")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/photos/999999")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/faces/999999/thumb")).StatusCode);
    }

    [Fact]
    public async Task Yedek_ucu_isi_baslatir_ve_sonucu_listeler()
    {
        var src = Path.Combine(Path.GetTempPath(), $"kisialbumu-api-{Guid.NewGuid():N}");
        var dst = src + "-yedek";
        Directory.CreateDirectory(src);
        File.WriteAllText(Path.Combine(src, "a.txt"), "merhaba");
        try
        {
            var c = Client();
            var start = await c.PostAsJsonAsync("/api/backups", new { source = src, target = dst, kind = "zip" });
            Assert.Equal(HttpStatusCode.Accepted, start.StatusCode);

            JsonElement job;
            var tries = 0;
            do
            {
                await Task.Delay(50);
                job = await c.GetFromJsonAsync<JsonElement>("/api/job");
            } while (job.GetProperty("running").GetBoolean() && ++tries < 200);

            Assert.Equal(JsonValueKind.Null, job.GetProperty("error").ValueKind);
            Assert.True(job.GetProperty("result").GetProperty("verified").GetBoolean());

            var list = await c.GetFromJsonAsync<JsonElement>("/api/backups");
            Assert.Contains(list.EnumerateArray(), b => b.GetProperty("source").GetString() == src);
        }
        finally
        {
            Directory.Delete(src, recursive: true);
            if (Directory.Exists(dst)) Directory.Delete(dst, recursive: true);
        }
    }

    [Fact]
    public async Task Durum_iki_tanima_modelini_listeler_ve_indirilmemis_modele_gecilemez()
    {
        var s = await _app.CreateClient().GetFromJsonAsync<JsonElement>("/api/status");
        var ids = s.GetProperty("recognizers").EnumerateArray().Select(r => r.GetProperty("id").GetString()).ToList();
        Assert.Equal(["sface", "arcface"], ids);
        Assert.Equal("sface", s.GetProperty("recognizer").GetString());

        var r = await Client().PostAsJsonAsync("/api/recognizer", new { recognizer = "arcface" });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("indir", (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        var unknown = await Client().PostAsJsonAsync("/api/recognizer", new { recognizer = "yok" });
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    [Fact]
    public async Task Bos_klasor_yolu_ile_tarama_reddedilir()
    {
        var r = await Client().PostAsJsonAsync("/api/scan", new { path = "", recursive = true });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }
}
