namespace Guardian.Data;

/// <summary>Append-only list of schema migrations. Never edit an existing entry; add a new one.</summary>
internal static class Migrations
{
    public static readonly string[] All =
    {
        // v1 — Phase 1
        """
        CREATE TABLE setting (
            key   TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );
        CREATE TABLE profile (
            id            INTEGER PRIMARY KEY,
            name          TEXT NOT NULL,
            settings_json TEXT NOT NULL,
            updated_utc   INTEGER NOT NULL
        );
        CREATE TABLE managed_user (
            sid          TEXT PRIMARY KEY COLLATE NOCASE,
            display_name TEXT NOT NULL,
            profile_id   INTEGER NOT NULL REFERENCES profile(id),
            added_utc    INTEGER NOT NULL
        );
        CREATE TABLE session_event (
            id         INTEGER PRIMARY KEY,
            ts_utc     INTEGER NOT NULL,
            kind       TEXT NOT NULL,
            session_id INTEGER,
            sid        TEXT,
            user_name  TEXT,
            managed    INTEGER NOT NULL DEFAULT 0
        );
        CREATE INDEX ix_session_event_ts ON session_event(ts_utc);
        CREATE TABLE alert (
            id       INTEGER PRIMARY KEY,
            ts_utc   INTEGER NOT NULL,
            severity TEXT NOT NULL,
            source   TEXT NOT NULL,
            message  TEXT NOT NULL
        );
        CREATE INDEX ix_alert_ts ON alert(ts_utc);
        CREATE TABLE change_journal (
            id              INTEGER PRIMARY KEY,
            applied_utc     INTEGER NOT NULL,
            kind            TEXT NOT NULL,
            target          TEXT NOT NULL,
            name            TEXT,
            prev_existed    INTEGER NOT NULL,
            prev_type       TEXT,
            prev_value      TEXT,
            new_value       TEXT,
            reverted_utc    INTEGER
        );
        """,
    };
}
