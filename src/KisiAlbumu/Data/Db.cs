using Dapper;
using Microsoft.Data.Sqlite;

namespace KisiAlbumu.Data;

/// <summary>SQLite bağlantı fabrikası ve şema kurulumu.</summary>
public sealed class Db(string path)
{
    /// <summary>Uygulamanın kendi veritabanı. Testler başka bir dosya yolu verir.</summary>
    public Db() : this(AppPaths.Database) { }

    private readonly string _connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = path,
        ForeignKeys = true,
        Cache = SqliteCacheMode.Private,
        DefaultTimeout = 30,
    }.ToString();

    public SqliteConnection Open()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    public void Init()
    {
        using var conn = Open();
        conn.Execute("PRAGMA journal_mode=WAL;");
        conn.Execute(Schema);
        Migrate(conn);
    }

    /// <summary>
    /// Eski sürümlerle oluşturulmuş veritabanlarını günceller. Her adım "zaten yapıldıysa atla" mantığıyla
    /// yazılır; böylece Init her açılışta güvenle tekrar çalışabilir.
    /// </summary>
    private static void Migrate(SqliteConnection conn)
    {
        // v2: yüz izinin hangi tanıma modeliyle üretildiği. Farklı modellerin izleri karşılaştırılamaz.
        // İlk sürümde tek model (SFace) vardı, eski kayıtlar ona aittir.
        AddColumnIfMissing(conn, "faces", "model", "TEXT NOT NULL DEFAULT 'sface'");
        AddColumnIfMissing(conn, "person_refs", "model", "TEXT NOT NULL DEFAULT 'sface'");
        conn.Execute("CREATE INDEX IF NOT EXISTS ix_faces_model ON faces(model);");
        conn.Execute("CREATE TABLE IF NOT EXISTS settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);");
    }

    private static void AddColumnIfMissing(SqliteConnection conn, string table, string column, string definition)
    {
        var exists = conn.Query<string>($"SELECT name FROM pragma_table_info('{table}')")
            .Any(n => n.Equals(column, StringComparison.OrdinalIgnoreCase));
        if (!exists) conn.Execute($"ALTER TABLE {table} ADD COLUMN {column} {definition};");
    }

    private const string Schema = """
        CREATE TABLE IF NOT EXISTS folders (
            id            INTEGER PRIMARY KEY AUTOINCREMENT,
            path          TEXT NOT NULL UNIQUE COLLATE NOCASE,
            recursive     INTEGER NOT NULL DEFAULT 1,
            last_scan_at  TEXT
        );

        CREATE TABLE IF NOT EXISTS photos (
            id          INTEGER PRIMARY KEY AUTOINCREMENT,
            folder_id   INTEGER NOT NULL REFERENCES folders(id) ON DELETE CASCADE,
            path        TEXT NOT NULL COLLATE NOCASE,
            size        INTEGER NOT NULL,
            mtime       INTEGER NOT NULL,
            width       INTEGER NOT NULL DEFAULT 0,
            height      INTEGER NOT NULL DEFAULT 0,
            face_count  INTEGER NOT NULL DEFAULT 0,
            error       TEXT,
            UNIQUE (folder_id, path)
        );
        CREATE INDEX IF NOT EXISTS ix_photos_folder ON photos(folder_id);

        -- name NULL ise "İsimsiz" bir gruptur. hidden=1 ise düzenlemeye katılmaz (ör. yabancılar).
        CREATE TABLE IF NOT EXISTS people (
            id          INTEGER PRIMARY KEY AUTOINCREMENT,
            name        TEXT,
            hidden      INTEGER NOT NULL DEFAULT 0,
            created_at  TEXT NOT NULL
        );

        -- confirmed=1: kullanıcı bu yüzün kime ait olduğuna (ya da kimseye ait olmadığına) karar verdi;
        -- yeniden gruplama bu yüzlere dokunmaz.
        CREATE TABLE IF NOT EXISTS faces (
            id          INTEGER PRIMARY KEY AUTOINCREMENT,
            photo_id    INTEGER NOT NULL REFERENCES photos(id) ON DELETE CASCADE,
            x REAL NOT NULL, y REAL NOT NULL, w REAL NOT NULL, h REAL NOT NULL,
            score       REAL NOT NULL,
            embedding   BLOB NOT NULL,
            person_id   INTEGER REFERENCES people(id) ON DELETE SET NULL,
            confirmed   INTEGER NOT NULL DEFAULT 0
        );
        CREATE INDEX IF NOT EXISTS ix_faces_photo  ON faces(photo_id);
        CREATE INDEX IF NOT EXISTS ix_faces_person ON faces(person_id);

        -- Kişinin "referans" yüz izleri. Fotoğraf silinse/taşınsa da kalır; böylece
        -- isim verdiğin kişiler başka klasörlerde de otomatik tanınır.
        CREATE TABLE IF NOT EXISTS person_refs (
            id              INTEGER PRIMARY KEY AUTOINCREMENT,
            person_id       INTEGER NOT NULL REFERENCES people(id) ON DELETE CASCADE,
            source_face_id  INTEGER,
            embedding       BLOB NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_refs_person ON person_refs(person_id);
        CREATE INDEX IF NOT EXISTS ix_refs_face   ON person_refs(source_face_id);

        CREATE TABLE IF NOT EXISTS operations (
            id          INTEGER PRIMARY KEY AUTOINCREMENT,
            folder_id   INTEGER,
            mode        TEXT NOT NULL,
            target      TEXT NOT NULL,
            created_at  TEXT NOT NULL,
            file_count  INTEGER NOT NULL,
            log_path    TEXT NOT NULL,
            undone      INTEGER NOT NULL DEFAULT 0
        );

        CREATE TABLE IF NOT EXISTS backups (
            id           INTEGER PRIMARY KEY AUTOINCREMENT,
            source       TEXT NOT NULL,
            path         TEXT NOT NULL,
            kind         TEXT NOT NULL,
            file_count   INTEGER NOT NULL,
            total_bytes  INTEGER NOT NULL,
            created_at   TEXT NOT NULL,
            verified     INTEGER NOT NULL DEFAULT 0
        );
        """;
}

public static class EmbeddingBlob
{
    public static byte[] ToBytes(float[] v)
    {
        var bytes = new byte[v.Length * sizeof(float)];
        Buffer.BlockCopy(v, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    public static float[] FromBytes(byte[] b)
    {
        var v = new float[b.Length / sizeof(float)];
        Buffer.BlockCopy(b, 0, v, 0, b.Length);
        return v;
    }
}
