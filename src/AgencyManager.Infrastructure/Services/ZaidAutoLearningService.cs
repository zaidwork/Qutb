using System.Text.RegularExpressions;
using AgencyManager.Core.Entities;
using AgencyManager.Infrastructure.Data;

namespace AgencyManager.Infrastructure.Services;

public sealed record AutoLearnedFact(string Category, string Key, string Content, int Importance);

/// <summary>
/// محرك التعلم التلقائي المستمر لزيد (Autonomous Auto-Learning):
/// يلتقط تلقائياً قواعد العمل، التفضيلات، سياسات التسعير، والتصحيحات من كلام المدير الطبيعي
/// بدون الحاجة لأن يكتب "احفظ بذاكرتك" في كل مرة، ويخزّنها بأمان في ZaidMemoryItems.
/// </summary>
public static class ZaidAutoLearningService
{
    private static readonly (Regex Pattern, string Category, int Importance, string KeyPrefix)[] Triggers =
    [
        (new Regex(@"(?:من اليوم وطالع|دايماً|دائما|خلي بالك|تذكر ان|تذكّر أن|تذكر انه|احفظ ان|احفظ انه|قاعدة شغل|قاعده شغل|سياستنا|اعتمد دايماً|اعتمد دائما)\s*[:\-،]?\s*(.+)", RegexOptions.IgnoreCase | RegexOptions.Compiled), "workflow", 4, "rule"),
        (new Regex(@"(?:لا يا زيد|غلط يا زيد|الصح ان|الصح انه|تعديل مهم|انتبه ان|انتبه انه)\s*[:\-،]?\s*(.+)", RegexOptions.IgnoreCase | RegexOptions.Compiled), "correction", 5, "fix"),
        (new Regex(@"(?:بفضل ان|بحب ان|اسلوبي|أسلوبي|تفضيلي|لا تحكي|ممنوع تحكي|احكي معي)\s*[:\-،]?\s*(.+)", RegexOptions.IgnoreCase | RegexOptions.Compiled), "preference", 4, "pref"),
        (new Regex(@"(?:سعرنا|تسعيرتنا|الحد الادنى|الحد الأدنى|عمولتنا|خصمنا)\s+(.+)", RegexOptions.IgnoreCase | RegexOptions.Compiled), "workflow", 4, "pricing")
    ];

    public static List<AutoLearnedFact> ExtractLearnableFacts(string? userPrompt)
    {
        if (string.IsNullOrWhiteSpace(userPrompt)) return [];
        var clean = userPrompt.Trim();
        if (clean.Length < 12 || clean.Length > 1500) return [];

        // تجاهل الأسئلة البحتة التي تنتهي بعلامة استفهام ولا تحمل توجيهاً
        if ((clean.EndsWith('?') || clean.EndsWith('؟')) &&
            !clean.Contains("تذكر", StringComparison.Ordinal) &&
            !clean.Contains("احفظ", StringComparison.Ordinal) &&
            !clean.Contains("من اليوم", StringComparison.Ordinal))
        {
            return [];
        }

        var results = new List<AutoLearnedFact>();
        var seenContent = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var line in clean.Split(['\n', '؛'], StringSplitOptions.RemoveEmptyEntries))
        {
            var segment = line.Trim();
            if (segment.Length < 10) continue;

            foreach (var (pattern, category, importance, prefix) in Triggers)
            {
                var m = pattern.Match(segment);
                if (!m.Success) continue;

                var extracted = m.Groups[1].Value.Trim().TrimEnd('.', '!', '،');
                if (extracted.Length < 8) continue;
                if (extracted.Length > 260) extracted = extracted[..260].TrimEnd() + "...";

                // عدم حفظ أي نص يحتوي على كلمات مرور أو PIN أو مفاتيح سرية
                if (ContainsSensitiveSecretPattern(extracted)) continue;

                var norm = ZaidPersonaHelper.NormalizeArabic(extracted);
                if (!seenContent.Add(norm)) continue;

                var keyWords = string.Join("_",
                    norm.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(4));
                var key = AgencyDynamicExtensionService.SanitizeKey($"{prefix}_{keyWords}", prefix);
                results.Add(new AutoLearnedFact(category, key, extracted, importance));
                break;
            }
        }

        return results.Take(3).ToList();
    }

    public static async Task<List<ZaidMemoryItem>> LearnFromUserMessageAsync(AppDbContext db, string? userPrompt)
    {
        var facts = ExtractLearnableFacts(userPrompt);
        if (facts.Count == 0) return [];

        var svc = new ZaidMemoryService(db);
        var saved = new List<ZaidMemoryItem>(facts.Count);
        foreach (var fact in facts)
        {
            var item = await svc.SaveMemoryAsync(fact.Category, fact.Key, fact.Content, fact.Importance);
            saved.Add(item);
        }
        return saved;
    }

    private static bool ContainsSensitiveSecretPattern(string text)
    {
        var lower = text.ToLowerInvariant();
        return lower.Contains("password") || lower.Contains("كلمة السر") || lower.Contains("كلمة المرور") ||
               lower.Contains("api_key") || lower.Contains("sk-") || lower.Contains("pin") ||
               lower.Contains("رمز الدخول") || lower.Contains("secret");
    }
}
