using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using Guardian.Core;
using Guardian.Data;
using Guardian.Ipc;

namespace Guardian.AdminConsole;

/// <summary>
/// Reads go straight to the database (opened read-only); changes go to the service over the admin pipe,
/// so the service stays the single writer and can apply changes immediately.
/// </summary>
public partial class MainWindow : Window
{
    private readonly AdminClient _client = new(ServerCheck.Verify);
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private List<LocalAccount> _accounts = new();
    private ProfileDto? _profile;
    private List<DayRow> _days = new();
    private bool _connected;

    private static readonly DayOfWeek[] WeekOrder =
    {
        DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday,
        DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday,
    };

    public MainWindow()
    {
        InitializeComponent();
        DataFolderText.Text = GuardianPaths.DataDirectory;
        TimeZoneBox.ItemsSource = TimeZoneInfo.GetSystemTimeZones();
        FromDate.SelectedDate = DateTime.Today.AddDays(-7);
        ToDate.SelectedDate = DateTime.Today;
        Loaded += async (_, _) =>
        {
            await RefreshStatus(); // loads accounts, profile and settings once connected
            LoadLog();
            LoadAlerts();
        };
        _timer.Tick += async (_, _) => await RefreshStatus();
        _timer.Start();
    }

    private static string Local(DateTimeOffset utc) => utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture);

    private void Error(string what, Exception ex) =>
        MessageBox.Show(this, $"{what}\n\n{ex.Message}", "Guardian", MessageBoxButton.OK, MessageBoxImage.Warning);

    private static GuardianDb OpenDb() => GuardianDb.Open(GuardianPaths.DatabasePath, readOnly: true);

    // ---------------- overview ----------------
    private async Task RefreshStatus()
    {
        try
        {
            var s = await _client.CallAsync<StatusResult>(AdminCommands.Status);
            ServiceText.Text = "Guardian service is running";
            ServiceText.Foreground = System.Windows.Media.Brushes.DarkGreen;
            ServiceDetail.Text = $"Version {s.Version} · started {Local(s.StartedUtc)} · {s.ManagedUserCount} managed account(s) · " +
                                 $"{s.UnreadAlerts} warning(s) in the last 24 h";
            SessionsGrid.ItemsSource = s.Sessions.Select(x => new SessionRow(x.SessionId, x.UserName ?? "(nobody)",
                x.Managed, x.IsLocked, x.IsConnected, Local(x.SinceUtc))).ToList();
            ConnectionText.Text = $"Connected · refreshed {DateTime.Now:HH:mm:ss}";

            if (!_connected)
            {
                // First connection, or the service came back: (re)load everything that comes from it.
                _connected = true;
                await LoadAccounts();
                await LoadProfile();
                await LoadSettings();
            }
        }
        catch (UnauthorizedAccessException ex)
        {
            // Keep polling: a refusal can be momentary (e.g. during a service restart).
            Disconnected("Refusing to talk to the admin pipe", ex.Message);
        }
        catch (Exception ex)
        {
            Disconnected("Guardian service is not reachable",
                "Is it installed and running? Check Services (services.msc) for \"Guardian\". " + ex.Message);
        }
    }

    private void Disconnected(string title, string detail)
    {
        _connected = false;
        ServiceText.Text = title;
        ServiceText.Foreground = System.Windows.Media.Brushes.DarkRed;
        ServiceDetail.Text = detail;
        SessionsGrid.ItemsSource = null; // don't show stale sessions as if they were live
        ConnectionText.Text = $"Not connected · retrying · {DateTime.Now:HH:mm:ss}";
    }

    // ---------------- accounts ----------------
    private async Task LoadAccounts()
    {
        try
        {
            _accounts = (await _client.CallAsync<List<LocalAccount>>(AdminCommands.ListAccounts)).ToList();
            AccountsGrid.ItemsSource = _accounts;
        }
        catch (Exception ex) { StatusBarText.Text = "Could not load accounts: " + ex.Message; }
    }

    private async Task SetManaged(bool managed)
    {
        if (AccountsGrid.SelectedItem is not LocalAccount a) { MessageBox.Show(this, "Select an account first."); return; }
        if (managed && AccountRules.WhyCannotManage(a) is { } why) { MessageBox.Show(this, why, "Guardian"); return; }
        try
        {
            await _client.CallAsync(AdminCommands.SetManaged, new SetManagedArgs(a.Sid, managed));
            await LoadAccounts();
            await RefreshStatus();
        }
        catch (Exception ex) { Error("Could not change the account.", ex); }
    }

    private async void Manage_Click(object s, RoutedEventArgs e) => await SetManaged(true);
    private async void Unmanage_Click(object s, RoutedEventArgs e) => await SetManaged(false);
    private async void RefreshAccounts_Click(object s, RoutedEventArgs e) => await LoadAccounts();

    // ---------------- screen time profile ----------------
    private async Task LoadProfile()
    {
        try
        {
            _profile = await _client.CallAsync<ProfileDto>(AdminCommands.GetProfile, new ProfileArgs(GuardianDb.DefaultProfileId));
            var p = _profile.Settings;
            _days = WeekOrder.Select(d => new DayRow(d, p.MinutesFor(d))).ToList();
            DaysList.ItemsSource = _days;
            WindowsBox.Text = string.Join(", ", p.AllowedWindows.Select(w => w.ToString()));
            WarningsBox.Text = string.Join(", ", p.WarningMinutes);
            GraceBox.Text = p.LogoffGraceSeconds.ToString();
            TimeZoneBox.SelectedValue = p.TimeZoneId;
            SaveProfileButton.IsEnabled = true;
        }
        catch (Exception ex) { StatusBarText.Text = "Could not load screen-time settings: " + ex.Message; }
    }

    private async void SaveProfile_Click(object s, RoutedEventArgs e)
    {
        if (_profile is null)
        {
            MessageBox.Show(this, "The screen-time settings weren't loaded from the service, so nothing was saved. Reloading them now.", "Guardian");
            await LoadProfile();
            return;
        }
        try
        {
            var minutes = new Dictionary<DayOfWeek, int>();
            foreach (var d in _days)
                minutes[d.DayOfWeek] = int.TryParse(d.Minutes, out var m) ? m
                    : throw new FormatException($"{d.Day}: '{d.Minutes}' is not a number of minutes.");

            var settings = _profile.Settings with
            {
                DailyMinutes = minutes,
                AllowedWindows = TimeWindow.ParseList(WindowsBox.Text),
                WarningMinutes = WarningsBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(x => int.TryParse(x, out var v) ? v : throw new FormatException($"'{x}' is not a number of minutes.")).ToList(),
                LogoffGraceSeconds = int.TryParse(GraceBox.Text, out var g) ? g : throw new FormatException("Grace must be a number of seconds."),
                TimeZoneId = TimeZoneBox.SelectedValue as string ?? _profile.Settings.TimeZoneId,
            };
            var errors = settings.Validate();
            if (errors.Count > 0) { MessageBox.Show(this, string.Join("\n", errors), "Guardian"); return; }
            await _client.CallAsync(AdminCommands.SaveProfile, new SaveProfileArgs(_profile.Id, settings));
            await LoadProfile();
            StatusBarText.Text = "Screen-time settings saved.";
        }
        catch (Exception ex) { Error("Could not save.", ex); }
    }

    private async void ReloadProfile_Click(object s, RoutedEventArgs e) => await LoadProfile();

    // ---------------- sign-in log ----------------
    private void LoadLog()
    {
        try
        {
            using var db = OpenDb();
            var from = new DateTimeOffset(FromDate.SelectedDate ?? DateTime.Today.AddDays(-7));
            var to = new DateTimeOffset((ToDate.SelectedDate ?? DateTime.Today).AddDays(1));
            LogGrid.ItemsSource = db.GetSessionEvents(from, to, SearchBox.Text, ManagedOnlyBox.IsChecked == true)
                .Select(x => new LogRow(Local(x.AtUtc), x.Kind.ToString(), x.User?.Name ?? "", x.SessionId, x.Managed))
                .ToList();
        }
        catch (Exception ex) { StatusBarText.Text = "Could not read the log: " + ex.Message; }
    }

    private void SearchLog_Click(object s, RoutedEventArgs e) => LoadLog();

    // ---------------- alerts ----------------
    private void LoadAlerts()
    {
        try
        {
            using var db = OpenDb();
            AlertsGrid.ItemsSource = db.GetAlerts().Select(a => new AlertRow(Local(a.AtUtc), a.Severity, a.Source, a.Message)).ToList();
        }
        catch (Exception ex) { StatusBarText.Text = "Could not read alerts: " + ex.Message; }
    }

    private void RefreshAlerts_Click(object s, RoutedEventArgs e) => LoadAlerts();

    // ---------------- settings ----------------
    private async Task LoadSettings()
    {
        try { RetentionBox.Text = (await _client.CallAsync<SettingsDto>(AdminCommands.GetSettings)).RetentionDays.ToString(); }
        catch (Exception ex) { StatusBarText.Text = "Could not load settings: " + ex.Message; }
    }

    private async void SaveSettings_Click(object s, RoutedEventArgs e)
    {
        try
        {
            if (!int.TryParse(RetentionBox.Text, out var days)) throw new FormatException("Enter a number of days.");
            await _client.CallAsync(AdminCommands.SaveSettings, new SettingsDto(days));
            StatusBarText.Text = "Settings saved.";
        }
        catch (Exception ex) { Error("Could not save.", ex); }
    }

    private void OpenLogs_Click(object s, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", GuardianPaths.LogDirectory) { UseShellExecute = true }); }
        catch (Exception ex) { Error("Could not open the folder.", ex); }
    }
}
