using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AgencyManager.Core.Common;
using AgencyManager.Core.Entities;
using AgencyManager.Core.Enums;
using AgencyManager.Core.Interfaces;
using AgencyManager.Core.Services;
using AgencyManager.Infrastructure.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace AgencyManager.Infrastructure.Services;

public sealed class ZaidLocalSettings
{
    public bool MagicCursorEnabled { get; set; } = true;
    public bool KeyboardSoundEnabled { get; set; } = true;
    public bool AutoNotifyOnDone { get; set; } = true;
    public int PreferredSlotHint { get; set; } = 0;
    public string ResponseVerbosity { get; set; } = "balanced"; // concise | balanced | detailed
    public string LocalOpenAiEndpoint { get; set; } = string.Empty; // Optional offline Ollama e.g. http://127.0.0.1:11434/v1/chat/completions
    public string LocalOpenAiModel { get; set; } = string.Empty;
    public string LocalEncryptedApiKey { get; set; } = string.Empty; // Protected by DPAPI + AES-256-GCM
}

public sealed record ZaidProxyHealthInfo(
    bool Reachable,
    bool NeedsSecretConfig,
    bool NeedsCloudLogin,
    int TotalSlots,
    string SummaryArabic,
    List<ZaidProviderHealthItem> Providers,
    bool VisionConfigured = false);

public sealed record ZaidProviderHealthItem(string Provider, int KeyCount, bool Configured, string Model);

public sealed record ZaidChatThreadSummary(
    Guid ThreadId,
    string Title,
    bool IsPinned,
    DateTime LastMessageAtUtc,
    int MessageCount,
    string Preview);

public class ZaidAiService : IDisposable
{
    private const string SettingsSealPurpose = "AgencyManager.ZaidAiSettings.v1";
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly AppDbContext _db;
    private readonly SupabaseCloudService _cloud;
    private readonly PdfReportService _pdfSvc;
    private readonly ISecurityService _security;
    private readonly IDesktopToastService _toastSvc;
    private readonly TeamAuthService? _teamAuth;
    private readonly SecurityAuditService? _auditSvc;
    private readonly SecurityStorageOptions? _storageOptions;
    private readonly DynamicExtensionNotifier? _extensionNotifier;
    private readonly GitHubAutoUpdateService? _updateSvc;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string _settingsPath;
    private static readonly SemaphoreSlim _confirmLock = new(1, 1);
    private bool _disposed;

    private Func<JsonElement, string>? _settingsUpdater;
    private Func<object>? _settingsReader;

    public ZaidLocalSettings LocalSettings { get; private set; }
    public string ActiveProvider { get; private set; } = "cerebras";
    public string ActiveModel { get; private set; } = "qwen-3.8-27b";
    private string? _lastAckPhrase;

    public ZaidAiService(
        AppDbContext db,
        SupabaseCloudService cloud,
        PdfReportService pdfSvc,
        ISecurityService security,
        IDesktopToastService toastSvc,
        SecurityStorageOptions? storageOptions = null,
        HttpClient? httpClient = null,
        TeamAuthService? teamAuth = null,
        SecurityAuditService? auditSvc = null,
        DynamicExtensionNotifier? extensionNotifier = null,
        GitHubAutoUpdateService? updateSvc = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _cloud = cloud ?? throw new ArgumentNullException(nameof(cloud));
        _pdfSvc = pdfSvc ?? throw new ArgumentNullException(nameof(pdfSvc));
        _security = security ?? throw new ArgumentNullException(nameof(security));
        _toastSvc = toastSvc ?? throw new ArgumentNullException(nameof(toastSvc));
        _storageOptions = storageOptions;
        _teamAuth = teamAuth;
        _auditSvc = auditSvc;
        _extensionNotifier = extensionNotifier;
        _updateSvc = updateSvc;
        _ownsHttp = httpClient == null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(50) };

        var dir = storageOptions?.PrimaryDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AgencyManager");
        _settingsPath = Path.Combine(dir, "zaid_ai_config.seal");
        LocalSettings = LoadSettings();
    }

    public void RegisterSettingsHandlers(Func<JsonElement, string> updater, Func<object> reader)
    {
        _settingsUpdater = updater;
        _settingsReader = reader;
    }

    public void UnregisterSettingsHandlers()
    {
        _settingsUpdater = null;
        _settingsReader = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ownsHttp) _http.Dispose();
        _confirmLock.Dispose();
        GC.SuppressFinalize(this);
    }

    private ZaidToolExecutor CreateExecutor(AgencyDocumentInfo agencyInfo) =>
        new(_db, _pdfSvc, agencyInfo, _security, _teamAuth, _auditSvc, _storageOptions,
            _settingsUpdater, _settingsReader, _cloud, () => LocalSettings, s => SaveSettings(s),
            _extensionNotifier, ActiveProvider, ActiveModel, _updateSvc);

    public static void EnsureLocalZaidSchema(SqliteConnection conn)
    {
        ArgumentNullException.ThrowIfNull(conn);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS ZaidMemoryItems (
                Id TEXT NOT NULL PRIMARY KEY,
                Category TEXT NOT NULL,
                Key TEXT NOT NULL,
                Content TEXT NOT NULL,
                Importance INTEGER NOT NULL DEFAULT 3,
                UsageCount INTEGER NOT NULL DEFAULT 1,
                CreatedAtUtc TEXT NOT NULL,
                LastUsedAtUtc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_ZaidMemoryItems_Key ON ZaidMemoryItems(Key);

            CREATE TABLE IF NOT EXISTS ZaidChatMessages (
                Id TEXT NOT NULL PRIMARY KEY,
                ThreadId TEXT NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000',
                ThreadTitle TEXT NOT NULL DEFAULT '',
                IsPinned INTEGER NOT NULL DEFAULT 0,
                Role TEXT NOT NULL,
                AckPhrase TEXT NOT NULL DEFAULT '',
                Content TEXT NOT NULL,
                ProviderUsed TEXT NOT NULL DEFAULT '',
                ModelUsed TEXT NOT NULL DEFAULT '',
                ImagePreviewsJson TEXT NOT NULL DEFAULT '[]',
                ActionLogsJson TEXT NOT NULL DEFAULT '[]',
                PendingConfirmationsJson TEXT NOT NULL DEFAULT '[]',
                CreatedAtUtc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_ZaidChatMessages_CreatedAtUtc ON ZaidChatMessages(CreatedAtUtc);

            CREATE TABLE IF NOT EXISTS AgencyCustomExtensions (
                Id TEXT NOT NULL PRIMARY KEY,
                ExtensionType TEXT NOT NULL,
                Key TEXT NOT NULL,
                DisplayTitle TEXT NOT NULL DEFAULT '',
                PayloadJson TEXT NOT NULL DEFAULT '{}',
                IsEnabled INTEGER NOT NULL DEFAULT 1,
                CreatedAtUtc TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_AgencyCustomExtensions_Type_Key ON AgencyCustomExtensions(ExtensionType, Key);";
        cmd.ExecuteNonQuery();

        EnsureChatColumn(conn, "ThreadId", "TEXT NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000'");
        EnsureChatColumn(conn, "ThreadTitle", "TEXT NOT NULL DEFAULT ''");
        EnsureChatColumn(conn, "IsPinned", "INTEGER NOT NULL DEFAULT 0");
        using var idxCmd = conn.CreateCommand();
        idxCmd.CommandText = "CREATE INDEX IF NOT EXISTS IX_ZaidChatMessages_ThreadId ON ZaidChatMessages(ThreadId);";
        idxCmd.ExecuteNonQuery();
    }

    private static void EnsureChatColumn(SqliteConnection conn, string columnName, string definition)
    {
        using var check = conn.CreateCommand();
        check.CommandText = "PRAGMA table_info('ZaidChatMessages');";
        using var reader = check.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader["name"]?.ToString(), columnName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }
        reader.Close();

        using var alter = conn.CreateCommand();
        alter.CommandText = $"ALTER TABLE ZaidChatMessages ADD COLUMN {columnName} {definition};";
        alter.ExecuteNonQuery();
    }

    public void SaveSettings(ZaidLocalSettings settings, string? plainLocalApiKey = null)
    {
        LocalSettings = settings ?? new ZaidLocalSettings();
        if (!string.IsNullOrWhiteSpace(plainLocalApiKey))
        {
            LocalSettings.LocalEncryptedApiKey = _security.EncryptSecret(plainLocalApiKey.Trim());
        }
        var sealedJson = _security.SealRecord(JsonSerializer.Serialize(LocalSettings, JsonOpts), SettingsSealPurpose);
        AtomicFileWriter.WriteAllTextAtomic(_settingsPath, sealedJson, Encoding.UTF8, restrictiveUnixMode: true);
    }

    private ZaidLocalSettings LoadSettings()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var sealedText = File.ReadAllText(_settingsPath, Encoding.UTF8);
                if (_security.TryUnsealRecord(sealedText, SettingsSealPurpose, out var json))
                {
                    return JsonSerializer.Deserialize<ZaidLocalSettings>(json, JsonOpts) ?? new ZaidLocalSettings();
                }
            }
        }
        catch { }
        return new ZaidLocalSettings();
    }

    public static async Task<string> BuildLiveWorkspaceSnapshotAsync(AppDbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);
        var sb = new StringBuilder();
        sb.AppendLine("بيانات النظام الحالية (استخدم هذه المعرّفات مباشرة دون تخمين؛ لا توجد هنا أي أسرار أو كلمات مرور):");

        var radar = ZaidIntelligenceService.Analyze(db);
        sb.AppendLine("• رادار الوكالة الحي: " + radar.ExecutiveSummaryArabic);

        var members = await db.TeamMembers.AsNoTracking().Where(m => m.IsActive).OrderBy(m => m.FullName).Take(25).ToListAsync();
        var tasks = await db.TaskItems.Include(t => t.AssignedToUser).AsNoTracking().Where(t => t.Status != TaskItemStatus.Completed).OrderBy(t => t.Deadline).Take(25).ToListAsync();
        if (members.Count > 0)
        {
            var wlMap = AgencyOperationsHelper.ComputeMemberWorkloads(members, tasks).ToDictionary(w => w.MemberId);
            sb.AppendLine("• فريق العمل والطاقة: " + string.Join(" | ", members.Select(m =>
            {
                var load = wlMap.TryGetValue(m.Id, out var w) ? $"ضغط={w.LoadPercent}% ({(w.LoadPercent >= 85 ? "مضغوط" : w.LoadPercent <= 35 ? "متاح" : "متوازن")})" : "متاح";
                return $"{m.FullName} [{m.DisplayRoleTitle}] {load} id={m.Id}";
            })));
        }

        var allClients = await db.Clients.AsNoTracking().OrderByDescending(c => c.CreatedAt).ToListAsync();
        var allContracts = await db.Contracts.Include(c => c.Client).AsNoTracking().OrderByDescending(c => c.CreatedAt).ToListAsync();
        var allPays = await db.PaymentRecords.AsNoTracking().Where(p => p.IsConfirmed && p.Amount > 0m).ToListAsync();
        var ledger = FinancialLedgerService.Compute(allClients, allContracts, allPays);
        var clients = allClients.Take(30).ToList();
        var contracts = allContracts.Take(25).ToList();

        sb.AppendLine($"• ملخص الذمم الكلي: العقود السارية={CurrencyHelper.FormatIls(ledger.TotalAgreedDeals)} | المحصّل={CurrencyHelper.FormatIls(ledger.TotalConfirmedPaid)} | الذمم المتبقية={CurrencyHelper.FormatIls(ledger.TotalOutstandingDebt)} | فائض دائن={CurrencyHelper.FormatIls(ledger.TotalAdvanceCredit)}");

        if (clients.Count > 0)
        {
            sb.AppendLine("• أحدث العملاء: " + string.Join(" | ", clients.Select(c =>
            {
                var s = ledger.GetClient(c.Id);
                var balLabel = s.AdvanceCredit > 0m ? $"رصيد_دائن={CurrencyHelper.FormatIls(s.AdvanceCredit)}" : $"ذمة={CurrencyHelper.FormatIls(s.OutstandingDebt)}";
                return $"{c.FullName} ({c.CompanyName}) id={c.Id} {balLabel}";
            })));
        }

        if (contracts.Count > 0)
        {
            sb.AppendLine("• أحدث العقود: " + string.Join(" | ", contracts.Select(c =>
            {
                var ce = ledger.GetContract(c.Id);
                var signTag = c.IsClientSigned ? "موقّع_إلكترونياً" : "بانتظار_التوقيع";
                return $"{c.ContractNumber}:{c.Title} ({c.Client?.FullName}) [{c.Status}|{signTag}] متبقي={CurrencyHelper.FormatIls(ce.RemainingBalance)} id={c.Id}";
            })));
        }

        var allTasksForProfit = await db.TaskItems.AsNoTracking().ToListAsync();
        var profitList = AgencyOperationsHelper.ComputeProjectProfitabilities(allContracts, allTasksForProfit, members, DateTime.UtcNow);
        if (profitList.Count > 0)
        {
            var topProfits = profitList.Take(8).Select(p =>
                $"{p.ContractNumber}:{p.Title} ربح={CurrencyHelper.FormatIls(p.NetProfit)} ({p.ProfitMarginPercent:0.#}% {p.HealthLabel} | {p.LoggedHours:0.#}س)");
            sb.AppendLine("• ربحية المشاريع الحية (شامل المؤقتات الجارية): " + string.Join(" | ", topProfits));
        }

        var runningTimers = allTasksForProfit.Where(t => t.IsTimerRunning && t.TimerStartedAt.HasValue).Take(8).ToList();
        if (runningTimers.Count > 0)
        {
            var memberMap = members.ToDictionary(m => m.Id, m => m.FullName);
            sb.AppendLine("• مؤقتات عمل شغّالة الآن: " + string.Join(" | ", runningTimers.Select(t =>
            {
                var elapsed = Math.Max(0, AgencyOperationsHelper.ComputeLiveElapsed(t, DateTime.UtcNow).TotalMinutes);
                var assignee = memberMap.TryGetValue(t.AssignedToUserId, out var fn) ? fn : "عضو";
                return $"{t.Title} ({assignee}) شغّال منذ {elapsed:0} د";
            })));
        }

        var checks = await db.BankChecks.Include(c => c.Client).AsNoTracking().Where(c => c.Status != CheckStatus.Cleared).OrderBy(c => c.DueDate).Take(20).ToListAsync();
        if (checks.Count > 0)
        {
            sb.AppendLine("• الشيكات الجارية: " + string.Join(" | ", checks.Select(ch => $"#{ch.CheckNumber} {ch.BankName} {CurrencyHelper.FormatIls(ch.Amount)} [{ch.Status}] استحقاق={ch.DueDate:yyyy-MM-dd} id={ch.Id}")));
        }

        if (tasks.Count > 0)
        {
            sb.AppendLine("• مهام مفتوحة: " + string.Join(" | ", tasks.Select(t => $"{t.Title} ({t.AssignedToUser?.FullName}) [{t.Status}] موعد={t.Deadline:yyyy-MM-dd} id={t.Id}")));
        }

        var leads = await db.LeadProposals.AsNoTracking().Where(l => l.Status != "converted" && l.Status != "archived").OrderByDescending(l => l.CreatedAt).Take(15).ToListAsync();
        if (leads.Count > 0)
        {
            sb.AppendLine("• فرص/عروض أسعار: " + string.Join(" | ", leads.Select(l => $"{l.ProjectTitle} ({l.FullName}) id={l.Id}")));
        }

        var exts = await db.AgencyCustomExtensions.AsNoTracking().Where(e => e.IsEnabled).OrderByDescending(e => e.UpdatedAtUtc).Take(30).ToListAsync();
        var templates = AgencyOperationsHelper.GetBuiltInContractTemplates()
            .Concat(AgencyOperationsHelper.ParseSavedContractTemplates(exts))
            .ToList();
        if (templates.Count > 0)
        {
            sb.AppendLine("• قوالب باقات العقود الجاهزة: " + string.Join(" | ", templates.Take(10).Select(t => $"{t.Name} [key={t.Key}] {CurrencyHelper.FormatIls(t.TotalPrice)} ({t.Items.Count} بنود)")));
        }

        if (exts.Count > 0)
        {
            sb.AppendLine("• الإضافات والثيمات والقواعد المخصصة: " + string.Join(" | ", exts.Take(20).Select(e => $"[{e.ExtensionType}] {e.DisplayTitle} ({e.Key})")));
        }

        return sb.ToString();
    }

    public async Task<List<ZaidChatMessage>> LoadRecentChatAsync(int limit = 40, Guid? threadId = null)
    {
        IQueryable<ZaidChatMessage> query = _db.ZaidChatMessages;
        if (threadId.HasValue)
        {
            var tid = threadId.Value;
            query = query.Where(m => m.ThreadId == tid);
        }

        var items = await query
            .OrderByDescending(m => m.CreatedAtUtc)
            .Take(Math.Clamp(limit, 1, 100))
            .ToListAsync();
        items.Reverse();
        return items;
    }

    public async Task<List<ZaidChatMessage>> LoadChatMessagesWithPendingCardsAsync(int limit = 60, Guid? threadId = null)
    {
        var recent = await LoadRecentChatAsync(limit, threadId);
        var seen = recent.Select(r => r.Id).ToHashSet();
        IQueryable<ZaidChatMessage> pendingQuery = _db.ZaidChatMessages
            .Where(m => m.PendingConfirmationsJson.Contains("\"pending\""));
        if (threadId.HasValue)
        {
            var tid = threadId.Value;
            pendingQuery = pendingQuery.Where(m => m.ThreadId == tid);
        }

        var olderWithPending = await pendingQuery
            .OrderBy(m => m.CreatedAtUtc)
            .ToListAsync();
        var merged = new List<ZaidChatMessage>();
        merged.AddRange(olderWithPending.Where(m => !seen.Contains(m.Id)));
        merged.AddRange(recent);
        return merged;
    }

    public async Task<List<ZaidChatThreadSummary>> LoadThreadsAsync(string? searchQuery = null)
    {
        var rows = await _db.ZaidChatMessages
            .AsNoTracking()
            .OrderBy(m => m.CreatedAtUtc)
            .Select(m => new { m.ThreadId, m.ThreadTitle, m.IsPinned, m.Role, m.Content, m.CreatedAtUtc })
            .ToListAsync();

        var normSearch = string.IsNullOrWhiteSpace(searchQuery)
            ? string.Empty
            : ZaidPersonaHelper.NormalizeArabic(searchQuery);

        var threads = rows
            .GroupBy(r => r.ThreadId)
            .Select(g =>
            {
                var explicitTitle = g.Select(x => x.ThreadTitle).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
                var firstUser = g.FirstOrDefault(x => x.Role == "user")?.Content
                                ?? g.First().Content;
                var derived = BuildThreadTitleFromContent(explicitTitle ?? firstUser);
                var lastMsg = g.Last();
                var previewRaw = (lastMsg.Content ?? string.Empty).ReplaceLineEndings(" ").Trim();
                var preview = previewRaw.Length > 64 ? previewRaw[..64] + "..." : previewRaw;

                return (Summary: new ZaidChatThreadSummary(
                    g.Key,
                    derived,
                    g.Any(x => x.IsPinned),
                    lastMsg.CreatedAtUtc,
                    g.Count(),
                    preview),
                    Haystack: ZaidPersonaHelper.NormalizeArabic(derived + " " + string.Join(" ", g.Select(x => x.Content))));
            })
            .Where(x => string.IsNullOrEmpty(normSearch) || x.Haystack.Contains(normSearch, StringComparison.Ordinal))
            .OrderByDescending(x => x.Summary.IsPinned)
            .ThenByDescending(x => x.Summary.LastMessageAtUtc)
            .Select(x => x.Summary)
            .ToList();

        return threads;
    }

    public async Task ToggleThreadPinAsync(Guid threadId, RoleType callerRole = RoleType.Admin)
    {
        if (callerRole != RoleType.Admin) return;
        var anyPinned = await _db.ZaidChatMessages.AnyAsync(m => m.ThreadId == threadId && m.IsPinned);
        await _db.ZaidChatMessages
            .Where(m => m.ThreadId == threadId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.IsPinned, !anyPinned));
    }

    public async Task RenameThreadAsync(Guid threadId, string newTitle, RoleType callerRole = RoleType.Admin)
    {
        if (callerRole != RoleType.Admin) return;
        var clean = (newTitle ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(clean)) return;
        await _db.ZaidChatMessages
            .Where(m => m.ThreadId == threadId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.ThreadTitle, clean));
    }

    public async Task DeleteThreadAsync(Guid threadId, RoleType callerRole = RoleType.Admin)
    {
        if (callerRole != RoleType.Admin) return;
        await _db.ZaidChatMessages.Where(m => m.ThreadId == threadId).ExecuteDeleteAsync();
        if (_cloud.IsConnected)
        {
            _ = await _cloud.TryDeleteCloudZaidThreadAsync(threadId);
        }
    }

    private static string BuildThreadTitleFromContent(string? raw)
    {
        var clean = (raw ?? string.Empty).ReplaceLineEndings(" ").Trim();
        if (string.IsNullOrWhiteSpace(clean)) return "محادثة جديدة";
        return clean.Length > 40 ? clean[..40].Trim() + "..." : clean;
    }

    public async Task ClearChatHistoryAsync(Guid? threadId = null, RoleType callerRole = RoleType.Admin)
    {
        if (callerRole != RoleType.Admin) return;
        if (threadId.HasValue)
        {
            var tid = threadId.Value;
            await _db.ZaidChatMessages.Where(m => m.ThreadId == tid).ExecuteDeleteAsync();
            if (_cloud.IsConnected)
            {
                _ = await _cloud.TryDeleteCloudZaidThreadAsync(tid);
            }
            return;
        }
        await _db.ZaidChatMessages.ExecuteDeleteAsync();
    }

    public async Task<ZaidProxyHealthInfo> CheckProxyHealthAsync()
    {
        var token = await _cloud.GetValidAccessTokenAsync();
        if (string.IsNullOrWhiteSpace(token))
        {
            return new ZaidProxyHealthInfo(false, false, true, 0, "يرجى ربط حساب الأدمن السحابي (Supabase) لتفعيل بوابة زيد السرية.", []);
        }

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{_cloud.Config.SupabaseUrl.TrimEnd('/')}/functions/v1/zaid-ai-proxy");
            req.Headers.Add("apikey", _cloud.Config.PublishableKey);
            req.Headers.Add("x-region", "ap-northeast-1");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Content = new StringContent(JsonSerializer.Serialize(new { action = "health" }), Encoding.UTF8, "application/json");

            using var resp = await _http.SendAsync(req);
            var body = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (!resp.IsSuccessStatusCode || !(root.TryGetProperty("ok", out var okEl) && okEl.GetBoolean()))
            {
                var msg = root.TryGetProperty("message", out var m) ? m.GetString() ?? body : body;
                return new ZaidProxyHealthInfo(false, false, resp.StatusCode == System.Net.HttpStatusCode.Unauthorized, 0, msg, []);
            }

            var totalSlots = root.TryGetProperty("total_slots", out var ts) ? ts.GetInt32() : 0;
            var needsSecret = root.TryGetProperty("needs_secret_config", out var ns) && ns.GetBoolean();
            var visionConfigured = root.TryGetProperty("vision_configured", out var vc) && vc.ValueKind == JsonValueKind.True;
            var list = new List<ZaidProviderHealthItem>();
            if (root.TryGetProperty("providers", out var pArr) && pArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in pArr.EnumerateArray())
                {
                    var provName = item.GetProperty("provider").GetString() ?? "";
                    var cfg = item.GetProperty("configured").GetBoolean();
                    var provHasVision = item.TryGetProperty("vision", out var pvEl) && pvEl.ValueKind == JsonValueKind.True;
                    if (!visionConfigured && (provHasVision || (cfg && (provName.Equals("cerebras", StringComparison.OrdinalIgnoreCase) || provName.Equals("groq", StringComparison.OrdinalIgnoreCase) || provName.Equals("cloudflare", StringComparison.OrdinalIgnoreCase)))))
                    {
                        visionConfigured = true;
                    }
                    list.Add(new ZaidProviderHealthItem(
                        provName,
                        item.GetProperty("key_count").GetInt32(),
                        cfg,
                        item.GetProperty("model").GetString() ?? ""));
                }
            }

            var summary = needsSecret
                ? "بوابة زيد مفعّلة! تبقّى إضافة مفاتيح Cerebras (أو Groq) داخل Supabase Secrets."
                : $"زيد جاهز أونلاين بـ {totalSlots} قنوات مفاتيح مع التبديل التلقائي!";

            return new ZaidProxyHealthInfo(true, needsSecret, false, totalSlots, summary, list, visionConfigured);
        }
        catch (Exception ex)
        {
            return new ZaidProxyHealthInfo(false, false, false, 0, $"تعذر فحص حالة البوابة: {ex.Message}", []);
        }
    }

    public static async Task<ZaidProxyChatResult> SendChatViaProxyAsync(
        SupabaseCloudService cloud,
        HttpClient http,
        ZaidProxyChatRequest request,
        string? accessTokenOverride = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cloud);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(request);

        cancellationToken.ThrowIfCancellationRequested();
        var token = !string.IsNullOrWhiteSpace(accessTokenOverride)
            ? accessTokenOverride
            : await cloud.GetValidAccessTokenAsync();

        if (string.IsNullOrWhiteSpace(token))
        {
            return new ZaidProxyChatResult(false, "", "", 0, 0, false, null, "جلسة الأدمن السحابية غير متصلة.", NeedsSecretConfig: false);
        }

        var url = $"{cloud.Config.SupabaseUrl.TrimEnd('/')}/functions/v1/zaid-ai-proxy";
        using var httpReq = new HttpRequestMessage(HttpMethod.Post, url);
        httpReq.Headers.Add("apikey", cloud.Config.PublishableKey);
        httpReq.Headers.Add("x-region", "ap-northeast-1");
        httpReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var payloadObj = new Dictionary<string, object?>
        {
            ["action"] = "chat",
            ["preferred_slot"] = request.PreferredSlot,
            ["messages"] = request.Messages,
            ["temperature"] = request.Temperature,
            ["max_tokens"] = request.MaxTokens
        };
        if (request.Tools != null && request.Tools.Count > 0)
        {
            payloadObj["tools"] = request.Tools;
            payloadObj["tool_choice"] = "auto";
        }

        httpReq.Content = new StringContent(JsonSerializer.Serialize(payloadObj, JsonOpts), Encoding.UTF8, "application/json");
        using var resp = await http.SendAsync(httpReq, cancellationToken);
        var text = await resp.Content.ReadAsStringAsync(cancellationToken);

        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            bool ok = resp.IsSuccessStatusCode && root.TryGetProperty("ok", out var okEl) && okEl.GetBoolean();
            bool needsSecret = root.TryGetProperty("needs_secret_config", out var secEl) && secEl.ValueKind == JsonValueKind.True;

            if (!ok)
            {
                var err = root.TryGetProperty("message", out var msgEl) ? msgEl.GetString() ?? text : text;
                return new ZaidProxyChatResult(false, "", "", 0, 0, false, null, err, needsSecret);
            }

            var provider = root.TryGetProperty("provider", out var pr) ? pr.GetString() ?? "cerebras" : "cerebras";
            var model = root.TryGetProperty("model", out var mo) ? mo.GetString() ?? "qwen-3.8-27b" : "qwen-3.8-27b";
            var slotIdx = root.TryGetProperty("slot_index", out var si) ? si.GetInt32() : 0;
            var totalSlots = root.TryGetProperty("total_slots", out var ts) ? ts.GetInt32() : 1;
            var fb = root.TryGetProperty("fallback_used", out var fbEl) && fbEl.GetBoolean();
            var visionUnavail = root.TryGetProperty("vision_unavailable", out var vuEl) && vuEl.ValueKind == JsonValueKind.True;

            JsonElement? msgClone = null;
            if (root.TryGetProperty("choice", out var choiceEl) && choiceEl.TryGetProperty("message", out var mEl))
            {
                msgClone = mEl.Clone();
            }

            return new ZaidProxyChatResult(true, provider, model, slotIdx, totalSlots, fb, msgClone, string.Empty, false, visionUnavail);
        }
        catch (Exception ex)
        {
            return new ZaidProxyChatResult(false, "", "", 0, 0, false, null, $"استجابة غير متوقعة من البوابة: {ex.Message}");
        }
    }

    public async Task<ZaidChatTurnResult> RunAssistantTurnAsync(
        string userPrompt,
        IReadOnlyList<ZaidImageInput>? attachments,
        AgencyDocumentInfo agencyInfo,
        string adminName,
        RoleType callerRole,
        Guid? threadId = null,
        CancellationToken cancellationToken = default,
        Action<string>? onProgress = null)
    {
        if (callerRole != RoleType.Admin)
        {
            return new ZaidChatTurnResult(false, "عذراً!", "المساعد التنفيذي زيد مخصص لصلاحية المدير العام فقط.", "", "", [], [], [], [], ErrorDetail: "RBAC denied");
        }

        var cleanPrompt = (userPrompt ?? string.Empty).Trim();
        if (cleanPrompt.Length > ZaidPersonaHelper.MaxUserPromptCharacters)
        {
            return new ZaidChatTurnResult(
                false,
                ZaidPersonaHelper.NextAckPhrase(_lastAckPhrase),
                $"الرسالة طويلة جداً ({cleanPrompt.Length:N0} حرفاً). الحد الأقصى المسموح به للطلب الواحد هو {ZaidPersonaHelper.MaxUserPromptCharacters:N0} حرفاً.",
                "", "", [], [], [], [],
                ErrorDetail: "Prompt exceeded character limit");
        }
        var effectiveVerbosity = string.IsNullOrWhiteSpace(LocalSettings.ResponseVerbosity) ? "balanced" : LocalSettings.ResponseVerbosity;
        var imgValidation = ZaidImageHelper.ValidateAttachments(attachments);
        if (!imgValidation.IsValid)
        {
            return new ZaidChatTurnResult(false, ZaidPersonaHelper.NextAckPhrase(_lastAckPhrase), imgValidation.Error ?? "مرفق غير صالح.", "", "", [], [], [], [], ErrorDetail: imgValidation.Error);
        }

        if (string.IsNullOrWhiteSpace(cleanPrompt) && imgValidation.DataUrls.Count == 0)
        {
            return new ZaidChatTurnResult(false, ZaidPersonaHelper.NextAckPhrase(_lastAckPhrase), "احكيلي شو بدك نعمل يا معلم وأنا جاهز فوراً!", "", "", [], [], [], []);
        }

        var ack = ZaidPersonaHelper.NextAckPhrase(_lastAckPhrase);
        _lastAckPhrase = ack;

        var effectiveThreadId = threadId ?? Guid.Empty;
        var threadMeta = await _db.ZaidChatMessages
            .AsNoTracking()
            .Where(m => m.ThreadId == effectiveThreadId)
            .OrderBy(m => m.CreatedAtUtc)
            .Select(m => new { m.ThreadTitle, m.IsPinned })
            .FirstOrDefaultAsync();

        var existingThreadTitle = !string.IsNullOrWhiteSpace(threadMeta?.ThreadTitle)
            ? threadMeta.ThreadTitle
            : BuildThreadTitleFromContent(cleanPrompt);
        var existingIsPinned = threadMeta?.IsPinned ?? false;

        var storedPreviewsJson = ZaidImageHelper.BuildStoredPreviewsJson(attachments);
        var userMsgEntity = new ZaidChatMessage
        {
            ThreadId = effectiveThreadId,
            ThreadTitle = existingThreadTitle,
            IsPinned = existingIsPinned,
            Role = "user",
            Content = string.IsNullOrWhiteSpace(cleanPrompt) ? "[مرفق صور للتحليل]" : cleanPrompt,
            ImagePreviewsJson = storedPreviewsJson,
            CreatedAtUtc = DateTime.UtcNow
        };
        _db.ZaidChatMessages.Add(userMsgEntity);
        await _db.SaveChangesAsync();

        onProgress?.Invoke("جاري قراءة سياق النظام والذاكرة الدائمة...");
        var autoLearned = await ZaidAutoLearningService.LearnFromUserMessageAsync(_db, cleanPrompt);
        var memories = await new ZaidMemoryService(_db).RecallRelevantAsync(cleanPrompt, 40);
        var systemBlueprint = await ZaidSystemBlueprintService.BuildCompactBlueprintForPromptAsync(_db);
        var liveSnapshot = await BuildLiveWorkspaceSnapshotAsync(_db);
        var systemPrompt = ZaidPersonaHelper.BuildSystemPrompt(agencyInfo, adminName, memories, liveSnapshot, effectiveVerbosity, systemBlueprint);

        var llmMessages = new List<object>
        {
            new { role = "system", content = systemPrompt }
        };

        var recentHistory = await _db.ZaidChatMessages
            .Where(m => m.ThreadId == effectiveThreadId)
            .OrderByDescending(m => m.CreatedAtUtc)
            .Take(20)
            .ToListAsync();
        recentHistory.Reverse();

        foreach (var h in recentHistory.Where(m => m.Id != userMsgEntity.Id))
        {
            var histContent = TruncateCleanly(h.Content ?? string.Empty, 2000);
            if (h.Role == "assistant" && !string.IsNullOrWhiteSpace(h.ActionLogsJson) && h.ActionLogsJson != "[]")
            {
                try
                {
                    var actList = JsonSerializer.Deserialize<List<string>>(h.ActionLogsJson, JsonOpts);
                    if (actList != null && actList.Count > 0)
                    {
                        histContent = $"{histContent}\n[سجل التنفيذ السابق: {string.Join(" | ", actList.Take(6))}]";
                    }
                }
                catch { }
            }
            llmMessages.Add(new { role = h.Role, content = histContent });
        }

        if (imgValidation.DataUrls.Count > 0)
        {
            var visionDirective = string.IsNullOrWhiteSpace(cleanPrompt)
                ? "افحص الصور المرفقة بخبرة عالية (شيك بنكي، فاتورة، إيصال تحويل/Bit، عقد، عرض سعر، أو تصميم/شعار): استخرج كافة الأرقام والأسماء والتواريخ والبنود بدقة في جدول مرتب مع مطابقة التفقيط للأرقام في الشيكات، ونفّذ الأدوات المناسبة في النظام مباشرةً إذا تضمنت معاملة واضحة:"
                : $"{cleanPrompt}\n\n[تعليمات الفحص البصري الدقيق: اقرأ كامل تفاصيل الصور المرفقة (شيكات/فواتير/إيصالات/عقود/تصاميم) بدقة عربية وعبرية وإنجليزية دون تخمين أي رقم غير واضح، ونفّذ الأدوات اللازمة إذا طُلب تسجيل أو تعديل.]";
            var parts = new List<object>
            {
                new
                {
                    type = "text",
                    text = visionDirective
                }
            };
            foreach (var dataUrl in imgValidation.DataUrls)
            {
                parts.Add(new { type = "image_url", image_url = new { url = dataUrl } });
            }
            llmMessages.Add(new { role = "user", content = parts });
        }
        else
        {
            llmMessages.Add(new { role = "user", content = cleanPrompt });
        }

        var executor = CreateExecutor(agencyInfo);
        var tools = ZaidToolCatalog.GetToolDefinitions();
        var actionLogs = new List<string>();
        foreach (var learned in autoLearned)
        {
            actionLogs.Add($"🧠 تعلّمت وحفظت تلقائياً [{learned.Category}]: {learned.Content}");
        }
        var pendingConfirmations = new List<ZaidPendingAction>();
        var visualSteps = new List<ZaidVisualStep>();
        var generatedPdfs = new List<ZaidGeneratedPdf>();

        string finalReply = "";
        string providerUsed = ActiveProvider;
        string modelUsed = ActiveModel;
        int nudgesUsed = 0;
        int maxRounds = ComputeMaxRoundsForPrompt(cleanPrompt);
        int resolvedMaxTokens = ResolveMaxTokens(cleanPrompt, effectiveVerbosity);
        bool wasCancelled = false;
        bool visionUnavailable = false;

        try
        {
            for (int round = 0; round < maxRounds; round++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                onProgress?.Invoke(round == 0
                    ? "جاري التفكير وتحليل الطلب..."
                    : $"جاري متابعة التنفيذ والربط الذكي (جولة {round + 1})...");

                var proxyResp = await CallProxyOrLocalFallbackAsync(llmMessages, tools, resolvedMaxTokens, cancellationToken);
                if (!proxyResp.Ok)
                {
                    var needsLogin = proxyResp.ErrorMessage.Contains("غير متصلة", StringComparison.Ordinal) ||
                                     proxyResp.ErrorMessage.Contains("Authorization", StringComparison.OrdinalIgnoreCase);

                    var friendlyErr = proxyResp.NeedsSecretConfig
                        ? "يا معلم كل الكود جاهز والبوابة شغّالة، بس ضايل تحط مفاتيح Cerebras داخل Supabase Edge Function Secrets باسم `CEREBRAS_API_KEYS` (وإذا بدك تحليل صور Vision ضيف `GROQ_API_KEYS`) عشان يشتغل الفشل التلقائي!"
                        : needsLogin
                            ? "يا معلم سجّل دخولك السحابي أولاً من تبويب «إدارة البوابة والحسابات» عشان أقدر أتصل ببوابة الذكاء الاصطناعي المحمية."
                            : $"تعذر الوصول للذكاء الاصطناعي حالياً: {proxyResp.ErrorMessage}";

                    await SaveAssistantMessageAsync(ack, friendlyErr, providerUsed, modelUsed, actionLogs, pendingConfirmations, effectiveThreadId, existingThreadTitle, existingIsPinned);
                    return new ZaidChatTurnResult(false, ack, friendlyErr, providerUsed, modelUsed, actionLogs, pendingConfirmations, visualSteps, generatedPdfs,
                        NeedsCloudLogin: needsLogin, NeedsSecretConfig: proxyResp.NeedsSecretConfig, ErrorDetail: proxyResp.ErrorMessage);
                }

                if (proxyResp.VisionUnavailable) visionUnavailable = true;
                providerUsed = proxyResp.Provider;
                modelUsed = proxyResp.Model;
                ActiveProvider = providerUsed;
                ActiveModel = modelUsed;
                if (proxyResp.SlotIndex != LocalSettings.PreferredSlotHint && providerUsed == "cerebras")
                {
                    LocalSettings.PreferredSlotHint = proxyResp.SlotIndex;
                    SaveSettings(LocalSettings);
                }

                if (proxyResp.MessageElement == null)
                {
                    break;
                }

                var msgEl = proxyResp.MessageElement.Value;
                var rawContent = msgEl.TryGetProperty("content", out var cEl) && cEl.ValueKind == JsonValueKind.String
                    ? cEl.GetString() ?? string.Empty
                    : string.Empty;
                var contentStr = ZaidPersonaHelper.StripReasoningTags(rawContent);

                var hasToolCalls = msgEl.TryGetProperty("tool_calls", out var tcEl) &&
                                   tcEl.ValueKind == JsonValueKind.Array &&
                                   tcEl.GetArrayLength() > 0;

                var inlineCalls = ZaidPersonaHelper.TryExtractInlineToolCalls(contentStr, out contentStr);

                if (!hasToolCalls && inlineCalls.Count == 0)
                {
                    if (ShouldRecoverFromStall(cleanPrompt, contentStr, imgValidation.DataUrls.Count > 0 && !visionUnavailable, actionLogs.Count, pendingConfirmations.Count, nudgesUsed))
                    {
                        nudgesUsed++;
                        if (!string.IsNullOrWhiteSpace(contentStr))
                        {
                            llmMessages.Add(new { role = "assistant", content = contentStr });
                        }
                        var nudgePrompt = actionLogs.Count > 0
                            ? "أكمل الآن تنفيذ طلب المدير بالكامل بناءً على البيانات التي جلبتها عبر استدعاء الأدوات المناسبة (أو قدّم ردّك التنفيذي الكامل بلهجة شامية واضحة، وممنوع طباعة وسوم XML خام مثل <tool_call>)."
                            : "تنبيه تنفيذ إلزامي: لا تتوقف عند وصف البيانات أو عبارة «تم استخراج النص»؛ نفّذ الآن الأدوات (Tools) المناسبة لإتمام الطلب كاملاً!";
                        llmMessages.Add(new
                        {
                            role = "user",
                            content = nudgePrompt
                        });
                        continue;
                    }

                    finalReply = ZaidPersonaHelper.StripToolMarkupForDisplay(contentStr);
                    break;
                }

                var toolCallObjs = new List<object>();
                var toolResponses = new List<object>();

                var invocationList = new List<(string CallId, string Name, string ArgsRaw)>();
                if (hasToolCalls)
                {
                    foreach (var tc in tcEl.EnumerateArray())
                    {
                        var callId = tc.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? Guid.NewGuid().ToString("N") : Guid.NewGuid().ToString("N");
                        var fnEl = tc.GetProperty("function");
                        var fnName = fnEl.GetProperty("name").GetString() ?? "";
                        var fnArgsRaw = fnEl.TryGetProperty("arguments", out var argsProp)
                            ? (argsProp.ValueKind == JsonValueKind.String ? argsProp.GetString() ?? "{}" : argsProp.GetRawText())
                            : "{}";
                        invocationList.Add((callId, fnName, fnArgsRaw));
                    }
                }
                else
                {
                    for (int idx = 0; idx < inlineCalls.Count; idx++)
                    {
                        var ic = inlineCalls[idx];
                        invocationList.Add(($"inline_{round}_{idx}_{Guid.NewGuid():N}"[..18], ic.Name, ic.ArgumentsJson));
                    }
                }

                foreach (var (callId, fnName, fnArgsRaw) in invocationList)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    onProgress?.Invoke($"جاري تنفيذ: {DescribeToolActivityArabic(fnName)}...");

                    toolCallObjs.Add(new
                    {
                        id = callId,
                        type = "function",
                        function = new { name = fnName, arguments = fnArgsRaw }
                    });

                    JsonElement parsedArgs;
                    try
                    {
                        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(fnArgsRaw) ? "{}" : fnArgsRaw);
                        parsedArgs = doc.RootElement.Clone();
                    }
                    catch
                    {
                        using var doc = JsonDocument.Parse("{}");
                        parsedArgs = doc.RootElement.Clone();
                    }

                    var execRes = await executor.ExecuteToolCallAsync(
                        fnName,
                        parsedArgs,
                        callerRole,
                        fromUntrustedSource: imgValidation.DataUrls.Count > 0);
                    if (execRes.Executed) actionLogs.Add(execRes.Message);
                    if (execRes.RequiresConfirmation && execRes.PendingAction != null) pendingConfirmations.Add(execRes.PendingAction);
                    if (execRes.ExtraPendingActions != null && execRes.ExtraPendingActions.Count > 0) pendingConfirmations.AddRange(execRes.ExtraPendingActions);
                    if (execRes.VisualStep != null) visualSteps.Add(execRes.VisualStep);
                    if (execRes.GeneratedPdf != null) generatedPdfs.Add(execRes.GeneratedPdf);

                    var toolResultJson = JsonSerializer.Serialize(new
                    {
                        executed = execRes.Executed,
                        requires_confirmation = execRes.RequiresConfirmation,
                        message = execRes.Message,
                        error = execRes.Error,
                        payload = execRes.Payload
                    }, JsonOpts);

                    if (round >= 6 && toolResultJson.Length > 2400)
                    {
                        toolResultJson = JsonSerializer.Serialize(new
                        {
                            executed = execRes.Executed,
                            requires_confirmation = execRes.RequiresConfirmation,
                            message = execRes.Message,
                            truncated_for_context = true
                        }, JsonOpts);
                    }

                    toolResponses.Add(new
                    {
                        role = "tool",
                        tool_call_id = callId,
                        content = toolResultJson
                    });
                }

                llmMessages.Add(new
                {
                    role = "assistant",
                    content = string.IsNullOrEmpty(contentStr) ? null : contentStr,
                    tool_calls = toolCallObjs
                });
                llmMessages.AddRange(toolResponses);
            }

            if (string.IsNullOrWhiteSpace(finalReply) && (actionLogs.Count > 0 || pendingConfirmations.Count > 0))
            {
                cancellationToken.ThrowIfCancellationRequested();
                onProgress?.Invoke("جاري صياغة الملخص النهائي...");
                var summaryResp = await CallProxyOrLocalFallbackAsync(llmMessages, [], resolvedMaxTokens, cancellationToken);
                if (summaryResp.Ok && summaryResp.MessageElement is { } sumEl &&
                    sumEl.TryGetProperty("content", out var sc) && sc.ValueKind == JsonValueKind.String)
                {
                    finalReply = ZaidPersonaHelper.StripToolMarkupForDisplay(sc.GetString());
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            wasCancelled = true;
            finalReply = actionLogs.Count > 0
                ? $"⏹️ تم إيقاف التوليد بناءً على طلبك بعد تنفيذ {actionLogs.Count} خطوة."
                : "⏹️ تم إيقاف الرد بناءً على طلبك.";
        }

        if (string.IsNullOrWhiteSpace(finalReply))
        {
            finalReply = actionLogs.Count > 0
                ? string.Join("\n• ", actionLogs)
                : "تم يا معلم! جاهز لأي أمر ثاني.";
        }

        if (visionUnavailable && imgValidation.DataUrls.Count > 0 && !wasCancelled)
        {
            finalReply += "\n\n> **ملاحظة حول الرؤية البصرية للصور:** تم حفظ وعرض صورك بوضوح في المحادثة، لكن مزود الذكاء الاصطناعي النشط حالياً نصّي فقط. لتفعيل قراءة الصور والفواتير والشيكات بصرياً تلقائياً، أضف مفتاح `GROQ_API_KEYS` في Supabase Edge Function Secrets.";
        }

        await SaveAssistantMessageAsync(ack, finalReply, providerUsed, modelUsed, actionLogs, pendingConfirmations, effectiveThreadId, existingThreadTitle, existingIsPinned);

        if (!wasCancelled && LocalSettings.AutoNotifyOnDone && (actionLogs.Count > 0 || pendingConfirmations.Count > 0))
        {
            var toastMsg = pendingConfirmations.Count > 0
                ? $"في بطاقة تأكيد بتستنى كبستك ({pendingConfirmations.Count})"
                : actionLogs.First();
            await _toastSvc.ShowToastAsync($"زيد • {ack}", toastMsg);
        }

        return new ZaidChatTurnResult(
            Ok: true,
            AckPhrase: ack,
            ReplyText: finalReply,
            ProviderUsed: providerUsed,
            ModelUsed: modelUsed,
            ActionLogs: actionLogs,
            PendingConfirmations: pendingConfirmations,
            VisualSteps: visualSteps,
            GeneratedPdfs: generatedPdfs,
            WasCancelled: wasCancelled,
            VisionUnavailable: visionUnavailable);
    }

    public static string DescribeToolActivityArabic(string? toolName) => (toolName ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "get_agency_overview" => "قراءة ملخص الوكالة الحي",
        "get_business_intelligence" => "تحليل الذكاء المالي والتنفيذي",
        "get_project_profitability" => "تحليل ربحية المشاريع والساعات",
        "get_client_dossier" => "فتح ملف العميل 360°",
        "manage_contract_templates" => "إدارة وتطبيق قوالب باقات العقود",
        "prepare_whatsapp_message" => "تجهيز رسالة ورابط واتساب الذكي",
        "manage_memory" or "save_memory" or "recall_memory" => "إدارة الذاكرة الدائمة",
        "execute_batch_actions" => "تنفيذ حزمة أوامر مترابطة",
        "evolve_system" => "تطوير النظام حياً",
        "manage_automation_rule" => "إدارة قواعد الأتمتة",
        "simulate_financial_scenario" => "محاكاة السيناريو المالي",
        "run_dynamic_analytics" => "تشغيل التحليلات المتقدمة",
        "manage_client" or "add_client" or "update_client" => "تحديث بيانات العميل",
        "manage_contract" or "add_contract" or "create_contract" => "إدارة العقود والمشاريع",
        "manage_task" or "add_task" or "create_task" => "إدارة المهام والمؤقت",
        "manage_check" or "add_check" => "إدارة الشيكات",
        "manage_payment" or "add_payment" => "قيد الدفعات والمقبوضات",
        "manage_expense" or "add_expense" => "إدارة المصاريف والسلف",
        "manage_team_member" => "إدارة فريق العمل والحسابات",
        "manage_cloud_portal" => "إدارة ومزامنة البوابة السحابية",
        "export_document" or "export_pdf" => "توليد المستند الرسمي",
        "search_records" => "البحث في السجلات",
        _ => $"تشغيل الأداة ({toolName})"
    };

    public async Task<(int ExecutedCount, int FailedCount, List<string> Messages)> ExecuteAllPendingCardsAsync(
        Guid messageId,
        AgencyDocumentInfo agencyInfo,
        RoleType callerRole)
    {
        if (callerRole != RoleType.Admin)
        {
            return (0, 1, ["غير مصرح بتنفيذ بطاقات التأكيد إلا للمدير العام."]);
        }

        var msg = await _db.ZaidChatMessages.AsNoTracking().FirstOrDefaultAsync(m => m.Id == messageId);
        if (msg == null) return (0, 0, []);
        var cards = JsonSerializer.Deserialize<List<ZaidPendingAction>>(msg.PendingConfirmationsJson, JsonOpts) ?? [];
        var pendingIds = cards.Where(c => c.Status == "pending").Select(c => c.ActionId).ToList();

        int okCount = 0;
        int failCount = 0;
        var results = new List<string>();
        foreach (var aid in pendingIds)
        {
            var res = await ExecuteConfirmedCardAsync(messageId, aid, agencyInfo, callerRole);
            if (res.Executed)
            {
                okCount++;
                results.Add(res.Message);
            }
            else
            {
                failCount++;
                results.Add(res.Error ?? res.Message);
            }
        }
        return (okCount, failCount, results);
    }

    public async Task<ZaidToolExecutionResult> ExecuteConfirmedCardAsync(
        Guid messageId,
        string actionId,
        AgencyDocumentInfo agencyInfo,
        RoleType callerRole)
    {
        await _confirmLock.WaitAsync();
        try
        {
            var msg = await _db.ZaidChatMessages.FirstOrDefaultAsync(m => m.Id == messageId);
            if (msg == null) return new ZaidToolExecutionResult(false, false, "لم أجد الرسالة.", "Message not found");

            var cards = JsonSerializer.Deserialize<List<ZaidPendingAction>>(msg.PendingConfirmationsJson, JsonOpts) ?? [];
            var target = cards.FirstOrDefault(c => c.ActionId == actionId);
            if (target == null) return new ZaidToolExecutionResult(false, false, "لم أجد بطاقة التأكيد.", "Card not found");
            if (target.Status != "pending") return new ZaidToolExecutionResult(false, false, "تم التعامل مع هذه البطاقة مسبقاً.", "Already processed");

            // حجز الحالة لمنع النقر المزدوج أو تكرار التنفيذ عند انقطاع الكهرباء
            target.Status = "executing";
            msg.PendingConfirmationsJson = JsonSerializer.Serialize(cards, JsonOpts);
            await _db.SaveChangesAsync();

            var executor = CreateExecutor(agencyInfo);
            ZaidToolExecutionResult res;
            try
            {
                res = await executor.ConfirmPendingActionAsync(target, callerRole);
            }
            catch (Exception ex)
            {
                target.Status = "pending";
                msg.PendingConfirmationsJson = JsonSerializer.Serialize(cards, JsonOpts);
                await _db.SaveChangesAsync();
                return new ZaidToolExecutionResult(false, false, $"تعذر التنفيذ: {ex.Message}", ex.Message);
            }

            if (res.Executed)
            {
                target.Status = "executed";
                var logs = JsonSerializer.Deserialize<List<string>>(msg.ActionLogsJson, JsonOpts) ?? [];
                logs.Add(res.Message);
                msg.ActionLogsJson = JsonSerializer.Serialize(logs, JsonOpts);
                msg.PendingConfirmationsJson = JsonSerializer.Serialize(cards, JsonOpts);
                await _db.SaveChangesAsync();

                if (LocalSettings.AutoNotifyOnDone)
                {
                    await _toastSvc.ShowToastAsync("زيد • تم التنفيذ ✅", res.Message);
                }
            }
            else
            {
                target.Status = "pending";
                msg.PendingConfirmationsJson = JsonSerializer.Serialize(cards, JsonOpts);
                await _db.SaveChangesAsync();
            }
            return res;
        }
        finally
        {
            _confirmLock.Release();
        }
    }

    public static int EstimateCommandCount(string? prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt)) return 1;
        var norm = ZaidPersonaHelper.NormalizeArabic(prompt);
        var parts = System.Text.RegularExpressions.Regex.Split(
            norm,
            @"(?:\n|،|,|;|؛|\d+[\.\)\-]\s+|\s+ثم\s+|\s+وبعدين\s+|\s+و(?=ضيف|اضف|عدل|احذف|اربط|سجل|قيد|انش[ئى]|جهز|غير|صرف|حول|اعرض|ابعت))");
        int count = parts.Count(p => !string.IsNullOrWhiteSpace(p) && p.Trim().Length >= 3);
        return Math.Max(1, count);
    }

    public static int ComputeMaxRoundsForPrompt(string? prompt)
    {
        var est = EstimateCommandCount(prompt);
        return Math.Clamp(15 + Math.Max(0, est - 4), 15, 36);
    }

    public async Task CancelConfirmationCardAsync(Guid messageId, string actionId, RoleType callerRole = RoleType.Admin)
    {
        if (callerRole != RoleType.Admin) return;
        var msg = await _db.ZaidChatMessages.FirstOrDefaultAsync(m => m.Id == messageId);
        if (msg == null) return;
        var cards = JsonSerializer.Deserialize<List<ZaidPendingAction>>(msg.PendingConfirmationsJson, JsonOpts) ?? [];
        var target = cards.FirstOrDefault(c => c.ActionId == actionId);
        if (target != null && target.Status == "pending")
        {
            target.Status = "cancelled";
            msg.PendingConfirmationsJson = JsonSerializer.Serialize(cards, JsonOpts);
            await _db.SaveChangesAsync();
        }
    }

    private async Task SaveAssistantMessageAsync(
        string ack,
        string content,
        string provider,
        string model,
        List<string> logs,
        List<ZaidPendingAction> pending,
        Guid threadId,
        string threadTitle,
        bool isPinned)
    {
        _db.ZaidChatMessages.Add(new ZaidChatMessage
        {
            ThreadId = threadId,
            ThreadTitle = threadTitle,
            IsPinned = isPinned,
            Role = "assistant",
            AckPhrase = ack,
            Content = content,
            ProviderUsed = provider,
            ModelUsed = model,
            ActionLogsJson = JsonSerializer.Serialize(logs, JsonOpts),
            PendingConfirmationsJson = JsonSerializer.Serialize(pending, JsonOpts),
            CreatedAtUtc = DateTime.UtcNow
        });
        await _db.SaveChangesAsync();
    }

    private static bool ShouldRecoverFromStall(
        string prompt,
        string content,
        bool hasImages,
        int executedCount,
        int pendingCount,
        int nudgesUsed)
    {
        if (nudgesUsed >= 2 || pendingCount > 0) return false;
        if (string.IsNullOrWhiteSpace(content)) return true;
        if (executedCount > 0) return false;

        var stallSignal = content.Contains("تم استخراج", StringComparison.Ordinal) ||
                          content.Contains("تم قراءة", StringComparison.Ordinal) ||
                          content.Contains("<tool_call", StringComparison.OrdinalIgnoreCase) ||
                          content.Contains("\"function\"", StringComparison.OrdinalIgnoreCase) ||
                          content.Contains("سأقوم ب", StringComparison.Ordinal) ||
                          content.Contains("جاري التنفيذ", StringComparison.Ordinal);
        if (!stallSignal) return false;

        if (hasImages) return true;
        var normPrompt = ZaidPersonaHelper.NormalizeArabic(prompt);
        return normPrompt.Contains("ضيف") || normPrompt.Contains("اضف") || normPrompt.Contains("عدل") ||
               normPrompt.Contains("سجل") || normPrompt.Contains("انشي") || normPrompt.Contains("احذف") ||
               normPrompt.Contains("قيد") || normPrompt.Contains("غير") || normPrompt.Contains("افتح") ||
               normPrompt.Contains("حلل") || normPrompt.Contains("ملخص") || normPrompt.Contains("افحص") ||
               normPrompt.Contains("جهز") || normPrompt.Contains("ابعت") || normPrompt.Contains("تقرير");
    }

    public static int ResolveMaxTokens(string? prompt, string? verbosity = "balanced")
    {
        var normVerbosity = (verbosity ?? "balanced").Trim().ToLowerInvariant();
        var baseLimit = normVerbosity switch
        {
            "concise" => 2048,
            "detailed" => 8192,
            _ => 4096
        };

        var est = EstimateCommandCount(prompt);
        if (est >= 10) return 8192;
        if (est >= 5 && baseLimit < 6144) return 6144;
        return baseLimit;
    }

    public static string TruncateCleanly(string? text, int maxChars)
    {
        if (string.IsNullOrEmpty(text) || maxChars <= 0 || text.Length <= maxChars)
        {
            return text ?? string.Empty;
        }

        var searchStart = Math.Max(0, maxChars - 60);
        var cut = -1;
        for (int i = Math.Min(maxChars, text.Length - 1); i >= searchStart; i--)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                cut = i;
                break;
            }
        }

        if (cut <= 0) cut = maxChars;
        return text[..cut].TrimEnd() + " ...";
    }

    public static bool IsAllowedLocalEndpoint(string? rawEndpoint)
    {
        if (string.IsNullOrWhiteSpace(rawEndpoint)) return false;
        if (!Uri.TryCreate(rawEndpoint.Trim(), UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;

        var host = uri.Host.Trim().Trim('[', ']').ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(host)) return false;
        if (host == "metadata.google.internal" ||
            host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var isLoopback = host == "localhost" ||
                         (System.Net.IPAddress.TryParse(host, out var parsedIp) && System.Net.IPAddress.IsLoopback(parsedIp));

        // ✅ SECURITY FIX (H-06): منع إرسال اللقطة المالية ومفاتيح API عبر HTTP غير مشفر لأي مضيف خارج loopback
        if (uri.Scheme == Uri.UriSchemeHttp && !isLoopback)
        {
            return false;
        }

        if (System.Net.IPAddress.TryParse(host, out var ip))
        {
            if (isLoopback) return true;
            return !IsPrivateOrReservedIp(ip);
        }

        return true;
    }

    private static bool IsPrivateOrReservedIp(System.Net.IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (System.Net.IPAddress.IsLoopback(ip) || ip.Equals(System.Net.IPAddress.Any) || ip.Equals(System.Net.IPAddress.IPv6Any))
            return true;

        var bytes = ip.GetAddressBytes();
        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            return bytes[0] == 0 ||
                   bytes[0] == 10 ||
                   bytes[0] == 127 ||
                   (bytes[0] == 169 && bytes[1] == 254) ||
                   (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) ||
                   (bytes[0] == 192 && bytes[1] == 168) ||
                   (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127);
        }
        return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || (bytes[0] & 0xFE) == 0xFC;
    }

    private static bool IsEndpointDnsSafe(string rawEndpoint)
    {
        if (!Uri.TryCreate(rawEndpoint.Trim(), UriKind.Absolute, out var uri)) return false;
        var host = uri.Host.Trim().Trim('[', ']').ToLowerInvariant();
        if (host == "localhost" || (System.Net.IPAddress.TryParse(host, out var ip) && System.Net.IPAddress.IsLoopback(ip)))
            return true;
        try
        {
            var resolved = System.Net.Dns.GetHostAddresses(host);
            return resolved.Length > 0 && !resolved.Any(IsPrivateOrReservedIp);
        }
        catch
        {
            return false;
        }
    }

    private async Task<ZaidProxyChatResult> CallProxyOrLocalFallbackAsync(
        List<object> messages,
        List<object> tools,
        int maxTokens = 4096,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var req = new ZaidProxyChatRequest(messages, tools, LocalSettings.PreferredSlotHint, 0.2, maxTokens);
        var proxyResult = await SendChatViaProxyAsync(_cloud, _http, req, null, cancellationToken);
        if (proxyResult.Ok || !IsAllowedLocalEndpoint(LocalSettings.LocalOpenAiEndpoint) || !IsEndpointDnsSafe(LocalSettings.LocalOpenAiEndpoint))
        {
            return proxyResult;
        }

        // Optional local offline OpenAI-compatible endpoint (e.g., Ollama / BYOK encrypted locally via DPAPI+AesGcm)
        try
        {
            using var httpReq = new HttpRequestMessage(HttpMethod.Post, LocalSettings.LocalOpenAiEndpoint.Trim());
            if (!string.IsNullOrWhiteSpace(LocalSettings.LocalEncryptedApiKey) &&
                _security.TryDecryptSecret(LocalSettings.LocalEncryptedApiKey, out var apiKey) &&
                !string.IsNullOrWhiteSpace(apiKey))
            {
                httpReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            }

            var model = string.IsNullOrWhiteSpace(LocalSettings.LocalOpenAiModel) ? "qwen2.5:7b" : LocalSettings.LocalOpenAiModel.Trim();
            httpReq.Content = new StringContent(JsonSerializer.Serialize(new
            {
                model,
                messages,
                tools,
                tool_choice = "auto",
                temperature = 0.25,
                max_tokens = maxTokens,
                stream = false
            }, JsonOpts), Encoding.UTF8, "application/json");

            using var resp = await _http.SendAsync(httpReq, cancellationToken);
            var text = await resp.Content.ReadAsStringAsync(cancellationToken);
            if (!resp.IsSuccessStatusCode)
            {
                return proxyResult;
            }

            using var doc = JsonDocument.Parse(text);
            var choice = doc.RootElement.GetProperty("choices")[0];
            var msgEl = choice.GetProperty("message").Clone();
            return new ZaidProxyChatResult(true, "local-fallback", model, 0, 1, true, msgEl, string.Empty);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return proxyResult;
        }
    }
}
