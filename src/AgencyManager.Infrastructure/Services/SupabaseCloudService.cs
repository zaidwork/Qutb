using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AgencyManager.Core.Entities;
using AgencyManager.Core.Enums;
using AgencyManager.Core.Interfaces;
using AgencyManager.Infrastructure.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace AgencyManager.Infrastructure.Services;

public sealed class PendingCloudDelete
{
    public string TableName { get; set; } = string.Empty;
    public Guid RowId { get; set; }
    public DateTime DeletedAtUtc { get; set; } = DateTime.UtcNow;
}

public sealed class CloudPortalConfig
{
    public string SupabaseUrl { get; set; } = "https://biosuurgfweocfqzrecg.supabase.co";
    public string PublishableKey { get; set; } = "sb_publishable_gRq4kCbVPiiPnPDAG5leWQ_TS1xNlxQ";
    // Official published Web Portal URL (editable in Control Center): https://vivid-pulsee.netlify.app
    public string WebPortalBaseUrl { get; set; } = AgencyManager.Core.Common.AppVersionInfo.DefaultWebPortalBaseUrl;
    public string AdminEmail { get; set; } = string.Empty;
    public string RefreshToken { get; set; } = string.Empty;
    public string AccessToken { get; set; } = string.Empty;
    public Guid? UserId { get; set; }
    public DateTime? TokenExpiresAtUtc { get; set; }
    public DateTime? LastSyncedAtUtc { get; set; }
    public DateTime? LastChatReadUtc { get; set; }
    public string AuthenticatedRole { get; set; } = string.Empty;
    public string AuthenticatedFullName { get; set; } = string.Empty;
    public Guid? LinkedEntityId { get; set; }
    public string DeviceWorkstationMode { get; set; } = string.Empty;
    public Dictionary<string, string> TablePayloadHashes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<PendingCloudDelete> PendingCloudDeletes { get; set; } = new();
}

public sealed record CloudAuthResult(
    bool Success,
    string Message,
    string? UserId = null,
    string? Email = null,
    string? Role = null,
    Guid? LinkedEntityId = null,
    string? FullName = null,
    bool IsClientPortalOnly = false);
public sealed record CloudSyncResult(bool Success, string Message, int PushedRecords = 0, int PulledUpdates = 0);
public sealed record CloudActionResult(bool Success, string Message, string? NormalizedEmail = null, bool NeedsSecretConfig = false);
public sealed record CloudPortalStatusResult(bool Reachable, bool HasAdmin, int ProfilesCount, bool BootstrapSecretConfigured = false, string? ErrorMessage = null);
public sealed record CloudDesktopAccountDto(Guid Id, string FullName, string Role, string RoleTitle, Guid? LinkedEntityId = null)
{
    public bool IsAdmin => string.Equals(Role, "admin", StringComparison.OrdinalIgnoreCase);
}

public sealed class CloudChatRoomMemberDto
{
    [JsonPropertyName("room_id")] public Guid RoomId { get; set; }
    [JsonPropertyName("user_id")] public Guid UserId { get; set; }
    [JsonPropertyName("joined_at")] public DateTime JoinedAt { get; set; }
}

public sealed class CloudProfileDto
{
    [JsonPropertyName("id")] public Guid Id { get; set; }
    [JsonPropertyName("email")] public string Email { get; set; } = string.Empty;
    [JsonPropertyName("full_name")] public string FullName { get; set; } = string.Empty;
    [JsonPropertyName("role")] public string Role { get; set; } = string.Empty;
    [JsonPropertyName("linked_entity_id")] public Guid? LinkedEntityId { get; set; }
    [JsonPropertyName("is_active")] public bool IsActive { get; set; }
    [JsonPropertyName("must_change_password")] public bool MustChangePassword { get; set; }
    [JsonPropertyName("created_at")] public DateTime CreatedAt { get; set; }
}

public sealed class CloudAdvanceRequestDto
{
    [JsonPropertyName("id")] public Guid Id { get; set; }
    [JsonPropertyName("team_member_id")] public Guid TeamMemberId { get; set; }
    [JsonPropertyName("amount")] public decimal Amount { get; set; }
    [JsonPropertyName("reason")] public string Reason { get; set; } = string.Empty;
    [JsonPropertyName("status")] public string Status { get; set; } = "pending";
    [JsonPropertyName("admin_note")] public string AdminNote { get; set; } = string.Empty;
    [JsonPropertyName("created_at")] public DateTime CreatedAt { get; set; }
}

public sealed class CloudChatRoomDto
{
    [JsonPropertyName("id")] public Guid Id { get; set; }
    [JsonPropertyName("room_type")] public string RoomType { get; set; } = string.Empty;
    [JsonPropertyName("title")] public string Title { get; set; } = string.Empty;
    [JsonPropertyName("client_id")] public Guid? ClientId { get; set; }
    [JsonPropertyName("contract_id")] public Guid? ContractId { get; set; }
    [JsonPropertyName("created_at")] public DateTime CreatedAt { get; set; }
}

public sealed class CloudChatMessageDto
{
    [JsonPropertyName("id")] public Guid Id { get; set; }
    [JsonPropertyName("room_id")] public Guid RoomId { get; set; }
    [JsonPropertyName("sender_id")] public Guid SenderId { get; set; }
    [JsonPropertyName("sender_name")] public string SenderName { get; set; } = string.Empty;
    [JsonPropertyName("sender_role")] public string SenderRole { get; set; } = string.Empty;
    [JsonPropertyName("body")] public string Body { get; set; } = string.Empty;
    [JsonPropertyName("attachment_name")] public string? AttachmentName { get; set; }
    [JsonPropertyName("attachment_url")] public string? AttachmentUrl { get; set; }
    [JsonPropertyName("is_pinned")] public bool IsPinned { get; set; }
    [JsonPropertyName("pinned_by")] public string PinnedBy { get; set; } = string.Empty;
    [JsonPropertyName("created_at")] public DateTime CreatedAt { get; set; }
}

public sealed class CloudExpenseDto
{
    [JsonPropertyName("id")] public Guid Id { get; set; }
    [JsonPropertyName("title")] public string Title { get; set; } = string.Empty;
    [JsonPropertyName("category")] public int Category { get; set; }
    [JsonPropertyName("amount")] public decimal Amount { get; set; }
    [JsonPropertyName("expense_date")] public DateTime ExpenseDate { get; set; }
    [JsonPropertyName("team_member_id")] public Guid? TeamMemberId { get; set; }
    [JsonPropertyName("notes")] public string Notes { get; set; } = string.Empty;
    [JsonPropertyName("advance_request_id")] public Guid? AdvanceRequestId { get; set; }
    [JsonPropertyName("created_at")] public DateTime CreatedAt { get; set; }
    [JsonPropertyName("updated_at")] public DateTime UpdatedAt { get; set; }
}

public sealed class CloudSubscriptionDto
{
    [JsonPropertyName("id")] public Guid Id { get; set; }
    [JsonPropertyName("service_name")] public string ServiceName { get; set; } = string.Empty;
    [JsonPropertyName("cost")] public decimal Cost { get; set; }
    [JsonPropertyName("cycle")] public int Cycle { get; set; }
    [JsonPropertyName("next_renewal_date")] public DateTime NextRenewalDate { get; set; }
    [JsonPropertyName("payment_card_or_method")] public string PaymentCardOrMethod { get; set; } = string.Empty;
    [JsonPropertyName("alert_days_before")] public int AlertDaysBefore { get; set; }
    [JsonPropertyName("is_active")] public bool IsActive { get; set; }
    [JsonPropertyName("notes")] public string Notes { get; set; } = string.Empty;
    [JsonPropertyName("created_at")] public DateTime CreatedAt { get; set; }
    [JsonPropertyName("updated_at")] public DateTime UpdatedAt { get; set; }
}

public sealed record ExpenseReconcilePlan(int PulledCount, List<Guid> ExpensesToPushIds);
public sealed record SubscriptionReconcilePlan(int PulledCount, List<Guid> IdsToPush);

/// <summary>
/// خدمة المزامنة السحابية الآمنة مع Supabase وإدارة حسابات البوابة:
/// - تخزين الإعدادات محلياً بتشفير DPAPI + AesGcm دون وضع أسرار service_role في الكود.
/// - عدم رفع أسرار الخزنة (VaultCredentials) أو تجزئات كلمات السر المحلية للسحابة نهائياً.
/// </summary>
public class SupabaseCloudService : IDisposable
{
    private const string ConfigSealPurpose = "AgencyManager.SupabaseCloudConfig.v2";
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private readonly ISecurityService _security;
    private readonly string _configPath;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly SemaphoreSlim _authLock = new(1, 1);
    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private readonly object _configFileLock = new();
    private bool _disposed;

    private string? _accessToken;
    private string? _lastSyncedCloudWatermark;
    public Guid? AuthenticatedUserId { get; private set; }
    public string? AuthenticatedEmail { get; private set; }
    public string AuthenticatedRole { get; private set; } = string.Empty;
    public string AuthenticatedFullName { get; private set; } = string.Empty;
    public Guid? LinkedEntityId { get; private set; }
    public bool IsConnected => !string.IsNullOrWhiteSpace(_accessToken);
    public bool IsAdminSession => IsConnected && string.Equals(AuthenticatedRole, "admin", StringComparison.OrdinalIgnoreCase);
    public bool IsTeamSession => IsConnected && string.Equals(AuthenticatedRole, "team_member", StringComparison.OrdinalIgnoreCase);
    public bool IsTeamWorkstationConfigured => string.Equals(Config.DeviceWorkstationMode, "team_member", StringComparison.OrdinalIgnoreCase) && Config.LinkedEntityId.HasValue;
    public bool CanUseAdminBiometricsOnThisDevice =>
        !IsTeamWorkstationConfigured &&
        (string.Equals(Config.DeviceWorkstationMode, "admin", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(Config.AuthenticatedRole, "admin", StringComparison.OrdinalIgnoreCase)) &&
        !string.IsNullOrWhiteSpace(Config.RefreshToken);
    public bool IsRealtimeConnected { get; private set; }
    public bool HasSavedSession => !string.IsNullOrWhiteSpace(Config.RefreshToken);
    public int UnreadIncomingMessagesCount { get; private set; }
    public int PendingAdvancesCount { get; private set; }
    public Guid? LatestIncomingMessageId { get; private set; }
    public string LatestIncomingMessagePreview { get; private set; } = string.Empty;
    public event Action? OnCloudStateChanged;
    public event Action<string>? OnRemoteTableChanged;
    public event Action<CloudSyncResult>? OnSyncCompleted;

    public static readonly HashSet<string> SyncedCloudTables = new(StringComparer.OrdinalIgnoreCase)
    {
        "clients",
        "team_members",
        "contracts",
        "contract_items",
        "task_items",
        "payment_records",
        "bank_checks",
        "company_expenses",
        "subscription_items",
        "lead_proposals",
        "client_brand_kits",
        "agency_custom_extensions",
        "entity_custom_values",
        "zaid_memories",
        "zaid_chat_messages"
    };

    public CloudPortalConfig Config { get; private set; }

    public SupabaseCloudService(ISecurityService security, SecurityStorageOptions? options = null, HttpClient? httpClient = null)
    {
        _security = security ?? throw new ArgumentNullException(nameof(security));
        var dir = options?.PrimaryDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AgencyManager");
        _configPath = Path.Combine(dir, "cloud_portal_config.seal");
        _ownsHttp = httpClient == null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        Config = LoadConfig();
        RestoreInMemoryFromConfig();
        AppDbContext.OnSyncableLocalEntitiesDeleted += EnqueuePendingCloudDeletes;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        AppDbContext.OnSyncableLocalEntitiesDeleted -= EnqueuePendingCloudDeletes;
        if (_ownsHttp) _http.Dispose();
        _authLock.Dispose();
        _syncLock.Dispose();
        GC.SuppressFinalize(this);
    }

    private void RestoreInMemoryFromConfig()
    {
        if (!string.IsNullOrWhiteSpace(Config.AccessToken) &&
            Config.UserId.HasValue &&
            Config.TokenExpiresAtUtc.HasValue &&
            Config.TokenExpiresAtUtc.Value > DateTime.UtcNow.AddMinutes(1))
        {
            _accessToken = Config.AccessToken;
            AuthenticatedUserId = Config.UserId;
            AuthenticatedEmail = Config.AdminEmail;
            AuthenticatedRole = string.IsNullOrWhiteSpace(Config.AuthenticatedRole) ? "admin" : Config.AuthenticatedRole;
            AuthenticatedFullName = Config.AuthenticatedFullName ?? string.Empty;
            LinkedEntityId = Config.LinkedEntityId;
        }
    }

    private void NotifyCloudStateChanged() => OnCloudStateChanged?.Invoke();

    public async Task<string?> GetValidAccessTokenAsync()
    {
        if (IsConnected &&
            Config.TokenExpiresAtUtc.HasValue &&
            Config.TokenExpiresAtUtc.Value > DateTime.UtcNow.AddMinutes(2))
        {
            return _accessToken;
        }

        if (HasSavedSession)
        {
            await TryRestoreSessionAsync();
        }

        return _accessToken;
    }

    public void SetPersistedSessionForTest(string refreshToken, Guid userId, string email)
    {
        Config.RefreshToken = refreshToken;
        Config.UserId = userId;
        Config.AdminEmail = email;
        Config.TokenExpiresAtUtc = DateTime.UtcNow.AddMinutes(30);
        SaveConfig(Config);
    }

    public void SaveConfig(CloudPortalConfig config)
    {
        lock (_configFileLock)
        {
            Config = config ?? new CloudPortalConfig();
            var sealedConfig = _security.SealRecord(JsonSerializer.Serialize(Config, JsonOpts), ConfigSealPurpose);
            AtomicFileWriter.WriteAllTextAtomic(_configPath, sealedConfig, Encoding.UTF8, restrictiveUnixMode: true);
        }
    }

    private CloudPortalConfig LoadConfig()
    {
        try
        {
            if (File.Exists(_configPath))
            {
                var sealedText = File.ReadAllText(_configPath, Encoding.UTF8);
                if (_security.TryUnsealRecord(sealedText, ConfigSealPurpose, out var json))
                {
                    return JsonSerializer.Deserialize<CloudPortalConfig>(json, JsonOpts) ?? new CloudPortalConfig();
                }
            }
        }
        catch { }
        return new CloudPortalConfig();
    }

    public Task<CloudAuthResult> SignInAdminAsync(string email, string password) =>
        SignInUnifiedAsync(email, password, requireAdmin: true);

    /// <summary>
    /// تسجيل دخول سحابي موحد على تطبيق سطح المكتب (يقبل المدير العام admin أو عضو الفريق team_member
    /// ويرفض حسابات العملاء مع توجيههم لبوابة الويب والموبايل المخصصة للعملاء).
    /// </summary>
    public async Task<CloudAuthResult> SignInUnifiedAsync(string email, string password, bool requireAdmin = false)
    {
        if (string.IsNullOrWhiteSpace(Config.SupabaseUrl) || string.IsNullOrWhiteSpace(Config.PublishableKey))
        {
            return new CloudAuthResult(false, "إعدادات رابط ومفتاح Supabase مفقودة.");
        }

        var normalizedEmail = (email ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(normalizedEmail) || string.IsNullOrEmpty(password))
        {
            return new CloudAuthResult(false, "يرجى إدخال البريد الإلكتروني وكلمة المرور.");
        }

        await _authLock.WaitAsync();
        try
        {
            var payload = JsonSerializer.Serialize(new { email = normalizedEmail, password });
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{Config.SupabaseUrl.TrimEnd('/')}/auth/v1/token?grant_type=password");
            req.Headers.Add("apikey", Config.PublishableKey);
            req.Content = new StringContent(payload, Encoding.UTF8, "application/json");

            using var resp = await _http.SendAsync(req);
            var body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
            {
                return new CloudAuthResult(false, "فشل تسجيل الدخول السحابي: تأكد من البريد الإلكتروني وكلمة المرور.");
            }

            using var doc = JsonDocument.Parse(body);
            var token = doc.RootElement.GetProperty("access_token").GetString();
            var refreshToken = doc.RootElement.TryGetProperty("refresh_token", out var rtEl) ? rtEl.GetString() : string.Empty;
            var expiresIn = doc.RootElement.TryGetProperty("expires_in", out var expEl) && expEl.TryGetInt32(out var secs) ? secs : 3600;
            var userIdStr = doc.RootElement.GetProperty("user").GetProperty("id").GetString();
            if (string.IsNullOrWhiteSpace(token) || !Guid.TryParse(userIdStr, out var userId))
            {
                return new CloudAuthResult(false, "استجابة مصادقة غير صالحة.");
            }

            using var profReq = CreateRestRequest(HttpMethod.Get, $"profiles?id=eq.{userId:D}&select=role,is_active,full_name,linked_entity_id", token);
            using var profResp = await _http.SendAsync(profReq);
            if (!profResp.IsSuccessStatusCode)
            {
                return new CloudAuthResult(false, "تعذر التحقق من صلاحيات الحساب في السحابة.");
            }
            var profBody = await profResp.Content.ReadAsStringAsync();
            using var profDoc = JsonDocument.Parse(profBody);
            if (profDoc.RootElement.ValueKind != JsonValueKind.Array || profDoc.RootElement.GetArrayLength() == 0)
            {
                return new CloudAuthResult(false, "هذا الحساب لا يملك ملف صلاحية في السحابة.");
            }

            var p = profDoc.RootElement[0];
            var role = (p.TryGetProperty("role", out var rEl) ? rEl.GetString() : null)?.Trim().ToLowerInvariant() ?? string.Empty;
            var isActive = p.TryGetProperty("is_active", out var actEl) && actEl.ValueKind == JsonValueKind.True;
            var fullName = (p.TryGetProperty("full_name", out var fnEl) ? fnEl.GetString() : null)?.Trim() ?? string.Empty;
            Guid? linkedEntityId = p.TryGetProperty("linked_entity_id", out var leEl) && leEl.ValueKind == JsonValueKind.String && Guid.TryParse(leEl.GetString(), out var parsedLinked)
                ? parsedLinked
                : null;

            if (!isActive)
            {
                return new CloudAuthResult(false, "هذا الحساب معطّل من قِبل الإدارة.");
            }

            if (role == "client")
            {
                return new CloudAuthResult(
                    false,
                    "حسابات العملاء تعمل عبر بوابة الويب والجوال المخصصة للعملاء وليس عبر برنامج فريق الوكالة.",
                    IsClientPortalOnly: true);
            }

            if (requireAdmin && role != "admin")
            {
                return new CloudAuthResult(false, "صلاحية المدير العام (admin) مطلوبة للمزامنة الإدارية الكاملة.");
            }

            if (role is not ("admin" or "team_member"))
            {
                return new CloudAuthResult(false, "دور هذا الحساب غير مدعوم في برنامج سطح المكتب.");
            }

            if (role == "team_member" && !linkedEntityId.HasValue)
            {
                return new CloudAuthResult(false, "حساب عضو الفريق غير مربوط بسجل كادر؛ يرجى مراجعة المدير العام.");
            }

            _accessToken = token;
            AuthenticatedUserId = userId;
            AuthenticatedEmail = normalizedEmail;
            AuthenticatedRole = role;
            AuthenticatedFullName = fullName;
            LinkedEntityId = linkedEntityId;

            Config.AdminEmail = AuthenticatedEmail;
            Config.AccessToken = token;
            Config.RefreshToken = string.IsNullOrWhiteSpace(refreshToken) ? Config.RefreshToken : refreshToken;
            Config.UserId = userId;
            Config.AuthenticatedRole = role;
            Config.AuthenticatedFullName = fullName;
            Config.LinkedEntityId = linkedEntityId;
            Config.DeviceWorkstationMode = role;
            Config.TokenExpiresAtUtc = DateTime.UtcNow.AddSeconds(Math.Max(120, expiresIn));
            SaveConfig(Config);
            NotifyCloudStateChanged();

            var okMsg = role == "admin"
                ? "تم الاتصال السحابي بحساب المدير بنجاح وحفظ الجلسة بأمان."
                : $"مرحباً {fullName} — تم الاتصال بحسابك الموحّد كعضو فريق وجاري سحب مهامك ومحادثاتك.";
            return new CloudAuthResult(true, okMsg, userId.ToString(), AuthenticatedEmail, role, linkedEntityId, fullName);
        }
        catch (Exception ex)
        {
            return new CloudAuthResult(false, $"تعذر الاتصال بسحابة Supabase: {ex.Message}");
        }
        finally
        {
            _authLock.Release();
        }
    }

    /// <summary>
    /// جلب قائمة حسابات سطح المكتب النشطة (الإدارة وأعضاء الفريق فقط — دون العملاء ودون كشف الإيميلات) لعرضها كبطاقات اختيار في شاشة الدخول.
    /// </summary>
    public async Task<List<CloudDesktopAccountDto>> GetDesktopLoginRosterAsync(CancellationToken ct = default)
    {
        var result = new List<CloudDesktopAccountDto>();
        if (string.IsNullOrWhiteSpace(Config.SupabaseUrl) || string.IsNullOrWhiteSpace(Config.PublishableKey))
        {
            return result;
        }

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{Config.SupabaseUrl.TrimEnd('/')}/functions/v1/admin-manage-users");
            req.Headers.Add("apikey", Config.PublishableKey);
            req.Headers.Add("x-region", "ap-northeast-1");
            req.Content = new StringContent(JsonSerializer.Serialize(new { action = "desktop_login_roster" }), Encoding.UTF8, "application/json");

            using var resp = await _http.SendAsync(req, ct);
            var text = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (!resp.IsSuccessStatusCode ||
                !root.TryGetProperty("ok", out var okEl) ||
                okEl.ValueKind != JsonValueKind.True ||
                !root.TryGetProperty("accounts", out var accEl) ||
                accEl.ValueKind != JsonValueKind.Array)
            {
                return result;
            }

            foreach (var item in accEl.EnumerateArray())
            {
                if (!item.TryGetProperty("id", out var idEl) || !Guid.TryParse(idEl.GetString(), out var accId)) continue;
                var fullName = item.TryGetProperty("full_name", out var fnEl) ? (fnEl.GetString() ?? string.Empty).Trim() : string.Empty;
                var role = item.TryGetProperty("role", out var rEl) ? (rEl.GetString() ?? string.Empty).Trim().ToLowerInvariant() : string.Empty;
                var roleTitle = item.TryGetProperty("role_title", out var rtEl) ? (rtEl.GetString() ?? string.Empty).Trim() : string.Empty;
                Guid? linkedId = item.TryGetProperty("linked_entity_id", out var leEl) && leEl.ValueKind == JsonValueKind.String && Guid.TryParse(leEl.GetString(), out var parsedLe)
                    ? parsedLe
                    : null;
                if (role is not ("admin" or "team_member")) continue;
                result.Add(new CloudDesktopAccountDto(
                    accId,
                    string.IsNullOrWhiteSpace(fullName) ? (role == "admin" ? "المدير العام" : "عضو فريق") : fullName,
                    role,
                    string.IsNullOrWhiteSpace(roleTitle) ? (role == "admin" ? "المدير العام (إدارة)" : "عضو فريق") : roleTitle,
                    linkedId));
            }
        }
        catch { }

        return result;
    }

    /// <summary>
    /// تسجيل الدخول الموحّد عبر اختيار بطاقة الحساب (account_id) وإدخال كلمة المرور فقط — يتم التحقق في الخادم دون كشف الإيميلات.
    /// </summary>
    public async Task<CloudAuthResult> SignInDesktopAccountByIdAsync(Guid accountId, string password)
    {
        if (accountId == Guid.Empty)
        {
            return new CloudAuthResult(false, "يرجى اختيار الحساب المطلوب أولاً.");
        }
        if (string.IsNullOrWhiteSpace(password))
        {
            return new CloudAuthResult(false, "يرجى إدخال كلمة المرور.");
        }
        if (string.IsNullOrWhiteSpace(Config.SupabaseUrl) || string.IsNullOrWhiteSpace(Config.PublishableKey))
        {
            return new CloudAuthResult(false, "إعدادات الاتصال السحابي غير مهيأة.");
        }

        await _authLock.WaitAsync();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{Config.SupabaseUrl.TrimEnd('/')}/functions/v1/admin-manage-users");
            req.Headers.Add("apikey", Config.PublishableKey);
            req.Headers.Add("x-region", "ap-northeast-1");
            req.Content = new StringContent(
                JsonSerializer.Serialize(new { action = "desktop_account_signin", account_id = accountId, password }),
                Encoding.UTF8,
                "application/json");

            using var resp = await _http.SendAsync(req);
            var text = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;

            var ok = resp.IsSuccessStatusCode && root.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True;
            if (!ok)
            {
                var errMsg = root.TryGetProperty("message", out var msgEl) && msgEl.ValueKind == JsonValueKind.String
                    ? msgEl.GetString() ?? "كلمة المرور غير صحيحة."
                    : "كلمة المرور غير صحيحة.";
                var clientOnly = root.TryGetProperty("client_portal_only", out var coEl) && coEl.ValueKind == JsonValueKind.True;
                return new CloudAuthResult(false, errMsg, IsClientPortalOnly: clientOnly);
            }

            var token = root.TryGetProperty("access_token", out var atEl) ? atEl.GetString() : null;
            var refreshToken = root.TryGetProperty("refresh_token", out var rtEl) ? rtEl.GetString() : null;
            var expiresIn = root.TryGetProperty("expires_in", out var expEl) && expEl.TryGetInt32(out var secs) ? secs : 3600;
            var userIdStr = root.TryGetProperty("user_id", out var uidEl) ? uidEl.GetString() : null;
            var email = root.TryGetProperty("email", out var emEl) ? (emEl.GetString() ?? string.Empty).Trim().ToLowerInvariant() : string.Empty;
            var fullName = root.TryGetProperty("full_name", out var fnEl) ? (fnEl.GetString() ?? string.Empty).Trim() : string.Empty;
            var role = root.TryGetProperty("role", out var rEl) ? (rEl.GetString() ?? string.Empty).Trim().ToLowerInvariant() : string.Empty;
            Guid? linkedEntityId = root.TryGetProperty("linked_entity_id", out var leEl) && leEl.ValueKind == JsonValueKind.String && Guid.TryParse(leEl.GetString(), out var parsedLe)
                ? parsedLe
                : null;

            if (string.IsNullOrWhiteSpace(token) || !Guid.TryParse(userIdStr, out var userId))
            {
                return new CloudAuthResult(false, "تعذر قراءة جلسة الدخول السحابية.");
            }
            if (role == "team_member" && !linkedEntityId.HasValue)
            {
                return new CloudAuthResult(false, "حساب عضو الفريق غير مربوط بسجل كادر؛ يرجى مراجعة المدير العام.");
            }

            _accessToken = token;
            AuthenticatedUserId = userId;
            AuthenticatedEmail = email;
            AuthenticatedRole = role;
            AuthenticatedFullName = fullName;
            LinkedEntityId = linkedEntityId;

            Config.AdminEmail = email;
            Config.AccessToken = token;
            Config.RefreshToken = string.IsNullOrWhiteSpace(refreshToken) ? Config.RefreshToken : refreshToken;
            Config.UserId = userId;
            Config.AuthenticatedRole = role;
            Config.AuthenticatedFullName = fullName;
            Config.LinkedEntityId = linkedEntityId;
            Config.DeviceWorkstationMode = role;
            Config.TokenExpiresAtUtc = DateTime.UtcNow.AddSeconds(Math.Max(120, expiresIn));
            SaveConfig(Config);
            NotifyCloudStateChanged();

            var okMsg = role == "admin"
                ? $"مرحباً {fullName} — تم الاتصال بحساب الإدارة بنجاح وحفظ الجلسة بأمان."
                : $"مرحباً {fullName} — تم الاتصال بحسابك الموحّد كعضو فريق وجاري سحب مهامك ومحادثاتك.";
            return new CloudAuthResult(true, okMsg, userId.ToString(), email, role, linkedEntityId, fullName);
        }
        catch (Exception ex)
        {
            return new CloudAuthResult(false, $"تعذر الاتصال بسحابة Vivid Pulse: {ex.Message}");
        }
        finally
        {
            _authLock.Release();
        }
    }

    public async Task<bool> TryRestoreSessionAsync()
    {
        if (string.IsNullOrWhiteSpace(Config.SupabaseUrl) || string.IsNullOrWhiteSpace(Config.PublishableKey))
        {
            return false;
        }

        await _authLock.WaitAsync();
        try
        {
            if (IsConnected &&
                Config.TokenExpiresAtUtc.HasValue &&
                Config.TokenExpiresAtUtc.Value > DateTime.UtcNow.AddMinutes(3))
            {
                return true;
            }

            if (string.IsNullOrWhiteSpace(Config.RefreshToken))
            {
                return false;
            }

            var payload = JsonSerializer.Serialize(new { refresh_token = Config.RefreshToken });
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{Config.SupabaseUrl.TrimEnd('/')}/auth/v1/token?grant_type=refresh_token");
            req.Headers.Add("apikey", Config.PublishableKey);
            req.Content = new StringContent(payload, Encoding.UTF8, "application/json");

            using var resp = await _http.SendAsync(req);
            if (!resp.IsSuccessStatusCode)
            {
                if ((int)resp.StatusCode is 400 or 401 or 403)
                {
                    ClearPersistedTokensLocked();
                }
                return false;
            }

            var body = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);
            var token = doc.RootElement.GetProperty("access_token").GetString();
            var nextRefresh = doc.RootElement.TryGetProperty("refresh_token", out var rtEl) ? rtEl.GetString() : Config.RefreshToken;
            var expiresIn = doc.RootElement.TryGetProperty("expires_in", out var expEl) && expEl.TryGetInt32(out var secs) ? secs : 3600;
            var userIdStr = doc.RootElement.GetProperty("user").GetProperty("id").GetString();
            var userEmail = doc.RootElement.GetProperty("user").TryGetProperty("email", out var emEl) ? emEl.GetString() : Config.AdminEmail;
            if (string.IsNullOrWhiteSpace(token) || !Guid.TryParse(userIdStr, out var userId))
            {
                return false;
            }

            // حفظ RefreshToken المدوّر فوراً قبل فحص profiles كي لا يُفقد التوكن الجديد عند انقطاع لحظي للشبكة
            if (!string.IsNullOrWhiteSpace(nextRefresh) && !string.Equals(nextRefresh, Config.RefreshToken, StringComparison.Ordinal))
            {
                Config.RefreshToken = nextRefresh;
                Config.UserId = userId;
                if (!string.IsNullOrWhiteSpace(userEmail)) Config.AdminEmail = userEmail.Trim().ToLowerInvariant();
                SaveConfig(Config);
            }

            using var profReq = CreateRestRequest(HttpMethod.Get, $"profiles?id=eq.{userId:D}&select=role,is_active,full_name,linked_entity_id", token);
            using var profResp = await _http.SendAsync(profReq);
            if (!profResp.IsSuccessStatusCode) return false;
            using var profDoc = JsonDocument.Parse(await profResp.Content.ReadAsStringAsync());
            if (profDoc.RootElement.ValueKind != JsonValueKind.Array || profDoc.RootElement.GetArrayLength() == 0)
            {
                ClearPersistedTokensLocked();
                return false;
            }

            var p = profDoc.RootElement[0];
            var role = (p.TryGetProperty("role", out var rEl) ? rEl.GetString() : null)?.Trim().ToLowerInvariant() ?? string.Empty;
            var isActive = p.TryGetProperty("is_active", out var actEl) && actEl.ValueKind == JsonValueKind.True;
            if (role is not ("admin" or "team_member") || !isActive)
            {
                ClearPersistedTokensLocked();
                return false;
            }

            var fullName = (p.TryGetProperty("full_name", out var fnEl) ? fnEl.GetString() : null)?.Trim() ?? string.Empty;
            Guid? linkedEntityId = p.TryGetProperty("linked_entity_id", out var leEl) && leEl.ValueKind == JsonValueKind.String && Guid.TryParse(leEl.GetString(), out var parsedLinked)
                ? parsedLinked
                : null;

            _accessToken = token;
            AuthenticatedUserId = userId;
            AuthenticatedEmail = string.IsNullOrWhiteSpace(userEmail) ? Config.AdminEmail : userEmail.Trim().ToLowerInvariant();
            AuthenticatedRole = role;
            AuthenticatedFullName = fullName;
            LinkedEntityId = linkedEntityId;
            Config.AdminEmail = AuthenticatedEmail;
            Config.AccessToken = token;
            if (!string.IsNullOrWhiteSpace(nextRefresh)) Config.RefreshToken = nextRefresh;
            Config.UserId = userId;
            Config.AuthenticatedRole = role;
            Config.AuthenticatedFullName = fullName;
            Config.LinkedEntityId = linkedEntityId;
            if (string.IsNullOrWhiteSpace(Config.DeviceWorkstationMode)) Config.DeviceWorkstationMode = role;
            Config.TokenExpiresAtUtc = DateTime.UtcNow.AddSeconds(Math.Max(120, expiresIn));
            SaveConfig(Config);
            NotifyCloudStateChanged();
            return true;
        }
        catch
        {
            return IsConnected;
        }
        finally
        {
            _authLock.Release();
        }
    }

    private void ClearPersistedTokensLocked()
    {
        _accessToken = null;
        AuthenticatedUserId = null;
        AuthenticatedEmail = null;
        AuthenticatedRole = string.Empty;
        AuthenticatedFullName = string.Empty;
        LinkedEntityId = null;
        Config.AccessToken = string.Empty;
        Config.RefreshToken = string.Empty;
        Config.UserId = null;
        Config.AuthenticatedRole = string.Empty;
        Config.AuthenticatedFullName = string.Empty;
        Config.TokenExpiresAtUtc = null;
        SaveConfig(Config);
        NotifyCloudStateChanged();
    }

    public void SignOutCloud()
    {
        _authLock.Wait();
        try
        {
            ClearPersistedTokensLocked();
        }
        finally
        {
            _authLock.Release();
        }
    }

    public void SwitchWorkstationAccountReset()
    {
        _authLock.Wait();
        try
        {
            Config.DeviceWorkstationMode = string.Empty;
            Config.LinkedEntityId = null;
            ClearPersistedTokensLocked();
        }
        finally
        {
            _authLock.Release();
        }
    }

    /// <summary>
    /// تطبيع صيغة أي بريد إلكتروني مخترع أو مختصر (أدمن/عميل/فريق) ليُقبل سحابياً مع تفعيل فوري دون تأكيد بريد.
    /// </summary>
    public static string NormalizeCustomPortalEmail(string? rawInput, string role)
    {
        var cleaned = (rawInput ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(cleaned) || cleaned.Any(char.IsWhiteSpace))
        {
            return string.Empty;
        }

        var fallbackDomain = role switch
        {
            "admin" => "admin.agencyos.local",
            "client" => "client.agencyos.local",
            "team_member" => "team.agencyos.local",
            _ => "agencyos.local"
        };

        if (!cleaned.Contains('@'))
        {
            return $"{cleaned}@{fallbackDomain}";
        }

        var parts = cleaned.Split('@');
        if (parts.Length != 2 || string.IsNullOrWhiteSpace(parts[0]) || string.IsNullOrWhiteSpace(parts[1]))
        {
            return string.Empty;
        }

        var normalizedDomain = parts[1].Contains('.') ? parts[1] : $"{parts[1]}.local";
        return $"{parts[0]}@{normalizedDomain}";
    }

    /// <summary>
    /// التحقق من سلامة رابط البوابة السحابية (http/https فقط) ومنع الروابط الخبيثة.
    /// </summary>
    public static string SanitizePortalUrl(string? rawUrl)
    {
        var trimmed = (rawUrl ?? string.Empty).Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return trimmed.TrimEnd('/');
        }
        return string.Empty;
    }

    public static string BuildLanPortalUrl(string hostIp, int port = 5173)
    {
        var host = (hostIp ?? string.Empty).Trim();
        return string.IsNullOrWhiteSpace(host) ? string.Empty : $"http://{host}:{port}";
    }

    public static List<string> GetLocalLanPortalUrls(int port = 5173)
    {
        var urls = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var ip = ua.Address.ToString();
                    if (ip.StartsWith("127.", StringComparison.Ordinal) ||
                        ip.StartsWith("169.254.", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    urls.Add(BuildLanPortalUrl(ip, port));
                }
            }
        }
        catch { }

        return urls.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static string BuildPortalInviteText(string fullName, string portalUrl, string email, string password, string roleLabel) =>
        $"مرحباً {fullName}\nتم تفعيل حسابكم ({roleLabel}) في بوابة Vivid Pulse السحابية:\n- رابط البوابة: {portalUrl}\n- البريد الإلكتروني: {email}\n- كلمة المرور: {password}\n(الحساب مفعّل فوراً ولا يتطلب تأكيد بريد إلكتروني).";

    public static int CountUnreadIncomingMessages(IEnumerable<CloudChatMessageDto> messages, Guid currentUserId, DateTime? sinceUtc = null) =>
        messages.Count(m =>
            m.SenderId != currentUserId &&
            (!sinceUtc.HasValue || m.CreatedAt.ToUniversalTime() > sinceUtc.Value.ToUniversalTime()));

    public async Task RefreshLiveActivitySummaryAsync()
    {
        if (!await TryRestoreSessionAsync() || !AuthenticatedUserId.HasValue || string.IsNullOrWhiteSpace(_accessToken))
        {
            return;
        }

        try
        {
            var cutoff = Config.LastChatReadUtc ?? DateTime.UtcNow.AddDays(-7);
            var recentMsgs = await GetTableAsync<CloudChatMessageDto>(
                $"chat_messages?select=id,room_id,sender_id,sender_name,sender_role,body,attachment_name,attachment_url,created_at&order=created_at.desc&limit=50");
            var unread = recentMsgs
                .Where(m => m.SenderId != AuthenticatedUserId.Value && m.CreatedAt.ToUniversalTime() > cutoff.ToUniversalTime())
                .ToList();

            var pendingAdvs = await GetAdvanceRequestsAsync();
            var nextUnread = unread.Count;
            var nextAdv = pendingAdvs.Count(a => a.Status == "pending");
            var newest = unread.FirstOrDefault();
            var changed = nextUnread != UnreadIncomingMessagesCount ||
                          nextAdv != PendingAdvancesCount ||
                          newest?.Id != LatestIncomingMessageId;

            UnreadIncomingMessagesCount = nextUnread;
            PendingAdvancesCount = nextAdv;
            if (newest != null)
            {
                LatestIncomingMessageId = newest.Id;
                LatestIncomingMessagePreview = $"{newest.SenderName}: {newest.Body}";
            }
            if (changed) NotifyCloudStateChanged();
        }
        catch { }
    }

    public void MarkChatReadNow()
    {
        lock (_configFileLock)
        {
            Config.LastChatReadUtc = DateTime.UtcNow;
            UnreadIncomingMessagesCount = 0;
            SaveConfig(Config);
        }
        NotifyCloudStateChanged();
    }

    /// <summary>
    /// استعلام بصمة فائق السرعة (استعلام واحد ~120 بايت) عبر دالة get_cloud_sync_watermark
    /// لكشف أي إضافة/تعديل/حذف في السحابة دون إجراء مزامنة ثقيلة عند عدم وجود تغييرات.
    /// </summary>
    public async Task<string?> GetCloudSyncWatermarkAsync(CancellationToken ct = default)
    {
        if (!await TryRestoreSessionAsync() || !IsConnected || string.IsNullOrWhiteSpace(_accessToken))
        {
            return null;
        }
        try
        {
            using var req = CreateRestRequest(HttpMethod.Post, "rpc/get_cloud_sync_watermark", _accessToken);
            req.Content = new StringContent("{}", Encoding.UTF8, "application/json");
            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("watermark", out var wm) &&
                wm.ValueKind == JsonValueKind.String)
            {
                return wm.GetString();
            }
            return null;
        }
        catch
        {
            return null;
        }
    }

    public async Task<bool> HasRemoteCloudChangesAsync(CancellationToken ct = default)
    {
        if (IsTeamSession)
        {
            return true;
        }
        var current = await GetCloudSyncWatermarkAsync(ct);
        if (string.IsNullOrWhiteSpace(current)) return false;
        return string.IsNullOrWhiteSpace(_lastSyncedCloudWatermark) ||
               !string.Equals(current, _lastSyncedCloudWatermark, StringComparison.Ordinal);
    }

    /// <summary>
    /// مستمع WebSocket فوري (Supabase Realtime postgres_changes) — يعمل بصفر استهلاك أثناء الخمول
    /// ويطلق OnRemoteTableChanged خلال أجزاء من الثانية فور أي تغيير من تطبيق الهاتف أو البوابة.
    /// </summary>
    public async Task RunRealtimeListenerAsync(CancellationToken ct)
    {
        int backoffSeconds = 3;
        while (!ct.IsCancellationRequested && !_disposed)
        {
            try
            {
                if (!await TryRestoreSessionAsync() || !IsConnected || string.IsNullOrWhiteSpace(_accessToken))
                {
                    IsRealtimeConnected = false;
                    await Task.Delay(TimeSpan.FromSeconds(5), ct);
                    continue;
                }

                var baseUrl = Config.SupabaseUrl.Trim().TrimEnd('/');
                if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var httpUri) || string.IsNullOrWhiteSpace(httpUri.Host))
                {
                    await Task.Delay(TimeSpan.FromSeconds(15), ct);
                    continue;
                }

                var wsScheme = httpUri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ? "wss" : "ws";
                var wsUrl = $"{wsScheme}://{httpUri.Host}/realtime/v1/websocket?apikey={Uri.EscapeDataString(Config.PublishableKey)}&vsn=1.0.0";

                using var ws = new ClientWebSocket();
                ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(25);
                using var connCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                using var sendLock = new SemaphoreSlim(1, 1);

                async Task SendJsonAsync(object payload, CancellationToken sendCt)
                {
                    var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOpts));
                    await sendLock.WaitAsync(sendCt);
                    try
                    {
                        if (ws.State == WebSocketState.Open)
                        {
                            await ws.SendAsync(bytes, WebSocketMessageType.Text, true, sendCt);
                        }
                    }
                    finally
                    {
                        sendLock.Release();
                    }
                }

                await ws.ConnectAsync(new Uri(wsUrl), connCts.Token);
                var tokenAtJoin = _accessToken;
                int msgRef = 1;

                await SendJsonAsync(new
                {
                    topic = "realtime:public",
                    @event = "phx_join",
                    payload = new
                    {
                        config = new
                        {
                            broadcast = new { self = false },
                            presence = new { key = "" },
                            postgres_changes = new[] { new { @event = "*", schema = "public" } }
                        },
                        access_token = tokenAtJoin
                    },
                    @ref = (msgRef++).ToString()
                }, connCts.Token);

                IsRealtimeConnected = true;
                backoffSeconds = 3;
                try { OnRemoteTableChanged?.Invoke("__reconnected__"); } catch { }

                // مهمة نبض خفيفة + تحديث التوكن عند تجديد الجلسة
                var heartbeatTask = Task.Run(async () =>
                {
                    try
                    {
                        using var hbTimer = new PeriodicTimer(TimeSpan.FromSeconds(25));
                        while (await hbTimer.WaitForNextTickAsync(connCts.Token))
                        {
                            if (ws.State != WebSocketState.Open) break;
                            await SendJsonAsync(new
                            {
                                topic = "phoenix",
                                @event = "heartbeat",
                                payload = new { },
                                @ref = (msgRef++).ToString()
                            }, connCts.Token);

                            if (!string.IsNullOrWhiteSpace(_accessToken) && !string.Equals(_accessToken, tokenAtJoin, StringComparison.Ordinal))
                            {
                                tokenAtJoin = _accessToken;
                                await SendJsonAsync(new
                                {
                                    topic = "realtime:public",
                                    @event = "access_token",
                                    payload = new { access_token = tokenAtJoin },
                                    @ref = (msgRef++).ToString()
                                }, connCts.Token);
                            }
                        }
                    }
                    catch { }
                }, connCts.Token);

                var buffer = new byte[16 * 1024];
                while (ws.State == WebSocketState.Open && !connCts.Token.IsCancellationRequested)
                {
                    using var ms = new MemoryStream();
                    WebSocketReceiveResult recv;
                    do
                    {
                        recv = await ws.ReceiveAsync(buffer, connCts.Token);
                        if (recv.MessageType == WebSocketMessageType.Close) break;
                        if (recv.Count > 0) ms.Write(buffer, 0, recv.Count);
                    } while (!recv.EndOfMessage && ms.Length < 1024 * 1024);

                    if (recv.MessageType == WebSocketMessageType.Close) break;
                    if (ms.Length == 0) continue;

                    try
                    {
                        using var doc = JsonDocument.Parse(ms.ToArray());
                        var root = doc.RootElement;
                        if (root.TryGetProperty("event", out var evEl) &&
                            string.Equals(evEl.GetString(), "postgres_changes", StringComparison.OrdinalIgnoreCase) &&
                            root.TryGetProperty("payload", out var payEl) &&
                            payEl.TryGetProperty("data", out var dataEl) &&
                            dataEl.TryGetProperty("table", out var tblEl))
                        {
                            var tbl = tblEl.GetString();
                            if (!string.IsNullOrWhiteSpace(tbl))
                            {
                                try { OnRemoteTableChanged?.Invoke(tbl); } catch { }
                            }
                        }
                    }
                    catch { }
                }

                connCts.Cancel();
                try { await heartbeatTask; } catch { }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                // إعادة اتصال هادئة عند انقطاع الشبكة أو استيقاظ الجهاز
            }
            finally
            {
                IsRealtimeConnected = false;
            }

            if (!ct.IsCancellationRequested && !_disposed)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(backoffSeconds), ct); } catch { break; }
                backoffSeconds = Math.Min(20, backoffSeconds * 2);
            }
        }
    }

    private static readonly System.Text.RegularExpressions.Regex SafeStoragePathRegex =
        new(@"^(chat|deliverables)/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/[A-Za-z0-9._-]+$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    public static bool IsSafeStoragePath(string? storagePath)
    {
        if (string.IsNullOrWhiteSpace(storagePath)) return false;
        var clean = storagePath.Trim().TrimStart('/');
        if (clean.Contains("..", StringComparison.Ordinal) ||
            clean.Contains('\\') ||
            clean.Contains('?') ||
            clean.Contains('#') ||
            clean.Any(char.IsControl))
        {
            return false;
        }
        return SafeStoragePathRegex.IsMatch(clean);
    }

    public async Task<string?> GetSignedAttachmentUrlAsync(string? storagePath)
    {
        if (!IsSafeStoragePath(storagePath) || !IsConnected || string.IsNullOrWhiteSpace(_accessToken))
        {
            return null;
        }
        try
        {
            var clean = storagePath!.Trim().TrimStart('/');
            var escapedPath = string.Join('/', clean.Split('/').Select(Uri.EscapeDataString));
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{Config.SupabaseUrl.TrimEnd('/')}/storage/v1/object/sign/portal-files/{escapedPath}");
            req.Headers.Add("apikey", Config.PublishableKey);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
            req.Content = new StringContent("{\"expiresIn\":900}", Encoding.UTF8, "application/json");
            using var resp = await _http.SendAsync(req);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var signedPath = doc.RootElement.TryGetProperty("signedURL", out var sp) ? sp.GetString() : null;
            if (string.IsNullOrWhiteSpace(signedPath)) return null;
            return signedPath.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? signedPath
                : $"{Config.SupabaseUrl.TrimEnd('/')}/storage/v1{signedPath}";
        }
        catch
        {
            return null;
        }
    }

    public async Task<CloudPortalStatusResult> GetCloudPortalStatusAsync()
    {
        try
        {
            using var doc = await CallEdgeFunctionAsync(new { action = "portal_status" });
            var root = doc.RootElement;
            var ok = root.TryGetProperty("ok", out var okEl) && okEl.GetBoolean();
            if (!ok)
            {
                var err = root.TryGetProperty("message", out var msgEl) ? msgEl.GetString() : "تعذر فحص حالة السحابة";
                return new CloudPortalStatusResult(false, false, 0, false, err);
            }

            var hasAdmin = root.TryGetProperty("has_admin", out var ha) && ha.GetBoolean();
            var count = root.TryGetProperty("profiles_count", out var pc) ? pc.GetInt32() : 0;
            var secretOk = root.TryGetProperty("bootstrap_secret_configured", out var sc) && sc.GetBoolean();
            return new CloudPortalStatusResult(true, hasAdmin, count, secretOk);
        }
        catch (Exception ex)
        {
            return new CloudPortalStatusResult(false, false, 0, false, ex.Message);
        }
    }

    public async Task<CloudActionResult> BootstrapFirstAdminAsync(string bootstrapSecret, string rawEmail, string password, string fullName)
    {
        var normalizedEmail = NormalizeCustomPortalEmail(rawEmail, "admin");
        if (string.IsNullOrWhiteSpace(normalizedEmail))
        {
            return new CloudActionResult(false, "يرجى إدخال صيغة بريد إلكتروني أو اسم مستخدم صالحة.");
        }
        if (string.IsNullOrWhiteSpace(password) || password.Length < 8)
        {
            return new CloudActionResult(false, "كلمة مرور الأدمن الأول يجب أن تتكون من 8 أحرف على الأقل.");
        }

        using var doc = await CallEdgeFunctionAsync(
            new
            {
                action = "bootstrap_first_admin",
                email = normalizedEmail,
                password,
                full_name = string.IsNullOrWhiteSpace(fullName) ? "المدير العام" : fullName.Trim()
            },
            bootstrapSecret: bootstrapSecret?.Trim());

        var res = ParseActionResult(doc) with { NormalizedEmail = normalizedEmail };
        if (res.Success)
        {
            var loginRes = await SignInAdminAsync(normalizedEmail, password);
            if (loginRes.Success)
            {
                return new CloudActionResult(true, $"تم تأسيس حساب الأدمن ({normalizedEmail}) والاتصال تلقائياً بنجاح.", normalizedEmail);
            }
        }
        return res;
    }

    private static readonly DateTime LegacyBaselineUtc = new(2020, 1, 2, 0, 0, 0, DateTimeKind.Utc);

    public static DateTime NormalizeSyncTimestamp(DateTime dt)
    {
        var utc = dt.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(dt, DateTimeKind.Utc)
            : dt.ToUniversalTime();
        return utc <= LegacyBaselineUtc ? DateTime.UtcNow : utc;
    }

    /// <summary>
    /// بناء حمولة عضو فريق آمنة للمزامنة السحابية دون أي حقول كلمات سر محلية (PasswordHash / AccessPinHash).
    /// </summary>
    public static object ToSafeCloudTeamMemberDto(TeamMember m) => new
    {
        id = m.Id,
        full_name = m.FullName,
        username = m.Username,
        role_type = (int)m.Role,
        custom_role_key = m.CustomRoleKey ?? string.Empty,
        custom_role_title = m.CustomRoleTitle ?? string.Empty,
        phone = m.Phone,
        email = m.Email,
        monthly_rate_or_salary = m.MonthlyRateOrSalary,
        is_active = m.IsActive,
        created_at = m.CreatedAt.ToUniversalTime(),
        updated_at = NormalizeSyncTimestamp(m.UpdatedAtUtc)
    };

    /// <summary>
    /// مقارنة بصمة محتوى الجدول ضد آخر دفعة سحابية لتفادي إعادة الرفع وإطلاق أحداث Realtime المتكررة عند عدم وجود تغييرات.
    /// </summary>
    public bool HasTablePayloadChanged(string tableName, object stablePayload, out string contentHash)
    {
        var json = JsonSerializer.Serialize(stablePayload, JsonOpts);
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        contentHash = Convert.ToHexString(digest);

        lock (_configFileLock)
        {
            if (Config.TablePayloadHashes == null || !Config.TablePayloadHashes.TryGetValue(tableName, out var existing))
            {
                return true;
            }
            return !string.Equals(existing, contentHash, StringComparison.Ordinal);
        }
    }

    public void MarkTablePayloadPushed(string tableName, string contentHash)
    {
        lock (_configFileLock)
        {
            Config.TablePayloadHashes ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Config.TablePayloadHashes[tableName] = contentHash;
            SaveConfig(Config);
        }
    }

    private async Task<int> UpsertTableIfChangedAsync<T>(string tableName, object stablePayload, List<T> upsertRows, string conflictColumn = "id", bool forcePush = false)
    {
        if (upsertRows.Count == 0)
        {
            return 0;
        }
        var changed = HasTablePayloadChanged(tableName, stablePayload, out var newHash);
        if (!changed && !forcePush)
        {
            return 0;
        }
        var pushed = await UpsertTableAsync(tableName, upsertRows, conflictColumn);
        MarkTablePayloadPushed(tableName, newHash);
        return pushed;
    }

    private static readonly HashSet<string> DeletableCloudTables = new(StringComparer.OrdinalIgnoreCase)
    {
        "clients",
        "team_members",
        "contracts",
        "contract_items",
        "task_items",
        "payment_records",
        "bank_checks",
        "company_expenses",
        "subscription_items",
        "lead_proposals",
        "zaid_memories",
        "zaid_chat_messages",
        "agency_custom_extensions",
        "entity_custom_values"
    };

    private static readonly Dictionary<string, int> CloudDeleteOrderPriority = new(StringComparer.OrdinalIgnoreCase)
    {
        ["payment_records"] = 1,
        ["bank_checks"] = 2,
        ["task_items"] = 3,
        ["contract_items"] = 4,
        ["contracts"] = 5,
        ["company_expenses"] = 6,
        ["subscription_items"] = 7,
        ["lead_proposals"] = 8,
        ["entity_custom_values"] = 9,
        ["agency_custom_extensions"] = 10,
        ["zaid_chat_messages"] = 11,
        ["zaid_memories"] = 12,
        ["team_members"] = 20,
        ["clients"] = 21
    };

    public void EnqueuePendingCloudDeletes(IReadOnlyList<(string TableName, Guid Id)> items)
    {
        if (items == null || items.Count == 0 || _disposed) return;
        lock (_configFileLock)
        {
            Config.PendingCloudDeletes ??= new List<PendingCloudDelete>();
            bool added = false;
            foreach (var (tbl, id) in items)
            {
                if (id == Guid.Empty || !DeletableCloudTables.Contains(tbl)) continue;
                if (!Config.PendingCloudDeletes.Any(p => p.RowId == id && string.Equals(p.TableName, tbl, StringComparison.OrdinalIgnoreCase)))
                {
                    Config.PendingCloudDeletes.Add(new PendingCloudDelete
                    {
                        TableName = tbl,
                        RowId = id,
                        DeletedAtUtc = DateTime.UtcNow
                    });
                    added = true;
                }
            }
            if (added)
            {
                SaveConfig(Config);
            }
        }
    }

    private HashSet<string> GetPendingDeleteKeySet()
    {
        lock (_configFileLock)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Config.PendingCloudDeletes != null)
            {
                foreach (var p in Config.PendingCloudDeletes)
                {
                    set.Add($"{p.TableName}:{p.RowId:D}");
                }
            }
            return set;
        }
    }

    private async Task<int> FlushPendingCloudDeletesAsync(bool includeParentEntities)
    {
        List<PendingCloudDelete> snapshot;
        lock (_configFileLock)
        {
            if (Config.PendingCloudDeletes == null || Config.PendingCloudDeletes.Count == 0) return 0;
            snapshot = Config.PendingCloudDeletes
                .Where(p => includeParentEntities || (!string.Equals(p.TableName, "team_members", StringComparison.OrdinalIgnoreCase) &&
                                                      !string.Equals(p.TableName, "clients", StringComparison.OrdinalIgnoreCase)))
                .OrderBy(p => CloudDeleteOrderPriority.TryGetValue(p.TableName, out var prio) ? prio : 15)
                .ToList();
        }

        if (snapshot.Count == 0) return 0;
        int deletedCount = 0;
        var succeeded = new List<PendingCloudDelete>();
        foreach (var item in snapshot)
        {
            if (await TryDeleteCloudRowAsync(item.TableName, item.RowId))
            {
                succeeded.Add(item);
                deletedCount++;
            }
        }

        if (succeeded.Count > 0)
        {
            lock (_configFileLock)
            {
                if (Config.PendingCloudDeletes != null)
                {
                    foreach (var done in succeeded)
                    {
                        Config.PendingCloudDeletes.RemoveAll(p =>
                            p.RowId == done.RowId &&
                            string.Equals(p.TableName, done.TableName, StringComparison.OrdinalIgnoreCase));
                    }
                    SaveConfig(Config);
                }
            }
        }
        return deletedCount;
    }

    public async Task<bool> TryDeleteCloudRowAsync(string tableName, Guid id)
    {
        if (!DeletableCloudTables.Contains(tableName)) return false;
        if (id == Guid.Empty || !IsConnected || string.IsNullOrWhiteSpace(_accessToken)) return false;
        try
        {
            using var req = CreateRestRequest(HttpMethod.Delete, $"{tableName}?id=eq.{id:D}", _accessToken);
            using var resp = await _http.SendAsync(req);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> TryDeleteCloudZaidThreadAsync(Guid threadId)
    {
        if (!IsConnected || string.IsNullOrWhiteSpace(_accessToken)) return false;
        try
        {
            using var req = CreateRestRequest(HttpMethod.Delete, $"zaid_chat_messages?thread_id=eq.{threadId:D}", _accessToken);
            using var resp = await _http.SendAsync(req);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private async Task<int> TryUpsertOptionalTableIfChangedAsync<T>(string tableName, object stablePayload, List<T> upsertRows, string conflictColumn = "id")
    {
        try
        {
            return await UpsertTableIfChangedAsync(tableName, stablePayload, upsertRows, conflictColumn);
        }
        catch
        {
            // الجدول الاختياري غير مفعّل بعد على السحابة — تخطّي صامت بدون كسر المزامنة الأساسية
            return 0;
        }
    }

    /// <summary>
    /// ضمان وجود عمود ربط السلف ومؤشر منع التكرار في قواعد SQLite المنشأة مسبقاً.
    /// </summary>
    public static void EnsureLocalExpenseSchema(SqliteConnection conn)
    {
        using (var existsCmd = conn.CreateCommand())
        {
            existsCmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='CompanyExpenses';";
            if (existsCmd.ExecuteScalar() is null) return;
        }

        bool hasColumn = false;
        using (var pragma = conn.CreateCommand())
        {
            pragma.CommandText = "PRAGMA table_info(CompanyExpenses);";
            using var reader = pragma.ExecuteReader();
            while (reader.Read())
            {
                if (string.Equals(reader.GetString(1), "AdvanceRequestId", StringComparison.OrdinalIgnoreCase))
                {
                    hasColumn = true;
                    break;
                }
            }
        }

        if (!hasColumn)
        {
            using var alter = conn.CreateCommand();
            alter.CommandText = "ALTER TABLE CompanyExpenses ADD COLUMN AdvanceRequestId TEXT NULL;";
            alter.ExecuteNonQuery();
        }

        using var idx = conn.CreateCommand();
        idx.CommandText = "CREATE UNIQUE INDEX IF NOT EXISTS uq_CompanyExpenses_AdvanceRequestId ON CompanyExpenses(AdvanceRequestId) WHERE AdvanceRequestId IS NOT NULL;";
        idx.ExecuteNonQuery();
    }

    /// <summary>
    /// [LOG-02] ضمان وجود عمود UpdatedAtUtc في الجداول المحلية القابلة للمزامنة لمنع تعارض وطمس التعديلات متعددة الأجهزة.
    /// </summary>
    public static void EnsureLocalSyncTimestampSchema(SqliteConnection conn)
    {
        string[] tables = ["Clients", "TeamMembers", "Contracts", "BankChecks", "PaymentRecords", "TaskItems"];
        foreach (var table in tables)
        {
            using (var existsCmd = conn.CreateCommand())
            {
                existsCmd.CommandText = $"SELECT 1 FROM sqlite_master WHERE type='table' AND name='{table}';";
                if (existsCmd.ExecuteScalar() is null) continue;
            }

            bool hasCol = false;
            using (var pragma = conn.CreateCommand())
            {
                pragma.CommandText = $"PRAGMA table_info({table});";
                using var reader = pragma.ExecuteReader();
                while (reader.Read())
                {
                    if (string.Equals(reader.GetString(1), "UpdatedAtUtc", StringComparison.OrdinalIgnoreCase))
                    {
                        hasCol = true;
                        break;
                    }
                }
            }

            if (!hasCol)
            {
                using var alter = conn.CreateCommand();
                alter.CommandText = $"ALTER TABLE {table} ADD COLUMN UpdatedAtUtc TEXT NOT NULL DEFAULT '2020-01-01 00:00:00';";
                alter.ExecuteNonQuery();
            }
        }
    }

    private static ExpenseCategory ClampExpenseCategory(int raw) =>
        Enum.IsDefined(typeof(ExpenseCategory), raw) ? (ExpenseCategory)raw : ExpenseCategory.Other;

    private static BillingCycle ClampBillingCycle(int raw) =>
        Enum.IsDefined(typeof(BillingCycle), raw) ? (BillingCycle)raw : BillingCycle.Monthly;

    /// <summary>
    /// إدراج أو ربط مصروف سلفة معتمد محلياً بدون تكرار عبر AdvanceRequestId أو المعرف السحابي.
    /// </summary>
    public static bool UpsertLocalAdvanceExpense(AppDbContext db, CloudExpenseDto cloudExp)
    {
        var tracked = db.CompanyExpenses.Local.FirstOrDefault(e =>
            e.Id == cloudExp.Id ||
            (cloudExp.AdvanceRequestId.HasValue && e.AdvanceRequestId == cloudExp.AdvanceRequestId.Value));

        var existing = tracked ?? db.CompanyExpenses.FirstOrDefault(e =>
            e.Id == cloudExp.Id ||
            (cloudExp.AdvanceRequestId.HasValue && e.AdvanceRequestId == cloudExp.AdvanceRequestId.Value));

        if (existing != null)
        {
            if (cloudExp.AdvanceRequestId.HasValue && !existing.AdvanceRequestId.HasValue)
            {
                existing.AdvanceRequestId = cloudExp.AdvanceRequestId;
            }
            return false;
        }

        if (cloudExp.Amount <= 0m) return false;

        db.CompanyExpenses.Add(new CompanyExpense
        {
            Id = cloudExp.Id == Guid.Empty ? Guid.NewGuid() : cloudExp.Id,
            Title = cloudExp.Title,
            Category = ClampExpenseCategory(cloudExp.Category),
            Amount = cloudExp.Amount,
            ExpenseDate = cloudExp.ExpenseDate.ToLocalTime(),
            TeamMemberId = cloudExp.TeamMemberId,
            PaymentMethod = PaymentMethod.Cash,
            ReceiptReferenceOrNote = cloudExp.Notes ?? string.Empty,
            AdvanceRequestId = cloudExp.AdvanceRequestId,
            CreatedAt = cloudExp.CreatedAt == default ? DateTime.Now : cloudExp.CreatedAt.ToLocalTime()
        });
        return true;
    }

    private static bool DatesCloseUtc(DateTime localDt, DateTime cloudUtc) =>
        Math.Abs((localDt.ToUniversalTime() - cloudUtc.ToUniversalTime()).TotalSeconds) <= 2.0;

    private static bool ExpenseMatches(CompanyExpense local, CloudExpenseDto cloud) =>
        string.Equals(local.Title, cloud.Title, StringComparison.Ordinal) &&
        (int)local.Category == cloud.Category &&
        local.Amount == cloud.Amount &&
        DatesCloseUtc(local.ExpenseDate, cloud.ExpenseDate) &&
        local.TeamMemberId == cloud.TeamMemberId &&
        string.Equals(local.ReceiptReferenceOrNote ?? string.Empty, cloud.Notes ?? string.Empty, StringComparison.Ordinal) &&
        local.AdvanceRequestId == cloud.AdvanceRequestId;

    private static bool SubscriptionMatches(SubscriptionItem local, CloudSubscriptionDto cloud) =>
        string.Equals(local.ServiceName, cloud.ServiceName, StringComparison.Ordinal) &&
        local.Cost == cloud.Cost &&
        (int)local.Cycle == cloud.Cycle &&
        DatesCloseUtc(local.NextRenewalDate, cloud.NextRenewalDate) &&
        string.Equals(local.PaymentCardOrMethod ?? string.Empty, cloud.PaymentCardOrMethod ?? string.Empty, StringComparison.Ordinal) &&
        local.AlertDaysBefore == cloud.AlertDaysBefore &&
        local.IsActive == cloud.IsActive &&
        string.Equals(local.Notes ?? string.Empty, cloud.Notes ?? string.Empty, StringComparison.Ordinal);

    /// <summary>
    /// تسوية ثنائية الاتجاه للمصروفات: تسحب السجلات المضافة من الويب/السلف وتدفع فقط السجلات الجديدة أو المعدلة محلياً.
    /// </summary>
    public static ExpenseReconcilePlan ReconcileExpenses(
        AppDbContext db,
        IEnumerable<CloudExpenseDto> cloudExpenses,
        DateTime? lastSyncedAtUtc)
    {
        var locals = db.CompanyExpenses.ToList();
        var localById = locals.ToDictionary(e => e.Id);
        var localByAdv = locals
            .Where(e => e.AdvanceRequestId.HasValue)
            .GroupBy(e => e.AdvanceRequestId!.Value)
            .ToDictionary(g => g.Key, g => g.First());

        var cloudList = cloudExpenses.ToList();
        var cloudById = cloudList.ToDictionary(c => c.Id);
        var cloudAdvIds = cloudList
            .Where(c => c.AdvanceRequestId.HasValue)
            .Select(c => c.AdvanceRequestId!.Value)
            .ToHashSet();

        int pulled = 0;
        var toPush = new HashSet<Guid>();

        foreach (var ce in cloudList)
        {
            if (localById.TryGetValue(ce.Id, out var local))
            {
                if (!ExpenseMatches(local, ce))
                {
                    if (ce.Amount > 0m && lastSyncedAtUtc.HasValue && ce.UpdatedAt.ToUniversalTime() > lastSyncedAtUtc.Value.AddSeconds(5))
                    {
                        local.Title = ce.Title;
                        local.Category = ClampExpenseCategory(ce.Category);
                        local.Amount = ce.Amount;
                        local.ExpenseDate = ce.ExpenseDate.ToLocalTime();
                        local.TeamMemberId = ce.TeamMemberId;
                        local.ReceiptReferenceOrNote = ce.Notes ?? string.Empty;
                        local.AdvanceRequestId = ce.AdvanceRequestId;
                        pulled++;
                    }
                    else
                    {
                        toPush.Add(local.Id);
                    }
                }
                continue;
            }

            if (ce.AdvanceRequestId.HasValue && localByAdv.TryGetValue(ce.AdvanceRequestId.Value, out _))
            {
                continue; // سلفة معتمدة مقيدة مسبقاً محلياً بمعرّف آخر، نتجنب أي ازدواج
            }

            bool isNewFromCloud = ce.AdvanceRequestId.HasValue ||
                                  !lastSyncedAtUtc.HasValue ||
                                  ce.CreatedAt.ToUniversalTime() > lastSyncedAtUtc.Value.AddSeconds(-5) ||
                                  ce.UpdatedAt.ToUniversalTime() > lastSyncedAtUtc.Value.AddSeconds(-5);

            if (isNewFromCloud && UpsertLocalAdvanceExpense(db, ce))
            {
                pulled++;
            }
        }

        foreach (var local in locals)
        {
            if (cloudById.ContainsKey(local.Id)) continue;
            if (local.AdvanceRequestId.HasValue && cloudAdvIds.Contains(local.AdvanceRequestId.Value)) continue;
            toPush.Add(local.Id);
        }

        return new ExpenseReconcilePlan(pulled, toPush.ToList());
    }

    /// <summary>
    /// تسوية ثنائية الاتجاه للاشتراكات: تسحب اشتراكات الويب الجديدة/المحدثة وتدفع المعدل محلياً فقط.
    /// </summary>
    public static SubscriptionReconcilePlan ReconcileSubscriptions(
        AppDbContext db,
        IEnumerable<CloudSubscriptionDto> cloudSubs,
        DateTime? lastSyncedAtUtc)
    {
        var locals = db.SubscriptionItems.ToList();
        var localById = locals.ToDictionary(s => s.Id);
        var cloudList = cloudSubs.ToList();
        var cloudById = cloudList.ToDictionary(s => s.Id);

        int pulled = 0;
        var toPush = new HashSet<Guid>();

        foreach (var cs in cloudList)
        {
            if (localById.TryGetValue(cs.Id, out var local))
            {
                if (!SubscriptionMatches(local, cs))
                {
                    if (cs.Cost > 0m && lastSyncedAtUtc.HasValue && cs.UpdatedAt.ToUniversalTime() > lastSyncedAtUtc.Value.AddSeconds(5))
                    {
                        local.ServiceName = cs.ServiceName;
                        local.Cost = cs.Cost;
                        local.Cycle = ClampBillingCycle(cs.Cycle);
                        local.NextRenewalDate = cs.NextRenewalDate.ToLocalTime();
                        local.PaymentCardOrMethod = cs.PaymentCardOrMethod ?? string.Empty;
                        local.AlertDaysBefore = cs.AlertDaysBefore;
                        local.IsActive = cs.IsActive;
                        local.Notes = cs.Notes ?? string.Empty;
                        pulled++;
                    }
                    else
                    {
                        toPush.Add(local.Id);
                    }
                }
                continue;
            }

            bool isNewFromCloud = !lastSyncedAtUtc.HasValue ||
                                  cs.CreatedAt.ToUniversalTime() > lastSyncedAtUtc.Value.AddSeconds(-5) ||
                                  cs.UpdatedAt.ToUniversalTime() > lastSyncedAtUtc.Value.AddSeconds(-5);

            if (isNewFromCloud && cs.Cost > 0m)
            {
                db.SubscriptionItems.Add(new SubscriptionItem
                {
                    Id = cs.Id == Guid.Empty ? Guid.NewGuid() : cs.Id,
                    ServiceName = cs.ServiceName,
                    Cost = cs.Cost,
                    Cycle = ClampBillingCycle(cs.Cycle),
                    NextRenewalDate = cs.NextRenewalDate.ToLocalTime(),
                    PaymentCardOrMethod = cs.PaymentCardOrMethod ?? string.Empty,
                    AlertDaysBefore = cs.AlertDaysBefore,
                    AutoRenew = true,
                    IsActive = cs.IsActive,
                    Notes = cs.Notes ?? string.Empty
                });
                pulled++;
            }
        }

        foreach (var local in locals)
        {
            if (!cloudById.ContainsKey(local.Id))
            {
                toPush.Add(local.Id);
            }
        }

        return new SubscriptionReconcilePlan(pulled, toPush.ToList());
    }

    public static bool ShouldApplyCloudUpdate(DateTime? lastSyncUtc, DateTime cloudUpdatedUtc)
    {
        if (!lastSyncUtc.HasValue || lastSyncUtc.Value <= DateTime.MinValue.AddDays(1))
            return true;
        return cloudUpdatedUtc > lastSyncUtc.Value;
    }

    /// <summary>
    /// [LOG-02] حسم التعارض لكل صف (Last-Write-Wins): لا تطمس التعديلات المحلية الأحدث من آخر مزامنة إلا إذا كانت النسخة السحابية أحدث فعلياً.
    /// </summary>
    public static bool ShouldApplyCloudUpdate(DateTime? lastSyncUtc, DateTime cloudUpdatedUtc, DateTime localUpdatedUtc)
    {
        if (cloudUpdatedUtc <= DateTime.MinValue.AddDays(1))
            return false;
        var localNorm = localUpdatedUtc.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(localUpdatedUtc, DateTimeKind.Utc)
            : localUpdatedUtc.ToUniversalTime();
        if (lastSyncUtc.HasValue && lastSyncUtc.Value > DateTime.MinValue.AddDays(1) && localNorm > lastSyncUtc.Value)
        {
            return cloudUpdatedUtc > localNorm;
        }
        return ShouldApplyCloudUpdate(lastSyncUtc, cloudUpdatedUtc);
    }

    /// <summary>
    /// [LOG-02] تحديد ما إذا كان الصف المحلي يحتاج فعلياً للرفع للسحابة (جديد غير موجود سحابياً أو معدّل محلياً بعد آخر مزامنة وبعد نسخة السحابة).
    /// يمنع إعادة ختم updated_at للصفوف غير المعدّلة وطمس تعديلات الأجهزة الأخرى.
    /// </summary>
    public static bool ShouldPushLocalRow(DateTime? lastSyncUtc, DateTime localUpdatedUtc, DateTime? cloudUpdatedUtc, bool existsInCloud)
    {
        if (!existsInCloud) return true;
        var localNorm = localUpdatedUtc.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(localUpdatedUtc, DateTimeKind.Utc)
            : localUpdatedUtc.ToUniversalTime();
        if (localNorm <= LegacyBaselineUtc)
            return false;
        if (cloudUpdatedUtc.HasValue && localNorm <= cloudUpdatedUtc.Value)
            return false;
        if (!lastSyncUtc.HasValue || lastSyncUtc.Value <= DateTime.MinValue.AddDays(1))
            return true;
        return localNorm > lastSyncUtc.Value;
    }

    public static string NormalizeZaidMemoryCategory(string? raw)
    {
        var clean = (raw ?? string.Empty).Trim().ToLowerInvariant();
        return clean is "preference" or "client_note" or "workflow" or "fact" or "correction"
            ? clean
            : "preference";
    }

    private static int GetIntSafe(JsonElement el, string prop, int fallback = 0) =>
        el.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var v) ? v : fallback;

    private static decimal GetDecimalSafe(JsonElement el, string prop, decimal fallback = 0m) =>
        el.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetDecimal(out var v) ? v : fallback;

    private static string GetStringSafe(JsonElement el, string prop, string fallback = "") =>
        el.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.String ? (p.GetString() ?? fallback) : fallback;

    public async Task<CloudSyncResult> SyncWithCloudAsync(AppDbContext db)
    {
        if (!await TryRestoreSessionAsync() || !IsConnected || string.IsNullOrWhiteSpace(_accessToken))
        {
            return new CloudSyncResult(false, "يرجى تسجيل الدخول السحابي الموحّد أولاً.");
        }

        if (IsTeamSession)
        {
            return await SyncTeamMemberScopeAsync(db);
        }

        if (!IsAdminSession)
        {
            return new CloudSyncResult(false, "صلاحية المدير العام مطلوبة للمزامنة الإدارية الكاملة.");
        }

        await _syncLock.WaitAsync();
        try
        {
            // تفريغ أي كيانات عالقة في ChangeTracker لمنع تعارض تتبّع EF Core (Duplicate Key Tracking)
            db.ChangeTracker.Clear();

            int pushed = 0;
            int pulled = 0;
            var lastSyncUtc = Config.LastSyncedAtUtc;

            // 0. تنفيذ عمليات الحذف المحلية المعلقة على السحابة أولاً (الجداول الأبناء قبل السحب) لمنع عودة السجلات المحذوفة
            pushed += await FlushPendingCloudDeletesAsync(includeParentEntities: false);
            var pendingDeletes = GetPendingDeleteKeySet();
            bool IsQueuedForDelete(string table, Guid rowId) => pendingDeletes.Contains($"{table}:{rowId:D}");

            // 1. سحب تحديثات العملاء وفريق العمل والعقود والمهام والمدفوعات والشيكات والمصاريف والفرص السحابية أولاً
            var cloudClients = await GetTableAsync<JsonElement>("clients?select=*");
            var localClientsMap = await db.Clients.ToDictionaryAsync(c => c.Id);
            foreach (var cc in cloudClients)
            {
                if (!cc.TryGetProperty("id", out var idEl) || !Guid.TryParse(idEl.GetString(), out var cid)) continue;
                if (IsQueuedForDelete("clients", cid)) continue;
                var cloudFullName = GetStringSafe(cc, "full_name");
                var cloudCompany = GetStringSafe(cc, "company_name");
                var cloudPhone = GetStringSafe(cc, "phone");
                var cloudEmail = GetStringSafe(cc, "email");
                var cloudAddress = GetStringSafe(cc, "address");
                var cloudNotes = GetStringSafe(cc, "notes");
                var cloudClientUpdatedUtc = cc.TryGetProperty("updated_at", out var cUpEl) && cUpEl.ValueKind == JsonValueKind.String && cUpEl.TryGetDateTime(out var cUpDt)
                    ? cUpDt.ToUniversalTime() : DateTime.MinValue;

                if (!localClientsMap.TryGetValue(cid, out var existingClient))
                {
                    var addedClient = new Client
                    {
                        Id = cid,
                        FullName = cloudFullName,
                        CompanyName = cloudCompany,
                        Phone = cloudPhone,
                        Email = cloudEmail,
                        Address = cloudAddress,
                        Notes = cloudNotes,
                        CreatedAt = cc.TryGetProperty("created_at", out var ca) && ca.ValueKind == JsonValueKind.String && ca.TryGetDateTime(out var dt) ? dt.ToLocalTime() : DateTime.Now,
                        UpdatedAtUtc = cloudClientUpdatedUtc > DateTime.MinValue.AddDays(1) ? cloudClientUpdatedUtc : DateTime.UtcNow
                    };
                    db.Clients.Add(addedClient);
                    localClientsMap[cid] = addedClient;
                    pulled++;
                }
                else if (ShouldApplyCloudUpdate(lastSyncUtc, cloudClientUpdatedUtc, existingClient.UpdatedAtUtc))
                {
                    bool changed = false;
                    if (!string.IsNullOrWhiteSpace(cloudFullName) && existingClient.FullName != cloudFullName) { existingClient.FullName = cloudFullName; changed = true; }
                    if (existingClient.CompanyName != cloudCompany) { existingClient.CompanyName = cloudCompany; changed = true; }
                    if (existingClient.Phone != cloudPhone) { existingClient.Phone = cloudPhone; changed = true; }
                    if (existingClient.Email != cloudEmail) { existingClient.Email = cloudEmail; changed = true; }
                    if (existingClient.Address != cloudAddress) { existingClient.Address = cloudAddress; changed = true; }
                    if (existingClient.Notes != cloudNotes) { existingClient.Notes = cloudNotes; changed = true; }
                    if (changed)
                    {
                        existingClient.UpdatedAtUtc = cloudClientUpdatedUtc;
                        pulled++;
                    }
                }
            }

            var cloudBrandKits = await GetTableAsync<JsonElement>("client_brand_kits?select=*");
            foreach (var bk in cloudBrandKits)
            {
                if (!bk.TryGetProperty("client_id", out var cidEl) || !Guid.TryParse(cidEl.GetString(), out var bCid)) continue;
                if (localClientsMap.TryGetValue(bCid, out var targetClient))
                {
                    var cols = bk.TryGetProperty("colors", out var cEl) ? cEl.GetString() ?? "" : "";
                    var fnts = bk.TryGetProperty("fonts", out var fEl) ? fEl.GetString() ?? "" : "";
                    var lnks = bk.TryGetProperty("links_notes", out var lEl) ? lEl.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(targetClient.BrandColors) && !string.IsNullOrWhiteSpace(cols)) { targetClient.BrandColors = cols; pulled++; }
                    if (string.IsNullOrWhiteSpace(targetClient.BrandFonts) && !string.IsNullOrWhiteSpace(fnts)) { targetClient.BrandFonts = fnts; pulled++; }
                    if (string.IsNullOrWhiteSpace(targetClient.BrandLinks) && !string.IsNullOrWhiteSpace(lnks)) { targetClient.BrandLinks = lnks; pulled++; }
                }
            }

            // 1أ. سحب أعضاء الفريق الجدد والتعديلات (مع توحيد معرّف المدير الأساسي عند التثبيت على جهاز جديد دون تكرار)
            var cloudMembers = await GetTableAsync<JsonElement>("team_members?select=*");
            var localMembersMap = await db.TeamMembers.ToDictionaryAsync(m => m.Id);

            // إذا كان هذا الجهاز جديداً وبه سجل admin افتراضي بمعرّف عشوائي يختلف عن معرّف admin السحابي، نعتمد المعرّف السحابي الموحّد
            var cloudPrimaryAdminEl = cloudMembers.FirstOrDefault(cm =>
                cm.TryGetProperty("username", out var uEl) &&
                string.Equals(uEl.GetString(), "admin", StringComparison.OrdinalIgnoreCase));
            if (cloudPrimaryAdminEl.ValueKind == JsonValueKind.Object &&
                cloudPrimaryAdminEl.TryGetProperty("id", out var cAdminIdEl) &&
                Guid.TryParse(cAdminIdEl.GetString(), out var cloudAdminId) &&
                !localMembersMap.ContainsKey(cloudAdminId))
            {
                var localPlaceholderAdmin = localMembersMap.Values.FirstOrDefault(m =>
                    string.Equals(m.Username, "admin", StringComparison.OrdinalIgnoreCase) && m.Id != cloudAdminId);
                if (localPlaceholderAdmin != null)
                {
                    var oldId = localPlaceholderAdmin.Id;
                    var replacementAdmin = new TeamMember
                    {
                        Id = cloudAdminId,
                        FullName = !string.IsNullOrWhiteSpace(GetStringSafe(cloudPrimaryAdminEl, "full_name"))
                            ? GetStringSafe(cloudPrimaryAdminEl, "full_name").Trim()
                            : localPlaceholderAdmin.FullName,
                        Username = "admin",
                        PasswordHash = localPlaceholderAdmin.PasswordHash,
                        AccessPinHash = localPlaceholderAdmin.AccessPinHash,
                        Role = RoleType.Admin,
                        CustomRoleKey = GetStringSafe(cloudPrimaryAdminEl, "custom_role_key").Trim(),
                        CustomRoleTitle = GetStringSafe(cloudPrimaryAdminEl, "custom_role_title").Trim(),
                        Phone = GetStringSafe(cloudPrimaryAdminEl, "phone").Trim(),
                        Email = GetStringSafe(cloudPrimaryAdminEl, "email").Trim(),
                        MonthlyRateOrSalary = Math.Max(0m, GetDecimalSafe(cloudPrimaryAdminEl, "monthly_rate_or_salary", 0m)),
                        IsActive = true,
                        CreatedAt = localPlaceholderAdmin.CreatedAt
                    };
                    db.TeamMembers.Add(replacementAdmin);
                    await db.SaveChangesAsync();

                    var oldTasks = await db.TaskItems.Where(t => t.AssignedToUserId == oldId).ToListAsync();
                    foreach (var ot in oldTasks) ot.AssignedToUserId = cloudAdminId;
                    var oldExps = await db.CompanyExpenses.Where(e => e.TeamMemberId == oldId).ToListAsync();
                    foreach (var oe in oldExps) oe.TeamMemberId = cloudAdminId;

                    db.TeamMembers.Remove(localPlaceholderAdmin);
                    var prevAdoptSuppress = db.SuppressSyncNotification;
                    db.SuppressSyncNotification = true;
                    try { await db.SaveChangesAsync(); }
                    finally { db.SuppressSyncNotification = prevAdoptSuppress; }

                    localMembersMap.Remove(oldId);
                    localMembersMap[cloudAdminId] = replacementAdmin;
                    pulled++;
                }
            }

            var localUsernames = localMembersMap.Values
                .Select(m => m.Username)
                .Where(u => !string.IsNullOrWhiteSpace(u))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var cm in cloudMembers)
            {
                if (!cm.TryGetProperty("id", out var idEl) || !Guid.TryParse(idEl.GetString(), out var mid)) continue;
                if (IsQueuedForDelete("team_members", mid)) continue;
                var cloudName = GetStringSafe(cm, "full_name").Trim();
                var cloudUser = GetStringSafe(cm, "username").Trim();
                var rawRole = GetIntSafe(cm, "role_type", (int)RoleType.Developer);
                var safeRole = Enum.IsDefined(typeof(RoleType), rawRole) ? (RoleType)rawRole : RoleType.Developer;
                var cloudCustomKey = GetStringSafe(cm, "custom_role_key").Trim();
                var cloudCustomTitle = GetStringSafe(cm, "custom_role_title").Trim();
                var cloudPhone = GetStringSafe(cm, "phone").Trim();
                var cloudEmail = GetStringSafe(cm, "email").Trim();
                var cloudSalary = Math.Max(0m, GetDecimalSafe(cm, "monthly_rate_or_salary", 0m));
                var cloudActive = !cm.TryGetProperty("is_active", out var actEl) || actEl.ValueKind != JsonValueKind.False;
                var cloudMemberUpdatedUtc = cm.TryGetProperty("updated_at", out var mUpEl) && mUpEl.ValueKind == JsonValueKind.String && mUpEl.TryGetDateTime(out var mUpDt)
                    ? mUpDt.ToUniversalTime() : DateTime.MinValue;

                if (!localMembersMap.TryGetValue(mid, out var lmem))
                {
                    if (string.IsNullOrWhiteSpace(cloudName)) continue;
                    var safeUsername = string.IsNullOrWhiteSpace(cloudUser) ? $"member_{mid:N}"[..15] : cloudUser;
                    if (localUsernames.Contains(safeUsername))
                    {
                        safeUsername = $"{safeUsername}_{mid.ToString("N")[..6]}";
                    }

                    var addedMember = new TeamMember
                    {
                        Id = mid,
                        FullName = cloudName,
                        Username = safeUsername,
                        PasswordHash = string.Empty,
                        AccessPinHash = string.Empty,
                        Role = safeRole,
                        CustomRoleKey = cloudCustomKey,
                        CustomRoleTitle = cloudCustomTitle,
                        Phone = cloudPhone,
                        Email = cloudEmail,
                        MonthlyRateOrSalary = cloudSalary,
                        IsActive = cloudActive,
                        CreatedAt = cm.TryGetProperty("created_at", out var caEl) && caEl.ValueKind == JsonValueKind.String && caEl.TryGetDateTime(out var cadt)
                            ? cadt.ToLocalTime() : DateTime.Now,
                        UpdatedAtUtc = cloudMemberUpdatedUtc > DateTime.MinValue.AddDays(1) ? cloudMemberUpdatedUtc : DateTime.UtcNow
                    };
                    db.TeamMembers.Add(addedMember);
                    localMembersMap[mid] = addedMember;
                    localUsernames.Add(safeUsername);
                    pulled++;
                }
                else if (ShouldApplyCloudUpdate(lastSyncUtc, cloudMemberUpdatedUtc, lmem.UpdatedAtUtc))
                {
                    bool changed = false;
                    bool isPrimaryAdmin = string.Equals(lmem.Username, "admin", StringComparison.OrdinalIgnoreCase);

                    if (!string.IsNullOrWhiteSpace(cloudName) && lmem.FullName != cloudName) { lmem.FullName = cloudName; changed = true; }
                    if (lmem.Phone != cloudPhone) { lmem.Phone = cloudPhone; changed = true; }
                    if (lmem.Email != cloudEmail) { lmem.Email = cloudEmail; changed = true; }
                    if (lmem.CustomRoleKey != cloudCustomKey) { lmem.CustomRoleKey = cloudCustomKey; changed = true; }
                    if (lmem.CustomRoleTitle != cloudCustomTitle) { lmem.CustomRoleTitle = cloudCustomTitle; changed = true; }
                    if (lmem.MonthlyRateOrSalary != cloudSalary) { lmem.MonthlyRateOrSalary = cloudSalary; changed = true; }

                    // حماية حساب المدير الأساسي المحلي من الإيقاف أو خفض الصلاحية عرضياً
                    if (!isPrimaryAdmin)
                    {
                        if (lmem.Role != safeRole) { lmem.Role = safeRole; changed = true; }
                        if (lmem.IsActive != cloudActive) { lmem.IsActive = cloudActive; changed = true; }
                    }
                    if (changed)
                    {
                        lmem.UpdatedAtUtc = cloudMemberUpdatedUtc;
                        pulled++;
                    }
                }
            }

            var cloudContracts = await GetTableAsync<JsonElement>("contracts?select=*");
            var localContractsMap = await db.Contracts.ToDictionaryAsync(c => c.Id);
            foreach (var cctr in cloudContracts)
            {
                if (!cctr.TryGetProperty("id", out var idEl) || !Guid.TryParse(idEl.GetString(), out var ctrId)) continue;
                if (IsQueuedForDelete("contracts", ctrId)) continue;
                if (!localContractsMap.TryGetValue(ctrId, out var lctr))
                {
                    if (!cctr.TryGetProperty("client_id", out var clEl) || !Guid.TryParse(clEl.GetString(), out var clId) || !localClientsMap.ContainsKey(clId))
                        continue;
                    var rawTotal = GetDecimalSafe(cctr, "total_amount", 0m);
                    if (rawTotal < 0m) continue;
                    var rawCtrStatus = GetIntSafe(cctr, "status", (int)ContractStatus.Active);
                    var safeCtrStatus = Enum.IsDefined(typeof(ContractStatus), rawCtrStatus)
                        ? (ContractStatus)rawCtrStatus
                        : ContractStatus.Active;
                    var addedCtr = new Contract
                    {
                        Id = ctrId,
                        ClientId = clId,
                        ContractNumber = GetStringSafe(cctr, "contract_number"),
                        Title = GetStringSafe(cctr, "title"),
                        TotalAmount = rawTotal,
                        StartDate = cctr.TryGetProperty("start_date", out var sdEl) && sdEl.ValueKind == JsonValueKind.String && sdEl.TryGetDateTime(out var sdt) ? sdt.ToLocalTime() : DateTime.Now,
                        DeliveryDeadline = cctr.TryGetProperty("delivery_deadline", out var ddEl) && ddEl.ValueKind == JsonValueKind.String && ddEl.TryGetDateTime(out var ddt) ? ddt.ToLocalTime() : DateTime.Now.AddDays(30),
                        Status = safeCtrStatus,
                        ProjectScope = GetStringSafe(cctr, "project_scope"),
                        TermsAndConditions = GetStringSafe(cctr, "terms_and_conditions"),
                        TrackingToken = !string.IsNullOrWhiteSpace(GetStringSafe(cctr, "tracking_token")) ? GetStringSafe(cctr, "tracking_token") : Contract.GenerateSecureTrackingToken(),
                        IsRetainer = cctr.TryGetProperty("is_retainer", out var irEl) && irEl.ValueKind == JsonValueKind.True,
                        BillingDay = Math.Clamp(GetIntSafe(cctr, "billing_day", 1), 1, 28),
                        NextBillingDate = cctr.TryGetProperty("next_billing_date", out var nbEl) && nbEl.ValueKind == JsonValueKind.String && nbEl.TryGetDateTime(out var nbdt) ? nbdt.ToLocalTime() : null,
                        ClientSignedName = GetStringSafe(cctr, "client_signed_name"),
                        ClientSignedAtUtc = cctr.TryGetProperty("client_signed_at", out var csaEl) && csaEl.ValueKind == JsonValueKind.String && csaEl.TryGetDateTime(out var csadt)
                            ? DateTime.SpecifyKind(csadt.ToUniversalTime(), DateTimeKind.Utc) : null,
                        ClientSignatureCode = GetStringSafe(cctr, "client_signature_code"),
                        CreatedAt = cctr.TryGetProperty("created_at", out var caEl) && caEl.ValueKind == JsonValueKind.String && caEl.TryGetDateTime(out var cadt) ? cadt.ToLocalTime() : DateTime.Now,
                        UpdatedAtUtc = cctr.TryGetProperty("updated_at", out var cUpAdd) && cUpAdd.ValueKind == JsonValueKind.String && cUpAdd.TryGetDateTime(out var cUpAddDt) ? cUpAddDt.ToUniversalTime() : DateTime.UtcNow
                    };
                    db.Contracts.Add(addedCtr);
                    localContractsMap[ctrId] = addedCtr;
                    pulled++;
                }
                else
                {
                    var cloudUpdated = cctr.TryGetProperty("updated_at", out var upEl) && upEl.ValueKind == JsonValueKind.String && upEl.TryGetDateTime(out var upDt)
                        ? upDt.ToUniversalTime() : DateTime.MinValue;
                    if (ShouldApplyCloudUpdate(lastSyncUtc, cloudUpdated, lctr.UpdatedAtUtc))
                    {
                        bool ctrChanged = false;
                        var cloudCtrTitle = GetStringSafe(cctr, "title");
                        if (!string.IsNullOrWhiteSpace(cloudCtrTitle) && lctr.Title != cloudCtrTitle) { lctr.Title = cloudCtrTitle; ctrChanged = true; }
                        var cloudScope = GetStringSafe(cctr, "project_scope");
                        if (cctr.TryGetProperty("project_scope", out var scEl) && scEl.ValueKind == JsonValueKind.String && lctr.ProjectScope != cloudScope)
                        {
                            lctr.ProjectScope = cloudScope;
                            ctrChanged = true;
                        }
                        if (cctr.TryGetProperty("delivery_deadline", out var ddUpEl) && ddUpEl.ValueKind == JsonValueKind.String && ddUpEl.TryGetDateTime(out var ddUpDt))
                        {
                            var localDd = ddUpDt.ToLocalTime();
                            if (Math.Abs((lctr.DeliveryDeadline - localDd).TotalMinutes) > 1) { lctr.DeliveryDeadline = localDd; ctrChanged = true; }
                        }
                        if (cctr.TryGetProperty("status", out var stUpEl) && stUpEl.ValueKind == JsonValueKind.Number && stUpEl.TryGetInt32(out var newStInt) && Enum.IsDefined(typeof(ContractStatus), newStInt))
                        {
                            var newSt = (ContractStatus)newStInt;
                            if (lctr.Status != newSt) { lctr.Status = newSt; ctrChanged = true; }
                        }
                        if (cctr.TryGetProperty("total_amount", out var amUpEl) && amUpEl.ValueKind == JsonValueKind.Number && amUpEl.TryGetDecimal(out var newAmt) && newAmt >= 0m && lctr.TotalAmount != newAmt)
                        {
                            lctr.TotalAmount = newAmt;
                            ctrChanged = true;
                        }
                        if (ctrChanged)
                        {
                            lctr.UpdatedAtUtc = cloudUpdated;
                            pulled++;
                        }
                    }

                    // التوقيع الإلكتروني من العميل غير قابل للعكس: يُعتمد دائماً عند وصوله من السحابة
                    var cloudSignedName = GetStringSafe(cctr, "client_signed_name");
                    DateTime? cloudSignedAt = cctr.TryGetProperty("client_signed_at", out var csaUpEl) && csaUpEl.ValueKind == JsonValueKind.String && csaUpEl.TryGetDateTime(out var csaUpDt)
                        ? DateTime.SpecifyKind(csaUpDt.ToUniversalTime(), DateTimeKind.Utc) : null;
                    var cloudSigCode = GetStringSafe(cctr, "client_signature_code");
                    if (cloudSignedAt.HasValue && !string.IsNullOrWhiteSpace(cloudSignedName))
                    {
                        if (!string.Equals(lctr.ClientSignedName, cloudSignedName, StringComparison.Ordinal) ||
                            lctr.ClientSignedAtUtc != cloudSignedAt ||
                            !string.Equals(lctr.ClientSignatureCode, cloudSigCode, StringComparison.Ordinal))
                        {
                            lctr.ClientSignedName = cloudSignedName;
                            lctr.ClientSignedAtUtc = cloudSignedAt;
                            lctr.ClientSignatureCode = cloudSigCode;
                            if (lctr.Status == ContractStatus.Draft)
                            {
                                lctr.Status = ContractStatus.Active;
                            }
                            pulled++;
                        }
                    }
                }
            }

            // 1أ-2. سحب بنود العقود (contract_items) لتوحيد تفاصيل العقود على كل الأجهزة
            var cloudContractItems = await GetTableAsync<JsonElement>("contract_items?select=*");
            var localItemsMap = await db.ContractItems.ToDictionaryAsync(ci => ci.Id);
            foreach (var cci in cloudContractItems)
            {
                if (!cci.TryGetProperty("id", out var ciIdEl) || !Guid.TryParse(ciIdEl.GetString(), out var ciId)) continue;
                if (IsQueuedForDelete("contract_items", ciId)) continue;
                if (!cci.TryGetProperty("contract_id", out var ciCtrEl) || !Guid.TryParse(ciCtrEl.GetString(), out var ciCtrId) || !localContractsMap.ContainsKey(ciCtrId))
                    continue;
                var ciTitle = GetStringSafe(cci, "title");
                var ciDesc = GetStringSafe(cci, "description");
                var ciPrice = Math.Max(0m, GetDecimalSafe(cci, "price", 0m));
                var rawCiRole = GetIntSafe(cci, "target_role", (int)RoleType.Developer);
                var ciRole = Enum.IsDefined(typeof(RoleType), rawCiRole) ? (RoleType)rawCiRole : RoleType.Developer;
                var ciHours = Math.Max(0, GetIntSafe(cci, "estimated_hours", 10));
                var ciUpdatedUtc = cci.TryGetProperty("updated_at", out var ciUpEl) && ciUpEl.ValueKind == JsonValueKind.String && ciUpEl.TryGetDateTime(out var ciUpDt)
                    ? ciUpDt.ToUniversalTime() : DateTime.MinValue;

                if (!localItemsMap.TryGetValue(ciId, out var lci))
                {
                    var addedItem = new ContractItem
                    {
                        Id = ciId,
                        ContractId = ciCtrId,
                        Title = ciTitle,
                        Description = ciDesc,
                        Price = ciPrice,
                        TargetRole = ciRole,
                        EstimatedHours = ciHours
                    };
                    db.ContractItems.Add(addedItem);
                    localItemsMap[ciId] = addedItem;
                    pulled++;
                }
                else if (ShouldApplyCloudUpdate(lastSyncUtc, ciUpdatedUtc))
                {
                    bool changed = false;
                    if (!string.IsNullOrWhiteSpace(ciTitle) && lci.Title != ciTitle) { lci.Title = ciTitle; changed = true; }
                    if (lci.Description != ciDesc) { lci.Description = ciDesc; changed = true; }
                    if (lci.Price != ciPrice) { lci.Price = ciPrice; changed = true; }
                    if (lci.TargetRole != ciRole) { lci.TargetRole = ciRole; changed = true; }
                    if (lci.EstimatedHours != ciHours) { lci.EstimatedHours = ciHours; changed = true; }
                    if (changed) pulled++;
                }
            }

            var cloudTasks = await GetTableAsync<JsonElement>("task_items?select=*");
            {
                {
                    var localTasks = await db.TaskItems.ToDictionaryAsync(t => t.Id);
                    foreach (var ct in cloudTasks)
                    {
                        if (!ct.TryGetProperty("id", out var tidEl) || !Guid.TryParse(tidEl.GetString(), out var tid)) continue;
                        if (IsQueuedForDelete("task_items", tid)) continue;
                        var rawTaskStatus = GetIntSafe(ct, "status", (int)TaskItemStatus.Pending);
                        var cloudStatus = Enum.IsDefined(typeof(TaskItemStatus), rawTaskStatus) ? (TaskItemStatus)rawTaskStatus : TaskItemStatus.Pending;
                        var cloudPct = Math.Clamp(GetIntSafe(ct, "progress_percentage", 0), 0, 100);
                        var cloudTitle = GetStringSafe(ct, "title");
                        var cloudDesc = GetStringSafe(ct, "description");
                        var cloudNotes = GetStringSafe(ct, "deliverable_link_or_notes");
                        var cloudRevs = Math.Max(0, GetIntSafe(ct, "current_revisions_count", 0));
                        var cloudActualHours = Math.Max(0m, GetDecimalSafe(ct, "actual_hours_spent", 0m));
                        var cloudTimerRunning = ct.TryGetProperty("is_timer_running", out var trEl) && trEl.ValueKind == JsonValueKind.True;
                        DateTime? cloudTimerStart = ct.TryGetProperty("timer_started_at", out var tsEl) && tsEl.ValueKind == JsonValueKind.String && tsEl.TryGetDateTime(out var tsDt)
                            ? tsDt.ToUniversalTime() : null;
                        DateTime? cloudCompletedAt = ct.TryGetProperty("completed_at", out var cmpEl) && cmpEl.ValueKind == JsonValueKind.String && cmpEl.TryGetDateTime(out var cmpDt)
                            ? cmpDt.ToLocalTime() : null;
                        var cloudTaskUpdatedUtc = ct.TryGetProperty("updated_at", out var tUpEl) && tUpEl.ValueKind == JsonValueKind.String && tUpEl.TryGetDateTime(out var tUpDt)
                            ? tUpDt.ToUniversalTime() : DateTime.MinValue;
                        Guid? cloudAssignedId = ct.TryGetProperty("assigned_to_user_id", out var auUpEl) && Guid.TryParse(auUpEl.GetString(), out var parsedAssigned) && localMembersMap.ContainsKey(parsedAssigned)
                            ? parsedAssigned : null;
                        var rawPriorityVal = GetIntSafe(ct, "priority", (int)TaskPriority.Medium);
                        var cloudPriority = Enum.IsDefined(typeof(TaskPriority), rawPriorityVal) ? (TaskPriority)rawPriorityVal : TaskPriority.Medium;

                        if (!localTasks.TryGetValue(tid, out var lt))
                        {
                            if (!cloudAssignedId.HasValue)
                                continue;
                            Guid? ctrId = ct.TryGetProperty("contract_id", out var cidEl) && cidEl.ValueKind == JsonValueKind.String && Guid.TryParse(cidEl.GetString(), out var parsedCtr) && localContractsMap.ContainsKey(parsedCtr)
                                ? parsedCtr : null;
                            var addedTask = new TaskItem
                            {
                                Id = tid,
                                Title = cloudTitle,
                                Description = cloudDesc,
                                ContractId = ctrId,
                                AssignedToUserId = cloudAssignedId.Value,
                                Deadline = ct.TryGetProperty("deadline", out var dl) && dl.ValueKind == JsonValueKind.String && dl.TryGetDateTime(out var dldt) ? dldt.ToLocalTime() : DateTime.Now.AddDays(7),
                                EstimatedHours = Math.Max(0m, GetDecimalSafe(ct, "estimated_hours", 4m)),
                                ActualHoursSpent = cloudActualHours,
                                ProgressPercentage = cloudPct,
                                Status = cloudStatus,
                                Priority = cloudPriority,
                                DeliverableLinkOrNotes = cloudNotes,
                                IsTimerRunning = cloudTimerRunning,
                                TimerStartedAt = cloudTimerStart,
                                CompletedAt = cloudStatus == TaskItemStatus.Completed ? (cloudCompletedAt ?? DateTime.Now) : null,
                                MaxFreeRevisions = Math.Max(0, GetIntSafe(ct, "max_free_revisions", 2)),
                                CurrentRevisionsCount = cloudRevs,
                                CreatedAt = ct.TryGetProperty("created_at", out var ca) && ca.ValueKind == JsonValueKind.String && ca.TryGetDateTime(out var cadt) ? cadt.ToLocalTime() : DateTime.Now,
                                UpdatedAtUtc = cloudTaskUpdatedUtc > DateTime.MinValue.AddDays(1) ? cloudTaskUpdatedUtc : DateTime.UtcNow
                            };
                            db.TaskItems.Add(addedTask);
                            localTasks[tid] = addedTask;
                            pulled++;
                            continue;
                        }

                        if (ShouldApplyCloudUpdate(lastSyncUtc, cloudTaskUpdatedUtc, lt.UpdatedAtUtc))
                        {
                            bool changed = false;
                            if (!string.IsNullOrWhiteSpace(cloudTitle) && lt.Title != cloudTitle) { lt.Title = cloudTitle; changed = true; }
                            if (lt.Description != cloudDesc) { lt.Description = cloudDesc; changed = true; }
                            if (cloudAssignedId.HasValue && lt.AssignedToUserId != cloudAssignedId.Value) { lt.AssignedToUserId = cloudAssignedId.Value; changed = true; }
                            if (lt.Priority != cloudPriority) { lt.Priority = cloudPriority; changed = true; }
                            if (lt.Status != cloudStatus) { lt.Status = cloudStatus; changed = true; }
                            if (lt.ProgressPercentage != cloudPct) { lt.ProgressPercentage = cloudPct; changed = true; }
                            if (lt.DeliverableLinkOrNotes != cloudNotes) { lt.DeliverableLinkOrNotes = cloudNotes; changed = true; }
                            if (lt.CurrentRevisionsCount != cloudRevs) { lt.CurrentRevisionsCount = cloudRevs; changed = true; }
                            if (lt.ActualHoursSpent != cloudActualHours) { lt.ActualHoursSpent = cloudActualHours; changed = true; }
                            if (lt.IsTimerRunning != cloudTimerRunning) { lt.IsTimerRunning = cloudTimerRunning; changed = true; }
                            if (lt.TimerStartedAt != cloudTimerStart) { lt.TimerStartedAt = cloudTimerStart; changed = true; }
                            if (changed)
                            {
                                lt.CompletedAt = cloudStatus == TaskItemStatus.Completed ? (cloudCompletedAt ?? lt.CompletedAt ?? DateTime.Now) : null;
                                lt.UpdatedAtUtc = cloudTaskUpdatedUtc;
                                pulled++;
                            }
                        }
                    }
                }
            }

            var cloudChecks = await GetTableAsync<JsonElement>("bank_checks?select=*");
            var localChecksMap = await db.BankChecks.ToDictionaryAsync(ch => ch.Id);
            foreach (var cch in cloudChecks)
            {
                if (!cch.TryGetProperty("id", out var chIdEl) || !Guid.TryParse(chIdEl.GetString(), out var chId)) continue;
                if (IsQueuedForDelete("bank_checks", chId)) continue;
                var rawChStatus = GetIntSafe(cch, "status", (int)CheckStatus.InVault);
                var cStatus = Enum.IsDefined(typeof(CheckStatus), rawChStatus) ? (CheckStatus)rawChStatus : CheckStatus.InVault;
                var cloudCheckUpdatedUtc = cch.TryGetProperty("updated_at", out var chUpEl) && chUpEl.ValueKind == JsonValueKind.String && chUpEl.TryGetDateTime(out var chUpDt)
                    ? chUpDt.ToUniversalTime() : DateTime.MinValue;
                if (!localChecksMap.TryGetValue(chId, out var lch))
                {
                    if (!cch.TryGetProperty("client_id", out var clEl) || !Guid.TryParse(clEl.GetString(), out var clId) || !localClientsMap.ContainsKey(clId))
                        continue;
                    Guid? ctrId = cch.TryGetProperty("contract_id", out var ctrEl) && ctrEl.ValueKind == JsonValueKind.String &&
                                  Guid.TryParse(ctrEl.GetString(), out var parsedCtr) &&
                                  localContractsMap.TryGetValue(parsedCtr, out var linkedCtr) &&
                                  linkedCtr.ClientId == clId && linkedCtr.Status != ContractStatus.Cancelled
                        ? parsedCtr : null;
                    var amtVal = GetDecimalSafe(cch, "amount", 0m);
                    if (amtVal <= 0m) continue;
                    lch = new BankCheck
                    {
                        Id = chId,
                        ClientId = clId,
                        ContractId = ctrId,
                        CheckNumber = GetStringSafe(cch, "check_number"),
                        BankName = GetStringSafe(cch, "bank_name"),
                        BranchName = GetStringSafe(cch, "branch_name"),
                        DrawerName = GetStringSafe(cch, "drawer_name"),
                        Amount = amtVal,
                        ReceivedDate = cch.TryGetProperty("issue_date", out var isd) && isd.ValueKind == JsonValueKind.String && isd.TryGetDateTime(out var isdt) ? isdt.ToLocalTime() : DateTime.Now,
                        DueDate = cch.TryGetProperty("due_date", out var dud) && dud.ValueKind == JsonValueKind.String && dud.TryGetDateTime(out var dudt) ? dudt.ToLocalTime() : DateTime.Now.AddDays(30),
                        Status = cStatus,
                        Notes = GetStringSafe(cch, "notes"),
                        UpdatedAtUtc = cloudCheckUpdatedUtc > DateTime.MinValue.AddDays(1) ? cloudCheckUpdatedUtc : DateTime.UtcNow
                    };
                    db.BankChecks.Add(lch);
                    localChecksMap[chId] = lch;
                    pulled++;
                }
                else if (lch.Status != cStatus &&
                         ShouldApplyCloudUpdate(lastSyncUtc, cloudCheckUpdatedUtc, lch.UpdatedAtUtc) &&
                         cStatus is CheckStatus.Cleared or CheckStatus.Bounced or CheckStatus.Deposited or CheckStatus.InVault)
                {
                    if (cStatus == CheckStatus.Bounced)
                    {
                        AgencyOperationsHelper.BounceCheckWithReversal(db, lch);
                    }
                    else if (cStatus == CheckStatus.Cleared)
                    {
                        AgencyOperationsHelper.ClearCheckToPayment(db, lch);
                    }
                    else if (lch.Status == CheckStatus.Cleared)
                    {
                        AgencyOperationsHelper.ReverseCheckPayment(db, lch, cStatus);
                    }
                    else
                    {
                        lch.Status = cStatus;
                    }
                    lch.UpdatedAtUtc = cloudCheckUpdatedUtc;
                    pulled++;
                }
            }

            var cloudPayments = await GetTableAsync<JsonElement>("payment_records?select=*");
            var localPaymentsMap = await db.PaymentRecords.ToDictionaryAsync(p => p.Id);
            var settledCheckIds = localPaymentsMap.Values.Where(p => p.BankCheckId != null).Select(p => p.BankCheckId!.Value).ToHashSet();
            foreach (var cp in cloudPayments)
            {
                if (!cp.TryGetProperty("id", out var pidEl) || !Guid.TryParse(pidEl.GetString(), out var pid))
                    continue;
                if (IsQueuedForDelete("payment_records", pid)) continue;
                var cloudConfirmed = !cp.TryGetProperty("is_confirmed", out var ic) || ic.ValueKind != JsonValueKind.False;
                var cloudPayUpdatedUtc = cp.TryGetProperty("updated_at", out var pUpEl) && pUpEl.ValueKind == JsonValueKind.String && pUpEl.TryGetDateTime(out var pUpDt)
                    ? pUpDt.ToUniversalTime() : DateTime.MinValue;
                if (localPaymentsMap.TryGetValue(pid, out var existingPay))
                {
                    if (ShouldApplyCloudUpdate(lastSyncUtc, cloudPayUpdatedUtc, existingPay.UpdatedAtUtc) && existingPay.IsConfirmed != cloudConfirmed)
                    {
                        existingPay.IsConfirmed = cloudConfirmed;
                        existingPay.UpdatedAtUtc = cloudPayUpdatedUtc;
                        pulled++;
                    }
                    continue;
                }
                if (!cp.TryGetProperty("client_id", out var clEl) || !Guid.TryParse(clEl.GetString(), out var clId) || !localClientsMap.ContainsKey(clId))
                    continue;
                var payAmt = GetDecimalSafe(cp, "amount", 0m);
                if (payAmt <= 0m) continue;
                Guid? ctrId = cp.TryGetProperty("contract_id", out var ctrEl) && ctrEl.ValueKind == JsonValueKind.String &&
                              Guid.TryParse(ctrEl.GetString(), out var pCtr) &&
                              localContractsMap.TryGetValue(pCtr, out var payCtr) &&
                              payCtr.ClientId == clId && payCtr.Status != ContractStatus.Cancelled
                    ? pCtr : null;
                Guid? chkId = cp.TryGetProperty("bank_check_id", out var bchkEl) && bchkEl.ValueKind == JsonValueKind.String && Guid.TryParse(bchkEl.GetString(), out var pChk)
                    ? pChk : null;
                if (chkId.HasValue && settledCheckIds.Contains(chkId.Value))
                    continue;

                var newPay = new PaymentRecord
                {
                    Id = pid,
                    ClientId = clId,
                    ContractId = ctrId,
                    BankCheckId = chkId,
                    Amount = payAmt,
                    PaymentDate = cp.TryGetProperty("payment_date", out var pd) && pd.TryGetDateTime(out var pdt) ? pdt.ToLocalTime() : DateTime.Now,
                    Method = cp.TryGetProperty("method", out var mEl) ? (PaymentMethod)mEl.GetInt32() : PaymentMethod.Cash,
                    ReferenceNumber = cp.TryGetProperty("reference_number", out var rn) ? rn.GetString() ?? "" : "",
                    Notes = cp.TryGetProperty("notes", out var nt) ? nt.GetString() ?? "" : "",
                    IsConfirmed = cloudConfirmed,
                    UpdatedAtUtc = cloudPayUpdatedUtc > DateTime.MinValue.AddDays(1) ? cloudPayUpdatedUtc : DateTime.UtcNow
                };
                db.PaymentRecords.Add(newPay);
                localPaymentsMap[pid] = newPay;
                if (chkId.HasValue) settledCheckIds.Add(chkId.Value);
                pulled++;
            }

            var cloudLeads = await GetTableAsync<JsonElement>("lead_proposals?select=*");
            var localLeadsMap = await db.LeadProposals.ToDictionaryAsync(l => l.Id);
            foreach (var cld in cloudLeads)
            {
                if (!cld.TryGetProperty("id", out var lidEl) || !Guid.TryParse(lidEl.GetString(), out var lid)) continue;
                if (IsQueuedForDelete("lead_proposals", lid)) continue;
                var cloudSt = cld.TryGetProperty("status", out var lsEl) ? lsEl.GetString() ?? "new" : "new";
                if (!localLeadsMap.TryGetValue(lid, out var ll))
                {
                    db.LeadProposals.Add(new LeadProposal
                    {
                        Id = lid,
                        FullName = cld.TryGetProperty("full_name", out var fn) ? fn.GetString() ?? "" : "",
                        CompanyName = cld.TryGetProperty("company_name", out var cn) ? cn.GetString() ?? "" : "",
                        Phone = cld.TryGetProperty("phone", out var ph) ? ph.GetString() ?? "" : "",
                        Email = cld.TryGetProperty("email", out var em) ? em.GetString() ?? "" : "",
                        ProjectTitle = cld.TryGetProperty("project_title", out var pt) ? pt.GetString() ?? "" : "",
                        ProposedAmount = Math.Max(0m, cld.TryGetProperty("proposed_amount", out var pa) ? pa.GetDecimal() : 0m),
                        Scope = cld.TryGetProperty("scope", out var sc) ? sc.GetString() ?? "" : "",
                        Status = cloudSt,
                        CreatedAt = cld.TryGetProperty("created_at", out var ca) && ca.TryGetDateTime(out var cadt) ? cadt.ToUniversalTime() : DateTime.UtcNow,
                        UpdatedAt = cld.TryGetProperty("updated_at", out var ua) && ua.TryGetDateTime(out var uadt) ? uadt.ToUniversalTime() : DateTime.UtcNow
                    });
                    pulled++;
                }
                else if (ll.Status != cloudSt && cloudSt is "converted" or "approved" or "archived")
                {
                    ll.Status = cloudSt;
                    pulled++;
                }
            }

            var cloudExpenses = await GetTableAsync<CloudExpenseDto>("company_expenses?select=*");
            var cloudSubs = await GetTableAsync<CloudSubscriptionDto>("subscription_items?select=*");

            var expPlan = ReconcileExpenses(db, cloudExpenses, lastSyncUtc);
            var subPlan = ReconcileSubscriptions(db, cloudSubs, lastSyncUtc);
            pulled += expPlan.PulledCount + subPlan.PulledCount;

            // 1ب. سحب ذاكرة زيد الموحدة والمحادثات والتطويرات الحية المنشأة من البوابة/الموبايل (اختياري وآمن)
            var cloudMemIdByLowerKey = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var cloudMemories = await GetTableAsync<JsonElement>("zaid_memories?select=*");
                if (cloudMemories.Count > 0)
                {
                    var localMemories = await db.ZaidMemoryItems.ToListAsync();
                    var memById = localMemories.ToDictionary(m => m.Id);
                    var memByKey = new Dictionary<string, ZaidMemoryItem>(StringComparer.OrdinalIgnoreCase);
                    foreach (var m in localMemories)
                    {
                        if (!string.IsNullOrWhiteSpace(m.Key) && !memByKey.ContainsKey(m.Key.Trim()))
                            memByKey[m.Key.Trim()] = m;
                    }

                    foreach (var cm in cloudMemories)
                    {
                        if (!cm.TryGetProperty("id", out var idEl) || !Guid.TryParse(idEl.GetString(), out var mid)) continue;
                        var key = GetStringSafe(cm, "key").Trim();
                        var content = GetStringSafe(cm, "content").Trim();
                        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(content)) continue;

                        cloudMemIdByLowerKey[key.ToLowerInvariant()] = mid;

                        var safeCat = NormalizeZaidMemoryCategory(GetStringSafe(cm, "category"));
                        var imp = Math.Clamp(GetIntSafe(cm, "importance", 3), 1, 5);
                        var usage = Math.Max(1, GetIntSafe(cm, "usage_count", 1));
                        var createdUtc = cm.TryGetProperty("created_at", out var ca) && ca.ValueKind == JsonValueKind.String && ca.TryGetDateTime(out var cadt)
                            ? cadt.ToUniversalTime() : DateTime.UtcNow;
                        var lastUsedUtc = cm.TryGetProperty("last_used_at", out var lua) && lua.ValueKind == JsonValueKind.String && lua.TryGetDateTime(out var ludt)
                            ? ludt.ToUniversalTime() : DateTime.UtcNow;
                        var cloudUpdated = cm.TryGetProperty("updated_at", out var ua) && ua.ValueKind == JsonValueKind.String && ua.TryGetDateTime(out var uadt)
                            ? uadt.ToUniversalTime() : lastUsedUtc;

                        var match = memById.TryGetValue(mid, out var byId)
                            ? byId
                            : (memByKey.TryGetValue(key, out var byKey) ? byKey : null);

                        if (match == null)
                        {
                            var addedMem = new ZaidMemoryItem
                            {
                                Id = mid,
                                Category = safeCat,
                                Key = key,
                                Content = content,
                                Importance = imp,
                                UsageCount = usage,
                                CreatedAtUtc = createdUtc,
                                LastUsedAtUtc = lastUsedUtc
                            };
                            db.ZaidMemoryItems.Add(addedMem);
                            memById[mid] = addedMem;
                            memByKey[key] = addedMem;
                            pulled++;
                        }
                        else if (ShouldApplyCloudUpdate(lastSyncUtc, cloudUpdated))
                        {
                            bool changed = false;
                            if (match.Category != safeCat) { match.Category = safeCat; changed = true; }
                            if (match.Content != content) { match.Content = content; changed = true; }
                            var mergedImp = Math.Max(match.Importance, imp);
                            if (match.Importance != mergedImp) { match.Importance = mergedImp; changed = true; }
                            var mergedUsage = Math.Max(match.UsageCount, usage);
                            if (match.UsageCount != mergedUsage) { match.UsageCount = mergedUsage; changed = true; }
                            if (lastUsedUtc > match.LastUsedAtUtc) { match.LastUsedAtUtc = lastUsedUtc; changed = true; }
                            if (changed) pulled++;
                        }
                    }
                }
            }
            catch { /* الجدول غير مفعّل بعد على السحابة */ }

            try
            {
                var cloudZaidMsgs = await GetTableAsync<JsonElement>("zaid_chat_messages?select=*&order=created_at.desc&limit=500");
                if (cloudZaidMsgs.Count > 0)
                {
                    var localZaidMsgs = await db.ZaidChatMessages.ToDictionaryAsync(m => m.Id);
                    foreach (var czm in cloudZaidMsgs)
                    {
                        if (!czm.TryGetProperty("id", out var idEl) || !Guid.TryParse(idEl.GetString(), out var msgId)) continue;
                        var role = GetStringSafe(czm, "role").Trim().ToLowerInvariant();
                        if (role is not ("user" or "assistant")) continue;

                        var threadId = czm.TryGetProperty("thread_id", out var tidEl) && tidEl.ValueKind == JsonValueKind.String && Guid.TryParse(tidEl.GetString(), out var parsedTid)
                            ? parsedTid : Guid.Empty;
                        var threadTitle = GetStringSafe(czm, "thread_title");
                        var isPinned = czm.TryGetProperty("is_pinned", out var ipEl) && ipEl.ValueKind == JsonValueKind.True;
                        var pendingJson = GetStringSafe(czm, "pending_confirmations_json");
                        if (string.IsNullOrWhiteSpace(pendingJson)) pendingJson = "[]";
                        var cloudUpdated = czm.TryGetProperty("updated_at", out var ua) && ua.ValueKind == JsonValueKind.String && ua.TryGetDateTime(out var uadt)
                            ? uadt.ToUniversalTime() : DateTime.MinValue;

                        if (!localZaidMsgs.TryGetValue(msgId, out var lzm))
                        {
                            var imgJson = GetStringSafe(czm, "image_previews_json");
                            var actJson = GetStringSafe(czm, "action_logs_json");
                            var createdUtc = czm.TryGetProperty("created_at", out var ca) && ca.ValueKind == JsonValueKind.String && ca.TryGetDateTime(out var cadt)
                                ? cadt.ToUniversalTime() : DateTime.UtcNow;
                            var addedMsg = new ZaidChatMessage
                            {
                                Id = msgId,
                                ThreadId = threadId,
                                ThreadTitle = threadTitle,
                                IsPinned = isPinned,
                                Role = role,
                                AckPhrase = GetStringSafe(czm, "ack_phrase"),
                                Content = GetStringSafe(czm, "content"),
                                ProviderUsed = GetStringSafe(czm, "provider_used"),
                                ModelUsed = GetStringSafe(czm, "model_used"),
                                ImagePreviewsJson = string.IsNullOrWhiteSpace(imgJson) ? "[]" : imgJson,
                                ActionLogsJson = string.IsNullOrWhiteSpace(actJson) ? "[]" : actJson,
                                PendingConfirmationsJson = pendingJson,
                                CreatedAtUtc = createdUtc
                            };
                            db.ZaidChatMessages.Add(addedMsg);
                            localZaidMsgs[msgId] = addedMsg;
                            pulled++;
                        }
                        else if (ShouldApplyCloudUpdate(lastSyncUtc, cloudUpdated))
                        {
                            bool changed = false;
                            if (!string.IsNullOrWhiteSpace(threadTitle) && lzm.ThreadTitle != threadTitle) { lzm.ThreadTitle = threadTitle; changed = true; }
                            if (lzm.IsPinned != isPinned) { lzm.IsPinned = isPinned; changed = true; }
                            if (lzm.PendingConfirmationsJson != pendingJson) { lzm.PendingConfirmationsJson = pendingJson; changed = true; }
                            if (changed) pulled++;
                        }
                    }
                }
            }
            catch { /* الجدول غير مفعّل بعد على السحابة */ }

            try
            {
                var virtualRoleMapId = new Guid("11111111-2222-3333-4444-555555555555");
                var cloudExts = await GetTableAsync<JsonElement>("agency_custom_extensions?select=*");
                if (cloudExts.Count > 0)
                {
                    var localExts = await db.AgencyCustomExtensions.ToListAsync();
                    var extByTypeKey = localExts.ToDictionary(e => $"{e.ExtensionType}::{e.Key}", StringComparer.OrdinalIgnoreCase);
                    foreach (var ce in cloudExts)
                    {
                        if (!ce.TryGetProperty("id", out var idEl) || !Guid.TryParse(idEl.GetString(), out var eid)) continue;
                        if (eid == virtualRoleMapId) continue;
                        var extType = GetStringSafe(ce, "extension_type");
                        var extKey = GetStringSafe(ce, "key");
                        if (string.IsNullOrWhiteSpace(extType) || string.IsNullOrWhiteSpace(extKey) || extType.Equals("MemberRoleMap", StringComparison.OrdinalIgnoreCase)) continue;
                        var title = GetStringSafe(ce, "display_title");
                        var payloadJson = GetStringSafe(ce, "payload_json");
                        if (string.IsNullOrWhiteSpace(payloadJson)) payloadJson = "{}";
                        var isEnabled = !ce.TryGetProperty("is_enabled", out var enEl) || enEl.ValueKind != JsonValueKind.False;
                        var cloudUpdated = ce.TryGetProperty("updated_at", out var ua) && ua.ValueKind == JsonValueKind.String && ua.TryGetDateTime(out var uadt)
                            ? uadt.ToUniversalTime() : DateTime.UtcNow;
                        var tk = $"{extType}::{extKey}";
                        if (!extByTypeKey.TryGetValue(tk, out var lex))
                        {
                            var addedExt = new AgencyCustomExtension
                            {
                                Id = eid,
                                ExtensionType = extType,
                                Key = extKey,
                                DisplayTitle = title,
                                PayloadJson = payloadJson,
                                IsEnabled = isEnabled,
                                CreatedAtUtc = cloudUpdated,
                                UpdatedAtUtc = cloudUpdated
                            };
                            db.AgencyCustomExtensions.Add(addedExt);
                            extByTypeKey[tk] = addedExt;
                            pulled++;
                        }
                        else if (cloudUpdated > lex.UpdatedAtUtc.AddSeconds(1))
                        {
                            lex.DisplayTitle = title;
                            lex.PayloadJson = payloadJson;
                            lex.IsEnabled = isEnabled;
                            lex.UpdatedAtUtc = cloudUpdated;
                            pulled++;
                        }
                    }
                }
            }
            catch { /* الجدول غير مفعّل بعد على السحابة */ }

            try
            {
                var cloudCustomVals = await GetTableAsync<JsonElement>("entity_custom_values?select=*");
                if (cloudCustomVals.Count > 0)
                {
                    var localVals = await db.EntityCustomValues.ToListAsync();
                    var valMap = localVals.ToDictionary(v => $"{v.EntityType}::{v.EntityId:D}::{v.FieldKey}", StringComparer.OrdinalIgnoreCase);
                    foreach (var cv in cloudCustomVals)
                    {
                        if (!cv.TryGetProperty("id", out var idEl) || !Guid.TryParse(idEl.GetString(), out var vid)) continue;
                        if (!cv.TryGetProperty("entity_id", out var eidEl) || !Guid.TryParse(eidEl.GetString(), out var entId)) continue;
                        var eType = GetStringSafe(cv, "entity_type");
                        var fKey = GetStringSafe(cv, "field_key");
                        var fVal = GetStringSafe(cv, "field_value");
                        if (string.IsNullOrWhiteSpace(eType) || string.IsNullOrWhiteSpace(fKey)) continue;
                        var cloudUpdated = cv.TryGetProperty("updated_at", out var ua) && ua.ValueKind == JsonValueKind.String && ua.TryGetDateTime(out var uadt)
                            ? uadt.ToUniversalTime() : DateTime.UtcNow;
                        var mapKey = $"{eType}::{entId:D}::{fKey}";
                        if (!valMap.TryGetValue(mapKey, out var lcv))
                        {
                            var addedVal = new EntityCustomValue
                            {
                                Id = vid,
                                EntityType = eType,
                                EntityId = entId,
                                FieldKey = fKey,
                                FieldValue = fVal,
                                UpdatedAtUtc = cloudUpdated
                            };
                            db.EntityCustomValues.Add(addedVal);
                            valMap[mapKey] = addedVal;
                            pulled++;
                        }
                        else if (cloudUpdated > lcv.UpdatedAtUtc.AddSeconds(1))
                        {
                            lcv.FieldValue = fVal;
                            lcv.UpdatedAtUtc = cloudUpdated;
                            pulled++;
                        }
                    }
                }
            }
            catch { /* الجدول غير مفعّل بعد على السحابة */ }

            // Save pulled entities before running RepairFinancialIntegrity (SuppressSyncNotification prevents echo push)
            var prevSuppress = db.SuppressSyncNotification;
            db.SuppressSyncNotification = true;
            try
            {
                if (pulled > 0)
                {
                    await db.SaveChangesAsync();
                }

                var repairedCount = AgencyOperationsHelper.RepairFinancialIntegrity(db);
                if (repairedCount > 0)
                {
                    pulled += repairedCount;
                    await db.SaveChangesAsync();
                }
            }
            finally
            {
                db.SuppressSyncNotification = prevSuppress;
            }

            // تجميع المعرفات الموجودة فعلياً في السحابة لإجبار رفع أي سجل أب مفقود ومنع أخطاء المفاتيح الخارجية (23503)
            static HashSet<Guid> ExtractCloudIds(List<JsonElement> rows)
            {
                var set = new HashSet<Guid>();
                foreach (var r in rows)
                {
                    if (r.TryGetProperty("id", out var idProp) && Guid.TryParse(idProp.GetString(), out var g))
                    {
                        set.Add(g);
                    }
                }
                return set;
            }

            static Dictionary<Guid, DateTime> ExtractCloudUpdatedMap(List<JsonElement> rows)
            {
                var map = new Dictionary<Guid, DateTime>();
                foreach (var r in rows)
                {
                    if (r.TryGetProperty("id", out var idProp) && Guid.TryParse(idProp.GetString(), out var g))
                    {
                        var dt = r.TryGetProperty("updated_at", out var upEl) && upEl.ValueKind == JsonValueKind.String && upEl.TryGetDateTime(out var parsed)
                            ? parsed.ToUniversalTime()
                            : DateTime.MinValue;
                        map[g] = dt;
                    }
                }
                return map;
            }

            var cloudClientUpdated = ExtractCloudUpdatedMap(cloudClients);
            var cloudMemberUpdated = ExtractCloudUpdatedMap(cloudMembers);
            var cloudContractUpdated = ExtractCloudUpdatedMap(cloudContracts);
            var cloudCheckUpdated = ExtractCloudUpdatedMap(cloudChecks);
            var cloudPaymentUpdated = ExtractCloudUpdatedMap(cloudPayments);
            var cloudTaskUpdated = ExtractCloudUpdatedMap(cloudTasks);
            var cloudLeadUpdated = ExtractCloudUpdatedMap(cloudLeads);
            var cloudAdvanceIds = new HashSet<Guid>();
            try
            {
                var cloudAdvRows = await GetTableAsync<JsonElement>("advance_requests?select=id");
                cloudAdvanceIds = ExtractCloudIds(cloudAdvRows);
            }
            catch { }

            // 2. دفع السجلات المحلية المعدّلة أو الجديدة فقط (Delta Push) بترتيب المفاتيح الخارجية الصارم دون إعادة ختم الصفوف غير المعدّلة
            var rawClients = await db.Clients.AsNoTracking().OrderBy(c => c.Id).ToListAsync();
            var validClientIds = rawClients.Select(c => c.Id).ToHashSet();
            var dirtyClients = rawClients
                .Where(c => ShouldPushLocalRow(
                    lastSyncUtc,
                    c.UpdatedAtUtc,
                    cloudClientUpdated.TryGetValue(c.Id, out var cUp) ? cUp : null,
                    cloudClientUpdated.ContainsKey(c.Id)))
                .Select(c => new
                {
                    id = c.Id,
                    full_name = c.FullName,
                    company_name = c.CompanyName,
                    phone = c.Phone,
                    email = c.Email,
                    address = c.Address,
                    notes = c.Notes,
                    created_at = c.CreatedAt.ToUniversalTime(),
                    updated_at = NormalizeSyncTimestamp(c.UpdatedAtUtc)
                }).ToList();
            pushed += await UpsertTableAsync("clients", dirtyClients);

            var rawMembers = await db.TeamMembers.AsNoTracking().OrderBy(m => m.Id).ToListAsync();
            var validMemberIds = rawMembers.Select(m => m.Id).ToHashSet();
            var dirtyMembers = rawMembers
                .Where(m => ShouldPushLocalRow(
                    lastSyncUtc,
                    m.UpdatedAtUtc,
                    cloudMemberUpdated.TryGetValue(m.Id, out var mUp) ? mUp : null,
                    cloudMemberUpdated.ContainsKey(m.Id)))
                .Select(ToSafeCloudTeamMemberDto)
                .ToList();
            pushed += await UpsertTableAsync("team_members", dirtyMembers);

            var rawContracts = (await db.Contracts.AsNoTracking().OrderBy(c => c.Id).ToListAsync())
                .Where(c => validClientIds.Contains(c.ClientId))
                .ToList();
            var validContractIds = rawContracts.Select(c => c.Id).ToHashSet();
            var dirtyContracts = rawContracts
                .Where(c => ShouldPushLocalRow(
                    lastSyncUtc,
                    c.UpdatedAtUtc,
                    cloudContractUpdated.TryGetValue(c.Id, out var ctUp) ? ctUp : null,
                    cloudContractUpdated.ContainsKey(c.Id)))
                .Select(c => new
                {
                    id = c.Id,
                    contract_number = c.ContractNumber,
                    title = c.Title,
                    client_id = c.ClientId,
                    total_amount = c.TotalAmount,
                    start_date = c.StartDate.ToUniversalTime(),
                    delivery_deadline = c.DeliveryDeadline.ToUniversalTime(),
                    status = (int)c.Status,
                    is_retainer = c.IsRetainer,
                    billing_day = c.BillingDay,
                    next_billing_date = c.NextBillingDate.HasValue ? c.NextBillingDate.Value.ToUniversalTime() : (DateTime?)null,
                    project_scope = c.ProjectScope,
                    terms_and_conditions = c.TermsAndConditions,
                    tracking_token = c.TrackingToken,
                    client_signed_name = c.ClientSignedName,
                    client_signed_at = AgencyOperationsHelper.NormalizeUtc(c.ClientSignedAtUtc),
                    client_signature_code = c.ClientSignatureCode,
                    created_at = c.CreatedAt.ToUniversalTime(),
                    updated_at = NormalizeSyncTimestamp(c.UpdatedAtUtc)
                }).ToList();
            pushed += await UpsertTableAsync("contracts", dirtyContracts);

            var items = (await db.ContractItems.AsNoTracking().OrderBy(ci => ci.Id).ToListAsync())
                .Where(ci => validContractIds.Contains(ci.ContractId))
                .Select(ci => new
                {
                    id = ci.Id,
                    contract_id = ci.ContractId,
                    title = ci.Title,
                    description = ci.Description,
                    price = ci.Price,
                    target_role = (int)ci.TargetRole,
                    estimated_hours = ci.EstimatedHours
                }).ToList();
            pushed += await UpsertTableIfChangedAsync("contract_items", items, items);

            // رفع الشيكات (bank_checks) قبل الدفعات (payment_records) لمنع خطأ payment_records_bank_check_id_fkey (23503)
            var rawChecks = (await db.BankChecks.AsNoTracking().OrderBy(ch => ch.Id).ToListAsync())
                .Where(ch => validClientIds.Contains(ch.ClientId))
                .ToList();
            var validCheckIds = rawChecks.Select(ch => ch.Id).ToHashSet();
            var dirtyChecks = rawChecks
                .Where(ch => ShouldPushLocalRow(
                    lastSyncUtc,
                    ch.UpdatedAtUtc,
                    cloudCheckUpdated.TryGetValue(ch.Id, out var chUp) ? chUp : null,
                    cloudCheckUpdated.ContainsKey(ch.Id)))
                .Select(ch => new
                {
                    id = ch.Id,
                    check_number = ch.CheckNumber,
                    bank_name = ch.BankName,
                    branch_name = ch.BranchName,
                    drawer_name = ch.DrawerName,
                    amount = ch.Amount,
                    issue_date = ch.ReceivedDate.ToUniversalTime(),
                    due_date = ch.DueDate.ToUniversalTime(),
                    status = (int)ch.Status,
                    client_id = ch.ClientId,
                    contract_id = ch.ContractId.HasValue && validContractIds.Contains(ch.ContractId.Value) ? ch.ContractId : (Guid?)null,
                    notes = ch.Notes,
                    updated_at = NormalizeSyncTimestamp(ch.UpdatedAtUtc)
                }).ToList();
            pushed += await UpsertTableAsync("bank_checks", dirtyChecks);

            var rawPayments = (await db.PaymentRecords.AsNoTracking().OrderBy(p => p.Id).ToListAsync())
                .Where(p => validClientIds.Contains(p.ClientId))
                .ToList();
            var dirtyPayments = rawPayments
                .Where(p => ShouldPushLocalRow(
                    lastSyncUtc,
                    p.UpdatedAtUtc,
                    cloudPaymentUpdated.TryGetValue(p.Id, out var pUp) ? pUp : null,
                    cloudPaymentUpdated.ContainsKey(p.Id)))
                .Select(p => new
                {
                    id = p.Id,
                    client_id = p.ClientId,
                    contract_id = p.ContractId.HasValue && validContractIds.Contains(p.ContractId.Value) ? p.ContractId : (Guid?)null,
                    bank_check_id = p.BankCheckId.HasValue && validCheckIds.Contains(p.BankCheckId.Value) ? p.BankCheckId : (Guid?)null,
                    amount = p.Amount,
                    payment_date = p.PaymentDate.ToUniversalTime(),
                    method = (int)p.Method,
                    reference_number = p.ReferenceNumber,
                    notes = p.Notes,
                    is_confirmed = p.IsConfirmed,
                    updated_at = NormalizeSyncTimestamp(p.UpdatedAtUtc)
                }).ToList();
            pushed += await UpsertTableAsync("payment_records", dirtyPayments);

            var rawTasks = (await db.TaskItems.AsNoTracking().OrderBy(t => t.Id).ToListAsync())
                .Where(t => validMemberIds.Contains(t.AssignedToUserId))
                .ToList();
            var dirtyTasks = rawTasks
                .Where(t => ShouldPushLocalRow(
                    lastSyncUtc,
                    t.UpdatedAtUtc,
                    cloudTaskUpdated.TryGetValue(t.Id, out var tUp) ? tUp : null,
                    cloudTaskUpdated.ContainsKey(t.Id)))
                .Select(t => new
                {
                    id = t.Id,
                    title = t.Title,
                    description = t.Description,
                    contract_id = t.ContractId.HasValue && validContractIds.Contains(t.ContractId.Value) ? t.ContractId : (Guid?)null,
                    assigned_to_user_id = t.AssignedToUserId,
                    deadline = t.Deadline.ToUniversalTime(),
                    estimated_hours = t.EstimatedHours,
                    actual_hours_spent = t.ActualHoursSpent,
                    progress_percentage = t.ProgressPercentage,
                    status = (int)t.Status,
                    priority = (int)t.Priority,
                    deliverable_link_or_notes = t.DeliverableLinkOrNotes,
                    is_timer_running = t.IsTimerRunning,
                    timer_started_at = AgencyOperationsHelper.NormalizeUtc(t.TimerStartedAt),
                    max_free_revisions = t.MaxFreeRevisions,
                    current_revisions_count = t.CurrentRevisionsCount,
                    created_at = t.CreatedAt.ToUniversalTime(),
                    completed_at = t.CompletedAt.HasValue ? t.CompletedAt.Value.ToUniversalTime() : (DateTime?)null,
                    updated_at = NormalizeSyncTimestamp(t.UpdatedAtUtc)
                }).ToList();
            pushed += await UpsertTableAsync("task_items", dirtyTasks);

            var subsToPushIds = subPlan.IdsToPush.ToHashSet();
            var subs = (await db.SubscriptionItems.AsNoTracking().ToListAsync())
                .Where(s => subsToPushIds.Contains(s.Id))
                .Select(s => new
                {
                    id = s.Id,
                    service_name = s.ServiceName,
                    cost = s.Cost,
                    cycle = (int)s.Cycle,
                    next_renewal_date = s.NextRenewalDate.ToUniversalTime(),
                    payment_card_or_method = s.PaymentCardOrMethod,
                    alert_days_before = s.AlertDaysBefore,
                    is_active = s.IsActive,
                    notes = s.Notes,
                    updated_at = DateTime.UtcNow
                }).ToList();
            pushed += await UpsertTableAsync("subscription_items", subs);

            var expToPushIds = expPlan.ExpensesToPushIds.ToHashSet();
            var expenses = (await db.CompanyExpenses.AsNoTracking().ToListAsync())
                .Where(e => expToPushIds.Contains(e.Id))
                .Select(e => new
                {
                    id = e.Id,
                    title = e.Title,
                    category = (int)e.Category,
                    amount = e.Amount,
                    expense_date = e.ExpenseDate.ToUniversalTime(),
                    team_member_id = e.TeamMemberId.HasValue && validMemberIds.Contains(e.TeamMemberId.Value) ? e.TeamMemberId : (Guid?)null,
                    notes = e.ReceiptReferenceOrNote,
                    advance_request_id = e.AdvanceRequestId.HasValue && cloudAdvanceIds.Contains(e.AdvanceRequestId.Value) ? e.AdvanceRequestId : (Guid?)null,
                    created_at = e.CreatedAt.ToUniversalTime(),
                    updated_at = DateTime.UtcNow
                }).ToList();
            pushed += await UpsertTableAsync("company_expenses", expenses);

            var stableKits = rawClients
                .Where(c => !string.IsNullOrWhiteSpace(c.BrandColors) || !string.IsNullOrWhiteSpace(c.BrandFonts) || !string.IsNullOrWhiteSpace(c.BrandLinks))
                .Select(c => new { client_id = c.Id, colors = c.BrandColors, fonts = c.BrandFonts, links_notes = c.BrandLinks })
                .ToList();
            var brandKits = stableKits.Select(k => new { k.client_id, k.colors, k.fonts, k.links_notes, updated_at = DateTime.UtcNow }).ToList();
            pushed += await UpsertTableIfChangedAsync("client_brand_kits", stableKits, brandKits, "client_id");

            var rawLeads = await db.LeadProposals.AsNoTracking().OrderBy(l => l.Id).ToListAsync();
            var dirtyLeads = rawLeads
                .Where(l => ShouldPushLocalRow(
                    lastSyncUtc,
                    l.UpdatedAt,
                    cloudLeadUpdated.TryGetValue(l.Id, out var lUp) ? lUp : null,
                    cloudLeadUpdated.ContainsKey(l.Id)))
                .Select(l => new
                {
                    id = l.Id,
                    full_name = l.FullName,
                    company_name = l.CompanyName,
                    phone = l.Phone,
                    email = l.Email,
                    project_title = l.ProjectTitle,
                    proposed_amount = l.ProposedAmount,
                    scope = l.Scope,
                    status = l.Status,
                    created_at = l.CreatedAt.ToUniversalTime(),
                    updated_at = NormalizeSyncTimestamp(l.UpdatedAt)
                }).ToList();
            pushed += await UpsertTableAsync("lead_proposals", dirtyLeads);

            // 3. مزامنة اختيارية آمنة لتطويرات زيد الحية (المناصب المخصصة، الحقول المخصصة، وقيمها)
            var rawExts = await db.AgencyCustomExtensions.AsNoTracking().OrderBy(e => e.Id).ToListAsync();
            var memberRoleMap = rawMembers
                .Where(m => !string.IsNullOrWhiteSpace(m.CustomRoleKey) || !string.IsNullOrWhiteSpace(m.CustomRoleTitle))
                .ToDictionary(
                    m => m.Id.ToString(),
                    m => new { key = m.CustomRoleKey, title = m.CustomRoleTitle });

            var stableExts = rawExts.Select(e => new
            {
                id = e.Id,
                extension_type = e.ExtensionType,
                key = e.Key,
                display_title = e.DisplayTitle,
                payload_json = e.PayloadJson,
                is_enabled = e.IsEnabled
            }).ToList();

            var extRows = rawExts.Select(e => new
            {
                id = e.Id,
                extension_type = e.ExtensionType,
                key = e.Key,
                display_title = e.DisplayTitle,
                payload_json = e.PayloadJson,
                is_enabled = e.IsEnabled,
                updated_at = e.UpdatedAtUtc
            }).ToList();

            if (memberRoleMap.Count > 0)
            {
                var mapId = new Guid("11111111-2222-3333-4444-555555555555");
                var mapJson = JsonSerializer.Serialize(memberRoleMap, JsonOpts);
                stableExts.Add(new
                {
                    id = mapId,
                    extension_type = "MemberRoleMap",
                    key = "team_member_custom_roles",
                    display_title = "خريطة مناصب الفريق المخصصة",
                    payload_json = mapJson,
                    is_enabled = true
                });
                extRows.Add(new
                {
                    id = mapId,
                    extension_type = "MemberRoleMap",
                    key = "team_member_custom_roles",
                    display_title = "خريطة مناصب الفريق المخصصة",
                    payload_json = mapJson,
                    is_enabled = true,
                    updated_at = DateTime.UtcNow
                });
            }

            if (extRows.Count > 0)
            {
                pushed += await TryUpsertOptionalTableIfChangedAsync("agency_custom_extensions", stableExts, extRows);
            }

            var rawCustomVals = await db.EntityCustomValues.AsNoTracking().OrderBy(v => v.Id).ToListAsync();
            if (rawCustomVals.Count > 0)
            {
                var stableVals = rawCustomVals.Select(v => new
                {
                    id = v.Id,
                    entity_type = v.EntityType,
                    entity_id = v.EntityId,
                    field_key = v.FieldKey,
                    field_value = v.FieldValue
                }).ToList();
                var valRows = rawCustomVals.Select(v => new
                {
                    id = v.Id,
                    entity_type = v.EntityType,
                    entity_id = v.EntityId,
                    field_key = v.FieldKey,
                    field_value = v.FieldValue,
                    updated_at = v.UpdatedAtUtc
                }).ToList();
                pushed += await TryUpsertOptionalTableIfChangedAsync("entity_custom_values", stableVals, valRows);
            }

            // 4. مزامنة ذاكرة زيد الدائمة وأحدث 200 رسالة محادثة ثنائياً مع نسخة الهاتف (تطبيع الفئات ومنع تعارض ux_zaid_memories_lower_key)
            var rawZaidMemories = await db.ZaidMemoryItems.AsNoTracking().OrderBy(m => m.Id).ToListAsync();
            var dedupedZaidMemories = rawZaidMemories
                .Where(m => !string.IsNullOrWhiteSpace(m.Key) && !string.IsNullOrWhiteSpace(m.Content))
                .GroupBy(m => m.Key.Trim().ToLowerInvariant())
                .Select(g => g.OrderByDescending(x => x.LastUsedAtUtc).ThenByDescending(x => x.Importance).First())
                .OrderBy(m => m.Id)
                .ToList();

            if (dedupedZaidMemories.Count > 0)
            {
                var normalizedMemories = dedupedZaidMemories.Select(m =>
                {
                    var trimmedKey = m.Key.Trim();
                    var targetId = cloudMemIdByLowerKey.TryGetValue(trimmedKey.ToLowerInvariant(), out var existingCloudId)
                        ? existingCloudId
                        : m.Id;
                    return new
                    {
                        id = targetId,
                        category = NormalizeZaidMemoryCategory(m.Category),
                        key = trimmedKey,
                        content = m.Content.Trim(),
                        importance = Math.Clamp(m.Importance, 1, 5),
                        usage_count = Math.Max(1, m.UsageCount),
                        created_at = m.CreatedAtUtc.ToUniversalTime(),
                        last_used_at = m.LastUsedAtUtc.ToUniversalTime(),
                        updated_at = m.LastUsedAtUtc.ToUniversalTime()
                    };
                }).ToList();

                var stableMem = normalizedMemories.Select(m => new
                {
                    m.id,
                    m.category,
                    m.key,
                    m.content,
                    m.importance,
                    m.usage_count,
                    m.last_used_at
                }).ToList();

                pushed += await TryUpsertOptionalTableIfChangedAsync("zaid_memories", stableMem, normalizedMemories);
            }

            var rawZaidMsgs = (await db.ZaidChatMessages.AsNoTracking()
                .OrderByDescending(m => m.CreatedAtUtc)
                .Take(200)
                .ToListAsync())
                .Where(m =>
                {
                    var r = (m.Role ?? string.Empty).Trim().ToLowerInvariant();
                    return r is "user" or "assistant";
                })
                .OrderBy(m => m.Id)
                .ToList();
            if (rawZaidMsgs.Count > 0)
            {
                var stableZaidMsgs = rawZaidMsgs.Select(m => new
                {
                    id = m.Id,
                    thread_id = m.ThreadId,
                    thread_title = m.ThreadTitle ?? string.Empty,
                    is_pinned = m.IsPinned,
                    role = m.Role.Trim().ToLowerInvariant(),
                    ack_phrase = m.AckPhrase ?? string.Empty,
                    content = m.Content ?? string.Empty,
                    provider_used = m.ProviderUsed ?? string.Empty,
                    model_used = m.ModelUsed ?? string.Empty,
                    image_previews_json = string.IsNullOrWhiteSpace(m.ImagePreviewsJson) ? "[]" : m.ImagePreviewsJson,
                    action_logs_json = string.IsNullOrWhiteSpace(m.ActionLogsJson) ? "[]" : m.ActionLogsJson,
                    pending_confirmations_json = string.IsNullOrWhiteSpace(m.PendingConfirmationsJson) ? "[]" : m.PendingConfirmationsJson,
                    created_at = m.CreatedAtUtc.ToUniversalTime()
                }).ToList();
                var zaidMsgRows = rawZaidMsgs.Select(m => new
                {
                    id = m.Id,
                    thread_id = m.ThreadId,
                    thread_title = m.ThreadTitle ?? string.Empty,
                    is_pinned = m.IsPinned,
                    role = m.Role.Trim().ToLowerInvariant(),
                    ack_phrase = m.AckPhrase ?? string.Empty,
                    content = m.Content ?? string.Empty,
                    provider_used = m.ProviderUsed ?? string.Empty,
                    model_used = m.ModelUsed ?? string.Empty,
                    image_previews_json = string.IsNullOrWhiteSpace(m.ImagePreviewsJson) ? "[]" : m.ImagePreviewsJson,
                    action_logs_json = string.IsNullOrWhiteSpace(m.ActionLogsJson) ? "[]" : m.ActionLogsJson,
                    pending_confirmations_json = string.IsNullOrWhiteSpace(m.PendingConfirmationsJson) ? "[]" : m.PendingConfirmationsJson,
                    created_at = m.CreatedAtUtc.ToUniversalTime(),
                    updated_at = DateTime.UtcNow
                }).ToList();
                pushed += await TryUpsertOptionalTableIfChangedAsync("zaid_chat_messages", stableZaidMsgs, zaidMsgRows);
            }

            // 5. تمرير المرحلة الثانية من الحذف السحابي (حذف team_members وclients بعد دفع المهام/العقود المنقولة بأمان)
            pushed += await FlushPendingCloudDeletesAsync(includeParentEntities: true);

            Config.LastSyncedAtUtc = DateTime.UtcNow;
            SaveConfig(Config);
            var latestWm = await GetCloudSyncWatermarkAsync();
            if (!string.IsNullOrWhiteSpace(latestWm))
            {
                _lastSyncedCloudWatermark = latestWm;
            }
            var syncResult = new CloudSyncResult(true, $"تمت المزامنة السحابية بنجاح (رفع {pushed} سجل، جلب {pulled} تحديث).", pushed, pulled);
            try { OnSyncCompleted?.Invoke(syncResult); } catch { }
            return syncResult;
        }
        catch (Exception ex)
        {
            try { db.ChangeTracker.Clear(); } catch { }
            return new CloudSyncResult(false, $"خطأ أثناء المزامنة: {ex.Message}");
        }
        finally
        {
            _syncLock.Release();
        }
    }

    public async Task<List<CloudProfileDto>> ListPortalProfilesAsync()
    {
        if (!IsConnected || string.IsNullOrWhiteSpace(_accessToken)) return [];
        var res = await CallEdgeFunctionAsync(new { action = "list_profiles" });
        if (!res.RootElement.TryGetProperty("ok", out var okEl) || !okEl.GetBoolean()) return [];
        return JsonSerializer.Deserialize<List<CloudProfileDto>>(res.RootElement.GetProperty("profiles").GetRawText(), JsonOpts) ?? [];
    }

    public async Task<CloudActionResult> ProvisionPortalUserAsync(string email, string password, string fullName, string role, Guid? linkedEntityId)
    {
        if (!IsConnected) return new CloudActionResult(false, "سجل الدخول السحابي أولاً.");
        var normalizedEmail = NormalizeCustomPortalEmail(email, role);
        if (string.IsNullOrWhiteSpace(normalizedEmail))
        {
            return new CloudActionResult(false, "صيغة البريد الإلكتروني غير صالحة (تجنب المسافات).");
        }
        var res = await CallEdgeFunctionAsync(new
        {
            action = "provision_user",
            email = normalizedEmail,
            password,
            full_name = fullName,
            role,
            linked_entity_id = linkedEntityId
        });
        return ParseActionResult(res) with { NormalizedEmail = normalizedEmail };
    }

    public async Task<CloudActionResult> ResetPortalPasswordAsync(Guid targetUserId, string newPassword)
    {
        if (!IsConnected) return new CloudActionResult(false, "سجل الدخول السحابي أولاً.");
        var res = await CallEdgeFunctionAsync(new
        {
            action = "reset_password",
            target_user_id = targetUserId,
            new_password = newPassword
        });
        return ParseActionResult(res);
    }

    public async Task<CloudActionResult> TogglePortalUserActiveAsync(Guid targetUserId, bool isActive)
    {
        if (!IsConnected) return new CloudActionResult(false, "سجل الدخول السحابي أولاً.");
        var res = await CallEdgeFunctionAsync(new
        {
            action = "toggle_active",
            target_user_id = targetUserId,
            is_active = isActive
        });
        return ParseActionResult(res);
    }

    public async Task<CloudActionResult> UpdatePortalProfileAsync(
        Guid targetUserId,
        string? role = null,
        string? fullName = null,
        string? newPassword = null,
        bool? isActive = null)
    {
        if (!IsConnected) return new CloudActionResult(false, "سجل الدخول السحابي أولاً.");
        var res = await CallEdgeFunctionAsync(new
        {
            action = "update_profile",
            target_user_id = targetUserId,
            role = string.IsNullOrWhiteSpace(role) ? null : role.Trim(),
            full_name = string.IsNullOrWhiteSpace(fullName) ? null : fullName.Trim(),
            new_password = string.IsNullOrWhiteSpace(newPassword) ? null : newPassword,
            is_active = isActive
        });
        return ParseActionResult(res);
    }

    public async Task<List<CloudAdvanceRequestDto>> GetAdvanceRequestsAsync()
    {
        if (!IsConnected || string.IsNullOrWhiteSpace(_accessToken)) return [];
        using var req = CreateRestRequest(HttpMethod.Get, "advance_requests?select=*&order=created_at.desc", _accessToken);
        using var resp = await _http.SendAsync(req);
        if (!resp.IsSuccessStatusCode) return [];
        return JsonSerializer.Deserialize<List<CloudAdvanceRequestDto>>(await resp.Content.ReadAsStringAsync(), JsonOpts) ?? [];
    }

    /// <summary>
    /// [LOG-01] محرك ترحيل الصفحات العام لمنع البتر الصامت عند 1,000 صف في PostgREST.
    /// </summary>
    public static async Task<List<T>> FetchAllPagesAsync<T>(
        Func<int, int, Task<(bool Ok, bool RangeEnd, List<T> Items)>> fetchPage,
        int pageSize = 1000,
        int maxPages = 20)
    {
        var boundedSize = Math.Clamp(pageSize, 1, 1000);
        var boundedPages = Math.Clamp(maxPages, 1, 100);
        var all = new List<T>();

        for (int page = 0; page < boundedPages; page++)
        {
            var from = page * boundedSize;
            var to = from + boundedSize - 1;
            var (ok, rangeEnd, items) = await fetchPage(from, to);
            if (rangeEnd) break;
            if (!ok)
            {
                return page == 0 ? [] : all;
            }
            if (items.Count == 0) break;
            all.AddRange(items);
            if (items.Count < boundedSize) break;
        }

        return all;
    }

    private async Task<List<T>> GetTableAsync<T>(string relativeQuery, int pageSize = 1000, int maxPages = 20)
    {
        if (string.IsNullOrWhiteSpace(_accessToken)) return [];

        // إذا كان الاستعلام يحدد limit صريحاً (مثل آخر 500 رسالة محادثة)، نفّذه بطلب واحد محدد
        if (relativeQuery.Contains("limit=", StringComparison.OrdinalIgnoreCase))
        {
            using var req = CreateRestRequest(HttpMethod.Get, relativeQuery, _accessToken);
            using var resp = await _http.SendAsync(req);
            if (!resp.IsSuccessStatusCode) return [];
            return JsonSerializer.Deserialize<List<T>>(await resp.Content.ReadAsStringAsync(), JsonOpts) ?? [];
        }

        return await FetchAllPagesAsync(async (from, to) =>
        {
            using var req = CreateRestRequest(HttpMethod.Get, relativeQuery, _accessToken);
            req.Headers.Add("Range-Unit", "items");
            req.Headers.TryAddWithoutValidation("Range", $"{from}-{to}");
            using var resp = await _http.SendAsync(req);
            if (resp.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable)
                return (true, true, new List<T>());
            if (!resp.IsSuccessStatusCode)
                return (false, false, new List<T>());
            var batch = JsonSerializer.Deserialize<List<T>>(await resp.Content.ReadAsStringAsync(), JsonOpts) ?? [];
            return (true, false, batch);
        }, pageSize, maxPages);
    }

    public async Task<CloudActionResult> ReviewAdvanceRequestAsync(Guid requestId, bool approve, string adminNote, AppDbContext? localDb = null, CloudAdvanceRequestDto? requestMeta = null)
    {
        if (!IsConnected || string.IsNullOrWhiteSpace(_accessToken)) return new CloudActionResult(false, "سجل الدخول السحابي أولاً.");
        using var req = CreateRestRequest(HttpMethod.Post, "rpc/review_advance_request", _accessToken);
        req.Content = new StringContent(JsonSerializer.Serialize(new
        {
            p_request_id = requestId,
            p_approve = approve,
            p_admin_note = adminNote
        }), Encoding.UTF8, "application/json");

        using var resp = await _http.SendAsync(req);
        var bodyText = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
        {
            return new CloudActionResult(false, bodyText);
        }

        using var doc = JsonDocument.Parse(bodyText);
        var root = doc.RootElement;
        bool rpcOk = root.TryGetProperty("ok", out var okProp) && okProp.GetBoolean();
        if (!rpcOk)
        {
            var alreadyMsg = root.TryGetProperty("message", out var msgProp) ? msgProp.GetString() : "الطلب مراجَع مسبقاً.";
            return new CloudActionResult(false, alreadyMsg ?? "الطلب مراجَع مسبقاً.");
        }

        if (approve && localDb != null)
        {
            CloudExpenseDto? cloudExpense = null;
            if (root.TryGetProperty("expense", out var expProp) && expProp.ValueKind == JsonValueKind.Object)
            {
                cloudExpense = JsonSerializer.Deserialize<CloudExpenseDto>(expProp.GetRawText(), JsonOpts);
            }

            if (cloudExpense == null && requestMeta != null)
            {
                Guid parsedExpId = root.TryGetProperty("expense_id", out var eidProp) && eidProp.ValueKind == JsonValueKind.String &&
                                   Guid.TryParse(eidProp.GetString(), out var eid)
                    ? eid
                    : Guid.NewGuid();
                var member = await localDb.TeamMembers.FirstOrDefaultAsync(m => m.Id == requestMeta.TeamMemberId);
                cloudExpense = new CloudExpenseDto
                {
                    Id = parsedExpId,
                    Title = $"سلفة فريق معتمدة: {member?.FullName ?? "عضو فريق"}",
                    Category = (int)ExpenseCategory.TeamSalaryOrAdvance,
                    Amount = requestMeta.Amount,
                    ExpenseDate = DateTime.UtcNow,
                    TeamMemberId = requestMeta.TeamMemberId,
                    Notes = requestMeta.Reason,
                    AdvanceRequestId = requestId,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
            }

            if (cloudExpense != null && UpsertLocalAdvanceExpense(localDb, cloudExpense))
            {
                await localDb.SaveChangesAsync();
            }
        }

        return new CloudActionResult(true, approve ? "تمت الموافقة وصرف السلفة وتقييدها بدون تكرار." : "تم رفض طلب السلفة.");
    }

    public async Task<List<CloudChatRoomDto>> GetChatRoomsAsync()
    {
        if (!IsConnected || string.IsNullOrWhiteSpace(_accessToken)) return [];
        using var req = CreateRestRequest(HttpMethod.Get, "chat_rooms?select=*&order=created_at.desc", _accessToken);
        using var resp = await _http.SendAsync(req);
        if (!resp.IsSuccessStatusCode) return [];
        return JsonSerializer.Deserialize<List<CloudChatRoomDto>>(await resp.Content.ReadAsStringAsync(), JsonOpts) ?? [];
    }

    public async Task<List<CloudChatMessageDto>> GetRoomMessagesAsync(Guid roomId)
    {
        if (!IsConnected || string.IsNullOrWhiteSpace(_accessToken)) return [];
        using var req = CreateRestRequest(HttpMethod.Get, $"chat_messages?room_id=eq.{roomId:D}&select=*&order=created_at.asc&limit=100", _accessToken);
        using var resp = await _http.SendAsync(req);
        if (!resp.IsSuccessStatusCode) return [];
        return JsonSerializer.Deserialize<List<CloudChatMessageDto>>(await resp.Content.ReadAsStringAsync(), JsonOpts) ?? [];
    }

    private static readonly System.Text.RegularExpressions.Regex BlockedChatExtRegex =
        new(@"\.(svg|svgz|html?|xhtml|mhtml|js|mjs|cjs|jsx|ts|tsx|php|phtml|asp|aspx|jsp|exe|msi|bat|cmd|ps1|vbs|vbe|scr|com|pif|hta|jar|dll|sh)$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    public async Task<(bool Ok, string StoragePath, string Error)> UploadChatAttachmentAsync(Guid roomId, string fileName, byte[] bytes, string contentType)
    {
        if (!await TryRestoreSessionAsync() || !IsConnected || string.IsNullOrWhiteSpace(_accessToken))
            return (false, string.Empty, "سجل الدخول السحابي أولاً.");
        if (bytes == null || bytes.Length == 0)
            return (false, string.Empty, "الملف فارغ.");
        if (bytes.Length > 15 * 1024 * 1024)
            return (false, string.Empty, "الحد الأقصى لحجم المرفق هو 15 ميجابايت.");

        var cleanBase = Path.GetFileName(fileName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleanBase) || BlockedChatExtRegex.IsMatch(cleanBase))
            return (false, string.Empty, "نوع الملف غير مسموح به لأسباب أمنية.");

        var safeName = System.Text.RegularExpressions.Regex.Replace(cleanBase, @"[^a-zA-Z0-9._-]", "_").TrimStart('.');
        if (string.IsNullOrWhiteSpace(safeName)) safeName = $"file_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}.bin";

        var storagePath = $"chat/{roomId:D}/{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}_{safeName}";
        if (!IsSafeStoragePath(storagePath))
            return (false, string.Empty, "مسار الملف غير صالح.");

        try
        {
            var escapedPath = string.Join('/', storagePath.Split('/').Select(Uri.EscapeDataString));
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{Config.SupabaseUrl.TrimEnd('/')}/storage/v1/object/portal-files/{escapedPath}");
            req.Headers.Add("apikey", Config.PublishableKey);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
            req.Headers.Add("x-upsert", "true");
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue(string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType);
            req.Content = content;
            using var resp = await _http.SendAsync(req);
            if (!resp.IsSuccessStatusCode)
            {
                return (false, string.Empty, $"تعذر رفع المرفق: {(int)resp.StatusCode}");
            }
            return (true, storagePath, string.Empty);
        }
        catch (Exception ex)
        {
            return (false, string.Empty, $"تعذر رفع المرفق: {ex.Message}");
        }
    }

    public async Task<(bool Ok, string StoragePath, string Error)> UploadDeliverableFileAsync(Guid scopeId, string fileName, byte[] bytes, string contentType)
    {
        if (!await TryRestoreSessionAsync() || !IsConnected || string.IsNullOrWhiteSpace(_accessToken))
            return (false, string.Empty, "سجل الدخول السحابي أولاً.");
        if (bytes == null || bytes.Length == 0)
            return (false, string.Empty, "الملف فارغ.");
        if (bytes.Length > 25 * 1024 * 1024)
            return (false, string.Empty, "الحد الأقصى لحجم ملف التسليم هو 25 ميجابايت.");

        var cleanBase = Path.GetFileName(fileName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleanBase) || BlockedChatExtRegex.IsMatch(cleanBase))
            return (false, string.Empty, "نوع الملف غير مسموح به لأسباب أمنية.");

        var safeName = System.Text.RegularExpressions.Regex.Replace(cleanBase, @"[^a-zA-Z0-9._-]", "_").TrimStart('.');
        if (string.IsNullOrWhiteSpace(safeName)) safeName = $"deliverable_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}.bin";

        var storagePath = $"deliverables/{scopeId:D}/{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}_{safeName}";
        if (!IsSafeStoragePath(storagePath))
            return (false, string.Empty, "مسار الملف غير صالح.");

        try
        {
            var escapedPath = string.Join('/', storagePath.Split('/').Select(Uri.EscapeDataString));
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{Config.SupabaseUrl.TrimEnd('/')}/storage/v1/object/portal-files/{escapedPath}");
            req.Headers.Add("apikey", Config.PublishableKey);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
            req.Headers.Add("x-upsert", "true");
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue(string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType);
            req.Content = content;
            using var resp = await _http.SendAsync(req);
            if (!resp.IsSuccessStatusCode)
            {
                return (false, string.Empty, $"تعذر رفع ملف التسليم: {(int)resp.StatusCode}");
            }
            return (true, storagePath, string.Empty);
        }
        catch (Exception ex)
        {
            return (false, string.Empty, $"تعذر رفع ملف التسليم: {ex.Message}");
        }
    }

    public Task<CloudActionResult> SendAdminMessageAsync(Guid roomId, string bodyText, string senderName, string? attachmentName = null, string? attachmentUrl = null) =>
        SendChatMessageAsync(roomId, bodyText, senderName, attachmentName, attachmentUrl);

    /// <summary>
    /// إرسال رسالة محادثة (نص/صورة/ملف/تسجيل صوتي) مع تمرير دور المرسل الحقيقي (admin أو team_member) المتوافق مع RLS.
    /// </summary>
    public async Task<CloudActionResult> SendChatMessageAsync(Guid roomId, string bodyText, string senderName, string? attachmentName = null, string? attachmentUrl = null)
    {
        if (!await TryRestoreSessionAsync() || !IsConnected || !AuthenticatedUserId.HasValue || string.IsNullOrWhiteSpace(_accessToken))
            return new CloudActionResult(false, "سجل الدخول السحابي أولاً.");

        var senderRole = string.IsNullOrWhiteSpace(AuthenticatedRole) ? "admin" : AuthenticatedRole;
        using var req = CreateRestRequest(HttpMethod.Post, "chat_messages", _accessToken);
        req.Content = new StringContent(JsonSerializer.Serialize(new
        {
            room_id = roomId,
            sender_id = AuthenticatedUserId.Value,
            sender_name = string.IsNullOrWhiteSpace(senderName) ? (AuthenticatedFullName ?? "مستخدم") : senderName,
            sender_role = senderRole,
            body = (bodyText ?? string.Empty).Trim(),
            attachment_name = attachmentName ?? string.Empty,
            attachment_url = attachmentUrl ?? string.Empty
        }), Encoding.UTF8, "application/json");
        using var resp = await _http.SendAsync(req);
        return resp.IsSuccessStatusCode
            ? new CloudActionResult(true, "تم إرسال الرسالة.")
            : new CloudActionResult(false, await resp.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// تقديم طلب سلفة جديد مباشرة من عضو الفريق إلى الإدارة عبر Supabase RLS.
    /// </summary>
    public async Task<CloudActionResult> SubmitTeamAdvanceRequestAsync(decimal amount, string reason)
    {
        if (!await TryRestoreSessionAsync() || !IsConnected || !AuthenticatedUserId.HasValue || !LinkedEntityId.HasValue || string.IsNullOrWhiteSpace(_accessToken))
            return new CloudActionResult(false, "يرجى تسجيل الدخول بحساب عضو الفريق السحابي أولاً.");
        var cleanAmt = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
        var cleanReason = (reason ?? string.Empty).Trim();
        if (cleanAmt <= 0m) return new CloudActionResult(false, "يرجى إدخال مبلغ سلفة أكبر من صفر.");
        if (string.IsNullOrWhiteSpace(cleanReason)) return new CloudActionResult(false, "يرجى كتابة سبب أو تفاصيل السلفة.");

        using var req = CreateRestRequest(HttpMethod.Post, "advance_requests", _accessToken);
        req.Content = new StringContent(JsonSerializer.Serialize(new
        {
            team_member_id = LinkedEntityId.Value,
            requested_by_user_id = AuthenticatedUserId.Value,
            amount = cleanAmt,
            reason = cleanReason,
            status = "pending",
            admin_note = string.Empty
        }), Encoding.UTF8, "application/json");
        using var resp = await _http.SendAsync(req);
        return resp.IsSuccessStatusCode
            ? new CloudActionResult(true, "تم إرسال طلب السلفة إلى الإدارة بنجاح.")
            : new CloudActionResult(false, $"تعذر إرسال طلب السلفة: {await resp.Content.ReadAsStringAsync()}");
    }

    /// <summary>
    /// دفع تحديث فوري لمهمة واحدة إلى Supabase (يعمل للمدير ولعضو الفريق معاً للعداد والتسليمات والحالة).
    /// </summary>
    public async Task<bool> PushSingleTaskUpdateAsync(TaskItem task)
    {
        if (task == null || !await TryRestoreSessionAsync() || !IsConnected || string.IsNullOrWhiteSpace(_accessToken))
            return false;

        try
        {
            using var req = CreateRestRequest(new HttpMethod("PATCH"), $"task_items?id=eq.{task.Id:D}", _accessToken);
            req.Content = new StringContent(JsonSerializer.Serialize(new
            {
                status = (int)task.Status,
                progress_percentage = Math.Clamp(task.ProgressPercentage, 0, 100),
                actual_hours_spent = Math.Max(0m, Math.Round(task.ActualHoursSpent, 4, MidpointRounding.AwayFromZero)),
                is_timer_running = task.IsTimerRunning,
                timer_started_at = AgencyOperationsHelper.NormalizeUtc(task.TimerStartedAt),
                deliverable_link_or_notes = task.DeliverableLinkOrNotes ?? string.Empty,
                current_revisions_count = Math.Max(0, task.CurrentRevisionsCount),
                completed_at = task.CompletedAt.HasValue ? task.CompletedAt.Value.ToUniversalTime() : (DateTime?)null,
                updated_at = DateTime.UtcNow
            }, JsonOpts), Encoding.UTF8, "application/json");
            using var resp = await _http.SendAsync(req);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// مزامنة نطاق عضو الفريق فقط (محمي بسياسات RLS): يسحب ملف العضو والمشاريع المرتبطة ومهامه فقط ويُحدّث قاعدة البيانات المحلية.
    /// </summary>
    public async Task<CloudSyncResult> SyncTeamMemberScopeAsync(AppDbContext db)
    {
        if (!await TryRestoreSessionAsync() || !IsTeamSession || !LinkedEntityId.HasValue || string.IsNullOrWhiteSpace(_accessToken))
        {
            return new CloudSyncResult(false, "يلزم تسجيل الدخول بحساب عضو الفريق السحابي أولاً.");
        }

        await _syncLock.WaitAsync();
        try
        {
            db.ChangeTracker.Clear();
            int pulled = 0;
            var myMemberId = LinkedEntityId.Value;

            // 1. سحب سجل عضو الفريق نفسه فقط
            var cloudMembers = await GetTableAsync<JsonElement>("team_members?select=*");
            var localMembers = await db.TeamMembers.ToDictionaryAsync(m => m.Id);
            foreach (var cm in cloudMembers)
            {
                if (!cm.TryGetProperty("id", out var idEl) || !Guid.TryParse(idEl.GetString(), out var mid)) continue;
                var cloudName = GetStringSafe(cm, "full_name").Trim();
                var cloudUser = GetStringSafe(cm, "username").Trim();
                var rawRole = GetIntSafe(cm, "role_type", (int)RoleType.Developer);
                var safeRole = Enum.IsDefined(typeof(RoleType), rawRole) && (RoleType)rawRole != RoleType.Admin
                    ? (RoleType)rawRole : RoleType.Developer;
                var customKey = GetStringSafe(cm, "custom_role_key").Trim();
                var customTitle = GetStringSafe(cm, "custom_role_title").Trim();
                var phone = GetStringSafe(cm, "phone").Trim();
                var email = GetStringSafe(cm, "email").Trim();
                var salary = Math.Max(0m, GetDecimalSafe(cm, "monthly_rate_or_salary", 0m));
                var active = !cm.TryGetProperty("is_active", out var aEl) || aEl.ValueKind != JsonValueKind.False;

                if (!localMembers.TryGetValue(mid, out var lmem))
                {
                    lmem = new TeamMember
                    {
                        Id = mid,
                        FullName = string.IsNullOrWhiteSpace(cloudName) ? AuthenticatedFullName : cloudName,
                        Username = string.IsNullOrWhiteSpace(cloudUser) ? $"member_{mid:N}"[..15] : cloudUser,
                        Role = safeRole,
                        CustomRoleKey = customKey,
                        CustomRoleTitle = customTitle,
                        Phone = phone,
                        Email = email,
                        MonthlyRateOrSalary = salary,
                        IsActive = active,
                        CreatedAt = DateTime.Now
                    };
                    db.TeamMembers.Add(lmem);
                    localMembers[mid] = lmem;
                    pulled++;
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(cloudName)) lmem.FullName = cloudName;
                    lmem.Role = safeRole;
                    lmem.CustomRoleKey = customKey;
                    lmem.CustomRoleTitle = customTitle;
                    lmem.Phone = phone;
                    lmem.Email = email;
                    lmem.MonthlyRateOrSalary = salary;
                    lmem.IsActive = active;
                    pulled++;
                }
            }

            // ضمان وجود سجل عضو الفريق محلياً حتى لو لم تُعاد صفوف
            if (!localMembers.ContainsKey(myMemberId))
            {
                var fallback = new TeamMember
                {
                    Id = myMemberId,
                    FullName = string.IsNullOrWhiteSpace(AuthenticatedFullName) ? (AuthenticatedEmail ?? "عضو فريق") : AuthenticatedFullName,
                    Username = $"member_{myMemberId:N}"[..15],
                    Role = RoleType.Developer,
                    Email = AuthenticatedEmail ?? string.Empty,
                    IsActive = true
                };
                db.TeamMembers.Add(fallback);
                localMembers[myMemberId] = fallback;
            }

            // 2. سحب العقود المرتبطة بمهام العضو (قراءة فقط لإظهار اسم المشروع)
            var cloudContracts = await GetTableAsync<JsonElement>("contracts?select=id,client_id,contract_number,title,status,delivery_deadline,created_at");
            var localClients = await db.Clients.ToDictionaryAsync(c => c.Id);
            var localContracts = await db.Contracts.ToDictionaryAsync(c => c.Id);
            foreach (var cctr in cloudContracts)
            {
                if (!cctr.TryGetProperty("id", out var idEl) || !Guid.TryParse(idEl.GetString(), out var ctrId)) continue;
                var clId = cctr.TryGetProperty("client_id", out var clEl) && Guid.TryParse(clEl.GetString(), out var pcl) ? pcl : Guid.Empty;
                if (clId == Guid.Empty) continue;
                if (!localClients.ContainsKey(clId))
                {
                    var stubClient = new Client { Id = clId, FullName = "عميل المشروع", CompanyName = string.Empty };
                    db.Clients.Add(stubClient);
                    localClients[clId] = stubClient;
                }
                var title = GetStringSafe(cctr, "title");
                var num = GetStringSafe(cctr, "contract_number");
                var rawSt = GetIntSafe(cctr, "status", (int)ContractStatus.Active);
                var safeSt = Enum.IsDefined(typeof(ContractStatus), rawSt) ? (ContractStatus)rawSt : ContractStatus.Active;
                var dl = cctr.TryGetProperty("delivery_deadline", out var ddEl) && ddEl.ValueKind == JsonValueKind.String && ddEl.TryGetDateTime(out var ddt)
                    ? ddt.ToLocalTime() : DateTime.Now.AddDays(30);

                if (!localContracts.TryGetValue(ctrId, out var lctr))
                {
                    lctr = new Contract
                    {
                        Id = ctrId,
                        ClientId = clId,
                        ContractNumber = num,
                        Title = title,
                        TotalAmount = 0m,
                        Status = safeSt,
                        DeliveryDeadline = dl
                    };
                    db.Contracts.Add(lctr);
                    localContracts[ctrId] = lctr;
                    pulled++;
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(title)) lctr.Title = title;
                    lctr.Status = safeSt;
                    lctr.DeliveryDeadline = dl;
                }
            }

            // 3. سحب مهام العضو فقط (مع حالة العداد بتوقيت UTC الدقيق) وإزالة المهام المحذوفة سحابياً
            var cloudTasks = await GetTableAsync<JsonElement>("task_items?select=*");
            var localTasks = await db.TaskItems.ToDictionaryAsync(t => t.Id);
            var cloudTaskIds = new HashSet<Guid>();
            foreach (var ct in cloudTasks)
            {
                if (!ct.TryGetProperty("id", out var tidEl) || !Guid.TryParse(tidEl.GetString(), out var tid)) continue;
                cloudTaskIds.Add(tid);
                var rawSt = GetIntSafe(ct, "status", (int)TaskItemStatus.Pending);
                var st = Enum.IsDefined(typeof(TaskItemStatus), rawSt) ? (TaskItemStatus)rawSt : TaskItemStatus.Pending;
                var rawPr = GetIntSafe(ct, "priority", (int)TaskPriority.Medium);
                var pr = Enum.IsDefined(typeof(TaskPriority), rawPr) ? (TaskPriority)rawPr : TaskPriority.Medium;
                var title = GetStringSafe(ct, "title");
                var desc = GetStringSafe(ct, "description");
                var notes = GetStringSafe(ct, "deliverable_link_or_notes");
                var pct = Math.Clamp(GetIntSafe(ct, "progress_percentage", 0), 0, 100);
                var est = Math.Max(0m, GetDecimalSafe(ct, "estimated_hours", 4m));
                var act = Math.Max(0m, GetDecimalSafe(ct, "actual_hours_spent", 0m));
                var running = ct.TryGetProperty("is_timer_running", out var trEl) && trEl.ValueKind == JsonValueKind.True;
                DateTime? startUtc = ct.TryGetProperty("timer_started_at", out var tsEl) && tsEl.ValueKind == JsonValueKind.String && tsEl.TryGetDateTime(out var tsDt)
                    ? DateTime.SpecifyKind(tsDt.ToUniversalTime(), DateTimeKind.Utc) : null;
                DateTime? compAt = ct.TryGetProperty("completed_at", out var cpEl) && cpEl.ValueKind == JsonValueKind.String && cpEl.TryGetDateTime(out var cpDt)
                    ? cpDt.ToLocalTime() : null;
                var deadline = ct.TryGetProperty("deadline", out var dlEl) && dlEl.ValueKind == JsonValueKind.String && dlEl.TryGetDateTime(out var dldt)
                    ? dldt.ToLocalTime() : DateTime.Now.AddDays(7);
                Guid? ctrId = ct.TryGetProperty("contract_id", out var cidEl) && cidEl.ValueKind == JsonValueKind.String && Guid.TryParse(cidEl.GetString(), out var pcid) && localContracts.ContainsKey(pcid)
                    ? pcid : null;

                if (!localTasks.TryGetValue(tid, out var lt))
                {
                    lt = new TaskItem
                    {
                        Id = tid,
                        Title = title,
                        Description = desc,
                        ContractId = ctrId,
                        AssignedToUserId = myMemberId,
                        Deadline = deadline,
                        EstimatedHours = est,
                        ActualHoursSpent = act,
                        ProgressPercentage = pct,
                        Status = st,
                        Priority = pr,
                        DeliverableLinkOrNotes = notes,
                        IsTimerRunning = running,
                        TimerStartedAt = startUtc,
                        MaxFreeRevisions = Math.Max(0, GetIntSafe(ct, "max_free_revisions", 2)),
                        CurrentRevisionsCount = Math.Max(0, GetIntSafe(ct, "current_revisions_count", 0)),
                        CompletedAt = compAt
                    };
                    db.TaskItems.Add(lt);
                    localTasks[tid] = lt;
                    pulled++;
                }
                else
                {
                    lt.Title = string.IsNullOrWhiteSpace(title) ? lt.Title : title;
                    lt.Description = desc;
                    lt.ContractId = ctrId;
                    lt.Deadline = deadline;
                    lt.EstimatedHours = est;
                    lt.ActualHoursSpent = act;
                    lt.ProgressPercentage = pct;
                    lt.Status = st;
                    lt.Priority = pr;
                    lt.DeliverableLinkOrNotes = notes;
                    lt.IsTimerRunning = running;
                    lt.TimerStartedAt = startUtc;
                    lt.CompletedAt = compAt;
                    pulled++;
                }
            }

            foreach (var stale in localTasks.Values.Where(t => !cloudTaskIds.Contains(t.Id)).ToList())
            {
                db.TaskItems.Remove(stale);
            }

            var prevSup = db.SuppressSyncNotification;
            db.SuppressSyncNotification = true;
            try { await db.SaveChangesAsync(); }
            finally { db.SuppressSyncNotification = prevSup; }

            Config.LastSyncedAtUtc = DateTime.UtcNow;
            SaveConfig(Config);

            var res = new CloudSyncResult(true, $"تمت مزامنة مهامك السحابية بنجاح (تحديث {pulled} سجل).", 0, pulled);
            try { OnSyncCompleted?.Invoke(res); } catch { }
            return res;
        }
        catch (Exception ex)
        {
            return new CloudSyncResult(false, $"تعذر مزامنة مهام عضو الفريق: {ex.Message}");
        }
        finally
        {
            _syncLock.Release();
        }
    }

    public async Task<List<CloudChatRoomMemberDto>> GetChatRoomMembersAsync(Guid roomId) =>
        await GetTableAsync<CloudChatRoomMemberDto>($"chat_room_members?room_id=eq.{roomId:D}&select=room_id,user_id,joined_at");

    public async Task<List<CloudExpenseDto>> GetRecentCloudExpensesAsync() =>
        await GetTableAsync<CloudExpenseDto>("company_expenses?select=*&order=expense_date.desc&limit=50");

    public async Task<List<CloudSubscriptionDto>> GetRecentCloudSubscriptionsAsync() =>
        await GetTableAsync<CloudSubscriptionDto>("subscription_items?select=*&order=next_renewal_date.asc&limit=50");

    public async Task<CloudActionResult> UpdateTeamGroupMembersAsync(Guid roomId, string title, IEnumerable<Guid> memberUserIds)
    {
        if (!IsConnected || !AuthenticatedUserId.HasValue || string.IsNullOrWhiteSpace(_accessToken))
            return new CloudActionResult(false, "سجل الدخول السحابي أولاً.");

        using var updReq = CreateRestRequest(new HttpMethod("PATCH"), $"chat_rooms?id=eq.{roomId:D}", _accessToken);
        updReq.Content = new StringContent(JsonSerializer.Serialize(new { title = title.Trim() }), Encoding.UTF8, "application/json");
        using var updResp = await _http.SendAsync(updReq);
        if (!updResp.IsSuccessStatusCode)
        {
            return new CloudActionResult(false, await updResp.Content.ReadAsStringAsync());
        }

        var current = await GetChatRoomMembersAsync(roomId);
        var currentSet = current.Select(m => m.UserId).ToHashSet();
        var targetSet = memberUserIds.Append(AuthenticatedUserId.Value).ToHashSet();

        var toAdd = targetSet.Except(currentSet).Select(uid => new { room_id = roomId, user_id = uid }).ToList();
        var toRemove = currentSet.Except(targetSet).Where(uid => uid != AuthenticatedUserId.Value).ToList();

        if (toAdd.Count > 0)
        {
            using var addReq = CreateRestRequest(HttpMethod.Post, "chat_room_members", _accessToken);
            addReq.Content = new StringContent(JsonSerializer.Serialize(toAdd), Encoding.UTF8, "application/json");
            using var addResp = await _http.SendAsync(addReq);
            if (!addResp.IsSuccessStatusCode)
                return new CloudActionResult(false, await addResp.Content.ReadAsStringAsync());
        }

        foreach (var uid in toRemove)
        {
            using var delReq = CreateRestRequest(HttpMethod.Delete, $"chat_room_members?room_id=eq.{roomId:D}&user_id=eq.{uid:D}", _accessToken);
            using var delResp = await _http.SendAsync(delReq);
            if (!delResp.IsSuccessStatusCode)
                return new CloudActionResult(false, await delResp.Content.ReadAsStringAsync());
        }

        return new CloudActionResult(true, "تم تحديث اسم وأعضاء الجروب بنجاح.");
    }

    public async Task<CloudActionResult> CreateTeamGroupAsync(string title, Guid? contractId, IEnumerable<Guid> memberUserIds)
    {
        if (!IsConnected || !AuthenticatedUserId.HasValue || string.IsNullOrWhiteSpace(_accessToken))
            return new CloudActionResult(false, "سجل الدخول السحابي أولاً.");

        using var req = CreateRestRequest(HttpMethod.Post, "chat_rooms", _accessToken);
        req.Headers.Add("Prefer", "return=representation");
        req.Content = new StringContent(JsonSerializer.Serialize(new
        {
            room_type = "team_group",
            title = title.Trim(),
            contract_id = contractId,
            created_by = AuthenticatedUserId.Value
        }), Encoding.UTF8, "application/json");

        using var resp = await _http.SendAsync(req);
        if (!resp.IsSuccessStatusCode) return new CloudActionResult(false, await resp.Content.ReadAsStringAsync());

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
            return new CloudActionResult(false, "تعذر قراءة معرف الجروب الجديد.");

        var roomId = doc.RootElement[0].GetProperty("id").GetGuid();
        var memberRows = memberUserIds.Append(AuthenticatedUserId.Value).Distinct()
            .Select(uid => new { room_id = roomId, user_id = uid })
            .ToList();

        using var memReq = CreateRestRequest(HttpMethod.Post, "chat_room_members", _accessToken);
        memReq.Content = new StringContent(JsonSerializer.Serialize(memberRows), Encoding.UTF8, "application/json");
        using var memResp = await _http.SendAsync(memReq);

        return memResp.IsSuccessStatusCode
            ? new CloudActionResult(true, "تم إنشاء جروب الفريق وإضافة الأعضاء بنجاح.")
            : new CloudActionResult(false, await memResp.Content.ReadAsStringAsync());
    }

    public async Task<CloudActionResult> TogglePinMessageAsync(Guid messageId, bool isPinned, string pinnedBy)
    {
        if (!IsConnected || string.IsNullOrWhiteSpace(_accessToken))
            return new CloudActionResult(false, "سجل الدخول السحابي أولاً.");

        using var req = CreateRestRequest(new HttpMethod("PATCH"), $"chat_messages?id=eq.{messageId:D}", _accessToken);
        req.Content = new StringContent(JsonSerializer.Serialize(new
        {
            is_pinned = isPinned,
            pinned_by = isPinned ? pinnedBy : ""
        }), Encoding.UTF8, "application/json");
        using var resp = await _http.SendAsync(req);
        return resp.IsSuccessStatusCode
            ? new CloudActionResult(true, isPinned ? "تم تثبيت الرسالة في الجروب." : "تم إلغاء التثبيت.")
            : new CloudActionResult(false, await resp.Content.ReadAsStringAsync());
    }

    private async Task<int> UpsertTableAsync<T>(string tableName, List<T> rows, string conflictColumn = "id")
    {
        if (rows.Count == 0 || string.IsNullOrWhiteSpace(_accessToken)) return 0;
        const int batchSize = 250;
        int totalPushed = 0;

        foreach (var chunk in rows.Chunk(batchSize))
        {
            using var req = CreateRestRequest(HttpMethod.Post, $"{tableName}?on_conflict={conflictColumn}", _accessToken);
            req.Headers.Add("Prefer", "resolution=merge-duplicates");
            req.Content = new StringContent(JsonSerializer.Serialize(chunk, JsonOpts), Encoding.UTF8, "application/json");
            using var resp = await _http.SendAsync(req);
            if (!resp.IsSuccessStatusCode)
            {
                var err = await resp.Content.ReadAsStringAsync();
                throw new InvalidOperationException($"Supabase upsert failed for {tableName}: {err}");
            }
            totalPushed += chunk.Length;
        }

        return totalPushed;
    }

    private HttpRequestMessage CreateRestRequest(HttpMethod method, string relativePath, string bearerToken)
    {
        var req = new HttpRequestMessage(method, $"{Config.SupabaseUrl.TrimEnd('/')}/rest/v1/{relativePath}");
        req.Headers.Add("apikey", Config.PublishableKey);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        return req;
    }

    private async Task<JsonDocument> CallEdgeFunctionAsync(object body, string? bootstrapSecret = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{Config.SupabaseUrl.TrimEnd('/')}/functions/v1/admin-manage-users");
        req.Headers.Add("apikey", Config.PublishableKey);
        req.Headers.Add("x-region", "ap-northeast-1");
        if (!string.IsNullOrWhiteSpace(_accessToken))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
        }
        if (!string.IsNullOrWhiteSpace(bootstrapSecret))
        {
            req.Headers.Add("x-bootstrap-secret", bootstrapSecret);
        }
        req.Content = new StringContent(JsonSerializer.Serialize(body, JsonOpts), Encoding.UTF8, "application/json");

        using var resp = await _http.SendAsync(req);
        var text = await resp.Content.ReadAsStringAsync();
        try
        {
            return JsonDocument.Parse(text);
        }
        catch
        {
            var errPayload = JsonSerializer.Serialize(new { ok = false, message = string.IsNullOrWhiteSpace(text) ? $"HTTP {(int)resp.StatusCode}" : text });
            return JsonDocument.Parse(errPayload);
        }
    }

    private static CloudActionResult ParseActionResult(JsonDocument doc)
    {
        var root = doc.RootElement;
        bool ok = root.TryGetProperty("ok", out var okProp) && okProp.GetBoolean();
        bool needsSecret = root.TryGetProperty("needs_secret_config", out var secProp) && secProp.ValueKind == JsonValueKind.True;
        string msg = root.TryGetProperty("message", out var msgProp)
            ? (msgProp.GetString() ?? (ok ? "تم بنجاح" : "فشل التنفيذ"))
            : (ok ? "تم بنجاح" : "فشل التنفيذ");
        return new CloudActionResult(ok, msg, NeedsSecretConfig: needsSecret);
    }
}
