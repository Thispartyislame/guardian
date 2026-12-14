using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Guardian.Core;

public enum FilterMode { Blocklist, Allowlist }

/// <summary>
/// A time-of-day window in the profile's time zone. If End is earlier than Start the window wraps past
/// midnight (e.g. 22:00-02:00). Start == End means the whole day (e.g. 00:00-00:00).
/// </summary>
public sealed record TimeWindow(TimeOnly Start, TimeOnly End)
{
    public bool IsAllDay => Start == End;

    public bool Contains(TimeOnly t) =>
        IsAllDay ? true
        : Start < End ? t >= Start && t < End
                      : t >= Start || t < End;

    public override string ToString() => $"{Start:HH\\:mm}-{End:HH\\:mm}";

    /// <summary>Parses "07:00-21:00" or a comma-separated list such as "07:00-08:00, 15:00-21:00".</summary>
    public static List<TimeWindow> ParseList(string text) =>
        text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(part =>
        {
            var bits = part.Split('-', StringSplitOptions.TrimEntries);
            if (bits.Length != 2
                || !TimeOnly.TryParseExact(bits[0], new[] { "H:mm", "HH:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var a)
                || !TimeOnly.TryParseExact(bits[1], new[] { "H:mm", "HH:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var b))
                throw new FormatException($"'{part}' should look like 07:00-21:00.");
            return new TimeWindow(a, b);
        }).ToList();
}

/// <summary>
/// Everything that is configurable per managed account. Stored as JSON in the database so adding a field
/// later needs no migration. Phase 1 only stores and edits it; screen-time enforcement starts in Phase 2,
/// website rules in Phase 3.
/// </summary>
public sealed record ProfileSettings
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public FilterMode FilterMode { get; init; } = FilterMode.Blocklist;

    /// <summary>Daily allowance in minutes per day of week.</summary>
    public Dictionary<DayOfWeek, int> DailyMinutes { get; init; } = new();

    /// <summary>Times of day when use is allowed at all. Outside them the session is locked.</summary>
    public List<TimeWindow> AllowedWindows { get; init; } = new();

    /// <summary>Warnings shown this many minutes before time runs out.</summary>
    public List<int> WarningMinutes { get; init; } = new() { 15, 5, 1 };

    /// <summary>After the lock at zero, sign the user out after this many seconds.</summary>
    public int LogoffGraceSeconds { get; init; } = 120;

    /// <summary>
    /// Schedules are evaluated in this zone, not the PC's current zone, because standard users can change
    /// the Windows time zone (they can't change the clock itself).
    /// </summary>
    public string TimeZoneId { get; init; } = TimeZoneInfo.Local.Id;

    /// <summary>Forced for the managed user's browser in Phase 3 (Cloudflare for Families: malware + adult content).</summary>
    public string FamilyDohTemplate { get; init; } = "https://family.cloudflare-dns.com/dns-query";

    public List<string> BlockedSites { get; init; } = new();
    public List<string> AllowedSites { get; init; } = new();

    /// <summary>Generic starting point: 2h on weekdays, 4h on weekends, allowed 07:00-21:00.</summary>
    public static ProfileSettings CreateDefault(string? timeZoneId = null) => new()
    {
        DailyMinutes = new()
        {
            [DayOfWeek.Monday] = 120, [DayOfWeek.Tuesday] = 120, [DayOfWeek.Wednesday] = 120,
            [DayOfWeek.Thursday] = 120, [DayOfWeek.Friday] = 120,
            [DayOfWeek.Saturday] = 240, [DayOfWeek.Sunday] = 240,
        },
        AllowedWindows = new() { new(new TimeOnly(7, 0), new TimeOnly(21, 0)) },
        TimeZoneId = timeZoneId ?? TimeZoneInfo.Local.Id,
    };

    public int MinutesFor(DayOfWeek day) => DailyMinutes.TryGetValue(day, out var m) ? m : 0;

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        foreach (DayOfWeek d in Enum.GetValues<DayOfWeek>())
        {
            if (!DailyMinutes.ContainsKey(d)) errors.Add($"No allowance set for {d}.");
            else if (DailyMinutes[d] is < 0 or > 1440) errors.Add($"{d}: allowance must be 0-1440 minutes.");
        }
        if (AllowedWindows.Count == 0) errors.Add("At least one allowed-hours window is required (use 00:00-00:00 for all day).");
        if (WarningMinutes.Any(m => m is <= 0 or > 120)) errors.Add("Warning times must be 1-120 minutes.");
        if (WarningMinutes.Distinct().Count() != WarningMinutes.Count) errors.Add("Warning times must be distinct.");
        if (LogoffGraceSeconds is < 0 or > 1800) errors.Add("Logoff grace must be 0-1800 seconds.");
        try { TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId); }
        catch (Exception) { errors.Add($"Unknown time zone '{TimeZoneId}'."); }
        return errors;
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static ProfileSettings FromJson(string json) =>
        JsonSerializer.Deserialize<ProfileSettings>(json, Json) ?? CreateDefault();
}
