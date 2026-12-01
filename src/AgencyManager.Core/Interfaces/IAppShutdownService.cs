namespace AgencyManager.Core.Interfaces;

public interface IAppShutdownService
{
    bool CanRestartSelf { get; }
    void RequestShutdown();
}
