using Guardian.Core;
using Microsoft.Data.Sqlite;

namespace Guardian.Data;

public sealed record AlertRecord(long Id, DateTimeOffset AtUtc, string Severity, string Source, string Message);
public sealed record ManagedUser(string Sid, string DisplayName, long ProfileId);
public sealed record ProfileRecord(long Id, string Name, ProfileSettings Settings);
public sealed record PurgeResult(int SessionEvents, int Alerts);

public static class SettingKeys
{
    public const string RetentionDays = "retention_days";
}

/// <summary>
/// The SQLite database. The service is the only writer; the Admin Console opens it read-only for
/// dashboards and sends changes to the service over the admin pipe. WAL mode lets both work at once.
/// One connection, serialized with a lock: our write volume is tiny.
/// </summary>
public sealed class GuardianDb : IDisposable
{
    public const long DefaultProfileId = 1;

    private readonly SqliteConnection _conn;
    private readonly object _gate = new();
    public bool ReadOnly { get; }

    private GuardianDb(SqliteConnection conn, bool readOnly) { _conn = conn; ReadOnly = readOnly; }

    public static GuardianDb Open(string path, bool readOnly = false)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString();
        var conn = new SqliteConnection(cs);
        conn.Open();
        var db = new GuardianDb(conn, readOnly);
        db.Exec("PRAGMA busy_timeout = 5000;");
        if (!readOnly)
        {
            db.Exec("PRAGMA journal_mode = WAL;");
            db.Exec("PRAGMA foreign_keys = ON;");
            db.Migrate();
            db.Seed();
        }
        return db;
    }

    /// <summary>Set when the database was created by a newer Guardian (e.g. after a downgrade). The service raises it as an alert.</summary>
    public string? NewerSchemaWarning { get; private set; }

    public int SchemaVersion => (int)(long)Scalar("PRAGMA user_version;")!;

    private void Migrate()
    {
        lock (_gate)
        {
            var v = SchemaVersion;
            if (v > Migrations.All.Length)
                NewerSchemaWarning = $"The database is schema v{v} but this Guardian version only knows v{Migrations.All.Length}. " +
                                     "An older Guardian was installed over a newer one; install the newer version again.";
            for (var i = v; i < Migrations.All.Length; i++)
            {
                using var tx = _conn.BeginTransaction();
                Exec(Migrations.All[i], tx: tx);
                Exec($"PRAGMA user_version = {i + 1};", tx: tx);
                tx.Commit();
            }
        }
    }

    private void Seed()
    {
        if (Scalar("SELECT COUNT(*) FROM profile WHERE id = $id", ("$id", DefaultProfileId)) is long n && n == 0)
            Exec("INSERT INTO profile(id, name, settings_json, updated_utc) VALUES ($id, 'Default', $j, $t)",
                ("$id", DefaultProfileId), ("$j", ProfileSettings.CreateDefault().ToJson()), ("$t", Now()));
        if (GetSetting(SettingKeys.RetentionDays) is null)
            SetSetting(SettingKeys.RetentionDays, Retention.DefaultDays.ToString());
    }

    // ---- settings ----
    public string? GetSetting(string key) => Scalar("SELECT value FROM setting WHERE key = $k", ("$k", key)) as string;

    public void SetSetting(string key, string value) =>
        Exec("INSERT INTO setting(key, value) VALUES ($k, $v) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
            ("$k", key), ("$v", value));

    public int RetentionDays =>
        int.TryParse(GetSetting(SettingKeys.RetentionDays), out var d) ? Retention.Clamp(d) : Retention.DefaultDays;

    // ---- profiles ----
    public IReadOnlyList<ProfileRecord> GetProfiles() =>
        Query("SELECT id, name, settings_json FROM profile ORDER BY id",
            r => new ProfileRecord(r.GetInt64(0), r.GetString(1), ProfileSettings.FromJson(r.GetString(2))));

    public ProfileRecord? GetProfile(long id) =>
        Query("SELECT id, name, settings_json FROM profile WHERE id = $id",
            r => new ProfileRecord(r.GetInt64(0), r.GetString(1), ProfileSettings.FromJson(r.GetString(2))),
            ("$id", id)).FirstOrDefault();

    public void SaveProfile(long id, ProfileSettings settings)
    {
        var errors = settings.Validate();
        if (errors.Count > 0) throw new ArgumentException(string.Join(" ", errors));
        var n = Exec("UPDATE profile SET settings_json = $j, updated_utc = $t WHERE id = $id",
            ("$id", id), ("$j", settings.ToJson()), ("$t", Now()));
        if (n == 0) throw new KeyNotFoundException($"Profile {id} does not exist.");
    }

    // ---- managed users ----
    public IReadOnlyList<ManagedUser> GetManagedUsers() =>
        Query("SELECT sid, display_name, profile_id FROM managed_user ORDER BY display_name",
            r => new ManagedUser(r.GetString(0), r.GetString(1), r.GetInt64(2)));

    public bool IsManaged(string sid) =>
        Scalar("SELECT COUNT(*) FROM managed_user WHERE sid = $s", ("$s", sid)) is long n && n > 0;

    public void SetManaged(string sid, string displayName, bool managed, long profileId = DefaultProfileId)
    {
        if (managed)
            Exec("""
                 INSERT INTO managed_user(sid, display_name, profile_id, added_utc) VALUES ($s, $n, $p, $t)
                 ON CONFLICT(sid) DO UPDATE SET display_name = excluded.display_name, profile_id = excluded.profile_id
                 """, ("$s", sid), ("$n", displayName), ("$p", profileId), ("$t", Now()));
        else
            Exec("DELETE FROM managed_user WHERE sid = $s", ("$s", sid));
    }

    // ---- session events ----
    public void AddSessionEvent(SessionEvent e) =>
        Exec("INSERT INTO session_event(ts_utc, kind, session_id, sid, user_name, managed) VALUES ($t, $k, $sess, $sid, $n, $m)",
            ("$t", e.AtUtc.ToUnixTimeMilliseconds()), ("$k", e.Kind.ToString()), ("$sess", e.SessionId),
            ("$sid", e.User?.Sid), ("$n", e.User?.Name), ("$m", e.Managed ? 1 : 0));

    /// <param name="text">Optional case-insensitive filter on user name or event kind.</param>
    public IReadOnlyList<SessionEvent> GetSessionEvents(DateTimeOffset fromUtc, DateTimeOffset toUtc,
        string? text = null, bool managedOnly = false, int limit = 5000)
    {
        // Escape LIKE wildcards so searching for "kid_2" doesn't also match "kidX2".
        var like = string.IsNullOrWhiteSpace(text) ? null
            : "%" + text.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        return Query("""
            SELECT ts_utc, kind, session_id, sid, user_name, managed FROM session_event
            WHERE ts_utc >= $from AND ts_utc < $to
              AND ($m = 0 OR managed = 1)
              AND ($like IS NULL OR user_name LIKE $like ESCAPE '\' OR kind LIKE $like ESCAPE '\')
            ORDER BY ts_utc DESC, id DESC LIMIT $lim
            """,
            r => new SessionEvent(
                DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(0)),
                Enum.TryParse<SessionEventKind>(r.GetString(1), out var k) ? k : SessionEventKind.Present,
                r.IsDBNull(2) ? null : r.GetInt32(2),
                r.IsDBNull(3) ? null : new UserRef(r.GetString(3), r.IsDBNull(4) ? "" : r.GetString(4)),
                r.GetInt64(5) != 0),
            ("$from", fromUtc.ToUnixTimeMilliseconds()), ("$to", toUtc.ToUnixTimeMilliseconds()),
            ("$m", managedOnly ? 1 : 0), ("$like", like), ("$lim", limit));
    }

    // ---- alerts ----
    public void AddAlert(string severity, string source, string message) =>
        Exec("INSERT INTO alert(ts_utc, severity, source, message) VALUES ($t, $sev, $src, $msg)",
            ("$t", Now()), ("$sev", severity), ("$src", source), ("$msg", message));

    public IReadOnlyList<AlertRecord> GetAlerts(int limit = 500) =>
        Query("SELECT id, ts_utc, severity, source, message FROM alert ORDER BY ts_utc DESC, id DESC LIMIT $l",
            r => new AlertRecord(r.GetInt64(0), DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(1)),
                r.GetString(2), r.GetString(3), r.GetString(4)), ("$l", limit));

    // ---- change journal ----
    public long AddJournal(string kind, string target, string? name, bool prevExisted, string? prevType,
        string? prevValue, string? newValue)
    {
        lock (_gate)
        {
            Exec("""
                 INSERT INTO change_journal(applied_utc, kind, target, name, prev_existed, prev_type, prev_value, new_value)
                 VALUES ($t, $k, $tg, $n, $pe, $pt, $pv, $nv)
                 """, ("$t", Now()), ("$k", kind), ("$tg", target), ("$n", name), ("$pe", prevExisted ? 1 : 0),
                ("$pt", prevType), ("$pv", prevValue), ("$nv", newValue));
            return (long)Scalar("SELECT last_insert_rowid()")!;
        }
    }

    public IReadOnlyList<JournalEntry> GetJournal() =>
        Query("SELECT id, applied_utc, kind, target, name, prev_existed, prev_type, prev_value, new_value, reverted_utc FROM change_journal ORDER BY id",
            r => new JournalEntry(r.GetInt64(0), DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(1)),
                r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), r.GetInt64(5) != 0,
                r.IsDBNull(6) ? null : r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7),
                r.IsDBNull(8) ? null : r.GetString(8),
                r.IsDBNull(9) ? null : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(9))));

    /// <summary>Marks every unreverted entry for the same (kind, target, name) as reverted.</summary>
    public void MarkReverted(JournalEntry e) =>
        Exec("""
             UPDATE change_journal SET reverted_utc = $t
             WHERE reverted_utc IS NULL AND kind = $k AND target = $tg COLLATE NOCASE
               AND (name = $n COLLATE NOCASE OR (name IS NULL AND $n IS NULL))
             """, ("$t", Now()), ("$k", e.Kind), ("$tg", e.Target), ("$n", e.Name));

    // ---- retention ----
    public PurgeResult Purge(DateTimeOffset cutoffUtc)
    {
        var c = cutoffUtc.ToUnixTimeMilliseconds();
        var s = Exec("DELETE FROM session_event WHERE ts_utc < $c", ("$c", c));
        var a = Exec("DELETE FROM alert WHERE ts_utc < $c", ("$c", c));
        return new PurgeResult(s, a);
    }

    // ---- helpers ----
    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private int Exec(string sql, params (string, object?)[] args) => Exec(sql, null, args);

    private int Exec(string sql, SqliteTransaction? tx, params (string, object?)[] args)
    {
        lock (_gate)
        {
            using var cmd = Command(sql, args);
            cmd.Transaction = tx;
            return cmd.ExecuteNonQuery();
        }
    }

    private object? Scalar(string sql, params (string, object?)[] args)
    {
        lock (_gate)
        {
            using var cmd = Command(sql, args);
            return cmd.ExecuteScalar();
        }
    }

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string, object?)[] args)
    {
        lock (_gate)
        {
            using var cmd = Command(sql, args);
            using var r = cmd.ExecuteReader();
            var list = new List<T>();
            while (r.Read()) list.Add(map(r));
            return list;
        }
    }

    private SqliteCommand Command(string sql, (string, object?)[] args)
    {
        var cmd = _conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (k, v) in args) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        return cmd;
    }

    public void Dispose()
    {
        lock (_gate) _conn.Dispose();
    }
}
