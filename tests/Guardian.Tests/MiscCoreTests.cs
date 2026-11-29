using Guardian.Core;

namespace Guardian.Tests;

public class RetentionTests
{
    [Fact]
    public void Cutoff_is_days_before_now_in_utc()
    {
        var now = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.FromHours(-5));
        Assert.Equal(new DateTimeOffset(2026, 8, 31, 17, 0, 0, TimeSpan.Zero), Retention.CutoffUtc(now, 90));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(90, 90)]
    [InlineData(99999, 3650)]
    public void Days_are_clamped(int input, int expected) => Assert.Equal(expected, Retention.Clamp(input));
}

public class ChangeJournalTests
{
    private static JournalEntry E(long id, string target, string? name, string? prev, bool reverted = false) =>
        new(id, DateTimeOffset.UnixEpoch.AddDays(id), JournalKinds.RegistryValue, target, name, prev is not null,
            prev is null ? null : "String", prev, "new", reverted ? DateTimeOffset.UnixEpoch : null);

    [Fact]
    public void Plan_is_newest_first_and_skips_reverted()
    {
        var plan = ChangeJournal.RevertPlan(new[]
        {
            E(1, @"HKLM\A", "x", null), E(2, @"HKLM\B", "y", "old"), E(3, @"HKLM\C", "z", null, reverted: true),
        });
        Assert.Equal(new long[] { 2, 1 }, plan.Select(e => e.Id));
    }

    [Fact]
    public void Repeated_changes_restore_the_original_value_only()
    {
        var plan = ChangeJournal.RevertPlan(new[]
        {
            E(1, @"HKLM\A", "x", "original"), E(5, @"hklm\a", "X", "guardian-v1"),
        });
        var only = Assert.Single(plan);
        Assert.Equal("original", only.PreviousValue);
    }

    [Fact]
    public void Keys_and_values_are_separate_entries()
    {
        var key = new JournalEntry(1, DateTimeOffset.UnixEpoch, JournalKinds.RegistryKey, @"HKLM\A", null, false, null, null, null, null);
        var plan = ChangeJournal.RevertPlan(new[] { key, E(2, @"HKLM\A", "x", null) });
        Assert.Equal(new long[] { 2, 1 }, plan.Select(e => e.Id)); // value removed before its key
    }
}

public class RegistryValueCodecTests
{
    public static IEnumerable<object[]> Values() => new[]
    {
        new object[] { "String", "hello" },
        new object[] { "ExpandString", "%ProgramData%\\x" },
        new object[] { "DWord", 1 },
        new object[] { "DWord", -1 },
        new object[] { "QWord", 1L << 40 },
        new object[] { "MultiString", new[] { "a", "b, c", "" } },
        new object[] { "Binary", new byte[] { 0, 1, 255 } },
    };

    [Theory]
    [MemberData(nameof(Values))]
    public void Round_trips(string kind, object value)
    {
        var back = RegistryValueCodec.Decode(kind, RegistryValueCodec.Encode(kind, value));
        Assert.Equal(value, back);
    }

    [Fact]
    public void Unknown_kind_throws() =>
        Assert.Throws<NotSupportedException>(() => RegistryValueCodec.Encode("None", 1));
}

public class AccountRulesTests
{
    [Fact]
    public void Standard_user_can_be_managed() =>
        Assert.Null(AccountRules.WhyCannotManage(new("S-1-5-21-1-2-3-1001", "PC\\kid", null, false, false)));

    [Fact]
    public void Administrators_cannot_be_managed() =>
        Assert.NotNull(AccountRules.WhyCannotManage(new("S-1-5-21-1-2-3-1000", "PC\\me", null, true, false)));

    [Theory]
    [InlineData("S-1-5-18")]
    [InlineData("S-1-5-32-545")]
    public void System_accounts_cannot_be_managed(string sid) =>
        Assert.NotNull(AccountRules.WhyCannotManage(new(sid, "x", null, false, false)));
}
