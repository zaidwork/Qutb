using System.IO;
using System.Text.Json;
using AgencyManager.Core.Entities;
using AgencyManager.Core.Enums;

namespace AgencyManager.Shared.Services;

public class AgencyPreferences
{
    public string AdminGreetingName { get; set; } = "كمال";
    public string AdminRoleTitle { get; set; } = "المدير العام التنفيذي";
    public string AdminEmail { get; set; } = "admin@vividpulse.local";
    public string AgencyName { get; set; } = "Vivid Pulse";
    public string AgencySlogan { get; set; } = "Brand. Strategy. Digital.";
    public string AgencyPhone { get; set; } = "+970 599 000 000";
    public string AgencyTaxNumber { get; set; } = "700192834";
    public string AgencyAddress { get; set; } = "فلسطين - رام الله - مجمع ريحان الطبي والتجاري";

    // الأمان
    public int AutoLockMinutes { get; set; } = 15;
    public bool LockOnWake { get; set; } = true;
    public bool BiometricUnlockEnabled { get; set; } = true;

    // المظهر والتخصيص
    public string AccentColor { get; set; } = "blue"; // blue, purple, emerald, orange, graphite, custom
    public string CustomAccentHex { get; set; } = string.Empty;
    public string CustomAccentName { get; set; } = string.Empty;
    public string GlassBlurLevel { get; set; } = "high"; // high, medium, low
    public bool EnableSpringAnimations { get; set; } = true;
    public bool CompactMode { get; set; } = false;

    // المالية والفوترة
    public string PrimaryCurrency { get; set; } = "ILS";
    public string CurrencySymbol { get; set; } = "₪";
    public string SecondaryCurrency { get; set; } = "USD";
    public decimal DefaultVatRate { get; set; } = 16.0m;
    public string InvoicePrefix { get; set; } = "AG-2026-";
    public int PaymentDueDays { get; set; } = 30;

    // الإشعارات
    public int ChequeAlertDays { get; set; } = 3;
    public bool OverdueDebtAlert { get; set; } = true;
    public bool SoundEffectsEnabled { get; set; } = true;

    // التحديثات الذرّية عبر GitHub (zaidwork/Qutb)
    public bool AutoCheckUpdatesOnStartup { get; set; } = true;
    public string GitHubUpdateRepo { get; set; } = "zaidwork/Qutb";
    public string SkippedUpdateVersion { get; set; } = string.Empty;
}

public class AppState : IDisposable
{
    private static readonly string PreferencesFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AgencyManager",
        "agency_preferences.json"
    );

    private readonly object _toastLock = new();
    private CancellationTokenSource? _toastCts;
    private bool _disposed;

    public AgencyPreferences Preferences { get; private set; } = new();

    public string AdminGreetingName
    {
        get => Preferences.AdminGreetingName;
        set
        {
            Preferences.AdminGreetingName = value;
            SavePreferences();
        }
    }

    public TeamMember? CurrentUser { get; private set; }
    public string CurrentTab { get; private set; } = "Dashboard";
    public string SelectedPeriod { get; private set; } = "all"; // month, quarter, year, all
    public string SelectedPeriodLabel { get; private set; } = "كافة التعاقدات";
    public string? PendingQuickAction { get; private set; }
    public Guid? SelectedPortalContractId { get; set; }
    public Guid? PendingPreviewDocumentId { get; set; }

    public string? ToastMessage { get; private set; }
    public string ToastType { get; private set; } = "success"; // success, warning, error, info
    public bool ShowToast { get; private set; }

    private readonly HashSet<Guid> _zaidHiddenIds = new();
    public IReadOnlyCollection<Guid> ZaidHiddenIds => _zaidHiddenIds;
    public Guid? PendingZaidStreamMessageId { get; private set; }
    public string PendingZaidStreamText { get; private set; } = string.Empty;
    public List<AgencyManager.Infrastructure.Services.ZaidGeneratedPdf> PendingZaidDownloads { get; private set; } = new();
    public Guid? ActiveZaidThreadId { get; set; }

    public bool ZaidMagicHudVisible { get; private set; }
    public string ZaidMagicHudText { get; private set; } = string.Empty;

    public event Action? OnChange;
    public event Action? OnToastChanged;
    public event Func<List<AgencyManager.Infrastructure.Services.ZaidVisualStep>, Task>? OnZaidVisualSequenceRequested;

    public bool IsAuthenticated => CurrentUser != null && CurrentUser.IsActive;
    public bool IsAdmin => IsAuthenticated && CurrentUser!.Role == RoleType.Admin;

    public AppState()
    {
        LoadPreferences();
    }

    private void LoadPreferences()
    {
        try
        {
            if (File.Exists(PreferencesFilePath))
            {
                var json = File.ReadAllText(PreferencesFilePath);
                var loaded = JsonSerializer.Deserialize<AgencyPreferences>(json);
                if (loaded != null)
                {
                    if (string.IsNullOrWhiteSpace(loaded.AgencyName) ||
                        loaded.AgencyName == "وكالة الرؤية الإبداعية للحلول الرقمية" ||
                        loaded.AgencyName.Contains("Agency OS", StringComparison.OrdinalIgnoreCase))
                    {
                        loaded.AgencyName = "Vivid Pulse";
                    }
                    if (string.IsNullOrWhiteSpace(loaded.AgencySlogan) ||
                        loaded.AgencySlogan.StartsWith("تصميم البرمجيات", StringComparison.Ordinal))
                    {
                        loaded.AgencySlogan = "Brand. Strategy. Digital.";
                    }
                    Preferences = loaded;
                }
            }
        }
        catch { }
    }

    public void SavePreferences()
    {
        try
        {
            var json = JsonSerializer.Serialize(Preferences, new JsonSerializerOptions { WriteIndented = true });
            AgencyManager.Infrastructure.Services.AtomicFileWriter.WriteAllTextAtomic(PreferencesFilePath, json);
        }
        catch { }
        NotifyStateChanged();
    }

    public RoleType CurrentRole => IsAuthenticated ? CurrentUser!.Role : RoleType.Developer;

    public bool CanAccessTab(string tabName) =>
        IsAuthenticated && AgencyManager.Infrastructure.Services.RbacAuthorizationService.CanAccessTab(CurrentRole, tabName);

    public AgencyManager.Infrastructure.Services.AgencyDocumentInfo BuildDocumentInfo() => new()
    {
        AgencyName = Preferences.AgencyName,
        AgencySlogan = Preferences.AgencySlogan,
        AgencyPhone = Preferences.AgencyPhone,
        AgencyAddress = Preferences.AgencyAddress,
        AgencyTaxNumber = Preferences.AgencyTaxNumber,
        InvoicePrefix = Preferences.InvoicePrefix,
        VatRatePercent = Preferences.DefaultVatRate,
        CurrencySymbol = Preferences.CurrencySymbol
    };

    public void SetCurrentUser(TeamMember? user)
    {
        CurrentUser = user;
        if (user != null && !CanAccessTab(CurrentTab))
        {
            CurrentTab = AgencyManager.Infrastructure.Services.RbacAuthorizationService.GetDefaultLandingTab(CurrentRole);
        }
        NotifyStateChanged();
    }

    public void SetTab(string tabName)
    {
        if (!CanAccessTab(tabName))
        {
            ShowNotification("غير مصرح لحسابك بالوصول إلى هذا القسم.", "warning");
            return;
        }
        CurrentTab = tabName;
        NotifyStateChanged();
    }

    public void SetPeriod(string periodKey, string label)
    {
        SelectedPeriod = periodKey;
        SelectedPeriodLabel = label;
        NotifyStateChanged();
    }

    public void NavigateWithQuickAction(string tabName, string actionKey)
    {
        if (!CanAccessTab(tabName))
        {
            ShowNotification("غير مصرح لحسابك بتنفيذ هذا الإجراء.", "warning");
            return;
        }
        PendingQuickAction = actionKey;
        CurrentTab = tabName;
        NotifyStateChanged();
    }

    public void OpenClientPortal(Guid contractId)
    {
        if (!CanAccessTab("ClientPortal"))
        {
            ShowNotification("غير مصرح لحسابك بالوصول إلى بوابة العميل.", "warning");
            return;
        }
        SelectedPortalContractId = contractId;
        CurrentTab = "ClientPortal";
        NotifyStateChanged();
    }

    public void OpenFilesHub(Guid? previewDocumentId = null)
    {
        if (!CanAccessTab("Files"))
        {
            ShowNotification("غير مصرح لحسابك بالوصول إلى مركز الملفات.", "warning");
            return;
        }
        PendingPreviewDocumentId = previewDocumentId;
        CurrentTab = "Files";
        NotifyStateChanged();
    }

    public string? ConsumeQuickAction(string expectedAction)
    {
        if (PendingQuickAction == expectedAction)
        {
            PendingQuickAction = null;
            return expectedAction;
        }
        return null;
    }

    public string? ConsumeQuickActionWithPrefix(string prefix)
    {
        if (!string.IsNullOrEmpty(PendingQuickAction) &&
            PendingQuickAction.StartsWith(prefix, StringComparison.Ordinal))
        {
            var suffix = PendingQuickAction[prefix.Length..];
            PendingQuickAction = null;
            return suffix;
        }
        return null;
    }

    public void ShowNotification(string message, string type = "success")
    {
        if (_disposed) return;
        CancellationToken token;
        lock (_toastLock)
        {
            _toastCts?.Cancel();
            _toastCts?.Dispose();
            _toastCts = new CancellationTokenSource();
            token = _toastCts.Token;
        }

        ToastMessage = message;
        ToastType = type;
        ShowToast = true;
        NotifyToastChanged();

        // إخفاء تلقائي بعد 3.5 ثانية مع إلغاء أي مؤقت سابق (دون إطلاق OnChange حتى لا يُمسح ChangeTracker في الشاشات)
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(3500, token);
                if (!token.IsCancellationRequested && !_disposed)
                {
                    ShowToast = false;
                    NotifyToastChanged();
                }
            }
            catch (TaskCanceledException) { }
            catch (ObjectDisposedException) { }
        });
    }

    public void CloseNotification()
    {
        lock (_toastLock)
        {
            _toastCts?.Cancel();
        }
        ShowToast = false;
        NotifyToastChanged();
    }

    public void NotifyToastChanged() => OnToastChanged?.Invoke();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_toastLock)
        {
            _toastCts?.Cancel();
            _toastCts?.Dispose();
            _toastCts = null;
        }
        GC.SuppressFinalize(this);
    }

    public void NotifyStateChanged() => OnChange?.Invoke();

    public void SetZaidMagicHud(bool visible, string text = "")
    {
        ZaidMagicHudVisible = visible;
        ZaidMagicHudText = text;
        NotifyStateChanged();
    }

    public void HideZaidEntities(IEnumerable<Guid> ids)
    {
        foreach (var id in ids)
        {
            if (id != Guid.Empty) _zaidHiddenIds.Add(id);
        }
        NotifyStateChanged();
    }

    public void RevealZaidEntity(Guid id)
    {
        if (id != Guid.Empty && _zaidHiddenIds.Remove(id))
        {
            NotifyStateChanged();
        }
    }

    public void RevealAllZaidEntities()
    {
        if (_zaidHiddenIds.Count > 0)
        {
            _zaidHiddenIds.Clear();
            NotifyStateChanged();
        }
    }

    public bool IsZaidEntityHidden(Guid id) => _zaidHiddenIds.Contains(id);

    public void SetPendingZaidStream(
        Guid messageId,
        string text,
        List<AgencyManager.Infrastructure.Services.ZaidGeneratedPdf>? downloads = null)
    {
        PendingZaidStreamMessageId = messageId;
        PendingZaidStreamText = text ?? string.Empty;
        PendingZaidDownloads = downloads ?? new List<AgencyManager.Infrastructure.Services.ZaidGeneratedPdf>();
    }

    public bool IsPendingZaidStreamMessage(Guid messageId) =>
        PendingZaidStreamMessageId.HasValue && PendingZaidStreamMessageId.Value == messageId;

    public bool TryConsumePendingZaidStream(
        out Guid messageId,
        out string text,
        out List<AgencyManager.Infrastructure.Services.ZaidGeneratedPdf> downloads)
    {
        if (!PendingZaidStreamMessageId.HasValue)
        {
            messageId = Guid.Empty;
            text = string.Empty;
            downloads = new List<AgencyManager.Infrastructure.Services.ZaidGeneratedPdf>();
            return false;
        }

        messageId = PendingZaidStreamMessageId.Value;
        text = PendingZaidStreamText;
        downloads = PendingZaidDownloads.ToList();
        PendingZaidStreamMessageId = null;
        PendingZaidStreamText = string.Empty;
        PendingZaidDownloads.Clear();
        return true;
    }

    public Task TriggerZaidVisualSequenceAsync(List<AgencyManager.Infrastructure.Services.ZaidVisualStep> steps)
    {
        if (steps == null || steps.Count == 0 || OnZaidVisualSequenceRequested == null)
        {
            return Task.CompletedTask;
        }
        return OnZaidVisualSequenceRequested.Invoke(steps);
    }
}
