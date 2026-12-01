using System.Windows;
using AgencyManager.Core.Interfaces;

namespace AgencyManager.Desktop.Services;

public sealed class WpfAppShutdownService : IAppShutdownService
{
    public bool CanRestartSelf => true;

    public void RequestShutdown()
    {
        if (Application.Current != null)
        {
            Application.Current.Dispatcher.Invoke(() => Application.Current.Shutdown(0));
        }
        else
        {
            Environment.Exit(0);
        }
    }
}
