using Guardian.Core;

namespace Guardian.Tests;

public class ProfileSettingsTests
{
    private static ProfileSettings Default() => ProfileSettings.CreateDefault("UTC");

    [Fact]
    public void Default_is_valid_and_matches_generic_limits()
    {
        var p = Default();
        Assert.Empty(p.Validate());
        Assert.Equal(120, p.MinutesFor(DayOfWeek.Wednesday));
        Assert.Equal(240, p.MinutesFor(DayOfWeek.Saturday));
        Assert.Equal(FilterMode.Blocklist, p.FilterMode);
        Assert.Equal("07:00-21:00", Assert.Single(p.AllowedWindows).ToString());
        Assert.Equal(new[] { 15, 5, 1 }, p.WarningMinutes);
    }

    [Fact]
    public void Json_round_trip_preserves_everything()
    {
        var p = Default() with { BlockedSites = new() { "example.com" }, LogoffGraceSeconds = 60 };
        var back = ProfileSettings.FromJson(p.ToJson());
        Assert.Equal(p.ToJson(), back.ToJson());
        Assert.Contains("\"Blocklist\"", p.ToJson()); // enums stored by name, not number
        Assert.Contains("\"Monday\"", p.ToJson());
    }

    [Fact]
    public void Missing_day_is_an_error()
    {
        var p = Default();
        p.DailyMinutes.Remove(DayOfWeek.Sunday);
        Assert.Contains(p.Validate(), e => e.Contains("Sunday"));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1441)]
    public void Out_of_range_allowance_is_an_error(int minutes)
    {
        var p = Default();
        p.DailyMinutes[DayOfWeek.Monday] = minutes;
        Assert.Contains(p.Validate(), e => e.Contains("Monday"));
    }

    [Fact]
    public void Bad_windows_warnings_grace_and_zone_are_errors()
    {
        var t = new TimeOnly(8, 0);
        var p = Default() with
        {
            AllowedWindows = new() { new TimeWindow(t, t) },
            WarningMinutes = new() { 5, 5 },
            LogoffGraceSeconds = -1,
            TimeZoneId = "Not/AZone",
        };
        var errors = p.Validate();
        Assert.Equal(3, errors.Count); // same start/end is allowed: it means all day
        Assert.Contains((Default() with { AllowedWindows = new() }).Validate(), e => e.Contains("At least one"));
    }

    [Fact]
    public void Unknown_day_returns_zero_minutes()
    {
        var p = new ProfileSettings();
        Assert.Equal(0, p.MinutesFor(DayOfWeek.Monday));
    }
}

public class TimeWindowTests
{
    private static TimeWindow W(int h1, int m1, int h2, int m2) => new(new TimeOnly(h1, m1), new TimeOnly(h2, m2));

    [Theory]
    [InlineData(7, 0, true)]   // start is inclusive
    [InlineData(12, 0, true)]
    [InlineData(20, 59, true)]
    [InlineData(21, 0, false)] // end is exclusive
    [InlineData(6, 59, false)]
    [InlineData(23, 30, false)]
    public void Daytime_window(int h, int m, bool expected) =>
        Assert.Equal(expected, W(7, 0, 21, 0).Contains(new TimeOnly(h, m)));

    [Theory]
    [InlineData(22, 0, true)]
    [InlineData(23, 59, true)]
    [InlineData(0, 0, true)]
    [InlineData(1, 59, true)]
    [InlineData(2, 0, false)]
    [InlineData(12, 0, false)]
    public void Overnight_window_wraps_midnight(int h, int m, bool expected) =>
        Assert.Equal(expected, W(22, 0, 2, 0).Contains(new TimeOnly(h, m)));

    [Theory]
    [InlineData(0, 0)]
    [InlineData(12, 0)]
    [InlineData(23, 59)]
    public void Same_start_and_end_means_all_day(int h, int m)
    {
        var w = W(0, 0, 0, 0);
        Assert.True(w.IsAllDay);
        Assert.True(w.Contains(new TimeOnly(h, m, 30)));
        Assert.Empty((ProfileSettings.CreateDefault("UTC") with { AllowedWindows = new() { w } }).Validate());
    }

    [Fact]
    public void ParseList_handles_one_or_many()
    {
        var list = TimeWindow.ParseList(" 07:00-08:00, 15:00 - 21:30 ,7:15-9:00");
        Assert.Equal(new[] { "07:00-08:00", "15:00-21:30", "07:15-09:00" }, list.Select(w => w.ToString()));
        Assert.Empty(TimeWindow.ParseList(""));
    }

    [Theory]
    [InlineData("7-9")]
    [InlineData("07:00")]
    [InlineData("25:00-26:00")]
    [InlineData("07:00-08:00-09:00")]
    public void ParseList_rejects_garbage(string text) =>
        Assert.Throws<FormatException>(() => TimeWindow.ParseList(text));
}
