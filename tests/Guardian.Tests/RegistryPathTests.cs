using Guardian.Core;

namespace Guardian.Tests;

public class RegistryPathTests
{
    private const string Sid = "S-1-5-21-111-222-333-1001";

    [Fact]
    public void User_path_is_split_into_hive_sid_and_inner_key()
    {
        var p = RegistryPath.Parse($@"HKEY_USERS\{Sid}\Software\Policies\Google\Chrome");
        Assert.Equal("HKEY_USERS", p.Hive);
        Assert.Equal(Sid, p.UserSid);
        Assert.Equal(@"Software\Policies\Google\Chrome", p.SubKeyInHive);
    }

    [Fact]
    public void Machine_path_has_no_user()
    {
        var p = RegistryPath.Parse(@"HKLM\SOFTWARE\Policies\Guardian");
        Assert.Equal("HKEY_LOCAL_MACHINE", p.Hive);
        Assert.Null(p.UserSid);
        Assert.Equal(@"SOFTWARE\Policies\Guardian", p.SubKeyInHive);
    }

    [Fact]
    public void Keys_to_ensure_never_include_the_users_hive_root()
    {
        var p = RegistryPath.Parse($@"HKEY_USERS\{Sid}\Software\Policies");
        Assert.Equal(new[] { $@"{Sid}\Software", $@"{Sid}\Software\Policies" }, p.KeysToEnsure());
    }

    [Fact]
    public void Keys_to_ensure_for_machine_paths_skip_nothing_but_the_hive()
    {
        var p = RegistryPath.Parse(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Guardian");
        Assert.Equal(new[] { "SOFTWARE", @"SOFTWARE\Policies", @"SOFTWARE\Policies\Guardian" }, p.KeysToEnsure());
    }

    [Theory]
    [InlineData(@"HKEY_CURRENT_USER\Software")]          // HKCU is whoever runs the code: SYSTEM, for the service
    [InlineData(@"HKEY_USERS\.DEFAULT\Software")]        // not a real user's hive
    [InlineData(@"HKEY_USERS\S-1-5-18\Software")]        // SYSTEM's hive
    [InlineData(@"Software\Policies")]
    [InlineData(@"HKLM\")]
    public void Rejects_paths_guardian_must_not_write(string path) =>
        Assert.Throws<ArgumentException>(() => RegistryPath.Parse(path));
}
