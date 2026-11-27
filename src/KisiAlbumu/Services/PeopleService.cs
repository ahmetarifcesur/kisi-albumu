using System.Text.RegularExpressions;
using Dapper;
using KisiAlbumu.Data;
using KisiAlbumu.Faces;
using Microsoft.Data.Sqlite;

namespace KisiAlbumu.Services;

public sealed class PersonSummary
{
    public long Id { get; set; }
    public string? Name { get; set; }
    public bool Hidden { get; set; }
    public int FaceCount { get; set; }
    public int PhotoCount { get; set; }
    public int ConfirmedCount { get; set; }
    public long? CoverFaceId { get; set; }
}

public sealed class FaceItem
{
    public long Id { get; set; }
    public long PhotoId { get; set; }
    public bool Confirmed { get; set; }
    public string Path { get; set; } = "";
    public string FileName => System.IO.Path.GetFileName(Path);
    public float Similarity { get; set; }
}

/// <summary>Kişileri adlandırma, birleştirme, gizleme ve yüzleri kişiler arasında taşıma.</summary>
public sealed partial class PeopleService(Db db, ClusterService cluster, SettingsService settings)
{
    public List<PersonSummary> List(long? folderId)
    {
        using var conn = db.Open();
        return conn.Query<PersonSummary>("""
            SELECT p.id, p.name, p.hidden,
                   COUNT(f.id)                AS face_count,
                   COUNT(DISTINCT f.photo_id) AS photo_count,
                   SUM(f.confirmed)           AS confirmed_count,
                   (SELECT f2.id FROM faces f2 WHERE f2.person_id = p.id
                    ORDER BY f2.confirmed DESC, f2.score * f2.w DESC LIMIT 1) AS cover_face_id
            FROM people p
            JOIN faces f   ON f.person_id = p.id
            JOIN photos ph ON ph.id = f.photo_id
            WHERE (@folderId IS NULL OR ph.folder_id = @folderId)
            GROUP BY p.id
            ORDER BY p.name IS NULL, photo_count DESC, p.id
            """, new { folderId }).ToList();
    }

    /// <summary>İsim verilmiş tüm kişiler (başka klasörlerden bilinenler dahil).</summary>
    public List<PersonSummary> Named()
    {
        using var conn = db.Open();
        return conn.Query<PersonSummary>("""
            SELECT p.id, p.name, p.hidden, COUNT(f.id) AS face_count
            FROM people p LEFT JOIN faces f ON f.person_id = p.id
            WHERE p.name IS NOT NULL
            GROUP BY p.id ORDER BY p.name COLLATE NOCASE
            """).ToList();
    }

    public PersonSummary? Get(long id)
    {
        using var conn = db.Open();
        return conn.QuerySingleOrDefault<PersonSummary>("SELECT id, name, hidden FROM people WHERE id = @id", new { id });
    }

    /// <summary>Kişinin yüzleri; her yüzün kişinin ortalamasına benzerliğiyle (şüphelileri bulmak için).</summary>
    public List<FaceItem> Faces(long personId, long? folderId)
    {
        using var conn = db.Open();
        var rows = conn.Query<(long Id, long PhotoId, long Confirmed, string Path, byte[] Embedding, string Model)>("""
            SELECT f.id, f.photo_id, f.confirmed, ph.path, f.embedding, f.model
            FROM faces f JOIN photos ph ON ph.id = f.photo_id
            WHERE f.person_id = @personId AND (@folderId IS NULL OR ph.folder_id = @folderId)
            """, new { personId, folderId }).ToList();

        // Ortalama yalnızca seçili modelin izleriyle hesaplanır (farklı modellerin izleri karşılaştırılamaz).
        var rec = settings.Recognizer;
        var embs = rows.Select(r => r.Model == rec.Id ? EmbeddingBlob.FromBytes(r.Embedding) : null).ToList();
        var centroid = new float[rec.Dimensions];
        foreach (var e in embs) if (e is not null) VectorMath.AddTo(centroid, e);
        VectorMath.Normalize(centroid);

        return rows.Select((r, i) => new FaceItem
            {
                Id = r.Id, PhotoId = r.PhotoId, Confirmed = r.Confirmed == 1, Path = r.Path,
                Similarity = embs[i] is { } e ? MathF.Round(VectorMath.Dot(centroid, e), 3) : 0,
            })
            .OrderByDescending(f => f.Similarity)
            .ToList();
    }

    /// <summary>
    /// İsimleri büyük/küçük harf farkı gözetmeden karşılaştırmak için anahtar. SQLite'ın NOCASE'i yalnızca
    /// İngilizce harfleri tanır ("ELİF" ≠ "Elif"); burada İ/I/ı/i aynı sayılır, ç/Ç, ş/Ş… de eşleşir.
    /// </summary>
    public static string NameKey(string name) =>
        name.Replace('İ', 'i').Replace('I', 'i').Replace('ı', 'i').ToLowerInvariant();

    /// <summary>Aynı isimli (harf büyüklüğü farkıyla) başka bir kişi var mı?</summary>
    private static long? FindByName(SqliteConnection conn, SqliteTransaction tx, string name, long? exceptId = null)
    {
        var key = NameKey(name);
        return conn.Query<(long Id, string Name)>("SELECT id, name FROM people WHERE name IS NOT NULL", transaction: tx)
            .Where(p => p.Id != exceptId && NameKey(p.Name) == key)
            .Select(p => (long?)p.Id)
            .FirstOrDefault();
    }

    public static string? CleanName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var clean = Spaces().Replace(name.Trim(), " ");
        return clean.Length > 60 ? clean[..60] : clean;
    }

    /// <summary>
    /// Kişiye isim verir ve yüzlerini onaylar. Aynı isimde başka biri varsa ikisini birleştirir.
    /// </summary>
    public long Rename(long id, string? rawName)
    {
        var name = CleanName(rawName);
        using var conn = db.Open();
        using var tx = conn.BeginTransaction();

        if (name is not null)
        {
            if (FindByName(conn, tx, name, exceptId: id) is long other)
            {
                MergeCore(conn, tx, id, other);
                tx.Commit();
                return other;
            }
        }

        conn.Execute("UPDATE people SET name = @name WHERE id = @id", new { name, id }, tx);
        ConfirmAll(conn, tx, id);
        tx.Commit();
        return id;
    }

    public void SetHidden(long id, bool hidden)
    {
        using var conn = db.Open();
        using var tx = conn.BeginTransaction();
        conn.Execute("UPDATE people SET hidden = @hidden WHERE id = @id", new { hidden = hidden ? 1 : 0, id }, tx);
        ConfirmAll(conn, tx, id);
        tx.Commit();
    }

    public void Merge(long sourceId, long targetId)
    {
        if (sourceId == targetId) return;
        using var conn = db.Open();
        using var tx = conn.BeginTransaction();
        MergeCore(conn, tx, sourceId, targetId);
        tx.Commit();
    }

    private static void MergeCore(SqliteConnection conn, SqliteTransaction tx, long sourceId, long targetId)
    {
        conn.Execute("""
            UPDATE people SET name = COALESCE(people.name, (SELECT s.name FROM people s WHERE s.id = @sourceId))
            WHERE id = @targetId
            """, new { sourceId, targetId }, tx);
        conn.Execute("UPDATE faces SET person_id = @targetId WHERE person_id = @sourceId", new { sourceId, targetId }, tx);
        conn.Execute("UPDATE person_refs SET person_id = @targetId WHERE person_id = @sourceId", new { sourceId, targetId }, tx);
        conn.Execute("DELETE FROM people WHERE id = @sourceId", new { sourceId }, tx);
        ConfirmAll(conn, tx, targetId);
    }

    /// <summary>
    /// Seçili yüzleri başka bir kişiye taşır. targetId null ve newPerson false ise yüzler
    /// "kimseye ait değil" olarak işaretlenir (bir daha otomatik atanmaz).
    /// </summary>
    public long? AssignFaces(long[] faceIds, long? targetId, bool newPerson, string? newName)
    {
        if (faceIds.Length == 0) return targetId;
        using var conn = db.Open();
        using var tx = conn.BeginTransaction();

        conn.Execute("DELETE FROM person_refs WHERE source_face_id IN @faceIds", new { faceIds }, tx);

        if (newPerson)
        {
            var name = CleanName(newName);
            targetId = name is null ? null : FindByName(conn, tx, name);
            targetId ??= conn.ExecuteScalar<long>(
                "INSERT INTO people(name, hidden, created_at) VALUES (@name, 0, @now) RETURNING id",
                new { name, now = DateTime.Now.ToString("s") }, tx);
        }

        conn.Execute("UPDATE faces SET person_id = @targetId, confirmed = 1 WHERE id IN @faceIds",
            new { targetId, faceIds }, tx);
        if (targetId is long t) AddRefs(conn, tx, t, faceIds);

        ClusterService.DeleteEmptyUnnamed(conn, tx);
        tx.Commit();
        return targetId;
    }

    /// <summary>Kişiyi tamamen unutur; yüzleri yeniden otomatik gruplanır.</summary>
    public void Forget(long id)
    {
        using (var conn = db.Open())
        using (var tx = conn.BeginTransaction())
        {
            conn.Execute("UPDATE faces SET person_id = NULL, confirmed = 0 WHERE person_id = @id", new { id }, tx);
            conn.Execute("DELETE FROM people WHERE id = @id", new { id }, tx);
            tx.Commit();
        }
        cluster.Recluster();
    }

    private static void ConfirmAll(SqliteConnection conn, SqliteTransaction tx, long personId)
    {
        var faceIds = conn.Query<long>("SELECT id FROM faces WHERE person_id = @personId", new { personId }, tx).ToArray();
        conn.Execute("UPDATE faces SET confirmed = 1 WHERE person_id = @personId", new { personId }, tx);
        AddRefs(conn, tx, personId, faceIds);
    }

    /// <summary>Kişinin referans yüz izlerine ekler (kişi başı üst sınırla, en net yüzler önce).</summary>
    internal static void AddRefs(SqliteConnection conn, SqliteTransaction tx, long personId, long[] faceIds)
    {
        var have = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM person_refs WHERE person_id = @personId", new { personId }, tx);
        var room = ClusterService.MaxRefsPerPerson - have;
        if (room <= 0 || faceIds.Length == 0) return;

        foreach (var chunk in faceIds.Chunk(500))
        {
            if (room <= 0) break;
            var added = conn.Execute("""
                INSERT INTO person_refs(person_id, source_face_id, embedding, model)
                SELECT @personId, f.id, f.embedding, f.model FROM faces f
                WHERE f.id IN @chunk
                  AND NOT EXISTS (SELECT 1 FROM person_refs r WHERE r.source_face_id = f.id)
                ORDER BY f.score * f.w DESC
                LIMIT @room
                """, new { personId, chunk, room }, tx);
            room -= added;
        }
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
