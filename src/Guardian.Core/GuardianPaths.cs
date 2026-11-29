namespace Guardian.Core;

/// <summary>Well-known locations and names shared by every component.</summary>
public static class GuardianPaths
{
    public const string ServiceName = "Guardian";

    /// <summary>C:\ProgramData\Guardian. ACL: SYSTEM + Administrators only (set by the installer, re-checked by the service).</summary>
    public static string DataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Guardian");

    public static string DatabasePath => Path.Combine(DataDirectory, "guardian.db");
    public static string LogDirectory => Path.Combine(DataDirectory, "logs");

    /// <summary>Well-known SIDs (language-independent, unlike group names).</summary>
    public const string LocalSystemSid = "S-1-5-18";
    public const string AdministratorsSid = "S-1-5-32-544";
}
