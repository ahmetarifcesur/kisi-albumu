using Dapper;
using KisiAlbumu.Data;
using KisiAlbumu.Faces;
using KisiAlbumu.Jobs;
using KisiAlbumu.Services;
using Microsoft.Data.Sqlite;

namespace KisiAlbumu.Tests.Support;

/// <summary>
/// Her test için ayrı bir geçici klasör ve boş bir veritabanı. Servisler gerçek SQLite ile çalışır.
/// Yüz tanıma modeli gerekmesin diye yüz izleri (embedding) yapay olarak üretilir:
/// aynı "kişinin" yüzleri ortak bir taban vektörün gürültülü kopyalarıdır.
/// </summary>
public sealed class TestStore : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), $"kisialbumu-t-{Guid.NewGuid():N}");
    public Db Db { get; }
    public SettingsService Settings { get; }
    public ClusterService Cluster { get; }
    public PeopleService People { get; }
    public ScanService Scans { get; }
    public BackupService Backups { get; }
    public OrganizeService Organizer { get; }

    private readonly Random _rng = new(42);

    public TestStore()
    {
        Directory.CreateDirectory(Root);
        Db = new Db(Path.Combine(Root, "test.db"));
        Db.Init();
        Settings = new SettingsService(Db);
        Cluster = new ClusterService(Db, Settings);
        People = new PeopleService(Db, Cluster, Settings);
        Scans = new ScanService(Db, Cluster, Settings);
        Backups = new BackupService(Db);
        Organizer = new OrganizeService(Db, Scans, Backups);
    }

    public SqliteConnection Open() => Db.Open();

    // ---------- yapay yüz izleri ----------

    public float[] RandomUnit(int dims = 128)
    {
        var v = new float[dims];
        for (int i = 0; i < v.Length; i++)
        {
            // Box-Muller ile normal dağılım: her yöne eşit olasılıklı rastgele bir yön.
            double u1 = 1 - _rng.NextDouble(), u2 = _rng.NextDouble();
            v[i] = (float)(Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2));
        }
        return VectorMath.Normalize(v);
    }

    /// <summary>Taban vektöre gürültü ekler. 0.6 gürültüde aynı kişinin iki yüzü ~0.7 benzer çıkar.</summary>
    public float[] Variant(float[] identity, float noise = 0.6f)
    {
        var r = RandomUnit(identity.Length);
        var v = new float[identity.Length];
        for (int i = 0; i < v.Length; i++) v[i] = identity[i] + noise * r[i];
        return VectorMath.Normalize(v);
    }

    // ---------- kayıt ekleme ----------

    public long AddFolder(string path)
    {
        Directory.CreateDirectory(path);
        using var c = Open();
        return c.ExecuteScalar<long>("INSERT INTO folders(path, recursive) VALUES (@path, 1) RETURNING id", new { path });
    }

    /// <summary>Diskte gerçek bir dosya oluşturur ve kaydını ekler.</summary>
    public long AddPhoto(long folderId, string path, int faceCount = 0, string content = "foto")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, $"{content}:{Path.GetFileName(path)}");
        var fi = new FileInfo(path);
        using var c = Open();
        return c.ExecuteScalar<long>("""
            INSERT INTO photos(folder_id, path, size, mtime, width, height, face_count)
            VALUES (@folderId, @path, @size, @mtime, 1000, 800, @faceCount) RETURNING id
            """, new { folderId, path, size = fi.Length, mtime = fi.LastWriteTimeUtc.Ticks, faceCount });
    }

    /// <param name="model">Yüz izinin modeli; verilmezse boyuttan anlaşılır (512 → arcface, aksi halde sface).</param>
    public long AddFace(long photoId, float[] embedding, long? personId = null, bool confirmed = false, float w = 100,
        string? model = null)
    {
        model ??= embedding.Length == 512 ? "arcface" : "sface";
        using var c = Open();
        c.Execute("UPDATE photos SET face_count = face_count + 1 WHERE id = @photoId AND face_count = 0", new { photoId });
        return c.ExecuteScalar<long>("""
            INSERT INTO faces(photo_id, x, y, w, h, score, embedding, person_id, confirmed, model)
            VALUES (@photoId, 10, 10, @w, @w, 0.95, @emb, @personId, @confirmed, @model) RETURNING id
            """, new { photoId, w, emb = EmbeddingBlob.ToBytes(embedding), personId, confirmed = confirmed ? 1 : 0, model });
    }

    public long AddPerson(string? name, bool hidden = false)
    {
        using var c = Open();
        return c.ExecuteScalar<long>(
            "INSERT INTO people(name, hidden, created_at) VALUES (@name, @hidden, '2026-01-01') RETURNING id",
            new { name, hidden = hidden ? 1 : 0 });
    }

    // ---------- sorgular ----------

    public long? PersonOf(long faceId)
    {
        using var c = Open();
        return c.ExecuteScalar<long?>("SELECT person_id FROM faces WHERE id = @faceId", new { faceId });
    }

    public bool IsConfirmed(long faceId)
    {
        using var c = Open();
        return c.ExecuteScalar<long>("SELECT confirmed FROM faces WHERE id = @faceId", new { faceId }) == 1;
    }

    public int Count(string sql, object? args = null)
    {
        using var c = Open();
        return c.ExecuteScalar<int>(sql, args);
    }

    public string PhotoPath(long photoId)
    {
        using var c = Open();
        return c.ExecuteScalar<string>("SELECT path FROM photos WHERE id = @photoId", new { photoId })!;
    }

    // ---------- işler ----------

    public static JobContext Job(CancellationToken token = default) =>
        new(new JobState { Id = 1, Kind = "test", Title = "test" }, token);

    /// <summary>Servislerin döndürdüğü anonim nesnelerden alan okumak için.</summary>
    public static T Field<T>(object result, string name) =>
        (T)result.GetType().GetProperty(name)!.GetValue(result)!;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools(); // havuzdaki bağlantılar dosyayı kilitlemesin
        try { Directory.Delete(Root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
