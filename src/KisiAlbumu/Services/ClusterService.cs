using Dapper;
using KisiAlbumu.Data;
using KisiAlbumu.Faces;
using Microsoft.Data.Sqlite;

namespace KisiAlbumu.Services;

/// <summary>
/// Yüzleri kişilere ayırır:
///  1) Kullanıcının daha önce isim verdiği / onayladığı kişilere benzeyen yüzler o kişiye atanır.
///  2) Kalanlar birbirine benzerliklerine göre "İsimsiz" gruplara toplanır.
/// Kullanıcının onayladığı yüzlere (confirmed=1) hiç dokunulmaz.
/// </summary>
public sealed class ClusterService(Db db, SettingsService settings)
{
    // Benzerlik eşikleri (bilinen kişiye atama, gruba katma, grupları birleştirme) seçili tanıma
    // modeline özeldir; bkz. Recognizers. Her modelin "aynı kişi" ölçeği farklıdır.

    public const int MaxRefsPerPerson = 60;

    private sealed class Cluster(int dims)
    {
        public float[] Sum = new float[dims];
        public float[] Centroid = new float[dims];
        public List<int> Members = [];

        public void Recompute()
        {
            Centroid = VectorMath.Normalize((float[])Sum.Clone());
        }
    }

    public object Recluster()
    {
        using var conn = db.Open();
        using var tx = conn.BeginTransaction();

        var rec = settings.Recognizer;
        var m = rec.Id;
        int dims = rec.Dimensions;

        // Yalnızca seçili modelin yüz izleri karşılaştırılır. Başka bir modelle üretilmiş (henüz yeniden
        // hesaplanmamış) yüzler olduğu gibi bırakılır.
        conn.Execute("UPDATE faces SET person_id = NULL WHERE confirmed = 0 AND model = @m", new { m }, tx);
        DeleteEmptyUnnamed(conn, tx);

        var refsByPerson = conn.Query<(long PersonId, byte[] Embedding)>(
                "SELECT person_id, embedding FROM person_refs WHERE model = @m", new { m }, tx)
            .GroupBy(r => r.PersonId)
            .Select(g => (PersonId: g.Key, Refs: g.Select(r => EmbeddingBlob.FromBytes(r.Embedding)).ToArray()))
            .ToList();

        var faces = conn.Query<(long Id, byte[] Embedding, double Score)>(
                "SELECT id, embedding, score FROM faces WHERE confirmed = 0 AND model = @m", new { m }, tx)
            .Select(f => (f.Id, Emb: EmbeddingBlob.FromBytes(f.Embedding), f.Score))
            .ToList();

        var assignments = new List<(long FaceId, long PersonId)>();
        var unmatched = new List<int>();

        // 1) Bilinen kişilerle eşleştir: kişinin en benzer 3 referansının ortalaması.
        var sims = new List<float>();
        for (int i = 0; i < faces.Count; i++)
        {
            long bestPerson = 0;
            float best = float.MinValue;
            foreach (var (personId, refs) in refsByPerson)
            {
                sims.Clear();
                foreach (var r in refs) sims.Add(VectorMath.Dot(faces[i].Emb, r));
                sims.Sort((a, b) => b.CompareTo(a));
                var k = Math.Min(3, sims.Count);
                float s = 0;
                for (int j = 0; j < k; j++) s += sims[j];
                s /= k;
                if (s > best) { best = s; bestPerson = personId; }
            }
            if (bestPerson != 0 && best >= rec.MatchThreshold) assignments.Add((faces[i].Id, bestPerson));
            else unmatched.Add(i);
        }

        // 2) Kalanları grupla (açgözlü merkez kümeleme + bir düzeltme turu + birleştirme).
        var clusters = new List<Cluster>();
        foreach (var i in unmatched.OrderByDescending(i => faces[i].Score))
        {
            var emb = faces[i].Emb;
            Cluster? target = null;
            float best = rec.ClusterThreshold;
            foreach (var c in clusters)
            {
                var s = VectorMath.Dot(c.Centroid, emb);
                if (s >= best) { best = s; target = c; }
            }
            if (target is null) { target = new Cluster(dims); clusters.Add(target); }
            target.Members.Add(i);
            VectorMath.AddTo(target.Sum, emb);
            target.Recompute();
        }

        // Düzeltme: her yüzü, nihai merkezler içinden en yakın olana taşı.
        if (clusters.Count > 1)
        {
            var centroids = clusters.Select(c => c.Centroid).ToArray();
            foreach (var c in clusters) { c.Members.Clear(); c.Sum = new float[dims]; }
            foreach (var i in unmatched)
            {
                int bestIdx = 0;
                float best = float.MinValue;
                for (int c = 0; c < centroids.Length; c++)
                {
                    var s = VectorMath.Dot(centroids[c], faces[i].Emb);
                    if (s > best) { best = s; bestIdx = c; }
                }
                clusters[bestIdx].Members.Add(i);
                VectorMath.AddTo(clusters[bestIdx].Sum, faces[i].Emb);
            }
            clusters.RemoveAll(c => c.Members.Count == 0);
            foreach (var c in clusters) c.Recompute();
        }

        // Birleştirme: çok benzeyen grupları birleştir.
        bool merged = true;
        while (merged && clusters.Count > 1)
        {
            merged = false;
            for (int a = 0; a < clusters.Count && !merged; a++)
            for (int b = a + 1; b < clusters.Count && !merged; b++)
            {
                if (VectorMath.Dot(clusters[a].Centroid, clusters[b].Centroid) < rec.MergeThreshold) continue;
                clusters[a].Members.AddRange(clusters[b].Members);
                VectorMath.AddTo(clusters[a].Sum, clusters[b].Sum);
                clusters[a].Recompute();
                clusters.RemoveAt(b);
                merged = true;
            }
        }

        var now = DateTime.Now.ToString("s");
        foreach (var c in clusters)
        {
            var personId = conn.ExecuteScalar<long>(
                "INSERT INTO people(name, hidden, created_at) VALUES (NULL, 0, @now) RETURNING id",
                new { now }, tx);
            foreach (var i in c.Members) assignments.Add((faces[i].Id, personId));
        }

        conn.Execute("UPDATE faces SET person_id = @PersonId WHERE id = @FaceId",
            assignments.Select(a => new { a.FaceId, a.PersonId }), tx);

        tx.Commit();
        return new
        {
            faces = faces.Count,
            matchedKnown = faces.Count - unmatched.Count,
            newGroups = clusters.Count,
        };
    }

    public static void DeleteEmptyUnnamed(SqliteConnection conn, SqliteTransaction tx) =>
        conn.Execute("""
            DELETE FROM people
            WHERE name IS NULL
              AND NOT EXISTS (SELECT 1 FROM faces f WHERE f.person_id = people.id)
            """, transaction: tx);
}
