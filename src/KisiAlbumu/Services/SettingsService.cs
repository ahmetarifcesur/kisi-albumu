using Dapper;
using KisiAlbumu.Data;
using KisiAlbumu.Faces;

namespace KisiAlbumu.Services;

/// <summary>Kalıcı uygulama ayarları (şimdilik yalnızca seçili yüz tanıma modeli).</summary>
public sealed class SettingsService(Db db)
{
    public RecognizerInfo Recognizer
    {
        get
        {
            using var conn = db.Open();
            return Recognizers.Get(conn.ExecuteScalar<string?>("SELECT value FROM settings WHERE key = 'recognizer'"));
        }
    }

    public void SetRecognizer(RecognizerInfo recognizer)
    {
        using var conn = db.Open();
        conn.Execute("""
            INSERT INTO settings(key, value) VALUES ('recognizer', @Id)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value
            """, recognizer);
    }
}
