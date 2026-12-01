namespace AgencyManager.Infrastructure.Services;

/// <summary>
/// منسق أحداث القفل التلقائي الصادرة عن نظام التشغيل (مثل Win+L أو السبات) إلى جلسات الواجهة النشطة.
/// </summary>
public class SystemLockNotifier
{
    public event Action<string>? LockRequested;

    public void RequestLock(string reason)
    {
        LockRequested?.Invoke(reason);
    }
}
