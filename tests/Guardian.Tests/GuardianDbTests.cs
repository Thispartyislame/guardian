using Guardian.Core;
using Guardian.Data;

namespace Guardian.Tests;

public sealed class GuardianDbTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("guardian-test-").FullName;
    private string DbPath => Path.Combine(_dir, "guardian.db");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    [Fact]
    public void Fresh_database_is_migrated_and_seeded()
    {
        using var db = GuardianDb.Open(DbPath);
        Assert.Equal(1, db.SchemaVersion);
        Assert.Equal(90, db.RetentionDays);
        var p = Assert.Single(db.GetProfiles());
        Assert.Equal("Default", p.Name);
        Assert.Equal(120, p.Settings.MinutesFor(DayOfWeek.Monday));
    }

    [Fact]
    public void Reopening_does_not_reseed_or_overwrite()
    {
        using (var db = GuardianDb.Open(DbPath))
        {
            db.SetSetting(SettingKeys.RetentionDays, "30");
            var s = db.GetProfile(1)!.Settings;
            s.DailyMinutes[DayOfWeek.Monday] = 45;
            db.SaveProfile(1, s with { TimeZoneId = "UTC" });
        }
        using var again = GuardianDb.Open(DbPath);
        Assert.Equal(30, again.RetentionDays);
        Assert.Single(again.GetProfiles());
        Assert.Equal(45, again.GetProfile(1)!.Settings.MinutesFor(DayOfWeek.Monday));
    }

    [Fact]
    public void Invalid_profile_is_rejected()
    {
        using var db = GuardianDb.Open(DbPath);
        var bad = db.GetProfile(1)!.Settings with { AllowedWindows = new() };
        Assert.Throws<ArgumentException>(() => db.SaveProfile(1, bad));
        Assert.Throws<KeyNotFoundException>(() => db.SaveProfile(99, ProfileSettings.CreateDefault("UTC")));
    }

    [Fact]
    public void Managed_users_can_be_added_updated_and_removed()
    {
        using var db = GuardianDb.Open(DbPath);
        db.SetManaged("S-1-5-21-1-1001", "PC\\kid", true);
        db.SetManaged("S-1-5-21-1-1001", "PC\\kid2", true); // rename, no duplicate
        Assert.True(db.IsManaged("s-1-5-21-1-1001")); // SIDs compare case-insensitively
        Assert.Equal("PC\\kid2", Assert.Single(db.GetManagedUsers()).DisplayName);
        db.SetManaged("S-1-5-21-1-1001", "PC\\kid2", false);
        Assert.Empty(db.GetManagedUsers());
    }

    [Fact]
    public void Session_events_are_filtered_and_purged()
    {
        using var db = GuardianDb.Open(DbPath);
        var kid = new UserRef("S-1-5-21-1-1001", "PC\\kid");
        var me = new UserRef("S-1-5-21-1-1000", "PC\\me");
        var t = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        db.AddSessionEvent(new(t, SessionEventKind.Logon, 2, kid, true));
        db.AddSessionEvent(new(t.AddHours(2), SessionEventKind.Logoff, 2, kid, true));
        db.AddSessionEvent(new(t.AddHours(3), SessionEventKind.Logon, 1, me, false));
        db.AddSessionEvent(new(t.AddHours(4), SessionEventKind.ServiceStop, null, null, false));

        var all = db.GetSessionEvents(t, t.AddDays(1));
        Assert.Equal(4, all.Count);
        Assert.Equal(SessionEventKind.ServiceStop, all[0].Kind); // newest first
        Assert.Null(all[0].User);

        Assert.Equal(2, db.GetSessionEvents(t, t.AddDays(1), managedOnly: true).Count);
        Assert.Single(db.GetSessionEvents(t, t.AddDays(1), text: "me"));
        Assert.Single(db.GetSessionEvents(t, t.AddDays(1), text: "logoff"));
        Assert.Empty(db.GetSessionEvents(t.AddDays(1), t.AddDays(2)));

        db.AddAlert("warning", "test", "old");
        var purged = db.Purge(t.AddHours(2.5));
        Assert.Equal(2, purged.SessionEvents);
        Assert.Equal(0, purged.Alerts); // alert was written "now", after the cutoff
        Assert.Equal(2, db.GetSessionEvents(t, t.AddDays(1)).Count);
    }

    [Fact]
    public void Text_filter_treats_like_wildcards_literally()
    {
        using var db = GuardianDb.Open(DbPath);
        var t = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        db.AddSessionEvent(new(t, SessionEventKind.Logon, 2, new UserRef("S-1-5-21-1-1001", "PC\\kid_2"), true));
        db.AddSessionEvent(new(t, SessionEventKind.Logon, 3, new UserRef("S-1-5-21-1-1002", "PC\\kidX2"), true));
        db.AddSessionEvent(new(t, SessionEventKind.Logon, 4, new UserRef("S-1-5-21-1-1003", "PC\\100%"), true));
        Assert.Equal("PC\\kid_2", Assert.Single(db.GetSessionEvents(t, t.AddDays(1), text: "kid_2")).User!.Name);
        Assert.Single(db.GetSessionEvents(t, t.AddDays(1), text: "%"));
        Assert.Single(db.GetSessionEvents(t, t.AddDays(1), text: "_2"));
        Assert.Equal(3, db.GetSessionEvents(t, t.AddDays(1), text: "PC\\").Count);
    }

    [Fact]
    public void Newer_schema_is_flagged_not_silently_used()
    {
        using (var db = GuardianDb.Open(DbPath)) { }
        using (var raw = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={DbPath};Pooling=False"))
        {
            raw.Open();
            using var cmd = raw.CreateCommand();
            cmd.CommandText = "PRAGMA user_version = 99;";
            cmd.ExecuteNonQuery();
        }
        using var again = GuardianDb.Open(DbPath);
        Assert.Contains("v99", again.NewerSchemaWarning);
        using var fresh = GuardianDb.Open(Path.Combine(_dir, "other.db"));
        Assert.Null(fresh.NewerSchemaWarning);
    }

    [Fact]
    public void Journal_entries_round_trip_and_mark_reverted_by_target()
    {
        using var db = GuardianDb.Open(DbPath);
        db.AddJournal(JournalKinds.RegistryValue, @"HKEY_USERS\S\Software\Policies\Google\Chrome", "IncognitoModeAvailability", false, null, null, "1");
        db.AddJournal(JournalKinds.RegistryValue, @"HKEY_USERS\S\Software\Policies\Google\Chrome", "incognitomodeavailability", true, "DWord", "1", "2");
        db.AddJournal(JournalKinds.RegistryKey, @"HKEY_USERS\S\Software\Policies\Google", null, false, null, null, null);

        var plan = ChangeJournal.RevertPlan(db.GetJournal());
        Assert.Equal(2, plan.Count);
        foreach (var e in plan) db.MarkReverted(e);
        Assert.All(db.GetJournal(), e => Assert.NotNull(e.RevertedUtc));
        Assert.Empty(ChangeJournal.RevertPlan(db.GetJournal()));
    }

    [Fact]
    public void Read_only_connection_can_read_while_writer_is_open()
    {
        using var writer = GuardianDb.Open(DbPath);
        writer.AddAlert("warning", "test", "hello");
        using var reader = GuardianDb.Open(DbPath, readOnly: true);
        Assert.Equal("hello", Assert.Single(reader.GetAlerts()).Message);
        writer.AddAlert("info", "test", "second");
        Assert.Equal(2, reader.GetAlerts().Count);
    }
}
