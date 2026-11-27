using System.Collections.Concurrent;
using Dapper;
using KisiAlbumu.Data;
using KisiAlbumu.Faces;
using KisiAlbumu.Jobs;
using Microsoft.Data.Sqlite;
using OpenCvSharp;

namespace KisiAlbumu.Services;

public sealed class FolderInfo
{
    public long Id { get; set; }
    public string Path { get; set; } = "";
    public bool Recursive { get; set; }
    public string? LastScanAt { get; set; }
    public int PhotoCount { get; set; }
    public int FaceCount { get; set; }
    public int NoFaceCount { get; set; }
    public int ErrorCount { get; set; }
    public bool Exists => Directory.Exists(Path);
}

/// <summary>
/// Klasördeki resimleri tarar. Daha önce taranmış ve değişmemiş dosyaları atlar (hızlı yeniden tarama),
/// silinmiş dosyaların kayıtlarını temizler, yeni/değişmiş dosyalarda yüz bulur.
/// </summary>
public sealed class ScanService(Db db, ClusterService cluster, SettingsService settings)
{
    private sealed record WorkItem(string Path, long Size, long Mtime);

    public List<FolderInfo> Folders()
    {
        using var conn = db.Open();
        return conn.Query<FolderInfo>("""
            SELECT fo.id, fo.path, fo.recursive, fo.last_scan_at,
                   (SELECT COUNT(*) FROM photos p WHERE p.folder_id = fo.id) AS photo_count,
                   (SELECT COUNT(*) FROM faces f JOIN photos p ON p.id = f.photo_id WHERE p.folder_id = fo.id) AS face_count,
                   (SELECT COUNT(*) FROM photos p WHERE p.folder_id = fo.id AND p.face_count = 0 AND p.error IS NULL) AS no_face_count,
                   (SELECT COUNT(*) FROM photos p WHERE p.folder_id = fo.id AND p.error IS NOT NULL) AS error_count
            FROM folders fo
            ORDER BY fo.last_scan_at DESC
            """).ToList();
    }

    public FolderInfo? Folder(long id) => Folders().FirstOrDefault(f => f.Id == id);

    public void RemoveFolder(long id)
    {
        using var conn = db.Open();
        var photoIds = conn.Query<long>("SELECT id FROM photos WHERE folder_id = @id", new { id }).ToList();
        using var tx = conn.BeginTransaction();
        DeletePhotos(conn, tx, photoIds);
        conn.Execute("DELETE FROM folders WHERE id = @id", new { id }, tx);
        ClusterService.DeleteEmptyUnnamed(conn, tx);
        tx.Commit();
    }

    public async Task<object?> RunAsync(string rawFolder, bool recursive, JobContext ctx)
    {
        var folder = FileOps.NormalizeDir(rawFolder);
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException($"Klasör bulunamadı: {folder}");

        using var conn = db.Open();
        conn.Execute("""
            INSERT INTO folders(path, recursive) VALUES (@folder, @recursive)
            ON CONFLICT(path) DO UPDATE SET recursive = excluded.recursive
            """, new { folder, recursive = recursive ? 1 : 0 });
        var folderId = conn.ExecuteScalar<long>("SELECT id FROM folders WHERE path = @folder", new { folder });

        ctx.Message("Dosyalar listeleniyor…");
        var files = Directory.EnumerateFiles(folder, "*", new EnumerationOptions
            {
                RecurseSubdirectories = recursive,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
            })
            .Where(ImageIo.IsImage)
            .ToList();

        var existing = conn.Query<(long Id, string Path, long Size, long Mtime)>(
                "SELECT id, path, size, mtime FROM photos WHERE folder_id = @folderId", new { folderId })
            .ToDictionary(p => p.Path, StringComparer.OrdinalIgnoreCase);

        var found = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
        var toDelete = existing.Values.Where(p => !found.Contains(p.Path)).Select(p => p.Id).ToList();
        int removed = toDelete.Count, updated = 0, unchanged = 0;

        var todo = new List<WorkItem>();
        foreach (var path in files)
        {
            var fi = new FileInfo(path);
            var item = new WorkItem(path, fi.Length, fi.LastWriteTimeUtc.Ticks);
            if (existing.TryGetValue(path, out var old))
            {
                if (old.Size == item.Size && old.Mtime == item.Mtime) { unchanged++; continue; }
                toDelete.Add(old.Id);
                updated++;
            }
            todo.Add(item);
        }

        using (var tx = conn.BeginTransaction())
        {
            DeletePhotos(conn, tx, toDelete);
            tx.Commit();
        }

        int processed = 0, faceTotal = 0, errors = 0;
        string? firstError = null;
        ctx.Report(0, todo.Count, todo.Count == 0 ? "Yeni ya da değişmiş resim yok." : "Yüzler aranıyor…");

        if (todo.Count > 0)
        {
            Cv2.SetNumThreads(1); // paralelliği dosya düzeyinde yapıyoruz
            var queue = new ConcurrentQueue<WorkItem>(todo);
            var writeLock = new Lock();
            var rec = settings.Recognizer;
            int workers = Math.Clamp(Environment.ProcessorCount / 2, 1, rec.MaxWorkers);
            workers = Math.Min(workers, todo.Count);

            var tasks = Enumerable.Range(0, workers).Select(_ => Task.Factory.StartNew(() =>
            {
                using var engine = new FaceEngine(rec);
                while (!ctx.Token.IsCancellationRequested && queue.TryDequeue(out var item))
                {
                    List<DetectedFace> faces = [];
                    int w = 0, h = 0;
                    string? error = null;
                    try
                    {
                        using var img = ImageIo.Load(item.Path);
                        if (img is null) error = "Resim çözülemedi (desteklenmeyen ya da bozuk dosya).";
                        else
                        {
                            w = img.Width; h = img.Height;
                            faces = engine.Analyze(img);
                        }
                    }
                    catch (Exception ex) { error = ex.Message; }

                    lock (writeLock)
                    {
                        SavePhoto(conn, folderId, item, w, h, faces, error, rec.Id);
                        processed++;
                        faceTotal += faces.Count;
                        if (error is not null) { errors++; firstError ??= $"{Path.GetFileName(item.Path)}: {error}"; }
                        ctx.Report(processed, todo.Count, Path.GetFileName(item.Path));
                    }
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();

            await Task.WhenAll(tasks);
        }

        ctx.Message("Yüzler kişilere ayrılıyor…");
        var clusterResult = cluster.Recluster();
        conn.Execute("UPDATE folders SET last_scan_at = @now WHERE id = @folderId",
            new { now = DateTime.Now.ToString("s"), folderId });
        ctx.Token.ThrowIfCancellationRequested();

        return new
        {
            folderId,
            folder,
            found = files.Count,
            added = todo.Count - updated,
            updated,
            removed,
            unchanged,
            processed,
            faces = faceTotal,
            errors,
            firstError,
            cluster = clusterResult,
        };
    }

    /// <summary>Seçili modelle üretilmemiş yüz sayısı (model değiştirildikten sonra yeniden hesaplanacaklar).</summary>
    public int StaleFaceCount()
    {
        using var conn = db.Open();
        return conn.ExecuteScalar<int>("SELECT COUNT(*) FROM faces WHERE model <> @Id", settings.Recognizer);
    }

    /// <summary>
    /// Tanıma modeli değiştiğinde var olan yüzlerin izlerini yeni modelle yeniden hesaplar. Yüz kayıtları
    /// (ve dolayısıyla isimler, onaylar, "bu kişi değil" kararları) AYNEN korunur; yalnızca iz değişir.
    /// Her fotoğrafta yüzler yeniden bulunur ve kayıtlı yüzlerle kutu örtüşmesine (IoU) göre eşleştirilir.
    /// </summary>
    public async Task<object?> ReembedAsync(JobContext ctx)
    {
        var rec = settings.Recognizer;
        if (!ModelManager.IsReady(rec)) throw new InvalidOperationException($"{rec.Title} modeli henüz indirilmedi.");
        using var conn = db.Open();

        var photos = conn.Query<(long Id, string Path)>("""
            SELECT DISTINCT p.id, p.path FROM photos p JOIN faces f ON f.photo_id = p.id WHERE f.model <> @Id
            """, rec).ToList();
        var stored = conn.Query<(long Id, long PhotoId, double X, double Y, double W, double H)>(
                "SELECT id, photo_id, x, y, w, h FROM faces WHERE model <> @Id", rec)
            .GroupBy(f => f.PhotoId).ToDictionary(g => g.Key, g => g.ToList());

        int done = 0, updated = 0, missing = 0;
        ctx.Report(0, photos.Count, $"Yüzler {rec.Title} ile yeniden hesaplanıyor…");
        Cv2.SetNumThreads(1);
        var queue = new ConcurrentQueue<(long Id, string Path)>(photos);
        var writeLock = new Lock();
        int workers = Math.Min(Math.Clamp(Environment.ProcessorCount / 2, 1, rec.MaxWorkers), Math.Max(1, photos.Count));

        var tasks = Enumerable.Range(0, workers).Select(_ => Task.Factory.StartNew(() =>
        {
            using var engine = new FaceEngine(rec);
            while (!ctx.Token.IsCancellationRequested && queue.TryDequeue(out var photo))
            {
                List<DetectedFace> found = [];
                try
                {
                    using var img = File.Exists(photo.Path) ? ImageIo.Load(photo.Path) : null;
                    if (img is not null) found = engine.Analyze(img, withThumbs: false);
                }
                catch { /* okunamayan fotoğrafın yüzleri eski izleriyle kalır */ }

                lock (writeLock)
                {
                    using var tx = conn.BeginTransaction();
                    foreach (var face in stored[photo.Id])
                    {
                        var best = found.Select(d => (d, iou: IoU(face.X, face.Y, face.W, face.H, d)))
                            .OrderByDescending(t => t.iou).FirstOrDefault();
                        if (best.d is null || best.iou < 0.5) { missing++; continue; }
                        conn.Execute("UPDATE faces SET embedding = @emb, model = @m WHERE id = @id",
                            new { emb = EmbeddingBlob.ToBytes(best.d.Embedding), m = rec.Id, id = face.Id }, tx);
                        updated++;
                    }
                    tx.Commit();
                    ctx.Report(++done, photos.Count, Path.GetFileName(photo.Path));
                }
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        await Task.WhenAll(tasks);

        // Referans izlerini yeni modele taşı: kaynak yüzü hâlâ duruyorsa onun yeni izini al,
        // duramıyorsa (fotoğraf silinmiş) eski izi bırak; sonra onaylı yüzlerden boşlukları doldur.
        ctx.Message("Kişilerin referansları güncelleniyor…");
        using (var tx = conn.BeginTransaction())
        {
            conn.Execute("""
                UPDATE person_refs
                SET embedding = (SELECT f.embedding FROM faces f WHERE f.id = person_refs.source_face_id),
                    model = @Id
                WHERE model <> @Id
                  AND EXISTS (SELECT 1 FROM faces f WHERE f.id = person_refs.source_face_id AND f.model = @Id)
                """, rec, tx);
            var dropped = conn.Execute("DELETE FROM person_refs WHERE model <> @Id", rec, tx);
            foreach (var personId in conn.Query<long>(
                         "SELECT DISTINCT person_id FROM faces WHERE confirmed = 1 AND person_id IS NOT NULL", transaction: tx).ToList())
            {
                var faceIds = conn.Query<long>(
                    "SELECT id FROM faces WHERE person_id = @personId AND confirmed = 1 AND model = @m",
                    new { personId, m = rec.Id }, tx).ToArray();
                PeopleService.AddRefs(conn, tx, personId, faceIds);
            }
            tx.Commit();
            ctx.Message($"{dropped} eski referans kaldırıldı.");
        }

        ctx.Message("Yüzler yeniden gruplanıyor…");
        var clusterResult = cluster.Recluster();
        ctx.Token.ThrowIfCancellationRequested();
        return new { model = rec.Title, photos = photos.Count, updated, missing, cluster = clusterResult };
    }

    private static double IoU(double x, double y, double w, double h, DetectedFace d)
    {
        double ix = Math.Max(0, Math.Min(x + w, d.X + d.W) - Math.Max(x, d.X));
        double iy = Math.Max(0, Math.Min(y + h, d.Y + d.H) - Math.Max(y, d.Y));
        double inter = ix * iy;
        double union = w * h + d.W * d.H - inter;
        return union <= 0 ? 0 : inter / union;
    }

    private static void SavePhoto(SqliteConnection conn, long folderId, WorkItem item, int w, int h,
        List<DetectedFace> faces, string? error, string model)
    {
        using var tx = conn.BeginTransaction();
        var photoId = conn.ExecuteScalar<long>("""
            INSERT INTO photos(folder_id, path, size, mtime, width, height, face_count, error)
            VALUES (@folderId, @Path, @Size, @Mtime, @w, @h, @count, @error)
            RETURNING id
            """, new { folderId, item.Path, item.Size, item.Mtime, w, h, count = faces.Count, error }, tx);

        foreach (var f in faces)
        {
            var faceId = conn.ExecuteScalar<long>("""
                INSERT INTO faces(photo_id, x, y, w, h, score, embedding, model)
                VALUES (@photoId, @X, @Y, @W, @H, @Score, @emb, @model)
                RETURNING id
                """, new { photoId, f.X, f.Y, f.W, f.H, f.Score, emb = EmbeddingBlob.ToBytes(f.Embedding), model }, tx);
            if (f.ThumbJpeg.Length > 0) File.WriteAllBytes(AppPaths.FaceThumb(faceId), f.ThumbJpeg);
        }
        tx.Commit();
    }

    private static void DeletePhotos(SqliteConnection conn, SqliteTransaction tx, List<long> photoIds)
    {
        foreach (var chunk in photoIds.Chunk(500))
        {
            var faceIds = conn.Query<long>("SELECT id FROM faces WHERE photo_id IN @chunk", new { chunk }, tx);
            foreach (var id in faceIds) TryDelete(AppPaths.FaceThumb(id));
            foreach (var id in chunk) TryDelete(AppPaths.PhotoThumb(id));
            conn.Execute("DELETE FROM photos WHERE id IN @chunk", new { chunk }, tx);
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { /* küçük resim zaten yoksa sorun değil */ }
    }
}
