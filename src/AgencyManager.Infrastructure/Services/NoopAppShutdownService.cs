using AgencyManager.Core.Interfaces;

namespace AgencyManager.Infrastructure.Services;

public sealed class NoopAppShutdownService : IAppShutdownService
{
    public bool CanRestartSelf => false;

    public void RequestShutdown()
    {
    }
}
