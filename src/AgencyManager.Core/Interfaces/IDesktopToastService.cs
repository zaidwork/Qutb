namespace AgencyManager.Core.Interfaces;

public interface IDesktopToastService
{
    Task ShowToastAsync(string title, string message, Action? onClick = null);
}
