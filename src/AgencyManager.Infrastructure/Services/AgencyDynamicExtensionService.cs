using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgencyManager.Core.Common;
using AgencyManager.Core.Entities;
using AgencyManager.Core.Enums;
using AgencyManager.Core.Models;
using AgencyManager.Core.Services;
using AgencyManager.Infrastructure.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace AgencyManager.Infrastructure.Services;

/// <summary>
/// ناشر أحداث التحديث الحي للامتدادات الديناميكية بحيث تنعكس أي تعديلات يجريها زيد
/// فوراً على كافة الشاشات المفتوحة (MainLayout, Dashboard, Tasks, Clients, Contracts, Finance) دون إعادة تشغيل.
/// </summary>
public sealed class DynamicExtensionNotifier
{
    public event Action? OnExtensionsChanged;

    public void NotifyChanged() => OnExtensionsChanged?.Invoke();
}

public sealed record RoleResolutionResult(
    RoleType BaseRole,
    string CustomRoleKey,
    string CustomRoleTitle,
    string ColorHex,
    string Icon,
    decimal DefaultMonthlySalary,
    bool IsCustomRole,
    bool MatchedKnownRole);

/// <summary>
/// محرك التطوير الحي للمنظومة (Level A Live Runtime Meta-Engine):
/// يدير المناصب الديناميكية، الحقول المخصصة وقيمها، بطاقات اللوحة الحية، الشاشات المخصصة،
/// تخصيص مسميات الواجهة، وسجل التطويرات والتراجع الفوري بضغطة زر (Rollback).
/// </summary>
public sealed class AgencyDynamicExtensionService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly Regex HexColorRegex = new(@"^#[0-9A-Fa-f]{6}$", RegexOptions.Compiled);
    private static readonly Regex UnsafeKeyCharsRegex = new(@"[^\p{L}\p{N}_\-\.]", RegexOptions.Compiled);

    private static readonly HashSet<string> AllowedEntityTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "client", "contract", "task", "team_member", "check"
    };

    private static readonly HashSet<string> AllowedFieldTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "text", "number", "currency", "date", "url", "select", "boolean"
    };

    private static readonly HashSet<string> AllowedWidgetMetrics = new(StringComparer.OrdinalIgnoreCase)
    {
        "clients_count",
        "active_contracts_count",
        "active_contracts_value",
        "outstanding_debt",
        "collected_revenue",
        "pending_checks_value",
        "open_tasks_count",
        "overdue_tasks_count",
        "team_count",
        "role_members_count",
        "role_payroll_sum",
        "custom_field_count",
        "custom_field_sum"
    };

    private static readonly HashSet<string> AllowedViewEntities = new(StringComparer.OrdinalIgnoreCase)
    {
        "clients", "contracts", "tasks", "team_members", "checks"
    };

    private readonly AppDbContext _db;
    private readonly DynamicExtensionNotifier? _notifier;
    private readonly SecurityAuditService? _auditSvc;

    public AgencyDynamicExtensionService(
        AppDbContext db,
        DynamicExtensionNotifier? notifier = null,
        SecurityAuditService? auditSvc = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _notifier = notifier;
        _auditSvc = auditSvc;
    }

    public static void EnsureDynamicSchema(SqliteConnection conn)
    {
        ArgumentNullException.ThrowIfNull(conn);
        EnsureColumnExists(conn, "TeamMembers", "CustomRoleKey", "TEXT NOT NULL DEFAULT ''");
        EnsureColumnExists(conn, "TeamMembers", "CustomRoleTitle", "TEXT NOT NULL DEFAULT ''");
        EnsureColumnExists(conn, "ContractItems", "CustomRoleKey", "TEXT NOT NULL DEFAULT ''");
        EnsureColumnExists(conn, "ContractItems", "CustomRoleTitle", "TEXT NOT NULL DEFAULT ''");

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS EntityCustomValues (
                Id TEXT NOT NULL PRIMARY KEY,
                EntityType TEXT NOT NULL,
                EntityId TEXT NOT NULL,
                FieldKey TEXT NOT NULL,
                FieldValue TEXT NOT NULL DEFAULT '',
                UpdatedAtUtc TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_EntityCustomValues_Entity_Field
                ON EntityCustomValues(EntityType, EntityId, FieldKey);
            CREATE INDEX IF NOT EXISTS IX_EntityCustomValues_Type_Field
                ON EntityCustomValues(EntityType, FieldKey);

            CREATE TABLE IF NOT EXISTS AgencyExtensionRevisions (
                Id TEXT NOT NULL PRIMARY KEY,
                ExtensionType TEXT NOT NULL,
                Key TEXT NOT NULL,
                Action TEXT NOT NULL,
                PreviousTitle TEXT NOT NULL DEFAULT '',
                PreviousPayloadJson TEXT NULL,
                PreviousIsEnabled INTEGER NULL,
                NewTitle TEXT NOT NULL DEFAULT '',
                NewPayloadJson TEXT NULL,
                NewIsEnabled INTEGER NULL,
                Actor TEXT NOT NULL DEFAULT 'ZaidAi',
                Reason TEXT NOT NULL DEFAULT '',
                CreatedAtUtc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_AgencyExtensionRevisions_CreatedAtUtc
                ON AgencyExtensionRevisions(CreatedAtUtc);";
        cmd.ExecuteNonQuery();
    }

    private static void EnsureColumnExists(SqliteConnection conn, string tableName, string columnName, string definition)
    {
        using var check = conn.CreateCommand();
        check.CommandText = $"PRAGMA table_info('{tableName}');";
        bool hasTable = false;
        using (var reader = check.ExecuteReader())
        {
            while (reader.Read())
            {
                hasTable = true;
                if (string.Equals(reader["name"]?.ToString(), columnName, StringComparison.OrdinalIgnoreCase))
                    return;
            }
        }
        if (!hasTable) return;

        using var alter = conn.CreateCommand();
        alter.CommandText = $"ALTER TABLE {tableName} ADD COLUMN {columnName} {definition};";
        alter.ExecuteNonQuery();
    }

    // =========================================================================
    // Sanitization & Validation Helpers (Security-First against XSS / CSS Injection)
    // =========================================================================

    public static string SanitizeHexColor(string? rawHex, string fallback = "#2563EB")
    {
        var trimmed = (rawHex ?? string.Empty).Trim();
        if (HexColorRegex.IsMatch(trimmed)) return trimmed.ToUpperInvariant();
        return fallback;
    }

    public static string SanitizeKey(string? rawKey, string fallbackPrefix = "ext")
    {
        var trimmed = (rawKey ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return $"{fallbackPrefix}_{Guid.NewGuid():N}"[..14];
        var replaced = Regex.Replace(trimmed, @"\s+", "_");
        replaced = UnsafeKeyCharsRegex.Replace(replaced, string.Empty).Trim('_', '-', '.');
        if (string.IsNullOrWhiteSpace(replaced)) return $"{fallbackPrefix}_{Guid.NewGuid():N}"[..14];
        return replaced.Length > 64 ? replaced[..64] : replaced;
    }

    public static string SanitizeShortText(string? raw, int maxLen = 120)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var clean = raw.Replace("<", string.Empty).Replace(">", string.Empty).Trim();
        return clean.Length > maxLen ? clean[..maxLen] : clean;
    }

    public static string SanitizeIcon(string? raw, string fallback = "✦")
    {
        var clean = SanitizeShortText(raw, 6);
        return string.IsNullOrWhiteSpace(clean) ? fallback : clean;
    }

    public static string NormalizeEntityType(string? raw)
    {
        var n = (raw ?? "client").Trim().ToLowerInvariant();
        return n switch
        {
            "client" or "clients" or "عميل" or "العملاء" => "client",
            "contract" or "contracts" or "عقد" or "العقود" => "contract",
            "task" or "tasks" or "مهمة" or "المهام" => "task",
            "team_member" or "team_members" or "member" or "employee" or "موظف" or "عضو" or "الفريق" => "team_member",
            "check" or "checks" or "شيك" or "الشيكات" => "check",
            _ => AllowedEntityTypes.Contains(n) ? n : "client"
        };
    }

    public static string NormalizeViewEntityType(string? raw)
    {
        var n = (raw ?? "clients").Trim().ToLowerInvariant();
        return n switch
        {
            "client" or "clients" or "عميل" or "العملاء" => "clients",
            "contract" or "contracts" or "عقد" or "العقود" => "contracts",
            "task" or "tasks" or "مهمة" or "المهام" => "tasks",
            "team_member" or "team_members" or "member" or "team" or "موظف" or "الفريق" => "team_members",
            "check" or "checks" or "شيك" or "الشيكات" => "checks",
            _ => AllowedViewEntities.Contains(n) ? n : "clients"
        };
    }

    public static RoleType SanitizeNonAdminBaseRole(string? raw, RoleType fallback = RoleType.Developer)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        var norm = ZaidPersonaHelper.NormalizeArabic(raw);
        if (norm.Contains("project") || norm.Contains("مدير مشاريع") || norm.Contains("pm")) return RoleType.ProjectManager;
        if (norm.Contains("design") || norm.Contains("مصمم") || norm.Contains("جرافيك") || norm.Contains("ui")) return RoleType.Designer;
        if (norm.Contains("video") || norm.Contains("مونت") || norm.Contains("فيديو")) return RoleType.VideoEditor;
        if (norm.Contains("dev") || norm.Contains("مبرمج") || norm.Contains("برمج")) return RoleType.Developer;
        if (Enum.TryParse<RoleType>(raw.Trim(), true, out var parsed) && parsed != RoleType.Admin)
            return parsed;
        return fallback;
    }

    // =========================================================================
    // 1. Dynamic Roles (المناصب الوظيفية الحية)
    // =========================================================================

    public static IReadOnlyList<CustomRoleDefinition> GetBuiltInRoles() =>
    [
        new CustomRoleDefinition { Key = "Admin", TitleAr = "مدير النظام (أدمن)", TitleEn = "Admin", ColorHex = "#1E293B", Icon = "👑", DefaultMonthlySalary = 15000m, BasePermissionRole = RoleType.Admin, Department = "الإدارة العليا", IsBuiltIn = true, IsEnabled = true },
        new CustomRoleDefinition { Key = "Developer", TitleAr = "مبرمج", TitleEn = "Developer", ColorHex = "#2563EB", Icon = "💻", DefaultMonthlySalary = 7500m, BasePermissionRole = RoleType.Developer, Department = "التقنية والبرمجة", IsBuiltIn = true, IsEnabled = true },
        new CustomRoleDefinition { Key = "Designer", TitleAr = "مصمم", TitleEn = "Designer", ColorHex = "#7C3AED", Icon = "🎨", DefaultMonthlySalary = 6000m, BasePermissionRole = RoleType.Designer, Department = "الإبداع والتصميم", IsBuiltIn = true, IsEnabled = true },
        new CustomRoleDefinition { Key = "VideoEditor", TitleAr = "مونتير ومؤثرات", TitleEn = "Video Editor", ColorHex = "#EA580C", Icon = "🎬", DefaultMonthlySalary = 5500m, BasePermissionRole = RoleType.VideoEditor, Department = "الإنتاج المرئي", IsBuiltIn = true, IsEnabled = true },
        new CustomRoleDefinition { Key = "ProjectManager", TitleAr = "مدير مشاريع", TitleEn = "Project Manager", ColorHex = "#059669", Icon = "📋", DefaultMonthlySalary = 8000m, BasePermissionRole = RoleType.ProjectManager, Department = "إدارة المشاريع", IsBuiltIn = true, IsEnabled = true }
    ];

    public async Task<List<CustomRoleDefinition>> GetCustomRolesAsync(bool includeDisabled = false)
    {
        var rows = await _db.AgencyCustomExtensions
            .AsNoTracking()
            .Where(e => e.ExtensionType == DynamicExtensionTypes.CustomRole && (includeDisabled || e.IsEnabled))
            .OrderBy(e => e.CreatedAtUtc)
            .ToListAsync();

        var list = new List<CustomRoleDefinition>(rows.Count);
        foreach (var row in rows)
        {
            var parsed = ParseCustomRole(row);
            if (parsed != null) list.Add(parsed);
        }
        return list;
    }

    public async Task<List<CustomRoleDefinition>> GetAllRolesAsync(bool includeAdmin = true, bool includeDisabled = false)
    {
        var result = new List<CustomRoleDefinition>();
        foreach (var b in GetBuiltInRoles())
        {
            if (!includeAdmin && b.BasePermissionRole == RoleType.Admin) continue;
            result.Add(b);
        }
        result.AddRange(await GetCustomRolesAsync(includeDisabled));
        return result;
    }

    public async Task<CustomRoleDefinition> UpsertCustomRoleAsync(
        CustomRoleDefinition input,
        string actor = "ZaidAi",
        string reason = "")
    {
        ArgumentNullException.ThrowIfNull(input);
        var titleAr = SanitizeShortText(input.TitleAr, 80);
        if (string.IsNullOrWhiteSpace(titleAr))
            throw new ArgumentException("اسم المنصب الوظيفي بالعربي مطلوب.");

        var key = SanitizeKey(string.IsNullOrWhiteSpace(input.Key) ? (string.IsNullOrWhiteSpace(input.TitleEn) ? titleAr : input.TitleEn) : input.Key, "role");
        // منع تزوير أو استبدال منصب Admin الأساسي
        if (key.Equals("Admin", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("لا يمكن تعديل أو تجاوز منصب مدير النظام (Admin) الأساسي عبر المناصب المخصصة.");

        var sanitized = new CustomRoleDefinition
        {
            Key = key,
            TitleAr = titleAr,
            TitleEn = SanitizeShortText(string.IsNullOrWhiteSpace(input.TitleEn) ? key : input.TitleEn, 80),
            ColorHex = SanitizeHexColor(input.ColorHex, "#0F766E"),
            Icon = SanitizeIcon(input.Icon, "✦"),
            DefaultMonthlySalary = input.DefaultMonthlySalary > 0m ? Math.Round(input.DefaultMonthlySalary, 2) : 5000m,
            BasePermissionRole = input.BasePermissionRole == RoleType.Admin ? RoleType.ProjectManager : input.BasePermissionRole,
            Department = SanitizeShortText(string.IsNullOrWhiteSpace(input.Department) ? "عمليات الوكالة" : input.Department, 60),
            Description = SanitizeShortText(input.Description, 240),
            IsBuiltIn = false,
            IsEnabled = input.IsEnabled
        };

        var payloadJson = JsonSerializer.Serialize(sanitized, JsonOpts);
        await UpsertExtensionWithRevisionAsync(
            DynamicExtensionTypes.CustomRole,
            sanitized.Key,
            sanitized.TitleAr,
            payloadJson,
            sanitized.IsEnabled,
            actor,
            string.IsNullOrWhiteSpace(reason) ? $"إضافة/تحديث منصب ديناميكي: {sanitized.TitleAr}" : reason);

        // تحديث مسمى المنصب تلقائياً لدى أي موظفين أو بنود عقود مرتبطين بنفس المفتاح
        var linkedMembers = await _db.TeamMembers.Where(m => m.CustomRoleKey == sanitized.Key).ToListAsync();
        foreach (var m in linkedMembers)
        {
            m.CustomRoleTitle = sanitized.TitleAr;
            if (m.Role != RoleType.Admin) m.Role = sanitized.BasePermissionRole;
        }
        var linkedItems = await _db.ContractItems.Where(ci => ci.CustomRoleKey == sanitized.Key).ToListAsync();
        foreach (var ci in linkedItems)
        {
            ci.CustomRoleTitle = sanitized.TitleAr;
            ci.TargetRole = sanitized.BasePermissionRole;
        }
        if (linkedMembers.Count > 0 || linkedItems.Count > 0)
        {
            await _db.SaveChangesAsync();
        }

        _notifier?.NotifyChanged();
        return sanitized;
    }

    public async Task<RoleResolutionResult> ResolveRoleAssignmentAsync(string? rawRoleInput)
    {
        var raw = (rawRoleInput ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new RoleResolutionResult(RoleType.Developer, "", RoleType.Developer.ToArabic(), "#2563EB", "💻", 6000m, false, false);
        }

        // 1) تحقق أولاً من المناصب المخصصة المفعّلة (بالـ Key أو الاسم العربي أو الإنجليزي)
        var customRoles = await GetCustomRolesAsync(includeDisabled: false);
        var normInput = ZaidPersonaHelper.NormalizeArabic(raw);
        var exactCustom = customRoles.FirstOrDefault(r =>
            r.Key.Equals(raw, StringComparison.OrdinalIgnoreCase) ||
            ZaidPersonaHelper.NormalizeArabic(r.TitleAr) == normInput ||
            r.TitleEn.Equals(raw, StringComparison.OrdinalIgnoreCase));

        exactCustom ??= ZaidPersonaHelper.FuzzyFindBestMatch(raw, customRoles, r => r.TitleAr, r => $"{r.TitleEn} {r.Key}");
        if (exactCustom != null)
        {
            return new RoleResolutionResult(
                exactCustom.BasePermissionRole == RoleType.Admin ? RoleType.ProjectManager : exactCustom.BasePermissionRole,
                exactCustom.Key,
                exactCustom.TitleAr,
                exactCustom.ColorHex,
                exactCustom.Icon,
                exactCustom.DefaultMonthlySalary,
                IsCustomRole: true,
                MatchedKnownRole: true);
        }

        // 2) تحقق من المناصب الأساسية المدمجة
        if (Enum.TryParse<RoleType>(raw, true, out var parsedEnum) && parsedEnum != RoleType.Admin)
        {
            var bi = GetBuiltInRoles().First(b => b.BasePermissionRole == parsedEnum);
            return new RoleResolutionResult(parsedEnum, "", bi.TitleAr, bi.ColorHex, bi.Icon, bi.DefaultMonthlySalary, false, true);
        }

        if (normInput is "مبرمج" or "مطور" or "برمجه" or "developer" or "dev")
            return new RoleResolutionResult(RoleType.Developer, "", RoleType.Developer.ToArabic(), "#2563EB", "💻", 7500m, false, true);
        if (normInput is "مصمم" or "تصميم" or "جرافيك" or "designer" or "ui/ux")
            return new RoleResolutionResult(RoleType.Designer, "", RoleType.Designer.ToArabic(), "#7C3AED", "🎨", 6000m, false, true);
        if (normInput is "مونتير" or "مونتاج" or "مونتير ومؤثرات" or "فيديو" or "videoeditor" or "video editor")
            return new RoleResolutionResult(RoleType.VideoEditor, "", RoleType.VideoEditor.ToArabic(), "#EA580C", "🎬", 5500m, false, true);
        if (normInput is "مدير مشاريع" or "مدير مشروع" or "projectmanager" or "project manager" or "pm")
            return new RoleResolutionResult(RoleType.ProjectManager, "", RoleType.ProjectManager.ToArabic(), "#059669", "📋", 8000m, false, true);

        return new RoleResolutionResult(RoleType.Developer, "", raw, "#0F766E", "✦", 5000m, false, MatchedKnownRole: false);
    }

    public static (string Title, string ColorHex, string Icon) ResolveMemberRoleVisual(
        TeamMember member,
        IReadOnlyList<CustomRoleDefinition> allRoles)
    {
        if (!string.IsNullOrWhiteSpace(member.CustomRoleKey))
        {
            var hit = allRoles.FirstOrDefault(r => r.Key.Equals(member.CustomRoleKey, StringComparison.OrdinalIgnoreCase));
            if (hit != null) return (hit.TitleAr, hit.ColorHex, hit.Icon);
            if (!string.IsNullOrWhiteSpace(member.CustomRoleTitle))
                return (member.CustomRoleTitle, "#0F766E", "✦");
        }
        var builtIn = allRoles.FirstOrDefault(r => r.IsBuiltIn && r.BasePermissionRole == member.Role);
        return builtIn != null
            ? (builtIn.TitleAr, builtIn.ColorHex, builtIn.Icon)
            : (member.DisplayRoleTitle, "#2563EB", "✦");
    }

    // =========================================================================
    // 2. Dynamic Custom Fields & Entity Values (الحقول المخصصة الحية ع الشاشات)
    // =========================================================================

    public async Task<List<CustomFieldDefinition>> GetCustomFieldsAsync(string? entityType = null, bool includeDisabled = false)
    {
        var normType = string.IsNullOrWhiteSpace(entityType) ? null : NormalizeEntityType(entityType);
        var rows = await _db.AgencyCustomExtensions
            .AsNoTracking()
            .Where(e => (e.ExtensionType == DynamicExtensionTypes.CustomField || e.ExtensionType == DynamicExtensionTypes.ClientField) &&
                        (includeDisabled || e.IsEnabled))
            .OrderBy(e => e.CreatedAtUtc)
            .ToListAsync();

        var result = new List<CustomFieldDefinition>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            var field = ParseCustomField(row);
            if (field == null) continue;
            if (normType != null && !field.EntityType.Equals(normType, StringComparison.OrdinalIgnoreCase)) continue;
            var dedup = $"{field.EntityType}:{field.Key}";
            if (seen.Add(dedup)) result.Add(field);
        }
        return result;
    }

    public async Task<CustomFieldDefinition> UpsertCustomFieldAsync(
        CustomFieldDefinition input,
        string actor = "ZaidAi",
        string reason = "")
    {
        ArgumentNullException.ThrowIfNull(input);
        var label = SanitizeShortText(input.Label, 80);
        if (string.IsNullOrWhiteSpace(label))
            throw new ArgumentException("عنوان الحقل المخصص مطلوب.");

        var entityType = NormalizeEntityType(input.EntityType);
        var fieldType = AllowedFieldTypes.Contains((input.FieldType ?? "text").Trim())
            ? input.FieldType!.Trim().ToLowerInvariant()
            : "text";
        var key = SanitizeKey(string.IsNullOrWhiteSpace(input.Key) ? label : input.Key, "field");
        var storageKey = $"{entityType}.{key}";

        var sanitized = new CustomFieldDefinition
        {
            Key = key,
            Label = label,
            EntityType = entityType,
            FieldType = fieldType,
            Options = (input.Options ?? []).Select(o => SanitizeShortText(o, 60)).Where(o => !string.IsNullOrWhiteSpace(o)).Distinct().Take(30).ToList(),
            Placeholder = SanitizeShortText(input.Placeholder, 100),
            DefaultValue = SanitizeShortText(input.DefaultValue, 120),
            ShowInCard = input.ShowInCard,
            IsRequired = input.IsRequired,
            IsEnabled = input.IsEnabled
        };

        var payloadJson = JsonSerializer.Serialize(sanitized, JsonOpts);
        await UpsertExtensionWithRevisionAsync(
            DynamicExtensionTypes.CustomField,
            storageKey,
            $"{sanitized.Label} ({TranslateEntityTypeArabic(entityType)})",
            payloadJson,
            sanitized.IsEnabled,
            actor,
            string.IsNullOrWhiteSpace(reason) ? $"إضافة/تحديث حقل مخصص «{sanitized.Label}» في {TranslateEntityTypeArabic(entityType)}" : reason);

        _notifier?.NotifyChanged();
        return sanitized;
    }

    public async Task<Dictionary<string, string>> GetEntityCustomValuesAsync(string entityType, Guid entityId)
    {
        var normType = NormalizeEntityType(entityType);
        var rows = await _db.EntityCustomValues
            .AsNoTracking()
            .Where(v => v.EntityType == normType && v.EntityId == entityId)
            .ToListAsync();
        return rows.ToDictionary(r => r.FieldKey, r => r.FieldValue, StringComparer.OrdinalIgnoreCase);
    }

    public async Task<Dictionary<Guid, Dictionary<string, string>>> GetAllCustomValuesForEntityTypeAsync(string entityType)
    {
        var normType = NormalizeEntityType(entityType);
        var rows = await _db.EntityCustomValues
            .AsNoTracking()
            .Where(v => v.EntityType == normType)
            .ToListAsync();

        var map = new Dictionary<Guid, Dictionary<string, string>>();
        foreach (var r in rows)
        {
            if (!map.TryGetValue(r.EntityId, out var inner))
            {
                inner = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                map[r.EntityId] = inner;
            }
            inner[r.FieldKey] = r.FieldValue;
        }
        return map;
    }

    public async Task SetEntityCustomValuesAsync(string entityType, Guid entityId, IDictionary<string, string> values)
    {
        if (entityId == Guid.Empty || values == null || values.Count == 0) return;
        var normType = NormalizeEntityType(entityType);

        var existing = await _db.EntityCustomValues
            .Where(v => v.EntityType == normType && v.EntityId == entityId)
            .ToListAsync();
        var byKey = existing.ToDictionary(v => v.FieldKey, StringComparer.OrdinalIgnoreCase);

        foreach (var kv in values)
        {
            var cleanKey = SanitizeKey(kv.Key);
            var cleanVal = SanitizeShortText(kv.Value, 500);
            if (byKey.TryGetValue(cleanKey, out var row))
            {
                if (string.IsNullOrWhiteSpace(cleanVal))
                {
                    _db.EntityCustomValues.Remove(row);
                }
                else
                {
                    row.FieldValue = cleanVal;
                    row.UpdatedAtUtc = DateTime.UtcNow;
                }
            }
            else if (!string.IsNullOrWhiteSpace(cleanVal))
            {
                _db.EntityCustomValues.Add(new EntityCustomValue
                {
                    EntityType = normType,
                    EntityId = entityId,
                    FieldKey = cleanKey,
                    FieldValue = cleanVal,
                    UpdatedAtUtc = DateTime.UtcNow
                });
            }
        }

        await _db.SaveChangesAsync();
        _notifier?.NotifyChanged();
    }

    // =========================================================================
    // 3. Dynamic Dashboard Widgets (بطاقات KPI حية على اللوحة الرئيسية)
    // =========================================================================

    public async Task<List<DashboardWidgetDefinition>> GetDashboardWidgetsAsync(bool includeDisabled = false)
    {
        var rows = await _db.AgencyCustomExtensions
            .AsNoTracking()
            .Where(e => e.ExtensionType == DynamicExtensionTypes.DashboardWidget && (includeDisabled || e.IsEnabled))
            .OrderBy(e => e.CreatedAtUtc)
            .ToListAsync();

        var list = new List<DashboardWidgetDefinition>(rows.Count);
        foreach (var row in rows)
        {
            var parsed = ParseDashboardWidget(row);
            if (parsed != null) list.Add(parsed);
        }
        return list.OrderBy(w => w.Order).ToList();
    }

    public async Task<DashboardWidgetDefinition> UpsertDashboardWidgetAsync(
        DashboardWidgetDefinition input,
        string actor = "ZaidAi",
        string reason = "")
    {
        ArgumentNullException.ThrowIfNull(input);
        var title = SanitizeShortText(input.Title, 80);
        if (string.IsNullOrWhiteSpace(title))
            throw new ArgumentException("عنوان بطاقة الـ KPI مطلوب.");

        var rawMetric = (input.MetricSource ?? string.Empty).Trim();
        var metric = AllowedWidgetMetrics.Contains(rawMetric)
            ? rawMetric.ToLowerInvariant()
            : "clients_count";

        var sanitized = new DashboardWidgetDefinition
        {
            Key = SanitizeKey(string.IsNullOrWhiteSpace(input.Key) ? title : input.Key, "kpi"),
            Title = title,
            Subtitle = SanitizeShortText(input.Subtitle, 120),
            MetricSource = metric,
            FilterKey = SanitizeShortText(input.FilterKey, 64),
            FilterValue = SanitizeShortText(input.FilterValue, 80),
            AccentHex = SanitizeHexColor(input.AccentHex, "#2563EB"),
            Icon = SanitizeIcon(input.Icon, "📊"),
            Unit = SanitizeShortText(input.Unit, 24),
            Order = Math.Clamp(input.Order, 1, 999),
            IsEnabled = input.IsEnabled
        };

        await UpsertExtensionWithRevisionAsync(
            DynamicExtensionTypes.DashboardWidget,
            sanitized.Key,
            sanitized.Title,
            JsonSerializer.Serialize(sanitized, JsonOpts),
            sanitized.IsEnabled,
            actor,
            string.IsNullOrWhiteSpace(reason) ? $"إضافة/تحديث بطاقة KPI حية: {sanitized.Title}" : reason);

        _notifier?.NotifyChanged();
        return sanitized;
    }

    public async Task<List<EvaluatedDashboardWidget>> EvaluateDashboardWidgetsAsync()
    {
        var defs = await GetDashboardWidgetsAsync(includeDisabled: false);
        if (defs.Count == 0) return [];

        var clients = await _db.Clients.AsNoTracking().ToListAsync();
        var contracts = await _db.Contracts.Include(c => c.Client).AsNoTracking().ToListAsync();
        var payments = await _db.PaymentRecords.AsNoTracking().Where(p => p.IsConfirmed && p.Amount > 0m).ToListAsync();
        var checks = await _db.BankChecks.AsNoTracking().ToListAsync();
        var tasks = await _db.TaskItems.AsNoTracking().ToListAsync();
        var members = await _db.TeamMembers.AsNoTracking().ToListAsync();
        var customVals = await _db.EntityCustomValues.AsNoTracking().ToListAsync();
        var ledger = FinancialLedgerService.Compute(clients, contracts, payments);

        var results = new List<EvaluatedDashboardWidget>(defs.Count);
        foreach (var w in defs)
        {
            var fk = (w.FilterKey ?? string.Empty).Trim();
            var fv = (w.FilterValue ?? string.Empty).Trim();
            var normFv = ZaidPersonaHelper.NormalizeArabic(fv);

            decimal num = 0m;
            string display;
            string detail = w.Subtitle;
            string tab = "Dashboard";

            switch (w.MetricSource)
            {
                case "clients_count":
                {
                    var filtered = string.IsNullOrWhiteSpace(fv)
                        ? clients
                        : clients.Where(c =>
                            ZaidPersonaHelper.ContainsNormalized($"{c.FullName} {c.CompanyName} {c.Address} {c.Notes}", fv) ||
                            customVals.Any(cv => cv.EntityType == "client" && cv.EntityId == c.Id &&
                                (string.IsNullOrWhiteSpace(fk) || cv.FieldKey.Equals(fk, StringComparison.OrdinalIgnoreCase)) &&
                                ZaidPersonaHelper.ContainsNormalized(cv.FieldValue, fv))).ToList();
                    num = filtered.Count;
                    display = $"{num:N0} {(string.IsNullOrWhiteSpace(w.Unit) ? "عميل" : w.Unit)}";
                    if (string.IsNullOrWhiteSpace(detail)) detail = string.IsNullOrWhiteSpace(fv) ? "إجمالي عملاء الوكالة" : $"مطابق لفلتر: {fv}";
                    tab = "Clients";
                    break;
                }
                case "active_contracts_count":
                {
                    var filtered = contracts.Where(c => c.Status == ContractStatus.Active &&
                        (string.IsNullOrWhiteSpace(fv) || ZaidPersonaHelper.ContainsNormalized($"{c.Title} {c.ProjectScope} {c.Client?.FullName}", fv))).ToList();
                    num = filtered.Count;
                    display = $"{num:N0} {(string.IsNullOrWhiteSpace(w.Unit) ? "عقد" : w.Unit)}";
                    if (string.IsNullOrWhiteSpace(detail)) detail = $"بقيمة إجمالية {CurrencyHelper.FormatIls(filtered.Sum(c => c.EffectiveTotalAmount))}";
                    tab = "Contracts";
                    break;
                }
                case "active_contracts_value":
                {
                    var filtered = contracts.Where(c => c.Status != ContractStatus.Cancelled &&
                        (string.IsNullOrWhiteSpace(fv) || ZaidPersonaHelper.ContainsNormalized($"{c.Title} {c.ProjectScope} {c.Client?.FullName}", fv))).ToList();
                    num = filtered.Sum(c => c.EffectiveTotalAmount);
                    display = CurrencyHelper.FormatIls(num);
                    if (string.IsNullOrWhiteSpace(detail)) detail = $"{filtered.Count} عقود سارية";
                    tab = "Contracts";
                    break;
                }
                case "outstanding_debt":
                {
                    if (string.IsNullOrWhiteSpace(fv))
                    {
                        num = ledger.TotalOutstandingDebt;
                        detail = string.IsNullOrWhiteSpace(detail) ? "إجمالي الذمم المتبقية للتحصيل" : detail;
                    }
                    else
                    {
                        var matchedIds = clients
                            .Where(c => ZaidPersonaHelper.ContainsNormalized($"{c.FullName} {c.CompanyName} {c.Notes}", fv) ||
                                        customVals.Any(cv => cv.EntityType == "client" && cv.EntityId == c.Id && ZaidPersonaHelper.ContainsNormalized(cv.FieldValue, fv)))
                            .Select(c => c.Id).ToHashSet();
                        num = matchedIds.Sum(id => ledger.GetClient(id).OutstandingDebt);
                        detail = string.IsNullOrWhiteSpace(detail) ? $"ذمم شريحة: {fv} ({matchedIds.Count} عميل)" : detail;
                    }
                    display = CurrencyHelper.FormatIls(num);
                    tab = "Finance";
                    break;
                }
                case "collected_revenue":
                {
                    num = ledger.TotalConfirmedPaid;
                    display = CurrencyHelper.FormatIls(num);
                    if (string.IsNullOrWhiteSpace(detail)) detail = "إجمالي المقبوضات المؤكدة";
                    tab = "Finance";
                    break;
                }
                case "pending_checks_value":
                {
                    var pending = checks.Where(ch => ch.Status is CheckStatus.InVault or CheckStatus.Deposited).ToList();
                    num = pending.Sum(ch => ch.Amount);
                    display = CurrencyHelper.FormatIls(num);
                    if (string.IsNullOrWhiteSpace(detail)) detail = $"{pending.Count} شيكات قيد التحصيل";
                    tab = "Checks";
                    break;
                }
                case "open_tasks_count":
                {
                    var open = tasks.Where(t => t.Status != TaskItemStatus.Completed &&
                        (string.IsNullOrWhiteSpace(fv) || ZaidPersonaHelper.ContainsNormalized($"{t.Title} {t.Description}", fv))).ToList();
                    num = open.Count;
                    display = $"{num:N0} {(string.IsNullOrWhiteSpace(w.Unit) ? "مهمة" : w.Unit)}";
                    if (string.IsNullOrWhiteSpace(detail)) detail = "مهام مفتوحة قيد التنفيذ";
                    tab = "Tasks";
                    break;
                }
                case "overdue_tasks_count":
                {
                    var overdue = tasks.Where(t => t.Status != TaskItemStatus.Completed && t.Deadline.Date < DateTime.Today).ToList();
                    num = overdue.Count;
                    display = $"{num:N0} {(string.IsNullOrWhiteSpace(w.Unit) ? "مهمة" : w.Unit)}";
                    if (string.IsNullOrWhiteSpace(detail)) detail = "مهام تجاوزت موعد التسليم";
                    tab = "Tasks";
                    break;
                }
                case "team_count":
                {
                    var activeMembers = members.Where(m => m.IsActive).ToList();
                    num = activeMembers.Count;
                    display = $"{num:N0} {(string.IsNullOrWhiteSpace(w.Unit) ? "عضو" : w.Unit)}";
                    if (string.IsNullOrWhiteSpace(detail)) detail = "كوادر نشطة بالوكالة";
                    tab = "Tasks";
                    break;
                }
                case "role_members_count":
                {
                    var targetRole = !string.IsNullOrWhiteSpace(fv) ? fv : fk;
                    var matched = members.Where(m => m.IsActive && MemberMatchesRoleFilter(m, targetRole)).ToList();
                    num = matched.Count;
                    display = $"{num:N0} {(string.IsNullOrWhiteSpace(w.Unit) ? "عضو" : w.Unit)}";
                    if (string.IsNullOrWhiteSpace(detail)) detail = $"رواتبهم الشهرية: {CurrencyHelper.FormatIls(matched.Sum(m => m.MonthlyRateOrSalary))}";
                    tab = "Tasks";
                    break;
                }
                case "role_payroll_sum":
                {
                    var targetRole = !string.IsNullOrWhiteSpace(fv) ? fv : fk;
                    var matched = members.Where(m => m.IsActive && (string.IsNullOrWhiteSpace(targetRole) || MemberMatchesRoleFilter(m, targetRole))).ToList();
                    num = matched.Sum(m => m.MonthlyRateOrSalary);
                    display = CurrencyHelper.FormatIls(num);
                    if (string.IsNullOrWhiteSpace(detail)) detail = $"{matched.Count} أعضاء نشطين";
                    tab = "Finance";
                    break;
                }
                case "custom_field_sum":
                {
                    var matchedVals = customVals.Where(cv =>
                        (string.IsNullOrWhiteSpace(fk) || cv.FieldKey.Equals(fk, StringComparison.OrdinalIgnoreCase)) &&
                        (string.IsNullOrWhiteSpace(fv) || cv.EntityType.Equals(NormalizeEntityType(fv), StringComparison.OrdinalIgnoreCase)));
                    foreach (var cv in matchedVals)
                    {
                        var cleaned = Regex.Replace(cv.FieldValue, @"[^\d\.\-]", "");
                        if (decimal.TryParse(cleaned, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
                            num += parsed;
                    }
                    display = w.Unit == "₪" || string.IsNullOrWhiteSpace(w.Unit)
                        ? CurrencyHelper.FormatIls(num)
                        : $"{num:N2} {w.Unit}";
                    if (string.IsNullOrWhiteSpace(detail)) detail = $"مجموع قيم الحقل المخصص ({fk})";
                    tab = "Clients";
                    break;
                }
                case "custom_field_count":
                {
                    var count = customVals.Count(cv =>
                        (string.IsNullOrWhiteSpace(fk) || cv.FieldKey.Equals(fk, StringComparison.OrdinalIgnoreCase)) &&
                        (string.IsNullOrWhiteSpace(fv) || ZaidPersonaHelper.ContainsNormalized(cv.FieldValue, fv)));
                    num = count;
                    display = $"{num:N0} {(string.IsNullOrWhiteSpace(w.Unit) ? "سجل" : w.Unit)}";
                    if (string.IsNullOrWhiteSpace(detail)) detail = string.IsNullOrWhiteSpace(fv) ? $"سجلات معبأة في ({fk})" : $"{fk} = {fv}";
                    tab = "Clients";
                    break;
                }
                default:
                    display = "0";
                    break;
            }

            results.Add(new EvaluatedDashboardWidget(w, display, num, detail, tab));
        }

        return results;
    }

    // =========================================================================
    // 4. Dynamic Custom Views (شاشات وتبويبات مخصصة تظهر فوراً في القائمة الجانبية)
    // =========================================================================

    public async Task<List<CustomViewDefinition>> GetCustomViewsAsync(bool includeDisabled = false)
    {
        var rows = await _db.AgencyCustomExtensions
            .AsNoTracking()
            .Where(e => e.ExtensionType == DynamicExtensionTypes.CustomView && (includeDisabled || e.IsEnabled))
            .OrderBy(e => e.CreatedAtUtc)
            .ToListAsync();

        var list = new List<CustomViewDefinition>(rows.Count);
        foreach (var row in rows)
        {
            var parsed = ParseCustomView(row);
            if (parsed != null) list.Add(parsed);
        }
        return list;
    }

    public async Task<CustomViewDefinition> UpsertCustomViewAsync(
        CustomViewDefinition input,
        string actor = "ZaidAi",
        string reason = "")
    {
        ArgumentNullException.ThrowIfNull(input);
        var title = SanitizeShortText(input.Title, 64);
        if (string.IsNullOrWhiteSpace(title))
            throw new ArgumentException("عنوان الشاشة المخصصة مطلوب.");

        var sanitized = new CustomViewDefinition
        {
            Key = SanitizeKey(string.IsNullOrWhiteSpace(input.Key) ? title : input.Key, "view"),
            Title = title,
            Description = SanitizeShortText(input.Description, 220),
            Icon = SanitizeIcon(input.Icon, "🧩"),
            AccentHex = SanitizeHexColor(input.AccentHex, "#2563EB"),
            EntityType = NormalizeViewEntityType(input.EntityType),
            FilterField = SanitizeShortText(input.FilterField, 64),
            FilterValue = SanitizeShortText(input.FilterValue, 80),
            IsEnabled = input.IsEnabled
        };

        await UpsertExtensionWithRevisionAsync(
            DynamicExtensionTypes.CustomView,
            sanitized.Key,
            sanitized.Title,
            JsonSerializer.Serialize(sanitized, JsonOpts),
            sanitized.IsEnabled,
            actor,
            string.IsNullOrWhiteSpace(reason) ? $"إنشاء/تحديث شاشة مخصصة في القائمة الجانبية: {sanitized.Title}" : reason);

        _notifier?.NotifyChanged();
        return sanitized;
    }

    public async Task<EvaluatedCustomView?> EvaluateCustomViewAsync(string viewKey)
    {
        var views = await GetCustomViewsAsync(includeDisabled: true);
        var def = views.FirstOrDefault(v => v.Key.Equals(viewKey, StringComparison.OrdinalIgnoreCase));
        if (def == null) return null;

        var ff = (def.FilterField ?? string.Empty).Trim();
        var fv = (def.FilterValue ?? string.Empty).Trim();
        var customFieldFilterKey = ff.StartsWith("custom_field:", StringComparison.OrdinalIgnoreCase)
            ? ff["custom_field:".Length..].Trim()
            : string.Empty;

        var cols = new List<string>();
        var rows = new List<List<string>>();

        switch (def.EntityType)
        {
            case "clients":
            {
                var clients = await _db.Clients.AsNoTracking().OrderByDescending(c => c.CreatedAt).ToListAsync();
                var contracts = await _db.Contracts.AsNoTracking().ToListAsync();
                var payments = await _db.PaymentRecords.AsNoTracking().Where(p => p.IsConfirmed && p.Amount > 0m).ToListAsync();
                var ledger = FinancialLedgerService.Compute(clients, contracts, payments);
                var cFields = await GetCustomFieldsAsync("client");
                var cVals = await GetAllCustomValuesForEntityTypeAsync("client");

                var filtered = clients.Where(c =>
                {
                    if (!string.IsNullOrWhiteSpace(customFieldFilterKey))
                    {
                        if (!cVals.TryGetValue(c.Id, out var m) || !m.TryGetValue(customFieldFilterKey, out var val))
                            return false;
                        return string.IsNullOrWhiteSpace(fv) || ZaidPersonaHelper.ContainsNormalized(val, fv);
                    }
                    if (ff.Equals("min_debt", StringComparison.OrdinalIgnoreCase) && decimal.TryParse(fv, out var minDebt))
                        return ledger.GetClient(c.Id).OutstandingDebt >= minDebt;
                    if (!string.IsNullOrWhiteSpace(fv))
                    {
                        var valBlob = cVals.TryGetValue(c.Id, out var m) ? string.Join(" ", m.Values) : "";
                        return ZaidPersonaHelper.ContainsNormalized($"{c.FullName} {c.CompanyName} {c.Address} {c.Notes} {valBlob}", fv);
                    }
                    return true;
                }).ToList();

                cols.AddRange(["العميل", "الشركة", "الهاتف", "إجمالي العقود", "الذمة المتبقية"]);
                foreach (var cf in cFields.Take(3)) cols.Add(cf.Label);

                foreach (var c in filtered)
                {
                    var st = ledger.GetClient(c.Id);
                    var r = new List<string>
                    {
                        c.FullName,
                        string.IsNullOrWhiteSpace(c.CompanyName) ? "—" : c.CompanyName,
                        string.IsNullOrWhiteSpace(c.Phone) ? "—" : c.Phone,
                        CurrencyHelper.FormatIls(st.TotalAgreedDeals),
                        st.OutstandingDebt > 0 ? CurrencyHelper.FormatIls(st.OutstandingDebt) : "مسدد ✓"
                    };
                    cVals.TryGetValue(c.Id, out var m);
                    foreach (var cf in cFields.Take(3))
                        r.Add(m != null && m.TryGetValue(cf.Key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : "—");
                    rows.Add(r);
                }

                return new EvaluatedCustomView(def, cols, rows,
                    $"إجمالي النتائج: {filtered.Count} عميل • مجموع الذمم: {CurrencyHelper.FormatIls(filtered.Sum(c => ledger.GetClient(c.Id).OutstandingDebt))}");
            }
            case "contracts":
            {
                var contracts = await _db.Contracts.Include(c => c.Client).AsNoTracking().OrderByDescending(c => c.CreatedAt).ToListAsync();
                var payments = await _db.PaymentRecords.AsNoTracking().Where(p => p.IsConfirmed && p.Amount > 0m).ToListAsync();
                var ledger = FinancialLedgerService.Compute([], contracts, payments);
                var cVals = await GetAllCustomValuesForEntityTypeAsync("contract");

                var filtered = contracts.Where(c =>
                {
                    if (!string.IsNullOrWhiteSpace(customFieldFilterKey))
                    {
                        if (!cVals.TryGetValue(c.Id, out var m) || !m.TryGetValue(customFieldFilterKey, out var val)) return false;
                        return string.IsNullOrWhiteSpace(fv) || ZaidPersonaHelper.ContainsNormalized(val, fv);
                    }
                    if (ff.Equals("status", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(fv))
                        return c.Status.ToString().Equals(fv, StringComparison.OrdinalIgnoreCase) || ZaidPersonaHelper.ContainsNormalized(c.Status.ToArabic(), fv);
                    if (ff.Equals("min_amount", StringComparison.OrdinalIgnoreCase) && decimal.TryParse(fv, out var minAmt))
                        return c.EffectiveTotalAmount >= minAmt;
                    if (!string.IsNullOrWhiteSpace(fv))
                        return ZaidPersonaHelper.ContainsNormalized($"{c.Title} {c.ContractNumber} {c.ProjectScope} {c.Client?.FullName}", fv);
                    return true;
                }).ToList();

                cols.AddRange(["رقم العقد", "المشروع", "العميل", "الحالة", "القيمة", "المتبقي", "التسليم"]);
                foreach (var c in filtered)
                {
                    var ce = ledger.GetContract(c.Id);
                    rows.Add([
                        c.ContractNumber,
                        c.Title,
                        c.Client?.FullName ?? "—",
                        c.Status.ToArabic(),
                        CurrencyHelper.FormatIls(c.EffectiveTotalAmount),
                        CurrencyHelper.FormatIls(ce.RemainingBalance),
                        c.DeliveryDeadline.ToString("yyyy-MM-dd")
                    ]);
                }

                return new EvaluatedCustomView(def, cols, rows,
                    $"إجمالي العقود: {filtered.Count} • القيمة الإجمالية: {CurrencyHelper.FormatIls(filtered.Sum(c => c.EffectiveTotalAmount))}");
            }
            case "tasks":
            {
                var tasks = await _db.TaskItems.Include(t => t.AssignedToUser).Include(t => t.Contract).AsNoTracking().OrderBy(t => t.Deadline).ToListAsync();
                var filtered = tasks.Where(t =>
                {
                    if (ff.Equals("overdue", StringComparison.OrdinalIgnoreCase))
                        return t.Status != TaskItemStatus.Completed && t.Deadline.Date < DateTime.Today;
                    if (ff.Equals("status", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(fv))
                        return t.Status.ToString().Equals(fv, StringComparison.OrdinalIgnoreCase) || ZaidPersonaHelper.ContainsNormalized(t.Status.ToArabic(), fv);
                    if (ff.Equals("role", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(fv))
                        return t.AssignedToUser != null && MemberMatchesRoleFilter(t.AssignedToUser, fv);
                    if (!string.IsNullOrWhiteSpace(fv))
                        return ZaidPersonaHelper.ContainsNormalized($"{t.Title} {t.Description} {t.AssignedToUser?.FullName} {t.Contract?.Title}", fv);
                    return true;
                }).ToList();

                cols.AddRange(["المهمة", "المسؤول", "المنصب", "العقد", "الحالة", "الأولوية", "الموعد"]);
                foreach (var t in filtered)
                {
                    rows.Add([
                        t.Title,
                        t.AssignedToUser?.FullName ?? "—",
                        t.AssignedToUser?.DisplayRoleTitle ?? "—",
                        t.Contract?.Title ?? "مهمة داخلية",
                        t.Status.ToArabic(),
                        t.Priority.ToArabic(),
                        t.Deadline.ToString("yyyy-MM-dd")
                    ]);
                }

                return new EvaluatedCustomView(def, cols, rows, $"إجمالي المهام المعروضة: {filtered.Count} مهمة");
            }
            case "team_members":
            {
                var members = await _db.TeamMembers.AsNoTracking().OrderBy(m => m.FullName).ToListAsync();
                var openTasks = await _db.TaskItems.AsNoTracking().Where(t => t.Status != TaskItemStatus.Completed).ToListAsync();
                var wlMap = AgencyOperationsHelper.ComputeMemberWorkloads(members, openTasks).ToDictionary(w => w.MemberId);

                var filtered = members.Where(m =>
                {
                    if (ff.Equals("role", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(fv))
                        return MemberMatchesRoleFilter(m, fv);
                    if (!string.IsNullOrWhiteSpace(fv))
                        return ZaidPersonaHelper.ContainsNormalized($"{m.FullName} {m.DisplayRoleTitle} {m.CustomRoleKey} {m.Phone}", fv);
                    return true;
                }).ToList();

                cols.AddRange(["الاسم", "المنصب الوظيفي", "الحالة", "الراتب الشهري", "ضغط العمل", "الهاتف"]);
                foreach (var m in filtered)
                {
                    var load = wlMap.TryGetValue(m.Id, out var w) ? $"{w.LoadPercent}%" : "0%";
                    rows.Add([
                        m.FullName,
                        m.DisplayRoleTitle,
                        m.IsActive ? "نشط" : "معطل",
                        CurrencyHelper.FormatIls(m.MonthlyRateOrSalary),
                        load,
                        string.IsNullOrWhiteSpace(m.Phone) ? "—" : m.Phone
                    ]);
                }

                return new EvaluatedCustomView(def, cols, rows,
                    $"إجمالي الكوادر: {filtered.Count} • مجموع الرواتب: {CurrencyHelper.FormatIls(filtered.Sum(m => m.MonthlyRateOrSalary))}");
            }
            case "checks":
            {
                var checks = await _db.BankChecks.Include(c => c.Client).AsNoTracking().OrderBy(c => c.DueDate).ToListAsync();
                var filtered = checks.Where(ch =>
                {
                    if (ff.Equals("status", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(fv))
                        return ch.Status.ToString().Equals(fv, StringComparison.OrdinalIgnoreCase) || ZaidPersonaHelper.ContainsNormalized(ch.Status.ToArabic(), fv);
                    if (!string.IsNullOrWhiteSpace(fv))
                        return ZaidPersonaHelper.ContainsNormalized($"{ch.CheckNumber} {ch.BankName} {ch.Client?.FullName} {ch.DrawerName}", fv);
                    return true;
                }).ToList();

                cols.AddRange(["رقم الشيك", "العميل", "البنك", "المبلغ", "الاستحقاق", "الحالة"]);
                foreach (var ch in filtered)
                {
                    rows.Add([
                        $"#{ch.CheckNumber}",
                        ch.Client?.FullName ?? "—",
                        ch.BankName,
                        CurrencyHelper.FormatIls(ch.Amount),
                        ch.DueDate.ToString("yyyy-MM-dd"),
                        ch.Status.ToArabic()
                    ]);
                }

                return new EvaluatedCustomView(def, cols, rows,
                    $"إجمالي الشيكات: {filtered.Count} • القيمة: {CurrencyHelper.FormatIls(filtered.Sum(ch => ch.Amount))}");
            }
            default:
                return new EvaluatedCustomView(def, [], [], "لا توجد بيانات.");
        }
    }

    // =========================================================================
    // 5. Dynamic UI Overrides (تخصيص مسميات التبويبات وشعارات وتنبيهات الواجهة)
    // =========================================================================

    public async Task<List<UiOverrideDefinition>> GetUiOverridesAsync(bool includeDisabled = false)
    {
        var rows = await _db.AgencyCustomExtensions
            .AsNoTracking()
            .Where(e => e.ExtensionType == DynamicExtensionTypes.UiOverride && (includeDisabled || e.IsEnabled))
            .OrderBy(e => e.UpdatedAtUtc)
            .ToListAsync();

        var list = new List<UiOverrideDefinition>(rows.Count);
        foreach (var row in rows)
        {
            var parsed = ParseUiOverride(row);
            if (parsed != null) list.Add(parsed);
        }
        return list;
    }

    public async Task<UiOverrideDefinition> UpsertUiOverrideAsync(
        UiOverrideDefinition input,
        string actor = "ZaidAi",
        string reason = "")
    {
        ArgumentNullException.ThrowIfNull(input);
        var targetKind = (input.TargetKind ?? "tab_label").Trim().ToLowerInvariant();
        if (targetKind is not ("tab_label" or "dashboard_banner" or "invoice_footer" or "brand_slogan"))
            targetKind = "tab_label";

        var targetKey = SanitizeShortText(string.IsNullOrWhiteSpace(input.TargetKey) ? input.Key : input.TargetKey, 64);
        var val = SanitizeShortText(input.Value, 240);
        if (string.IsNullOrWhiteSpace(val))
            throw new ArgumentException("القيمة الجديدة للتخصيص مطلوبة.");

        var key = SanitizeKey(string.IsNullOrWhiteSpace(input.Key) ? $"{targetKind}_{targetKey}" : input.Key, "ui");
        var sanitized = new UiOverrideDefinition
        {
            Key = key,
            TargetKind = targetKind,
            TargetKey = targetKey,
            Value = val,
            AccentHex = SanitizeHexColor(input.AccentHex, "#2563EB"),
            IsEnabled = input.IsEnabled
        };

        await UpsertExtensionWithRevisionAsync(
            DynamicExtensionTypes.UiOverride,
            sanitized.Key,
            $"تخصيص واجهة: {sanitized.TargetKey} → {sanitized.Value}",
            JsonSerializer.Serialize(sanitized, JsonOpts),
            sanitized.IsEnabled,
            actor,
            string.IsNullOrWhiteSpace(reason) ? $"تعديل واجهة حي ({targetKind})" : reason);

        _notifier?.NotifyChanged();
        return sanitized;
    }

    public static string ResolveTabLabel(string tabKey, string defaultLabel, IReadOnlyList<UiOverrideDefinition>? overrides)
    {
        if (overrides == null || overrides.Count == 0) return defaultLabel;
        var hit = overrides.LastOrDefault(o =>
            o.IsEnabled &&
            o.TargetKind.Equals("tab_label", StringComparison.OrdinalIgnoreCase) &&
            o.TargetKey.Equals(tabKey, StringComparison.OrdinalIgnoreCase));
        return hit != null && !string.IsNullOrWhiteSpace(hit.Value) ? hit.Value : defaultLabel;
    }

    // =========================================================================
    // 6. Automation Rules (قواعد الأتمتة التلقائية If X → Do Y)
    // =========================================================================

    public async Task<List<AutomationRuleDefinition>> GetAutomationRulesAsync(bool includeDisabled = false)
    {
        var rows = await _db.AgencyCustomExtensions
            .AsNoTracking()
            .Where(e => e.ExtensionType == DynamicExtensionTypes.AutomationRule && (includeDisabled || e.IsEnabled))
            .OrderBy(e => e.CreatedAtUtc)
            .ToListAsync();

        var list = new List<AutomationRuleDefinition>(rows.Count);
        foreach (var row in rows)
        {
            var parsed = ParseAutomationRule(row);
            if (parsed != null) list.Add(parsed);
        }
        return list;
    }

    public async Task<AutomationRuleDefinition> UpsertAutomationRuleAsync(
        AutomationRuleDefinition input,
        string actor = "ZaidAi",
        string reason = "")
    {
        ArgumentNullException.ThrowIfNull(input);
        var title = SanitizeShortText(input.Title, 100);
        if (string.IsNullOrWhiteSpace(title))
            throw new ArgumentException("عنوان قاعدة الأتمتة مطلوب.");

        var trigger = (input.TriggerEvent ?? "contract_created").Trim().ToLowerInvariant();
        if (trigger is not ("contract_created" or "contract_activated" or "client_created" or "task_completed" or "payment_recorded" or "check_bounced"))
            trigger = "contract_created";

        var sanitizedActions = (input.Actions ?? [])
            .Take(10)
            .Select(a => new AutomationActionStep
            {
                ActionType = (a.ActionType ?? "create_task").Trim().ToLowerInvariant() is var t &&
                             t is "create_task" or "notify_admin" or "save_memory" or "append_note" ? t : "create_task",
                TitleTemplate = SanitizeShortText(a.TitleTemplate, 120),
                BodyTemplate = SanitizeShortText(a.BodyTemplate, 300),
                TargetRoleKey = SanitizeShortText(a.TargetRoleKey, 64),
                EstimatedHours = Math.Clamp(a.EstimatedHours <= 0 ? 6 : a.EstimatedHours, 1, 200),
                DeadlineDays = Math.Clamp(a.DeadlineDays <= 0 ? 5 : a.DeadlineDays, 1, 180),
                Priority = string.IsNullOrWhiteSpace(a.Priority) ? "Medium" : a.Priority.Trim()
            })
            .Where(a => !string.IsNullOrWhiteSpace(a.TitleTemplate) || !string.IsNullOrWhiteSpace(a.BodyTemplate))
            .ToList();

        if (sanitizedActions.Count == 0)
            throw new ArgumentException("يجب أن تحتوي قاعدة الأتمتة على خطوة تنفيذية واحدة على الأقل.");

        var sanitized = new AutomationRuleDefinition
        {
            Key = SanitizeKey(string.IsNullOrWhiteSpace(input.Key) ? title : input.Key, "auto"),
            Title = title,
            Description = SanitizeShortText(input.Description, 240),
            TriggerEvent = trigger,
            MinAmount = input.MinAmount.HasValue && input.MinAmount.Value > 0m ? Math.Round(input.MinAmount.Value, 2) : null,
            KeywordContains = SanitizeShortText(input.KeywordContains, 80),
            RoleKey = SanitizeShortText(input.RoleKey, 64),
            Actions = sanitizedActions,
            TriggerCount = input.TriggerCount,
            LastTriggeredUtc = input.LastTriggeredUtc,
            IsEnabled = input.IsEnabled
        };

        await UpsertExtensionWithRevisionAsync(
            DynamicExtensionTypes.AutomationRule,
            sanitized.Key,
            sanitized.Title,
            JsonSerializer.Serialize(sanitized, JsonOpts),
            sanitized.IsEnabled,
            actor,
            string.IsNullOrWhiteSpace(reason) ? $"إضافة/تحديث قاعدة أتمتة: {sanitized.Title}" : reason);

        _notifier?.NotifyChanged();
        return sanitized;
    }

    // =========================================================================
    // 7. Generic Management, Evolution Audit & 1-Click Rollback
    // =========================================================================

    public async Task<List<AgencyCustomExtension>> GetAllExtensionsAsync() =>
        await _db.AgencyCustomExtensions
            .AsNoTracking()
            .OrderByDescending(e => e.UpdatedAtUtc)
            .ToListAsync();

    public async Task<List<AgencyExtensionRevision>> GetRecentRevisionsAsync(int limit = 40) =>
        await _db.AgencyExtensionRevisions
            .AsNoTracking()
            .OrderByDescending(r => r.CreatedAtUtc)
            .Take(Math.Clamp(limit, 1, 100))
            .ToListAsync();

    public async Task<AgencyCustomExtension?> ToggleExtensionAsync(Guid id, bool? targetState = null, string actor = "Admin")
    {
        var ext = await _db.AgencyCustomExtensions.FirstOrDefaultAsync(e => e.Id == id);
        if (ext == null) return null;

        var prevEnabled = ext.IsEnabled;
        ext.IsEnabled = targetState ?? !ext.IsEnabled;
        ext.UpdatedAtUtc = DateTime.UtcNow;

        _db.AgencyExtensionRevisions.Add(new AgencyExtensionRevision
        {
            ExtensionType = ext.ExtensionType,
            Key = ext.Key,
            Action = "toggle",
            PreviousTitle = ext.DisplayTitle,
            PreviousPayloadJson = ext.PayloadJson,
            PreviousIsEnabled = prevEnabled,
            NewTitle = ext.DisplayTitle,
            NewPayloadJson = ext.PayloadJson,
            NewIsEnabled = ext.IsEnabled,
            Actor = actor,
            Reason = ext.IsEnabled ? "تفعيل إضافة ديناميكية" : "تعطيل إضافة ديناميكية",
            CreatedAtUtc = DateTime.UtcNow
        });

        await _db.SaveChangesAsync();
        _auditSvc?.LogEvent("DynamicExtensionToggle", actor, RoleType.Admin, $"{ext.ExtensionType}:{ext.Key} -> Enabled={ext.IsEnabled}", "Info");
        _notifier?.NotifyChanged();
        return ext;
    }

    public async Task<bool> DeleteExtensionAsync(Guid id, string actor = "Admin", string reason = "حذف إضافة ديناميكية")
    {
        var ext = await _db.AgencyCustomExtensions.FirstOrDefaultAsync(e => e.Id == id);
        if (ext == null) return false;

        _db.AgencyExtensionRevisions.Add(new AgencyExtensionRevision
        {
            ExtensionType = ext.ExtensionType,
            Key = ext.Key,
            Action = "delete",
            PreviousTitle = ext.DisplayTitle,
            PreviousPayloadJson = ext.PayloadJson,
            PreviousIsEnabled = ext.IsEnabled,
            NewTitle = string.Empty,
            NewPayloadJson = null,
            NewIsEnabled = null,
            Actor = actor,
            Reason = reason,
            CreatedAtUtc = DateTime.UtcNow
        });

        _db.AgencyCustomExtensions.Remove(ext);
        await _db.SaveChangesAsync();
        _auditSvc?.LogEvent("DynamicExtensionDelete", actor, RoleType.Admin, $"Deleted {ext.ExtensionType}:{ext.Key}", "Warning");
        _notifier?.NotifyChanged();
        return true;
    }

    public async Task<(bool Ok, string Message)> RollbackRevisionAsync(Guid revisionId, string actor = "Admin")
    {
        var rev = await _db.AgencyExtensionRevisions.AsNoTracking().FirstOrDefaultAsync(r => r.Id == revisionId);
        if (rev == null) return (false, "لم أجد التعديل المطلوب للتراجع عنه.");

        var current = await _db.AgencyCustomExtensions
            .FirstOrDefaultAsync(e => e.ExtensionType == rev.ExtensionType && e.Key == rev.Key);

        string outcome;
        if (rev.PreviousPayloadJson == null)
        {
            // كانت عملية إنشاء جديدة -> التراجع يعني إزالتها
            if (current != null) _db.AgencyCustomExtensions.Remove(current);
            outcome = $"تم التراجع وحذف «{rev.NewTitle}» ({rev.ExtensionType}) بنجاح.";
        }
        else
        {
            // كانت عملية تعديل أو تعطيل أو حذف -> استعادة النسخة السابقة بالضبط
            if (current == null)
            {
                _db.AgencyCustomExtensions.Add(new AgencyCustomExtension
                {
                    ExtensionType = rev.ExtensionType,
                    Key = rev.Key,
                    DisplayTitle = rev.PreviousTitle,
                    PayloadJson = rev.PreviousPayloadJson,
                    IsEnabled = rev.PreviousIsEnabled ?? true,
                    CreatedAtUtc = DateTime.UtcNow,
                    UpdatedAtUtc = DateTime.UtcNow
                });
            }
            else
            {
                current.DisplayTitle = rev.PreviousTitle;
                current.PayloadJson = rev.PreviousPayloadJson;
                current.IsEnabled = rev.PreviousIsEnabled ?? true;
                current.UpdatedAtUtc = DateTime.UtcNow;
            }
            outcome = $"تمت استعادة النسخة السابقة من «{rev.PreviousTitle}» ({rev.ExtensionType}) بنجاح.";
        }

        _db.AgencyExtensionRevisions.Add(new AgencyExtensionRevision
        {
            ExtensionType = rev.ExtensionType,
            Key = rev.Key,
            Action = "rollback",
            PreviousTitle = current?.DisplayTitle ?? string.Empty,
            PreviousPayloadJson = current?.PayloadJson,
            PreviousIsEnabled = current?.IsEnabled,
            NewTitle = rev.PreviousTitle,
            NewPayloadJson = rev.PreviousPayloadJson,
            NewIsEnabled = rev.PreviousIsEnabled,
            Actor = actor,
            Reason = $"تراجع عن تعديل ({rev.Action})",
            CreatedAtUtc = DateTime.UtcNow
        });

        await _db.SaveChangesAsync();
        _auditSvc?.LogEvent("DynamicExtensionRollback", actor, RoleType.Admin, $"{rev.ExtensionType}:{rev.Key} <- rev {rev.Id}", "Warning");
        _notifier?.NotifyChanged();
        return (true, outcome);
    }

    private async Task UpsertExtensionWithRevisionAsync(
        string extensionType,
        string key,
        string displayTitle,
        string payloadJson,
        bool isEnabled,
        string actor,
        string reason)
    {
        var existing = await _db.AgencyCustomExtensions
            .FirstOrDefaultAsync(e => e.ExtensionType == extensionType && e.Key == key);

        if (existing == null)
        {
            _db.AgencyCustomExtensions.Add(new AgencyCustomExtension
            {
                ExtensionType = extensionType,
                Key = key,
                DisplayTitle = displayTitle,
                PayloadJson = payloadJson,
                IsEnabled = isEnabled,
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow
            });

            _db.AgencyExtensionRevisions.Add(new AgencyExtensionRevision
            {
                ExtensionType = extensionType,
                Key = key,
                Action = "create",
                PreviousTitle = string.Empty,
                PreviousPayloadJson = null,
                PreviousIsEnabled = null,
                NewTitle = displayTitle,
                NewPayloadJson = payloadJson,
                NewIsEnabled = isEnabled,
                Actor = actor,
                Reason = reason,
                CreatedAtUtc = DateTime.UtcNow
            });
        }
        else
        {
            _db.AgencyExtensionRevisions.Add(new AgencyExtensionRevision
            {
                ExtensionType = extensionType,
                Key = key,
                Action = "update",
                PreviousTitle = existing.DisplayTitle,
                PreviousPayloadJson = existing.PayloadJson,
                PreviousIsEnabled = existing.IsEnabled,
                NewTitle = displayTitle,
                NewPayloadJson = payloadJson,
                NewIsEnabled = isEnabled,
                Actor = actor,
                Reason = reason,
                CreatedAtUtc = DateTime.UtcNow
            });

            existing.DisplayTitle = displayTitle;
            existing.PayloadJson = payloadJson;
            existing.IsEnabled = isEnabled;
            existing.UpdatedAtUtc = DateTime.UtcNow;
        }

        await _db.SaveChangesAsync();
        _auditSvc?.LogEvent("DynamicExtensionUpsert", actor, RoleType.Admin, $"{extensionType}:{key} ({displayTitle})", "Info");
    }

    // =========================================================================
    // Parsers & Helpers
    // =========================================================================

    private static bool MemberMatchesRoleFilter(TeamMember m, string filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return true;
        if (!string.IsNullOrWhiteSpace(m.CustomRoleKey) && m.CustomRoleKey.Equals(filter, StringComparison.OrdinalIgnoreCase)) return true;
        if (ZaidPersonaHelper.ContainsNormalized(m.CustomRoleTitle, filter)) return true;
        if (m.Role.ToString().Equals(filter, StringComparison.OrdinalIgnoreCase)) return true;
        return ZaidPersonaHelper.ContainsNormalized(m.Role.ToArabic(), filter);
    }

    public static CustomRoleDefinition? ParseCustomRole(AgencyCustomExtension row)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize<CustomRoleDefinition>(row.PayloadJson, JsonOpts);
            if (parsed == null) return null;
            parsed.Key = string.IsNullOrWhiteSpace(parsed.Key) ? row.Key : parsed.Key;
            parsed.TitleAr = string.IsNullOrWhiteSpace(parsed.TitleAr) ? row.DisplayTitle : parsed.TitleAr;
            parsed.ColorHex = SanitizeHexColor(parsed.ColorHex, "#0F766E");
            parsed.Icon = SanitizeIcon(parsed.Icon, "✦");
            parsed.IsBuiltIn = false;
            parsed.IsEnabled = row.IsEnabled;
            return parsed;
        }
        catch { return null; }
    }

    public static CustomFieldDefinition? ParseCustomField(AgencyCustomExtension row)
    {
        try
        {
            if (row.ExtensionType == DynamicExtensionTypes.ClientField)
            {
                return new CustomFieldDefinition
                {
                    Key = SanitizeKey(row.Key),
                    Label = string.IsNullOrWhiteSpace(row.DisplayTitle) ? row.Key : row.DisplayTitle,
                    EntityType = "client",
                    FieldType = "text",
                    ShowInCard = true,
                    IsEnabled = row.IsEnabled
                };
            }

            var parsed = JsonSerializer.Deserialize<CustomFieldDefinition>(row.PayloadJson, JsonOpts);
            if (parsed == null) return null;
            parsed.Key = string.IsNullOrWhiteSpace(parsed.Key) ? SanitizeKey(row.Key) : parsed.Key;
            parsed.Label = string.IsNullOrWhiteSpace(parsed.Label) ? row.DisplayTitle : parsed.Label;
            parsed.EntityType = NormalizeEntityType(parsed.EntityType);
            parsed.IsEnabled = row.IsEnabled;
            return parsed;
        }
        catch { return null; }
    }

    public static DashboardWidgetDefinition? ParseDashboardWidget(AgencyCustomExtension row)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize<DashboardWidgetDefinition>(row.PayloadJson, JsonOpts);
            if (parsed == null) return null;
            parsed.Key = string.IsNullOrWhiteSpace(parsed.Key) ? row.Key : parsed.Key;
            parsed.Title = string.IsNullOrWhiteSpace(parsed.Title) ? row.DisplayTitle : parsed.Title;
            parsed.AccentHex = SanitizeHexColor(parsed.AccentHex, "#2563EB");
            parsed.Icon = SanitizeIcon(parsed.Icon, "📊");
            parsed.IsEnabled = row.IsEnabled;
            return parsed;
        }
        catch { return null; }
    }

    public static CustomViewDefinition? ParseCustomView(AgencyCustomExtension row)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize<CustomViewDefinition>(row.PayloadJson, JsonOpts);
            if (parsed == null) return null;
            parsed.Key = string.IsNullOrWhiteSpace(parsed.Key) ? row.Key : parsed.Key;
            parsed.Title = string.IsNullOrWhiteSpace(parsed.Title) ? row.DisplayTitle : parsed.Title;
            parsed.AccentHex = SanitizeHexColor(parsed.AccentHex, "#2563EB");
            parsed.Icon = SanitizeIcon(parsed.Icon, "🧩");
            parsed.EntityType = NormalizeViewEntityType(parsed.EntityType);
            parsed.IsEnabled = row.IsEnabled;
            return parsed;
        }
        catch { return null; }
    }

    public static AutomationRuleDefinition? ParseAutomationRule(AgencyCustomExtension row)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize<AutomationRuleDefinition>(row.PayloadJson, JsonOpts);
            if (parsed == null) return null;
            parsed.Key = string.IsNullOrWhiteSpace(parsed.Key) ? row.Key : parsed.Key;
            parsed.Title = string.IsNullOrWhiteSpace(parsed.Title) ? row.DisplayTitle : parsed.Title;
            parsed.IsEnabled = row.IsEnabled;
            return parsed;
        }
        catch { return null; }
    }

    public static UiOverrideDefinition? ParseUiOverride(AgencyCustomExtension row)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize<UiOverrideDefinition>(row.PayloadJson, JsonOpts);
            if (parsed == null) return null;
            parsed.Key = string.IsNullOrWhiteSpace(parsed.Key) ? row.Key : parsed.Key;
            parsed.AccentHex = SanitizeHexColor(parsed.AccentHex, "#2563EB");
            parsed.IsEnabled = row.IsEnabled;
            return parsed;
        }
        catch { return null; }
    }

    public static string TranslateEntityTypeArabic(string entityType) => NormalizeEntityType(entityType) switch
    {
        "client" => "العملاء",
        "contract" => "العقود",
        "task" => "المهام",
        "team_member" => "فريق العمل",
        "check" => "الشيكات",
        _ => "عام"
    };

    public static string TranslateExtensionTypeArabic(string extType) => extType switch
    {
        DynamicExtensionTypes.CustomRole => "منصب وظيفي ديناميكي",
        DynamicExtensionTypes.CustomField or DynamicExtensionTypes.ClientField => "حقل مخصص حي",
        DynamicExtensionTypes.DashboardWidget => "بطاقة KPI حية",
        DynamicExtensionTypes.CustomView => "شاشة/تبويب مخصص",
        DynamicExtensionTypes.AutomationRule => "قاعدة أتمتة تلقائية",
        DynamicExtensionTypes.UiOverride => "تخصيص واجهة ومسميات",
        DynamicExtensionTypes.ThemePreset => "ثيم ومظهر مخصص",
        DynamicExtensionTypes.WorkflowMacro => "ماكرو سير عمل",
        _ => "قاعدة عمل مخصصة"
    };
}
