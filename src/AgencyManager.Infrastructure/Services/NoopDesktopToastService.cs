using AgencyManager.Core.Interfaces;

namespace AgencyManager.Infrastructure.Services;

public sealed class NoopDesktopToastService : IDesktopToastService
{
    public Task ShowToastAsync(string title, string message, Action? onClick = null) => Task.CompletedTask;
}
