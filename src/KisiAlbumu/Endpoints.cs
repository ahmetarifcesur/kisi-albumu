using Dapper;
using KisiAlbumu.Data;
using KisiAlbumu.Faces;
using KisiAlbumu.Jobs;
using KisiAlbumu.Services;

namespace KisiAlbumu;

public static class Endpoints
{
    public sealed record ScanRequest(string Path, bool Recursive = true);
    public sealed record ModelRequest(string? Recognizer);
    public sealed record PickRequest(string? Initial, string? Title);
    public sealed record PathRequest(string Path);
    public sealed record RenameRequest(string? Name);
    public sealed record HideRequest(bool Hidden);
    public sealed record MergeRequest(long TargetId);
    public sealed record AssignRequest(long[] FaceIds, long? TargetId, bool NewPerson = false, string? NewName = null);
    public sealed record BackupRequest(string Source, string? Target, string Kind = "zip");
    public sealed record RestoreRequest(string Target);

    private static IResult Started(bool ok, string? error) =>
        ok ? Results.Accepted() : Results.Conflict(new { error });

    public static void MapApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        // ---- Genel durum, modeller, iş takibi ----
        api.MapGet("/status", (SettingsService settings, ScanService scans, JobRunner jobs) =>
        {
            var active = settings.Recognizer;
            return new
            {
                modelsReady = ModelManager.IsReady(active),
                models = ModelManager.Required(active).Select(m => new { m.Title, m.FileName, m.Present, m.SizeText }),
                recognizer = active.Id,
                recognizers = Recognizers.All.Select(r => new
                {
                    r.Id, r.Title, r.Description, downloaded = r.Model.Present, size = r.Model.SizeText,
                }),
                staleFaces = scans.StaleFaceCount(),
                modelsDir = AppPaths.Models,
                dataDir = AppPaths.DataDir,
                defaultBackupDir = AppPaths.DefaultBackupDir,
                job = jobs.Current,
            };
        });

        // Seçili modelin (ya da istenen modelin) eksik dosyalarını indirir.
        api.MapPost("/models/download", (ModelRequest? req, ModelManager models, SettingsService settings, JobRunner jobs) =>
        {
            var rec = req?.Recognizer is { } id ? Recognizers.Get(id) : settings.Recognizer;
            return Started(jobs.TryStart("models", $"{rec.Title} indiriliyor", async ctx =>
            {
                ctx.UseBytes();
                await models.DownloadAsync(ModelManager.Required(rec), (d, t, m) => ctx.Report(d, t, m), ctx.Token);
                return new { ready = ModelManager.IsReady(rec), recognizer = rec.Id };
            }, out var err), err);
        });

        // Tanıma modelini değiştirir ve var olan yüzleri yeni modelle yeniden hesaplamaya başlar.
        api.MapPost("/recognizer", (ModelRequest req, SettingsService settings, ScanService scans, JobRunner jobs) =>
        {
            var rec = Recognizers.All.FirstOrDefault(r => r.Id == req.Recognizer);
            if (rec is null) return Results.BadRequest(new { error = "Bilinmeyen model." });
            if (!ModelManager.IsReady(rec)) return Results.BadRequest(new { error = $"Önce {rec.Title} modelini indir." });
            if (jobs.IsBusy) return Results.Conflict(new { error = "Bir iş çalışırken model değiştirilemez." });
            settings.SetRecognizer(rec);
            if (scans.StaleFaceCount() == 0) return Results.Ok(new { reembedding = false });
            return Started(jobs.TryStart("reembed", $"Yüzler {rec.Title} ile yeniden hesaplanıyor",
                scans.ReembedAsync, out var err), err);
        });

        api.MapPost("/reembed", (ScanService scans, JobRunner jobs) =>
            Started(jobs.TryStart("reembed", "Yüzler yeniden hesaplanıyor", scans.ReembedAsync, out var err), err));

        api.MapGet("/job", (JobRunner jobs) => Results.Ok(jobs.Current));
        api.MapPost("/job/cancel", (JobRunner jobs) => { jobs.Cancel(); return Results.Ok(); });

        api.MapPost("/pick-folder", async (PickRequest req) =>
            Results.Ok(new { path = await WindowsShell.PickFolderAsync(req.Initial, req.Title ?? "Klasör seç") }));

        api.MapPost("/reveal", (PathRequest req) =>
        {
            try { WindowsShell.Reveal(req.Path); return Results.Ok(); }
            catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
        });

        // ---- Klasörler ve tarama ----
        api.MapGet("/folders", (ScanService scans) => scans.Folders());
        api.MapGet("/folders/{id:long}", (long id, ScanService scans) =>
            scans.Folder(id) is { } f ? Results.Ok(f) : Results.NotFound());
        api.MapDelete("/folders/{id:long}", (long id, ScanService scans, JobRunner jobs) =>
        {
            if (jobs.IsBusy) return Results.Conflict(new { error = "Bir iş çalışırken klasör kaldırılamaz." });
            scans.RemoveFolder(id);
            return Results.Ok();
        });

        api.MapPost("/scan", (ScanRequest req, ScanService scans, SettingsService settings, JobRunner jobs) =>
        {
            if (!ModelManager.IsReady(settings.Recognizer)) return Results.BadRequest(new { error = "Önce yüz tanıma modellerini indir." });
            if (string.IsNullOrWhiteSpace(req.Path) || !Directory.Exists(req.Path.Trim().Trim('"')))
                return Results.BadRequest(new { error = "Klasör bulunamadı." });
            return Started(jobs.TryStart("scan", "Klasör taranıyor",
                ctx => scans.RunAsync(req.Path, req.Recursive, ctx), out var err), err);
        });

        api.MapPost("/recluster", (ClusterService cluster, JobRunner jobs) =>
            jobs.IsBusy ? Results.Conflict(new { error = "Bir iş çalışıyor, biraz bekle." }) : Results.Ok(cluster.Recluster()));

        // ---- Kişiler ----
        api.MapGet("/people", (long? folderId, PeopleService people) => people.List(folderId));
        api.MapGet("/people/named", (PeopleService people) => people.Named());
        api.MapGet("/people/{id:long}", (long id, PeopleService people) =>
            people.Get(id) is { } p ? Results.Ok(p) : Results.NotFound());
        api.MapGet("/people/{id:long}/faces", (long id, long? folderId, PeopleService people) => people.Faces(id, folderId));
        api.MapPost("/people/{id:long}/rename", (long id, RenameRequest req, PeopleService people) =>
            Results.Ok(new { id = people.Rename(id, req.Name) }));
        api.MapPost("/people/{id:long}/hide", (long id, HideRequest req, PeopleService people) =>
        {
            people.SetHidden(id, req.Hidden);
            return Results.Ok();
        });
        api.MapPost("/people/{id:long}/merge", (long id, MergeRequest req, PeopleService people) =>
        {
            people.Merge(id, req.TargetId);
            return Results.Ok(new { id = req.TargetId });
        });
        api.MapPost("/people/{id:long}/forget", (long id, PeopleService people, JobRunner jobs) =>
        {
            if (jobs.IsBusy) return Results.Conflict(new { error = "Bir iş çalışıyor, biraz bekle." });
            people.Forget(id);
            return Results.Ok();
        });
        api.MapPost("/faces/assign", (AssignRequest req, PeopleService people) =>
            Results.Ok(new { personId = people.AssignFaces(req.FaceIds, req.TargetId, req.NewPerson, req.NewName) }));

        // ---- Resimler ----
        api.MapGet("/faces/{id:long}/thumb", (long id) =>
        {
            var path = AppPaths.FaceThumb(id);
            return File.Exists(path) ? Results.File(path, "image/jpeg") : Results.NotFound();
        });

        api.MapGet("/photos/{id:long}/thumb", (long id, Db db) =>
        {
            var cached = AppPaths.PhotoThumb(id);
            if (File.Exists(cached)) return Results.File(cached, "image/jpeg");
            using var conn = db.Open();
            var path = conn.ExecuteScalar<string?>("SELECT path FROM photos WHERE id = @id", new { id });
            if (path is null || !File.Exists(path)) return Results.NotFound();
            var bytes = ImageIo.Thumbnail(path, 360);
            if (bytes is null) return Results.NotFound();
            File.WriteAllBytes(cached, bytes);
            return Results.Bytes(bytes, "image/jpeg");
        });

        api.MapGet("/photos/{id:long}/image", (long id, Db db) =>
        {
            using var conn = db.Open();
            var path = conn.ExecuteScalar<string?>("SELECT path FROM photos WHERE id = @id", new { id });
            if (path is null || !File.Exists(path)) return Results.NotFound();
            var bytes = ImageIo.Thumbnail(path, 1600, 90);
            return bytes is null ? Results.NotFound() : Results.Bytes(bytes, "image/jpeg");
        });

        api.MapGet("/photos/{id:long}", (long id, Db db) =>
        {
            using var conn = db.Open();
            var photo = conn.QuerySingleOrDefault<(long Id, string Path, long Width, long Height)>(
                "SELECT id, path, width, height FROM photos WHERE id = @id", new { id });
            if (photo.Path is null) return Results.NotFound();
            var faces = conn.Query<(long Id, double X, double Y, double W, double H, long? PersonId, string? Name, long Confirmed)>("""
                SELECT f.id, f.x, f.y, f.w, f.h, f.person_id, p.name, f.confirmed
                FROM faces f LEFT JOIN people p ON p.id = f.person_id WHERE f.photo_id = @id
                """, new { id });
            return Results.Ok(new
            {
                photo.Id, photo.Path, fileName = Path.GetFileName(photo.Path), photo.Width, photo.Height,
                faces = faces.Select(f => new { f.Id, f.X, f.Y, f.W, f.H, f.PersonId, f.Name, confirmed = f.Confirmed == 1 }),
            });
        });

        // Birlikte arama: seçilen kişilerin HEPSİNİN olduğu fotoğraflar. noFaces=true: kimsenin olmadığı fotoğraflar.
        api.MapGet("/photos", (long folderId, string? people, bool? noFaces, Db db) =>
        {
            using var conn = db.Open();
            if (noFaces == true)
                return Results.Ok(conn.Query<(long Id, string Path)>(
                    "SELECT id, path FROM photos WHERE folder_id = @folderId AND face_count = 0 AND error IS NULL ORDER BY path LIMIT 3000",
                    new { folderId }).Select(p => new { p.Id, fileName = Path.GetFileName(p.Path) }));

            var ids = (people ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(long.Parse).Distinct().ToArray();
            if (ids.Length == 0) return Results.Ok(Array.Empty<object>());
            var rows = conn.Query<(long Id, string Path)>("""
                SELECT ph.id, ph.path FROM photos ph
                WHERE ph.folder_id = @folderId
                  AND (SELECT COUNT(DISTINCT f.person_id) FROM faces f
                       WHERE f.photo_id = ph.id AND f.person_id IN @ids) = @n
                ORDER BY ph.path LIMIT 3000
                """, new { folderId, ids, n = ids.Length });
            return Results.Ok(rows.Select(p => new { p.Id, fileName = Path.GetFileName(p.Path) }));
        });

        // ---- Düzenleme ----
        api.MapGet("/organize/default-target", (long folderId, ScanService scans, OrganizeService org) =>
            scans.Folder(folderId) is { } f ? Results.Ok(new { target = org.DefaultTarget(f.Path) }) : Results.NotFound());
        api.MapPost("/organize/preview", (OrganizeOptions o, OrganizeService org) =>
        {
            try { return Results.Ok(org.Preview(o)); }
            catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
        });
        api.MapPost("/organize", (OrganizeOptions o, OrganizeService org, JobRunner jobs) =>
            Started(jobs.TryStart("organize", o.Mode == "move" ? "Fotoğraflar taşınıyor" : "Fotoğraflar kopyalanıyor",
                ctx => Task.FromResult<object?>(org.Execute(o, ctx)), out var err), err));
        api.MapGet("/operations", (long? folderId, OrganizeService org) => org.Operations(folderId));
        api.MapPost("/operations/{id:long}/undo", (long id, OrganizeService org, JobRunner jobs) =>
            Started(jobs.TryStart("undo", "Düzenleme geri alınıyor",
                ctx => Task.FromResult<object?>(org.Undo(id, ctx)), out var err), err));

        // ---- Yedekler ----
        api.MapGet("/backups", (BackupService b) => b.List());
        api.MapPost("/backups", (BackupRequest req, BackupService b, JobRunner jobs) =>
            Started(jobs.TryStart("backup", "Yedek alınıyor",
                ctx => Task.FromResult<object?>(b.Create(req.Source, req.Target, req.Kind, ctx)), out var err), err));
        api.MapGet("/backups/{id:long}/restore-target", (long id, BackupService b) =>
            b.Get(id) is { } info ? Results.Ok(new { target = b.SuggestRestoreTarget(info) }) : Results.NotFound());
        api.MapPost("/backups/{id:long}/restore", (long id, RestoreRequest req, BackupService b, JobRunner jobs) =>
            Started(jobs.TryStart("restore", "Yedek geri yükleniyor",
                ctx => Task.FromResult<object?>(b.Restore(id, req.Target, ctx)), out var err), err));
        api.MapDelete("/backups/{id:long}", (long id, BackupService b, JobRunner jobs) =>
        {
            if (jobs.IsBusy) return Results.Conflict(new { error = "Bir iş çalışırken yedek silinemez." });
            try { b.Delete(id); return Results.Ok(); }
            catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
        });
    }
}
