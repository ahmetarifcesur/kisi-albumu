using System.Text.Json;
using Dapper;
using KisiAlbumu.Data;
using KisiAlbumu.Jobs;

namespace KisiAlbumu.Services;

public sealed class OrganizeOptions
{
    public long FolderId { get; set; }
    public string Target { get; set; } = "";
    /// <summary>"copy" (kopyala, orijinaller yerinde kalır) ya da "move" (taşı).</summary>
    public string Mode { get; set; } = "copy";
    /// <summary>Birden fazla kişinin olduğu fotoğraflar: "each" = her kişinin klasörüne, "group" = ortak klasöre.</summary>
    public string Multi { get; set; } = "each";
    public bool IncludeUnnamed { get; set; }
    public bool NoFaceFolder { get; set; } = true;
    public long[]? PersonIds { get; set; }
    public bool BackupFirst { get; set; }
    public string? BackupDir { get; set; }
}

public sealed class OperationInfo
{
    public long Id { get; set; }
    public long? FolderId { get; set; }
    public string Mode { get; set; } = "";
    public string Target { get; set; } = "";
    public string CreatedAt { get; set; } = "";
    public int FileCount { get; set; }
    public bool Undone { get; set; }
}

/// <summary>
/// Fotoğrafları içindeki kişilere göre klasörlere kopyalar/taşır. Her işlem bir kayıt dosyasına
/// yazılır ve "Geri al" ile tamamen geri döndürülebilir.
/// </summary>
public sealed class OrganizeService(Db db, ScanService scans, BackupService backups)
{
    public const string NoFaceFolderName = "Kişi Yok";
    public const string GroupFolderName = "Birden Fazla Kişi";

    private sealed record PlanItem(long PhotoId, string Path, string[] Folders);
    private sealed record LogEntry(string Op, string Src, string Dst, long Size);

    public string DefaultTarget(string folderPath)
    {
        var dir = new DirectoryInfo(folderPath);
        return dir.Parent is null
            ? Path.Combine(folderPath, "Kişilere Göre")
            : Path.Combine(dir.Parent.FullName, $"{dir.Name} - Kişilere Göre");
    }

    private List<PlanItem> BuildPlan(OrganizeOptions o)
    {
        using var conn = db.Open();
        var photos = conn.Query<(long Id, string Path, long FaceCount, string? Error)>(
            "SELECT id, path, face_count, error FROM photos WHERE folder_id = @FolderId ORDER BY path", o).ToList();

        var rows = conn.Query<(long PhotoId, long PersonId, string? Name, long Hidden, double Size)>("""
            SELECT f.photo_id, p.id, p.name, p.hidden, MAX(f.w) AS size
            FROM faces f
            JOIN people p  ON p.id = f.person_id
            JOIN photos ph ON ph.id = f.photo_id
            WHERE ph.folder_id = @FolderId
            GROUP BY f.photo_id, p.id
            """, o).ToList();

        var filter = o.PersonIds is { Length: > 0 } ? o.PersonIds.ToHashSet() : null;
        bool Qualifies((long PhotoId, long PersonId, string? Name, long Hidden, double Size) r) =>
            r.Hidden == 0 && (r.Name is not null || o.IncludeUnnamed) && (filter is null || filter.Contains(r.PersonId));

        // Kişi başına klasör adı; aynı ada düşen iki farklı kişi karışmasın diye numara eklenir.
        var folderNames = new Dictionary<long, string>();
        foreach (var g in rows.Where(Qualifies).GroupBy(r => r.PersonId).Select(g => g.First())
                     .GroupBy(r => FileOps.SafeFolderName(r.Name ?? $"İsimsiz Kişi {r.PersonId}"), StringComparer.OrdinalIgnoreCase))
        {
            var list = g.ToList();
            foreach (var r in list) folderNames[r.PersonId] = list.Count == 1 ? g.Key : $"{g.Key} ({r.PersonId})";
        }

        var byPhoto = rows.Where(Qualifies).GroupBy(r => r.PhotoId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.Size).Select(r => folderNames[r.PersonId]).ToArray());

        var plan = new List<PlanItem>();
        foreach (var p in photos)
        {
            if (byPhoto.TryGetValue(p.Id, out var folders))
            {
                if (folders.Length > 1 && o.Multi == "group") folders = [GroupFolderName];
                plan.Add(new PlanItem(p.Id, p.Path, folders));
            }
            else if (p.FaceCount == 0 && p.Error is null && o.NoFaceFolder && filter is null)
            {
                plan.Add(new PlanItem(p.Id, p.Path, [NoFaceFolderName]));
            }
        }
        return plan;
    }

    public object Preview(OrganizeOptions o)
    {
        var folder = scans.Folder(o.FolderId) ?? throw new InvalidOperationException("Önce klasörü tara.");
        var plan = BuildPlan(o);
        var target = string.IsNullOrWhiteSpace(o.Target) ? DefaultTarget(folder.Path) : FileOps.NormalizeDir(o.Target);
        var groups = plan.SelectMany(p => p.Folders).GroupBy(f => f)
            .Select(g => new { folder = g.Key, count = g.Count() })
            .OrderByDescending(g => g.count).ToList();

        var warnings = new List<string>();
        if (o.Mode == "copy" && FileOps.IsSameOrInside(target, folder.Path) && folder.Recursive)
            warnings.Add("Hedef, taranan klasörün içinde. Klasörü tekrar tararsan kopyalar da taranır ve kişiler iki kat görünür.");
        if (plan.Count == 0)
            warnings.Add("Düzenlenecek fotoğraf yok. Kişilere isim ver ya da \"İsimsiz grupları da dahil et\" seçeneğini aç.");

        return new
        {
            target,
            photos = plan.Count,
            totalPhotos = folder.PhotoCount,
            fileOps = plan.Sum(p => p.Folders.Length),
            unplaced = folder.PhotoCount - plan.Count,
            groups,
            warnings,
        };
    }

    public object Execute(OrganizeOptions o, JobContext ctx)
    {
        var folder = scans.Folder(o.FolderId) ?? throw new InvalidOperationException("Önce klasörü tara.");
        var target = string.IsNullOrWhiteSpace(o.Target) ? DefaultTarget(folder.Path) : FileOps.NormalizeDir(o.Target);
        bool move = o.Mode == "move";
        var plan = BuildPlan(o);
        if (plan.Count == 0) throw new InvalidOperationException("Düzenlenecek fotoğraf yok.");

        object? backup = null;
        if (o.BackupFirst)
        {
            ctx.Message("Önce yedek alınıyor…");
            backup = backups.Create(folder.Path, o.BackupDir, "zip", ctx);
            ctx.UseCount();
        }

        Directory.CreateDirectory(target);
        var log = new List<LogEntry>();
        int copied = 0, moved = 0, skipped = 0, errors = 0;
        string? firstError = null;
        using var conn = db.Open();

        // İşlem kaydı en başta açılır; iptal ya da hata olsa bile o ana kadar yapılanlar geri alınabilir.
        var now = DateTime.Now;
        var logPath = Path.Combine(AppPaths.Operations, $"{now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..8]}.json");
        SaveLog(log, logPath);
        var opId = conn.ExecuteScalar<long>("""
            INSERT INTO operations(folder_id, mode, target, created_at, file_count, log_path)
            VALUES (@FolderId, @mode, @target, @now, 0, @logPath) RETURNING id
            """, new { o.FolderId, mode = move ? "move" : "copy", target, now = now.ToString("s"), logPath });

        try
        {
            RunPlan();
        }
        finally
        {
            SaveLog(log, logPath);
            conn.Execute("UPDATE operations SET file_count = @count WHERE id = @opId", new { count = log.Count, opId });
        }

        return new { operationId = opId, target, copied, moved, skipped, errors, firstError, backup };

        void RunPlan()
        {
            for (int i = 0; i < plan.Count; i++)
            {
                ctx.Token.ThrowIfCancellationRequested();
                var item = plan[i];
                ctx.Report(i, plan.Count, Path.GetFileName(item.Path));
                var src = new FileInfo(item.Path);
                if (!src.Exists) { errors++; firstError ??= $"Bulunamadı: {item.Path}"; continue; }
    
                try
                {
                    // Taşıma modunda: önce diğer klasörlere kopyala, en son ilk (en büyük yüzlü) kişiye taşı.
                    var dirs = item.Folders.Select(f => Path.Combine(target, f)).ToArray();
                    var copyDirs = move ? dirs.Skip(1) : dirs;
                    foreach (var dir in copyDirs)
                    {
                        Directory.CreateDirectory(dir);
                        var (dst, already) = FileOps.Destination(dir, src);
                        if (already) { skipped++; continue; }
                        File.Copy(src.FullName, dst);
                        log.Add(new LogEntry("copy", src.FullName, dst, src.Length));
                        copied++;
                    }
                    if (move)
                    {
                        Directory.CreateDirectory(dirs[0]);
                        var (dst, already) = FileOps.Destination(dirs[0], src);
                        if (already) { skipped++; continue; }
                        File.Move(src.FullName, dst);
                        log.Add(new LogEntry("move", src.FullName, dst, src.Length));
                        conn.Execute("UPDATE photos SET path = @dst WHERE id = @id", new { dst, id = item.PhotoId });
                        moved++;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    errors++;
                    firstError ??= $"{src.Name}: {ex.Message}";
                }
                if (i % 50 == 49) SaveLog(log, logPath);
            }
        }
    }

    private static void SaveLog(List<LogEntry> log, string path) =>
        File.WriteAllText(path, JsonSerializer.Serialize(log));

    public List<OperationInfo> Operations(long? folderId)
    {
        using var conn = db.Open();
        return conn.Query<OperationInfo>(
            "SELECT * FROM operations WHERE (@folderId IS NULL OR folder_id = @folderId) ORDER BY id DESC LIMIT 30",
            new { folderId }).ToList();
    }

    public object Undo(long id, JobContext ctx)
    {
        using var conn = db.Open();
        var op = conn.QuerySingleOrDefault<(string LogPath, long Undone)>(
            "SELECT log_path, undone FROM operations WHERE id = @id", new { id });
        if (op.LogPath is null) throw new InvalidOperationException("İşlem bulunamadı.");
        if (op.Undone == 1) throw new InvalidOperationException("Bu işlem zaten geri alınmış.");

        var log = JsonSerializer.Deserialize<List<LogEntry>>(File.ReadAllText(op.LogPath)) ?? [];
        int removedCopies = 0, movedBack = 0, kept = 0;
        var touchedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = log.Count - 1; i >= 0; i--)
        {
            ctx.Token.ThrowIfCancellationRequested();
            var e = log[i];
            ctx.Report(log.Count - i, log.Count, Path.GetFileName(e.Dst));
            touchedDirs.Add(Path.GetDirectoryName(e.Dst)!);
            var dst = new FileInfo(e.Dst);
            if (!dst.Exists) { kept++; continue; }

            if (e.Op == "copy")
            {
                // Kopya sonradan değiştirildiyse silme — kullanıcının emeği olabilir.
                if (dst.Length == e.Size) { dst.Delete(); removedCopies++; } else kept++;
            }
            else if (e.Op == "move")
            {
                if (File.Exists(e.Src)) { kept++; continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(e.Src)!);
                File.Move(e.Dst, e.Src);
                conn.Execute("UPDATE photos SET path = @Src WHERE path = @Dst", e);
                movedBack++;
            }
        }

        // İşlemin oluşturduğu ve artık boş kalan klasörleri kaldır.
        var target = conn.ExecuteScalar<string>("SELECT target FROM operations WHERE id = @id", new { id });
        foreach (var dir in touchedDirs.OrderByDescending(d => d.Length))
            TryRemoveEmpty(dir);
        if (target is not null) TryRemoveEmpty(target);

        conn.Execute("UPDATE operations SET undone = 1 WHERE id = @id", new { id });
        return new { removedCopies, movedBack, kept };
    }

    private static void TryRemoveEmpty(string dir)
    {
        try
        {
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        }
        catch { /* boş değilse ya da kilitliyse kalsın */ }
    }
}
