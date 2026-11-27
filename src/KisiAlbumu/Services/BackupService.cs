using System.IO.Compression;
using Dapper;
using KisiAlbumu.Data;
using KisiAlbumu.Jobs;
using Microsoft.VisualBasic.FileIO;

namespace KisiAlbumu.Services;

public sealed class BackupInfo
{
    public long Id { get; set; }
    public string Source { get; set; } = "";
    public string Path { get; set; } = "";
    public string Kind { get; set; } = "zip";
    public int FileCount { get; set; }
    public long TotalBytes { get; set; }
    public string CreatedAt { get; set; } = "";
    public bool Verified { get; set; }
    public bool Exists => Kind == "zip" ? File.Exists(Path) : Directory.Exists(Path);
    public string Size => FileOps.FormatBytes(TotalBytes);
}

/// <summary>
/// Klasörün TAMAMINI (resim olsun olmasın bütün dosyalarıyla) ZIP ya da düz klasör kopyası olarak yedekler,
/// yedeği doğrular ve gerektiğinde boş bir klasöre geri yükler. Hiçbir dosyanın üzerine yazmaz.
/// </summary>
public sealed class BackupService(Db db)
{
    // Zaten sıkıştırılmış biçimler: ZIP'e tekrar sıkıştırmadan konur (çok daha hızlı, boyut aynı).
    private static readonly HashSet<string> Compressed = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jfif", ".png", ".webp", ".heic", ".heif", ".gif", ".mp4", ".mov", ".mkv",
        ".avi", ".3gp", ".m4v", ".mp3", ".m4a", ".aac", ".zip", ".rar", ".7z", ".gz",
    };

    public List<BackupInfo> List()
    {
        using var conn = db.Open();
        return conn.Query<BackupInfo>("SELECT * FROM backups ORDER BY id DESC").ToList();
    }

    public BackupInfo? Get(long id)
    {
        using var conn = db.Open();
        return conn.QuerySingleOrDefault<BackupInfo>("SELECT * FROM backups WHERE id = @id", new { id });
    }

    public object Create(string rawSource, string? rawTarget, string kind, JobContext ctx)
    {
        var source = FileOps.NormalizeDir(rawSource);
        if (!Directory.Exists(source)) throw new DirectoryNotFoundException($"Yedeklenecek klasör bulunamadı: {source}");
        var targetDir = FileOps.NormalizeDir(string.IsNullOrWhiteSpace(rawTarget) ? AppPaths.DefaultBackupDir : rawTarget);
        if (FileOps.IsSameOrInside(targetDir, source))
            throw new InvalidOperationException("Yedek, yedeklenen klasörün içine konamaz. Başka bir konum seç (tercihen başka bir disk).");
        kind = kind == "folder" ? "folder" : "zip";
        Directory.CreateDirectory(targetDir);

        ctx.Message("Dosyalar listeleniyor…");
        var files = FileOps.AllFiles(source).Select(f => new FileInfo(f)).ToList();
        long totalBytes = files.Sum(f => f.Length);

        var drive = new DriveInfo(Path.GetPathRoot(targetDir)!);
        if (drive.IsReady && drive.AvailableFreeSpace < totalBytes + 50_000_000)
            throw new IOException($"Hedef diskte yeterli yer yok. Gereken: {FileOps.FormatBytes(totalBytes)}, boş: {FileOps.FormatBytes(drive.AvailableFreeSpace)}");

        var baseName = FileOps.SafeFolderName(new DirectoryInfo(source).Name.TrimEnd(':', '\\'));
        var name = $"{baseName}_yedek_{DateTime.Now:yyyyMMdd_HHmmss}";
        var finalPath = Path.Combine(targetDir, kind == "zip" ? name + ".zip" : name);
        var partPath = finalPath + ".part";

        ctx.UseBytes();
        var failed = new List<string>();
        long doneBytes = 0;
        try
        {
            if (kind == "zip") WriteZip(source, files, partPath, ctx, failed, ref doneBytes, totalBytes);
            else CopyTree(source, files, partPath, ctx, failed, ref doneBytes, totalBytes);

            ctx.Message("Yedek doğrulanıyor…");
            var (count, bytes) = kind == "zip" ? MeasureZip(partPath) : MeasureDir(partPath);
            var expectedCount = files.Count - failed.Count;
            var expectedBytes = files.Where(f => !failed.Contains(f.FullName)).Sum(f => f.Length);
            bool verified = failed.Count == 0 && count == expectedCount && bytes == expectedBytes;

            if (kind == "zip") File.Move(partPath, finalPath);
            else Directory.Move(partPath, finalPath);

            using var conn = db.Open();
            var id = conn.ExecuteScalar<long>("""
                INSERT INTO backups(source, path, kind, file_count, total_bytes, created_at, verified)
                VALUES (@source, @finalPath, @kind, @count, @bytes, @now, @verified) RETURNING id
                """, new { source, finalPath, kind, count, bytes, now = DateTime.Now.ToString("s"), verified = verified ? 1 : 0 });

            return new
            {
                id, path = finalPath, files = count, size = FileOps.FormatBytes(bytes), verified,
                failed = failed.Take(20).ToList(), failedCount = failed.Count,
            };
        }
        catch
        {
            TryDeletePart(partPath, kind);
            throw;
        }
    }

    private static void WriteZip(string source, List<FileInfo> files, string zipPath, JobContext ctx,
        List<string> failed, ref long doneBytes, long totalBytes)
    {
        using var fs = new FileStream(zipPath, FileMode.CreateNew);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        var buffer = new byte[1 << 20];
        foreach (var file in files)
        {
            ctx.Token.ThrowIfCancellationRequested();
            var rel = Path.GetRelativePath(source, file.FullName).Replace('\\', '/');
            try
            {
                using var src = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var level = Compressed.Contains(file.Extension) ? CompressionLevel.NoCompression : CompressionLevel.Optimal;
                var entry = zip.CreateEntry(rel, level);
                var mtime = file.LastWriteTime;
                entry.LastWriteTime = mtime.Year < 1980 ? new DateTime(1980, 1, 1) : mtime;
                using var dst = entry.Open();
                int read;
                while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
                {
                    dst.Write(buffer, 0, read);
                    doneBytes += read;
                    ctx.Report(doneBytes, totalBytes, rel);
                }
            }
            catch (IOException) { failed.Add(file.FullName); }
            catch (UnauthorizedAccessException) { failed.Add(file.FullName); }
        }
    }

    private static void CopyTree(string source, List<FileInfo> files, string destRoot, JobContext ctx,
        List<string> failed, ref long doneBytes, long totalBytes)
    {
        Directory.CreateDirectory(destRoot);
        foreach (var file in files)
        {
            ctx.Token.ThrowIfCancellationRequested();
            var rel = Path.GetRelativePath(source, file.FullName);
            var dest = Path.Combine(destRoot, rel);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(file.FullName, dest);
                doneBytes += file.Length;
                ctx.Report(doneBytes, totalBytes, rel);
            }
            catch (IOException) { failed.Add(file.FullName); }
            catch (UnauthorizedAccessException) { failed.Add(file.FullName); }
        }
    }

    private static (int Count, long Bytes) MeasureZip(string zipPath)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var entries = zip.Entries.Where(e => !e.FullName.EndsWith('/')).ToList();
        return (entries.Count, entries.Sum(e => e.Length));
    }

    private static (int Count, long Bytes) MeasureDir(string dir)
    {
        var files = FileOps.AllFiles(dir).Select(f => new FileInfo(f)).ToList();
        return (files.Count, files.Sum(f => f.Length));
    }

    public string SuggestRestoreTarget(BackupInfo b) =>
        FileOps.IsEmptyOrMissing(b.Source) ? b.Source : $"{b.Source} (geri yüklenen {DateTime.Now:yyyy-MM-dd HHmm})";

    public object Restore(long id, string rawTarget, JobContext ctx)
    {
        var b = Get(id) ?? throw new InvalidOperationException("Yedek bulunamadı.");
        if (!b.Exists) throw new FileNotFoundException($"Yedek dosyası yerinde yok: {b.Path}");
        var target = FileOps.NormalizeDir(rawTarget);
        if (!FileOps.IsEmptyOrMissing(target))
            throw new InvalidOperationException("Geri yükleme hedefi boş bir klasör olmalı (hiçbir dosyanın üzerine yazılmaz).");
        Directory.CreateDirectory(target);
        ctx.UseBytes();

        long done = 0;
        int count = 0;
        if (b.Kind == "zip")
        {
            using var zip = ZipFile.OpenRead(b.Path);
            long total = zip.Entries.Sum(e => e.Length);
            foreach (var entry in zip.Entries)
            {
                ctx.Token.ThrowIfCancellationRequested();
                if (entry.FullName.EndsWith('/')) continue;
                var dest = Path.GetFullPath(Path.Combine(target, entry.FullName));
                if (!FileOps.IsSameOrInside(dest, target)) continue; // bozuk/zararlı yol: klasör dışına yazma
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                entry.ExtractToFile(dest, overwrite: false);
                done += entry.Length;
                count++;
                ctx.Report(done, total, entry.FullName);
            }
        }
        else
        {
            var files = FileOps.AllFiles(b.Path).Select(f => new FileInfo(f)).ToList();
            long total = files.Sum(f => f.Length);
            foreach (var file in files)
            {
                ctx.Token.ThrowIfCancellationRequested();
                var rel = Path.GetRelativePath(b.Path, file.FullName);
                var dest = Path.Combine(target, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(file.FullName, dest);
                done += file.Length;
                count++;
                ctx.Report(done, total, rel);
            }
        }
        return new { restoredTo = target, files = count, size = FileOps.FormatBytes(done) };
    }

    /// <summary>Yedeği Geri Dönüşüm Kutusu'na gönderir ve listeden kaldırır.</summary>
    public void Delete(long id)
    {
        var b = Get(id) ?? throw new InvalidOperationException("Yedek bulunamadı.");
        if (b.Kind == "zip" && File.Exists(b.Path))
            FileSystem.DeleteFile(b.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        else if (b.Kind == "folder" && Directory.Exists(b.Path))
            FileSystem.DeleteDirectory(b.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        using var conn = db.Open();
        conn.Execute("DELETE FROM backups WHERE id = @id", new { id });
    }

    private static void TryDeletePart(string partPath, string kind)
    {
        try
        {
            if (kind == "zip") File.Delete(partPath);
            else if (Directory.Exists(partPath)) Directory.Delete(partPath, recursive: true);
        }
        catch { /* yarım kalan yedeği silemezsek kullanıcı elle silebilir; .part uzantılıdır */ }
    }
}
