using Microsoft.Data.Sqlite;
namespace Revision.Data;

/// <summary>Opens the local database, backing it up before any migration.</summary>
public sealed class Database : IDisposable
{
    readonly SqliteConnection _c; readonly object _gate = new(); SqliteTransaction? _tx; int _depth;
    public string Path { get; }
    public string? LastBackup { get; private set; }

    public static readonly string[] Migrations =
    [
        """
        CREATE TABLE profiles(id TEXT PRIMARY KEY, name TEXT NOT NULL, colour TEXT NOT NULL, created TEXT NOT NULL, cloud_user TEXT, email TEXT);
        CREATE TABLE courses(id TEXT PRIMARY KEY, profile_id TEXT NOT NULL REFERENCES profiles(id) ON DELETE CASCADE, course_key TEXT NOT NULL, info TEXT NOT NULL, target TEXT, exam_date TEXT, archived INTEGER NOT NULL DEFAULT 0, updated TEXT NOT NULL);
        CREATE TABLE packs(id TEXT PRIMARY KEY, version TEXT NOT NULL, title TEXT NOT NULL, course_key TEXT NOT NULL, info TEXT NOT NULL, licence TEXT NOT NULL, local_only INTEGER NOT NULL, installed TEXT NOT NULL, sha TEXT NOT NULL);
        CREATE TABLE topics(course_key TEXT NOT NULL, id TEXT NOT NULL, json TEXT NOT NULL, sort INTEGER NOT NULL, PRIMARY KEY(course_key,id));
        CREATE TABLE papers(id TEXT PRIMARY KEY, pack_id TEXT NOT NULL, course_key TEXT NOT NULL, json TEXT NOT NULL);
        CREATE TABLE questions(id TEXT NOT NULL, version INTEGER NOT NULL, qkey TEXT NOT NULL, pack_id TEXT NOT NULL, course_key TEXT NOT NULL, marks INTEGER NOT NULL, json TEXT NOT NULL, added TEXT NOT NULL, current INTEGER NOT NULL DEFAULT 1, PRIMARY KEY(id,version));
        CREATE INDEX ix_questions_course ON questions(course_key,current);
        CREATE TABLE assets(pack_id TEXT NOT NULL, name TEXT NOT NULL, data BLOB NOT NULL, PRIMARY KEY(pack_id,name));
        CREATE TABLE boundaries(id TEXT NOT NULL, version INTEGER NOT NULL, json TEXT NOT NULL, PRIMARY KEY(id,version));
        CREATE TABLE sessions(id TEXT PRIMARY KEY, profile_id TEXT NOT NULL REFERENCES profiles(id) ON DELETE CASCADE, course_key TEXT NOT NULL, json TEXT NOT NULL, state TEXT NOT NULL, started TEXT NOT NULL, updated TEXT NOT NULL);
        CREATE TABLE drafts(session_id TEXT NOT NULL REFERENCES sessions(id) ON DELETE CASCADE, part_id TEXT NOT NULL, json TEXT NOT NULL, updated TEXT NOT NULL, PRIMARY KEY(session_id,part_id));
        CREATE TABLE item_state(session_id TEXT NOT NULL REFERENCES sessions(id) ON DELETE CASCADE, question_id TEXT NOT NULL, flagged INTEGER NOT NULL DEFAULT 0, skipped INTEGER NOT NULL DEFAULT 0, seconds REAL NOT NULL DEFAULT 0, hints INTEGER NOT NULL DEFAULT 0, PRIMARY KEY(session_id,question_id));
        CREATE TABLE submissions(id TEXT PRIMARY KEY, session_id TEXT NOT NULL REFERENCES sessions(id) ON DELETE CASCADE, profile_id TEXT NOT NULL, question_id TEXT NOT NULL, question_version INTEGER NOT NULL, meta TEXT NOT NULL, answers TEXT NOT NULL, seconds REAL NOT NULL, assisted INTEGER NOT NULL, submitted TEXT NOT NULL, UNIQUE(session_id,question_id));
        CREATE TABLE jobs(id TEXT PRIMARY KEY, submission_id TEXT NOT NULL REFERENCES submissions(id) ON DELETE CASCADE, parts TEXT NOT NULL, state TEXT NOT NULL, tries INTEGER NOT NULL DEFAULT 0, next_try TEXT, error TEXT);
        CREATE TABLE results(id TEXT PRIMARY KEY, submission_id TEXT NOT NULL REFERENCES submissions(id) ON DELETE CASCADE, session_id TEXT NOT NULL, profile_id TEXT NOT NULL, question_id TEXT NOT NULL, part_id TEXT NOT NULL, awarded INTEGER NOT NULL, max INTEGER NOT NULL, source TEXT NOT NULL, needs_review INTEGER NOT NULL, json TEXT NOT NULL, active INTEGER NOT NULL, supersedes TEXT, reason TEXT, created TEXT NOT NULL);
        CREATE UNIQUE INDEX ux_active_result ON results(session_id,part_id) WHERE active=1;
        CREATE INDEX ix_results_profile ON results(profile_id,active);
        CREATE TABLE attachments(id TEXT PRIMARY KEY, profile_id TEXT NOT NULL REFERENCES profiles(id) ON DELETE CASCADE, mime TEXT NOT NULL, data BLOB NOT NULL, created TEXT NOT NULL);
        CREATE TABLE bookmarks(profile_id TEXT NOT NULL REFERENCES profiles(id) ON DELETE CASCADE, qkey TEXT NOT NULL, deleted INTEGER NOT NULL DEFAULT 0, updated TEXT NOT NULL, PRIMARY KEY(profile_id,qkey));
        CREATE TABLE settings(scope TEXT NOT NULL, name TEXT NOT NULL, value TEXT NOT NULL, PRIMARY KEY(scope,name));
        CREATE TABLE sync_queue(seq INTEGER PRIMARY KEY AUTOINCREMENT, profile_id TEXT NOT NULL REFERENCES profiles(id) ON DELETE CASCADE, kind TEXT NOT NULL, entity TEXT NOT NULL, UNIQUE(profile_id,kind,entity));
        """,
        """
        CREATE TABLE reports(id TEXT PRIMARY KEY, profile_id TEXT NOT NULL REFERENCES profiles(id) ON DELETE CASCADE, question_id TEXT NOT NULL, text TEXT NOT NULL, created TEXT NOT NULL);
        ALTER TABLE questions ADD COLUMN reviewed INTEGER NOT NULL DEFAULT 1;
        """
    ];

    public Database(string path)
    {
        Path = path; Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!); bool existed = File.Exists(path);
        _c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()); _c.Open();
        Exec("PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON; PRAGMA synchronous=FULL; PRAGMA busy_timeout=5000;"); Migrate(existed);
    }
    public int SchemaVersion => (int)Scalar<long>("PRAGMA user_version");

    void Migrate(bool existed)
    {
        int v = SchemaVersion; if (v > Migrations.Length) throw new InvalidOperationException("Your saved work was made by a newer version of the app. Update the app to open it."); if (v == Migrations.Length) return;
        if (existed && v > 0) LastBackup = Backup($"before-v{Migrations.Length}");
        for (; v < Migrations.Length; v++) { int n = v; Tx(() => { Exec(Migrations[n]); Exec($"PRAGMA user_version={n + 1}"); }); }
    }
    public string Backup(string label)
    {
        var dir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path)!, "backups"); Directory.CreateDirectory(dir); var f = System.IO.Path.Combine(dir, $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{label}.db"); BackupTo(f);
        foreach (var old in new DirectoryInfo(dir).GetFiles("*.db").OrderByDescending(x => x.Name).Skip(10)) old.Delete(); return f;
    }
    public void BackupTo(string file) { lock (_gate) { using var d = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString()); d.Open(); _c.BackupDatabase(d); } }

    public void Tx(Action a) => Tx(() => { a(); return 0; });
    public T Tx<T>(Func<T> f)
    {
        lock (_gate)
        {
            if (_depth > 0) return f(); _tx = _c.BeginTransaction(); _depth++;
            try { var r = f(); _tx.Commit(); return r; } catch { _tx.Rollback(); throw; } finally { _depth--; _tx.Dispose(); _tx = null; }
        }
    }
    SqliteCommand Cmd(string sql, object?[] a) { var c = _c.CreateCommand(); c.CommandText = sql; c.Transaction = _tx; for (int i = 0; i < a.Length; i++) c.Parameters.AddWithValue("$" + (i + 1), a[i] switch { null => DBNull.Value, bool b => b ? 1 : 0, DateTime d => Time(d), Enum e => e.ToString(), var x => x }); return c; }
    public int Exec(string sql, params object?[] a) { lock (_gate) { using var c = Cmd(sql, a); return c.ExecuteNonQuery(); } }
    public T? Scalar<T>(string sql, params object?[] a) { lock (_gate) { using var c = Cmd(sql, a); var v = c.ExecuteScalar(); return v is null or DBNull ? default : (T)v; } }
    public List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params object?[] a) { lock (_gate) { using var c = Cmd(sql, a); using var r = c.ExecuteReader(); var l = new List<T>(); while (r.Read()) l.Add(map(r)); return l; } }
    public static string Time(DateTime d) => d.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", System.Globalization.CultureInfo.InvariantCulture);
    public static DateTime Time(string s) => DateTime.Parse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal);
    public void Dispose() => _c.Dispose();
}
public static class ReaderX { public static string? Str(this SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i); public static DateTime When(this SqliteDataReader r, int i) => Database.Time(r.GetString(i)); }
