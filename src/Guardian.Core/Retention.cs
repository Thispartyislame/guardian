namespace Guardian.Core;

public static class Retention
{
    public const int DefaultDays = 90;
    public const int MinDays = 1;
    public const int MaxDays = 3650;

    public static int Clamp(int days) => Math.Clamp(days, MinDays, MaxDays);

    /// <summary>Anything recorded before this instant is deleted.</summary>
    public static DateTimeOffset CutoffUtc(DateTimeOffset nowUtc, int days) => nowUtc.ToUniversalTime().AddDays(-Clamp(days));
}
