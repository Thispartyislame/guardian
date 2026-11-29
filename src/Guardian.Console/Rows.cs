using System.ComponentModel;

namespace Guardian.AdminConsole;

// Small display rows for the grids. Times are shown in the PC's local time.

public sealed record SessionRow(int SessionId, string UserName, bool Managed, bool IsLocked, bool IsConnected, string Since);

public sealed record LogRow(string Time, string Kind, string User, int? SessionId, bool Managed);

public sealed record AlertRow(string Time, string Severity, string Source, string Message);

public sealed class DayRow(DayOfWeek day, int minutes) : INotifyPropertyChanged
{
    public DayOfWeek DayOfWeek { get; } = day;
    public string Day => DayOfWeek.ToString();

    private string _minutes = minutes.ToString();
    public string Minutes
    {
        get => _minutes;
        set { _minutes = value; PropertyChanged?.Invoke(this, new(nameof(Minutes))); PropertyChanged?.Invoke(this, new(nameof(Hours))); }
    }

    public string Hours => int.TryParse(Minutes, out var m) && m >= 0 ? $"= {m / 60}h {m % 60:00}m" : "not a number";

    public event PropertyChangedEventHandler? PropertyChanged;
}
