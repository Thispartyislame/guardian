using System.Security.Principal;
using System.Windows;

namespace Guardian.AdminConsole;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // The manifest already demands elevation; this double-checks we really hold an admin token.
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
        {
            MessageBox.Show("Guardian's console can only be opened by an administrator.", "Guardian",
                MessageBoxButton.OK, MessageBoxImage.Stop);
            Shutdown(1);
            return;
        }
        base.OnStartup(e);
        new MainWindow().Show();
    }
}
