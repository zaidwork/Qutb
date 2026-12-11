using System.Globalization;
using System.Text;
using System.Text.Json;
using AgencyManager.Core.Common;
using AgencyManager.Core.Entities;
using AgencyManager.Core.Enums;
using AgencyManager.Core.Interfaces;
using AgencyManager.Core.Models;
using AgencyManager.Core.Services;
using AgencyManager.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace AgencyManager.Infrastructure.Services;

public static class ZaidToolCatalog
{
    public static readonly HashSet<string> SensitiveTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "delete_client",
        "delete_contract",
        "delete_task",
        "delete_check",
        "delete_expense",
        "delete_subscription",
        "delete_lead",
        "delete_memory",
        "clear_bank_check",
        "bounce_bank_check"
    };

    public static bool IsSensitiveInvocation(string toolName, JsonElement args)
    {
        if (SensitiveTools.Contains(toolName)) return true;

        var fn = toolName.ToLowerInvariant();
        var action = ZaidJsonHelper.GetStr(args, "action").ToLowerInvariant();

        if (action == "delete") return true;
        if (fn == "manage_team_member")
        {
            var hasPin = !string.IsNullOrWhiteSpace(ZaidJsonHelper.GetStr(args, "pin"));
            var wantsAdmin = ZaidJsonHelper.GetStr(args, "role").Equals("Admin", StringComparison.OrdinalIgnoreCase) ||
                             ZaidJsonHelper.GetBool(args, false, "full_permissions", "is_co_admin");
            if (action == "set_pin" || hasPin || action == "toggle_active" || (action is "add" or "update" && wantsAdmin))
            {
                return true;
            }
        }
        if (fn == "check_system_updates")
        {
            var reqRepo = ZaidJsonHelper.GetStr(args, "repo", "repository");
            if (!string.IsNullOrWhiteSpace(reqRepo) &&
                (!GitHubAutoUpdateService.TryParseOwnerRepo(reqRepo, out var o, out var r) ||
                 !GitHubAutoUpdateService.IsAllowedRepository(o, r)))
            {
                return true;
            }
        }
        if (fn is "manage_check" &&
            (action is "clear" or "bounce" or "delete" or "revert" or "in_vault" or "return_to_vault" or "un_clear" or "set_status" ||
             (action == "update" && !string.IsNullOrWhiteSpace(ZaidJsonHelper.GetStr(args, "status")))))
        {
            return true;
        }
        if (fn is "manage_contract" or "update_contract_status")
        {
            if (action == "delete") return true;
            var status = ZaidJsonHelper.GetStr(args, "status").Trim().ToLowerInvariant();
            return (action == "update_status" || fn == "update_contract_status") &&
                   status is "cancelled" or "completed" or "ملغي" or "ملغى" or "مكتمل" or "مسلم";
        }
        if (fn == "manage_cloud_portal" && action is "provision_account" or "update_profile" or "toggle_account" or "reset_password" or "review_advance" or "send_chat_message")
        {
            return true;
        }
        if (fn == "manage_system_settings" && action is "create_backup" or "update_settings")
        {
            return true;
        }
        if (fn == "evolve_system" && action is "delete_extension" or "rollback_revision")
        {
            return true;
        }
        if (fn == "manage_automation_rule" && action == "delete")
        {
            return true;
        }
        return false;
    }

    /// <summary>
    /// [SEC-07] عند قدوم الطلب من مصدر غير موثوق (مثل صورة فاتورة/شيك أو لقطة شاشة من عميل)،
    /// تُوجَّه عمليات الكتابة المالية وتعديل الذاكرة/النظام إلزامياً عبر بطاقة تأكيد لمنع Indirect Prompt Injection.
    /// </summary>
    public static bool IsUntrustedSourceWriteInvocation(string toolName, JsonElement args)
    {
        var fn = (toolName ?? string.Empty).Trim().ToLowerInvariant();
        var action = ZaidJsonHelper.GetStr(args, "action").Trim().ToLowerInvariant();
        if (action is "list" or "get" or "search" or "read" or "overview" or "list_evolutions")
        {
            return false;
        }

        return fn is
            "manage_payment" or "add_payment" or "record_payment" or
            "manage_expense" or "add_expense" or
            "manage_check" or "add_check" or
            "manage_subscription" or "add_subscription" or
            "manage_contract" or "add_contract" or "create_contract" or
            "manage_contract_templates" or
            "save_memory" or "manage_memory" or
            "evolve_system" or "manage_automation_rule" or
            "manage_team_member" or "manage_cloud_portal" or "manage_system_settings";
    }

    public static List<object> GetToolDefinitions() =>
    [
        Fn("get_agency_overview", "ملخص شامل وفوري لأرقام الوكالة والعملاء والعقود والمهام والشيكات والمالية والاشتراكات وضغط العمل للفريق.", new { }, []),
        Fn("inspect_system_blueprint", "فحص ذاتي شامل لزيد وبنية المنظومة الحية: الشاشات، قواعد المحاسبة، الإحصاءات، كافة المناصب والحقول والكروت والشاشات وقواعد الأتمتة التي تم تطويرها وسجل التعديلات.", new { }, []),
        Fn("evolve_system", "محرك التطوير الحي للنظام (المستوى A — ينعكس فوراً على الشاشات بدون إعادة تشغيل): إنشاء/تعديل منصب وظيفي جديد (upsert_role)، حقل مخصص يظهر ع الفورم والبطاقات (upsert_field)، تعبئة قيم الحقول المخصصة (set_custom_values)، بطاقة KPI حية باللوحة الرئيسية (upsert_widget)، شاشة/تبويب جانبي مخصص (upsert_view)، تعديل مسميات وشعارات الواجهة (upsert_ui_override)، تفعيل/تعطيل (toggle_extension)، حذف أو تراجع فوري ببطاقة تأكيد (delete_extension, rollback_revision)، أو عرض التطويرات (list_evolutions).", new
        {
            action = Prop("string", "upsert_role, upsert_field, set_custom_values, upsert_widget, upsert_view, upsert_ui_override, toggle_extension, delete_extension, rollback_revision, list_evolutions"),
            key = Prop("string", "معرف فريد للإضافة أو المنصب أو الحقل"),
            title = Prop("string", "الاسم العربي الظاهر على الشاشة"),
            title_en = Prop("string", "الاسم الإنجليزي (للمناصب)"),
            description = Prop("string", "وصف مختصر"),
            color_hex = Prop("string", "لون الشارة أو البطاقة مثل #EA580C أو #0F766E"),
            icon = Prop("string", "أيقونة/إيموجي قصير مثل 📣 أو 🎯 أو 📊"),
            default_salary = Prop("number", "الراتب الشهري الافتراضي بالشيكل للمنصب الجديد"),
            base_role = Prop("string", "قالب الصلاحية الأساسي للمنصب: Developer, Designer, VideoEditor, ProjectManager"),
            department = Prop("string", "القسم التابع له المنصب"),
            entity_type = Prop("string", "نوع السجل للحقل/الشاشة: client, contract, task, team_member, check (أو clients, contracts, tasks, team_members, checks)"),
            entity_id = Prop("string", "معرف السجل عند set_custom_values"),
            entity_name = Prop("string", "اسم العميل/العقد/المهمة/الموظف عند set_custom_values"),
            field_type = Prop("string", "نوع الحقل: text, number, currency, date, url, select, boolean"),
            options = new { type = "array", description = "خيارات القائمة المنسدلة عند field_type=select" },
            placeholder = Prop("string", "نص إرشادي داخل الحقل"),
            show_in_card = Prop("boolean", "إظهار الحقل على البطاقة والجدول"),
            values = new { type = "object", description = "قاموس { field_key: value } عند set_custom_values" },
            metric_source = Prop("string", "مصدر بطاقة KPI: clients_count, active_contracts_count, active_contracts_value, outstanding_debt, collected_revenue, pending_checks_value, open_tasks_count, overdue_tasks_count, team_count, role_members_count, role_payroll_sum, custom_field_count, custom_field_sum"),
            filter_key = Prop("string", "مفتاح الفلتر للويدجت أو الشاشة (مثل status, role, overdue, min_amount, min_debt, custom_field:KEY)"),
            filter_value = Prop("string", "قيمة الفلتر"),
            unit = Prop("string", "وحدة القياس مثل ₪ أو عميل أو عضو"),
            target_kind = Prop("string", "نوع تخصيص الواجهة: tab_label, dashboard_banner, invoice_footer, brand_slogan"),
            target_key = Prop("string", "مفتاح العنصر بالواجهة مثل Dashboard, Contracts, Clients, Tasks, Finance, Checks"),
            value = Prop("string", "القيمة أو النص الجديد"),
            extension_id = Prop("string", "معرف الإضافة عند toggle أو delete"),
            revision_id = Prop("string", "معرف التعديل عند rollback_revision"),
            is_enabled = Prop("boolean", "تفعيل أو تعطيل")
        }, ["action"]),
        Fn("manage_automation_rule", "إدارة قواعد الأتمتة التلقائية (If X → Do Y) التي تتنفذ تلقائياً عند إضافة عقد/عميل/دفعة أو اكتمال مهمة أو ارتجاع شيك.", new
        {
            action = Prop("string", "add, list, toggle, delete, test_trigger"),
            key = Prop("string", "معرف فريد للقاعدة"),
            title = Prop("string", "اسم القاعدة"),
            description = Prop("string", "وصف القاعدة"),
            trigger_event = Prop("string", "contract_created, contract_activated, client_created, task_completed, payment_recorded, check_bounced"),
            min_amount = Prop("number", "الحد الأدنى للمبلغ لتفعيل القاعدة"),
            keyword_contains = Prop("string", "كلمة مفتاحية شرطية في العنوان أو العميل"),
            role_key = Prop("string", "فلتر منصب اختياري"),
            actions = new { type = "array", description = "مصفوفة خطوات [{ action_type: create_task|notify_admin|save_memory|append_note, title_template, body_template, target_role_key, estimated_hours, deadline_days, priority }]" },
            is_enabled = Prop("boolean", "تفعيل أو تعطيل")
        }, ["action"]),
        Fn("simulate_financial_scenario", "محاكي السيناريوهات المالية المستقبلية («شو بصير لو...»): يحسب تأثير التوظيف الجديد أو خسارة/كسب عميل أو تعديل الأسعار أو دفعة واحدة على السيولة والأرباح لمدة 1 إلى 24 شهراً.", new
        {
            horizon_months = Prop("integer", "عدد الأشهر للتوقع (افتراضي 6)"),
            delta_monthly_revenue = Prop("number", "التغيّر في الإيراد الشهري بالشيكل (موجب لعميل جديد، سالب لخسارة عميل)"),
            delta_monthly_payroll = Prop("number", "التغيّر في الرواتب الشهرية بالشيكل (موجب لتوظيف جديد)"),
            delta_monthly_expenses = Prop("number", "التغيّر في المصاريف/الاشتراكات الشهرية بالشيكل"),
            one_time_cash_delta = Prop("number", "تأثير نقدي لمرة واحدة بالشهر الأول (موجب أو سالب)"),
            price_adjustment_percent = Prop("number", "نسبة تعديل الأسعار % (مثل 15 لرفع الأسعار 15%)"),
            label = Prop("string", "عنوان وصفي للسيناريو")
        }, []),
        Fn("run_dynamic_analytics", "محرك تحليلات Super-Admin الحرة عبر كافة الجداول والمناصب المخصصة والحقول الديناميكية.", new
        {
            analysis_type = Prop("string", "role_profitability, client_efficiency, cashflow_forecast_90d, custom_field_breakdown, extensions_audit"),
            filter_key = Prop("string", "مفتاح الحقل المخصص أو الفلتر الاختياري"),
            filter_value = Prop("string", "قيمة الفلتر الاختيارية (مثل client, contract)")
        }, ["analysis_type"]),
        Fn("get_business_intelligence", "تحليل مالي وتشغيلي عميق: ربحية العقود، صافي ربح الشهر، توقعات السيولة 30/60/90 يوم، كاشف تآكل الأرباح، أولوية تحصيل الذمم، ضغط الفريق، ورادار التنبيهات الحية.", new
        {
            focus = Prop("string", "full, financial_health, team_capacity, contract_profitability, collections_priority, alerts")
        }, []),
        Fn("get_client_dossier", "ملف 360 درجة لأي عميل (الرصيد المالي الموحد، العقود، الدفعات، الشيكات، المهام، ورابط البوابة، دون الخزنة).", new
        {
            client_id = Prop("string", "معرف العميل"),
            client_name = Prop("string", "اسم العميل أو الشركة"),
            query = Prop("string", "كلمة البحث عن العميل")
        }, []),
        Fn("execute_batch_actions", "تنفيذ حزمة كبيرة تصل إلى 50 أمراً مختلفاً ومترابطاً في طلب واحد مرتب، مع دعم ربط مخرجات خطوة بالخطوات التالية عبر $ref:0.client_id أو $last.client_id، وفصل أي أمر حساس تلقائياً في بطاقة تأكيد.", new
        {
            actions = new
            {
                type = "array",
                description = "مصفوفة خطوات التنفيذ: كل عنصر { \"tool\": \"اسم_الأداة\", \"args\": { ... } }"
            }
        }, ["actions"]),
        Fn("manage_theme_and_appearance", "تعديل لون وثيم ومظهر النظام فوراً — يدعم الألوان الجاهزة أو ابتكار وإضافة أي لون غير موجود مسبقاً (مثل بني، ذهبي، عنابي، تركوازي، أو أي كود #RRGGBB).", new
        {
            color = Prop("string", "اسم اللون بالعربي أو الإنجليزي (بني، ذهبي، أزرق، أو #RRGGBB)"),
            compact_mode = Prop("boolean", "تفعيل الوضع المضغوط"),
            glass_blur_level = Prop("string", "high, medium, low")
        }, []),
        Fn("manage_custom_capability", "إضافة وتعديل قواعد عمل مخصصة، حقول بيانات إضافية للعملاء، أو قوالب أوامر متكررة في قاعدة الامتدادات الديناميكية حتى لو لم تكن موجودة في الواجهة الافتراضية.", new
        {
            action = Prop("string", "add_rule, add_field, add_macro, list, toggle, delete"),
            key = Prop("string", "معرف فريد للقاعدة أو الميزة"),
            title = Prop("string", "العنوان العربي"),
            description = Prop("string", "التفاصيل أو القيمة أو خطوات الأتمتة"),
            is_enabled = Prop("boolean", "تفعيل/تعطيل")
        }, ["action"]),
        Fn("search_records", "البحث في كافة سجلات النظام غير السرية.", new
        {
            entity_type = Prop("string", "all, clients, contracts, tasks, checks, payments, expenses, subscriptions, leads, team_members, chat_rooms, advances, audit_logs"),
            query = Prop("string", "كلمة البحث أو اتركها فارغة لعرض الأحدث")
        }, []),
        Fn("save_memory", "حفظ معلومة أو قاعدة عمل في الذاكرة الدائمة لزيد.", new
        {
            category = Prop("string", "preference, client_note, workflow, fact, correction"),
            key = Prop("string", "عنوان مختصر"),
            content = Prop("string", "تفاصيل المعلومة"),
            importance = Prop("integer", "1 إلى 5")
        }, ["key", "content"]),
        Fn("recall_memory", "استرجاع الملاحظات والذكريات المحفوظة.", new { query = Prop("string", "كلمة مفتاحية") }, []),
        Fn("manage_memory", "إدارة كاملة للذاكرة الدائمة لزيد (استعراض، حفظ، تعديل ذاكرة موجودة، أو حذف ذاكرة قديمة/متعارضة ببطاقة تأكيد).", new
        {
            action = Prop("string", "list, save, update, delete"),
            memory_id = Prop("string", "معرف الذاكرة (اختياري)"),
            query = Prop("string", "كلمة البحث أو مفتاح الذاكرة الموجودة"),
            key = Prop("string", "المفتاح/العنوان الجديد أو المستهدف"),
            content = Prop("string", "المحتوى الجديد للذاكرة"),
            category = Prop("string", "preference, client_note, workflow, fact, correction"),
            importance = Prop("integer", "1 إلى 5")
        }, ["action"]),
        Fn("manage_contract_templates", "إدارة وتطبيق قوالب باقات العقود الجاهزة والمخصصة: عرض القوالب، حفظ قالب جديد، حذف قالب مخصص، أو تطبيق قالب على عميل لإنشاء عقد كامل ببنوده ومهامه بأمر واحد.", new
        {
            action = Prop("string", "list, save, delete, apply_to_contract"),
            template_key = Prop("string", "معرف القالب أو اسمه (مثل tpl_social_monthly أو باقة هوية بصرية)"),
            name = Prop("string", "اسم القالب الجديد عند save"),
            category = Prop("string", "التصنيف مثل تسويق ومحتوى / تصميم وهوية / برمجة وتطوير"),
            project_title = Prop("string", "عنوان المشروع الافتراضي أو المخصص"),
            project_scope = Prop("string", "نطاق العمل"),
            is_retainer = Prop("boolean", "باقة شهرية متكررة"),
            delivery_days = Prop("integer", "مدة التسليم بالأيام"),
            client_id = Prop("string", "معرف العميل عند apply_to_contract"),
            client_name = Prop("string", "اسم العميل عند apply_to_contract"),
            decompose_to_tasks = Prop("boolean", "توليد مهام الفريق تلقائياً من بنود الباقة (افتراضي true)"),
            items = new { type = "array", description = "بنود القالب عند save: [{ title, description, price, role, estimated_hours }]" }
        }, ["action"]),
        Fn("get_project_profitability", "تحليل ربحية كل مشروع/عقد بدقة عالية (القيمة المتفق عليها مقابل الساعات الفعلية + المؤقتات الشغّالة الآن × أجر الساعة، صافي الربح، هامش الربح %، حالة التوقيع الإلكتروني، وكشف المشاريع التي تتآكل أرباحها).", new
        {
            contract_id = Prop("string", "معرف عقد محدد (اختياري)"),
            contract_title = Prop("string", "عنوان أو رقم عقد محدد (اختياري)"),
            client_name = Prop("string", "فلترة حسب اسم العميل (اختياري)"),
            only_at_risk = Prop("boolean", "عرض المشاريع ذات الهامش الضيق أو الخاسرة فقط (< 25%)")
        }, []),
        Fn("prepare_whatsapp_message", "تجهيز رسالة احترافية ورابط واتساب مباشر قابل للنقر للعميل (ملخص عقد + رابط تتبع، عرض سعر، سند قبض، تذكير ذمة، تنبيه شيك مستحق/مرتجع، أو رسالة مخصصة — بدون أي كلمات مرور أو أسرار).", new
        {
            kind = Prop("string", "contract_summary, quote_proposal, payment_receipt, debt_reminder, check_due, check_bounced, custom"),
            client_id = Prop("string", "معرف العميل"),
            client_name = Prop("string", "اسم العميل"),
            contract_id = Prop("string", "معرف العقد (لـ contract_summary)"),
            contract_title = Prop("string", "عنوان أو رقم العقد"),
            check_number = Prop("string", "رقم الشيك (لـ check_due / check_bounced)"),
            project_title = Prop("string", "عنوان المشروع (لـ quote_proposal)"),
            amount = Prop("number", "القيمة التقديرية بالشيكل (لـ quote_proposal)"),
            validity_days = Prop("integer", "صلاحية عرض السعر بالأيام (افتراضي 14)"),
            custom_message = Prop("string", "نص الرسالة المخصصة عند kind=custom")
        }, ["kind"]),
        Fn("navigate_tab", "فتح أي شاشة بالنظام.", new { tab = Prop("string", "Dashboard, ZaidAi, Contracts, Clients, Checks, Tasks, Finance, Vault, ClientPortal, CloudAdmin, Settings") }, ["tab"]),
        Fn("add_client", "إضافة عميل جديد.", new
        {
            full_name = Prop("string", "الاسم الكامل"),
            company_name = Prop("string", "الشركة"),
            phone = Prop("string", "الهاتف"),
            email = Prop("string", "البريد"),
            address = Prop("string", "العنوان"),
            notes = Prop("string", "ملاحظات")
        }, ["full_name"]),
        Fn("update_client", "تعديل بيانات عميل موجود.", new
        {
            client_id = Prop("string", "معرف العميل"),
            client_name = Prop("string", "اسم العميل"),
            full_name = Prop("string", "الاسم الجديد"),
            company_name = Prop("string", "الشركة"),
            phone = Prop("string", "الهاتف"),
            email = Prop("string", "البريد"),
            address = Prop("string", "العنوان"),
            notes = Prop("string", "الملاحظات")
        }, []),
        Fn("manage_team_member", "إدارة فريق العمل وحسابات تسجيل الدخول المحلية على السيستم (إضافة، تعديل، تعيين PIN من 6 أرقام ليظهر على شاشة الدخول، إنشاء/ترقية نائب مدير بصلاحيات كاملة مع full_permissions=true، تفعيل/تعطيل، أو حذف). يدعم أي منصب مخصص جديد ويُظهره فوراً على الشاشات وشاشة الدخول!", new
        {
            action = Prop("string", "add, update, set_pin, toggle_active, delete"),
            member_id = Prop("string", "معرف العضو"),
            member_name = Prop("string", "اسم أو يوزر العضو للبحث"),
            full_name = Prop("string", "الاسم الكامل"),
            username = Prop("string", "اسم الدخول"),
            role = Prop("string", "أي منصب أساسي (Admin, Developer, Designer, VideoEditor, ProjectManager) أو أي منصب مخصص/جديد مثل «نائب المدير»، «مدير سوشيال ميديا»، «Media Buyer»"),
            custom_role_title = Prop("string", "المسمى الوظيفي المخصص الظاهر ع الشاشة وشاشة الدخول مثل «نائب المدير»"),
            full_permissions = Prop("boolean", "true لمنح صلاحيات مدير كاملة (نائب مدير / Co-Admin) — يتطلب بطاقة تأكيد ورمز PIN شخصي"),
            role_color_hex = Prop("string", "لون شارة المنصب الجديد إذا كان مخصصاً مثل #EA580C"),
            role_icon = Prop("string", "أيقونة المنصب الجديد مثل 👑 أو 📣"),
            monthly_salary = Prop("number", "الراتب الشهري بالشيكل"),
            phone = Prop("string", "الهاتف"),
            email = Prop("string", "البريد"),
            pin = Prop("string", "رمز PIN شخصي من 6 أرقام لتسجيل الدخول على شاشة القفل (غير 123456 أو 000000)"),
            is_active = Prop("boolean", "نشط أم معطل"),
            custom_fields = new { type = "object", description = "قيم الحقول المخصصة الاختيارية { key: value }" }
        }, ["action"]),
        Fn("manage_contract", "إدارة العقود والمشاريع (إضافة، تعديل، تفكيك لمهام، تغيير حالة، حذف).", new
        {
            action = Prop("string", "add, update, decompose_to_tasks, update_status, delete"),
            contract_id = Prop("string", "معرف العقد"),
            contract_title = Prop("string", "عنوان أو رقم العقد"),
            client_id = Prop("string", "معرف العميل"),
            client_name = Prop("string", "اسم العميل"),
            title = Prop("string", "عنوان العقد"),
            total_amount = Prop("number", "المبلغ بالشيكل"),
            delivery_days = Prop("integer", "أيام التسليم"),
            status = Prop("string", "Draft, Active, Completed, Cancelled"),
            project_scope = Prop("string", "نطاق العمل"),
            is_retainer = Prop("boolean", "باقة شهرية متكررة"),
            decompose_to_tasks = Prop("boolean", "توليد المهام تلقائياً")
        }, ["action"]),
        Fn("manage_lead", "إدارة الفرص وعروض الأسعار وتحويلها لعقد وعميل.", new
        {
            action = Prop("string", "add, update, convert_to_contract, delete"),
            lead_id = Prop("string", "معرف العرض"),
            query = Prop("string", "اسم أو عنوان العرض"),
            full_name = Prop("string", "اسم العميل المحتمل"),
            company_name = Prop("string", "الشركة"),
            phone = Prop("string", "الهاتف"),
            project_title = Prop("string", "عنوان المشروع"),
            proposed_amount = Prop("number", "القيمة بالشيكل"),
            scope = Prop("string", "الوصف"),
            status = Prop("string", "new, sent, approved, converted, archived")
        }, ["action"]),
        Fn("manage_task", "إدارة المهام وساعة التوقيت والمراجعات.", new
        {
            action = Prop("string", "add, update, set_status, start_timer, stop_timer, add_revision, delete"),
            task_id = Prop("string", "معرف المهمة"),
            task_title = Prop("string", "عنوان المهمة"),
            title = Prop("string", "العنوان"),
            description = Prop("string", "الوصف"),
            assigned_to = Prop("string", "اسم عضو الفريق"),
            contract_title = Prop("string", "العقد المرتبط"),
            priority = Prop("string", "Low, Medium, High, Urgent"),
            status = Prop("string", "Pending, InProgress, UnderReview, Completed, Blocked"),
            progress_percentage = Prop("integer", "0..100"),
            deadline_days = Prop("integer", "أيام التسليم"),
            estimated_hours = Prop("number", "الساعات المتوقعة"),
            deliverable_link = Prop("string", "رابط التسليم")
        }, ["action"]),
        Fn("manage_check", "إدارة الشيكات (قيد، تعديل كامل البيانات، إيداع للتحصيل، إرجاع أي شيك مصروف/مرتجع إلى الخزنة أو الإيداع عبر revert/in_vault/set_status، أو صرف/إرجاع/حذف مع بطاقة تأكيد).", new
        {
            action = Prop("string", "add, update, deposit, clear, bounce, revert, in_vault, return_to_vault, set_status, delete"),
            check_id = Prop("string", "معرف الشيك"),
            check_number = Prop("string", "رقم الشيك للبحث أو التعيين"),
            new_check_number = Prop("string", "رقم الشيك الجديد عند التعديل"),
            client_id = Prop("string", "معرف العميل"),
            client_name = Prop("string", "اسم العميل"),
            contract_id = Prop("string", "معرف العقد المرتبط"),
            contract_title = Prop("string", "عنوان العقد المرتبط"),
            bank_name = Prop("string", "اسم البنك"),
            drawer_name = Prop("string", "صاحب الشيك / الساحب"),
            branch_name = Prop("string", "الفرع"),
            amount = Prop("number", "المبلغ"),
            due_days = Prop("integer", "أيام الاستحقاق"),
            due_date = Prop("string", "yyyy-MM-dd"),
            received_date = Prop("string", "تاريخ الاستلام yyyy-MM-dd"),
            status = Prop("string", "InVault (في الخزنة/غير مستلم), Deposited (مودع بالبنك), Cleared (مصروف/مستلم), Bounced (مرتجع)"),
            notes = Prop("string", "ملاحظات أو سبب التعديل/الإرجاع")
        }, ["action"]),
        Fn("manage_payment", "إدارة سندات القبض والدفعات.", new
        {
            action = Prop("string", "add, update, delete"),
            payment_id = Prop("string", "معرف السند"),
            query = Prop("string", "مرجع أو اسم العميل"),
            client_id = Prop("string", "معرف العميل"),
            client_name = Prop("string", "اسم العميل"),
            contract_title = Prop("string", "العقد"),
            amount = Prop("number", "المبلغ بالشيكل"),
            method = Prop("string", "Cash, BankTransfer, Bit, Check, CreditCard"),
            reference_number = Prop("string", "المرجع"),
            notes = Prop("string", "البيان")
        }, ["action"]),
        Fn("manage_expense", "إدارة المصروفات والسلف.", new
        {
            action = Prop("string", "add, update, delete"),
            expense_id = Prop("string", "معرف المصروف"),
            query = Prop("string", "عنوان المصروف للبحث"),
            title = Prop("string", "بيان المصروف"),
            amount = Prop("number", "المبلغ"),
            category = Prop("string", "TeamSalaryOrAdvance, SoftwareSubscription, OfficeAndEquipment, Marketing, Other"),
            payment_method = Prop("string", "Cash, BankTransfer, Bit, CreditCard"),
            team_member_name = Prop("string", "اسم العضو"),
            notes = Prop("string", "ملاحظات")
        }, ["action"]),
        Fn("manage_subscription", "إدارة اشتراكات الأدوات وتجديدها.", new
        {
            action = Prop("string", "add, update, renew, toggle_active, delete"),
            subscription_id = Prop("string", "معرف الاشتراك"),
            service_name = Prop("string", "اسم الخدمة"),
            cost = Prop("number", "التكلفة"),
            cycle = Prop("string", "Monthly, Yearly"),
            renewal_days = Prop("integer", "أيام التجديد القادم"),
            payment_method = Prop("string", "وسيلة الدفع"),
            is_active = Prop("boolean", "نشط"),
            notes = Prop("string", "ملاحظات")
        }, ["action"]),
        Fn("manage_cloud_portal", "إدارة البوابة السحابية (الويب)، المزامنة، الشات، السلف، وحسابات دخول الويب (إنشاء حساب جديد أو تحديث دور/كلمة مرور حساب موجود عبر update_profile أو reset_password).", new
        {
            action = Prop("string", "sync_now, list_profiles, list_advances, list_chat_rooms, send_chat_message, create_chat_group, provision_account, update_profile, toggle_account, reset_password, review_advance"),
            email = Prop("string", "البريد الإلكتروني أو المعرف"),
            password = Prop("string", "كلمة المرور (6+ أحرف)"),
            full_name = Prop("string", "الاسم الكامل"),
            role = Prop("string", "client, team_member, admin"),
            linked_entity_name = Prop("string", "اسم العميل أو العضو لربطه بالحساب"),
            target_user_id = Prop("string", "معرف المستخدم السحابي"),
            is_active = Prop("boolean", "تفعيل أو تجميد"),
            room_id = Prop("string", "معرف الغرفة"),
            room_title = Prop("string", "عنوان الغرفة أو الجروب"),
            message = Prop("string", "نص الرسالة"),
            advance_id = Prop("string", "معرف طلب السلفة"),
            approve = Prop("boolean", "موافقة أم رفض"),
            admin_note = Prop("string", "ملاحظة الإدارة")
        }, ["action"]),
        Fn("export_document", "توليد تقارير وعقود PDF رسمية احترافية (العربية، العبرية، أو ثنائي اللغة) أو بوابة عميل HTML أو رابط واتساب.", new
        {
            report_type = Prop("string", "payment_invoice_pdf, contract_pdf, client_statement_pdf, monthly_digest_pdf, client_portal_html, whatsapp_link"),
            query = Prop("string", "اسم العميل أو رقم العقد أو المرجع"),
            language = Prop("string", "ar (العربية), he (العبرية), bilingual (ثنائي اللغة عربي+عبري) — للعقود"),
            whatsapp_kind = Prop("string", "debt, payment, check_due, contract"),
            year = Prop("integer", "السنة للتقرير الشهري"),
            month = Prop("integer", "الشهر 1..12 للتقرير الشهري")
        }, ["report_type", "query"]),
        Fn("manage_system_settings", "قراءة أو تعديل إعدادات الوكالة والمظهر والنظام أو أخذ نسخة احتياطية مشفرة.", new
        {
            action = Prop("string", "get, update, create_backup"),
            agency_name = Prop("string", "اسم الوكالة"),
            agency_slogan = Prop("string", "الشعار"),
            agency_phone = Prop("string", "الهاتف"),
            agency_tax_number = Prop("string", "الرقم الضريبي"),
            agency_address = Prop("string", "العنوان"),
            admin_greeting_name = Prop("string", "اسم الترحيب بالمدير"),
            default_vat_rate = Prop("number", "نسبة الضريبة %"),
            cheque_alert_days = Prop("integer", "أيام تنبيه الشيكات"),
            accent_color = Prop("string", "blue, purple, emerald, orange, graphite"),
            compact_mode = Prop("boolean", "وضع مضغوط"),
            magic_cursor_enabled = Prop("boolean", "تفعيل المؤشر السحري"),
            keyboard_sound_enabled = Prop("boolean", "صوت الكيبورد")
        }, ["action"]),
        Fn("check_system_updates", "فحص التحديثات الذرّية للنظام مباشرة من قناة تحديثات Vivid Pulse الرسمية ومعرفة الإصدار الحالي والإصدار الأحدث وملاحظات الإصدار وحجم الحزمة وحالة بصمة SHA-256.", new
        {
            repo = Prop("string", "معرّف قناة التحديث (اختياري؛ يُترك فارغاً لاستخدام القناة الرسمية المقفلة)")
        }, []),
        Fn("delete_record", "حذف سجل من أي قسم (يتطلب دائماً بطاقة تأكيد سريعة بضغطة زر).", new
        {
            entity_type = Prop("string", "client, contract, task, check, payment, expense, subscription, lead, team_member, memory"),
            id = Prop("string", "معرف السجل"),
            query = Prop("string", "الاسم أو الرقم أو العنوان للبحث")
        }, ["entity_type"])
    ];

    private static object Prop(string type, string description) => new { type, description };

    private static object Fn(string name, string description, object properties, string[] required) => new
    {
        type = "function",
        function = new { name, description, parameters = new { type = "object", properties, required } }
    };
}

internal static class ZaidJsonHelper
{
    public static string GetStr(JsonElement el, params string[] keys)
    {
        if (el.ValueKind != JsonValueKind.Object) return string.Empty;
        foreach (var k in keys)
        {
            if (el.TryGetProperty(k, out var val))
            {
                if (val.ValueKind == JsonValueKind.String) return val.GetString()?.Trim() ?? string.Empty;
                if (val.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False) return val.ToString();
            }
        }
        return string.Empty;
    }

    private static string NormalizeDigitsAndNumberText(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (ch is >= '٠' and <= '٩') sb.Append((char)('0' + (ch - '٠')));
            else if (ch is >= '۰' and <= '۹') sb.Append((char)('0' + (ch - '۰')));
            else if (ch == '٫') sb.Append('.');
            else if (ch is ',' or '٬' or '₪' or '$' or '€' or ' ' or '\u00A0') continue;
            else if (char.IsDigit(ch) || ch is '.' or '-' or '+') sb.Append(ch);
        }
        return sb.ToString();
    }

    public static decimal GetDecimal(JsonElement el, params string[] keys)
    {
        var s = NormalizeDigitsAndNumberText(GetStr(el, keys));
        return decimal.TryParse(s, NumberStyles.Number | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var d) ? d : 0m;
    }

    public static int GetInt(JsonElement el, int fallback, params string[] keys)
    {
        var s = NormalizeDigitsAndNumberText(GetStr(el, keys));
        if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)) return i;
        return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var dec) ? (int)Math.Round(dec) : fallback;
    }

    public static bool TryParseFlexibleDate(string raw, out DateTime parsed)
    {
        parsed = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw.Trim())
        {
            if (ch is >= '٠' and <= '٩') sb.Append((char)('0' + (ch - '٠')));
            else if (ch is >= '۰' and <= '۹') sb.Append((char)('0' + (ch - '۰')));
            else sb.Append(ch);
        }
        var clean = sb.ToString().Trim();
        string[] formats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "yyyy/MM/dd", "dd-MM-yyyy", "d-M-yyyy", "yyyy-MM-ddTHH:mm:ss"];
        return DateTime.TryParseExact(clean, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed)
               || DateTime.TryParse(clean, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed);
    }

    public static bool GetBool(JsonElement el, bool fallback, params string[] keys)
    {
        if (el.ValueKind != JsonValueKind.Object) return fallback;
        foreach (var k in keys)
        {
            if (!el.TryGetProperty(k, out var val)) continue;
            if (val.ValueKind == JsonValueKind.True) return true;
            if (val.ValueKind == JsonValueKind.False) return false;
            if (bool.TryParse(val.ToString(), out var b)) return b;
        }
        return fallback;
    }

    public static Guid? GetGuid(JsonElement el, params string[] keys)
    {
        var s = GetStr(el, keys);
        return Guid.TryParse(s, out var id) ? id : null;
    }

    public static JsonElement ToActionJson(string actionName, JsonElement original)
    {
        var dict = new Dictionary<string, JsonElement>();
        if (original.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in original.EnumerateObject()) dict[p.Name] = p.Value.Clone();
        }
        dict["action"] = JsonSerializer.SerializeToElement(actionName);
        return JsonSerializer.SerializeToElement(dict);
    }
}

public class ZaidToolExecutor
{
    private readonly AppDbContext _db;
    private readonly PdfReportService _pdfSvc;
    private readonly AgencyDocumentInfo _agencyInfo;
    private readonly ISecurityService? _security;
    private readonly TeamAuthService? _teamAuth;
    private readonly SecurityAuditService? _auditSvc;
    private readonly SecurityStorageOptions? _storageOptions;
    private readonly SupabaseCloudService? _cloud;
    private readonly Func<JsonElement, string>? _onUpdateSettings;
    private readonly Func<object>? _onGetSettings;
    private readonly Func<ZaidLocalSettings>? _onGetLocalSettings;
    private readonly Action<ZaidLocalSettings>? _onSaveLocalSettings;
    private readonly DynamicExtensionNotifier? _extensionNotifier;
    private readonly GitHubAutoUpdateService? _updateSvc;
    private readonly string? _activeProvider;
    private readonly string? _activeModel;
    private readonly ZaidMemoryService _memorySvc;
    private readonly AgencyDynamicExtensionService _extSvc;
    private readonly ZaidAutomationAndAnalyticsEngine _engine;

    public ZaidToolExecutor(
        AppDbContext db,
        PdfReportService pdfSvc,
        AgencyDocumentInfo agencyInfo,
        ISecurityService? security = null,
        TeamAuthService? teamAuth = null,
        SecurityAuditService? auditSvc = null,
        SecurityStorageOptions? storageOptions = null,
        Func<JsonElement, string>? onUpdateSettings = null,
        Func<object>? onGetSettings = null,
        SupabaseCloudService? cloud = null,
        Func<ZaidLocalSettings>? onGetLocalSettings = null,
        Action<ZaidLocalSettings>? onSaveLocalSettings = null,
        DynamicExtensionNotifier? extensionNotifier = null,
        string? activeProvider = null,
        string? activeModel = null,
        GitHubAutoUpdateService? updateSvc = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _pdfSvc = pdfSvc ?? throw new ArgumentNullException(nameof(pdfSvc));
        _agencyInfo = agencyInfo ?? new AgencyDocumentInfo();
        _security = security;
        _teamAuth = teamAuth;
        _auditSvc = auditSvc;
        _storageOptions = storageOptions;
        _onUpdateSettings = onUpdateSettings;
        _onGetSettings = onGetSettings;
        _cloud = cloud;
        _onGetLocalSettings = onGetLocalSettings;
        _onSaveLocalSettings = onSaveLocalSettings;
        _extensionNotifier = extensionNotifier;
        _activeProvider = activeProvider;
        _activeModel = activeModel;
        _updateSvc = updateSvc;
        _memorySvc = new ZaidMemoryService(db);
        _extSvc = new AgencyDynamicExtensionService(db, extensionNotifier, auditSvc);
        _engine = new ZaidAutomationAndAnalyticsEngine(db, extensionNotifier, auditSvc);
    }

    public async Task<ZaidToolExecutionResult> ExecuteToolCallAsync(
        string toolName,
        JsonElement args,
        RoleType callerRole,
        bool fromUntrustedSource = false)
    {
        if (callerRole != RoleType.Admin)
            return Fail("غير مصرح بتنفيذ أوامر المساعد الإداري زيد إلا للمدير العام (Admin) فقط.");

        if (toolName.Contains("vault", StringComparison.OrdinalIgnoreCase) ||
            toolName.Contains("recovery_key", StringComparison.OrdinalIgnoreCase) ||
            toolName.Contains("admin_pin", StringComparison.OrdinalIgnoreCase))
        {
            return Fail("خزنة كلمات المرور والأسرار وأرقام PIN الرئيسية محمية ولا تغادر جهازك أبداً.");
        }

        if (ZaidToolCatalog.IsSensitiveInvocation(toolName, args))
            return await BuildConfirmationResultAsync(toolName, args, fromUntrustedSource: false);

        if (fromUntrustedSource && ZaidToolCatalog.IsUntrustedSourceWriteInvocation(toolName, args))
            return await BuildConfirmationResultAsync(toolName, args, fromUntrustedSource: true);

        return await DispatchToolCoreAsync(toolName, args, confirmed: false, callerRole, fromUntrustedSource);
    }

    public async Task<ZaidToolExecutionResult> ConfirmPendingActionAsync(ZaidPendingAction action, RoleType callerRole)
    {
        if (callerRole != RoleType.Admin)
            return Fail("غير مصرح بتأكيد الإجراءات الحساسة إلا للمدير العام.");

        ArgumentNullException.ThrowIfNull(action);
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(action.ArgumentsJson) ? "{}" : action.ArgumentsJson);
        var result = await DispatchToolCoreAsync(action.ToolName, doc.RootElement, confirmed: true, callerRole, fromUntrustedSource: false);
        if (result.Executed) action.Status = "executed";
        return result;
    }

    private async Task<ZaidToolExecutionResult> DispatchToolCoreAsync(
        string toolName,
        JsonElement args,
        bool confirmed,
        RoleType callerRole,
        bool fromUntrustedSource = false)
    {
        var fn = toolName.ToLowerInvariant();
        return fn switch
        {
            "get_agency_overview" => await GetAgencyOverviewAsync(),
            "inspect_system_blueprint" => await InspectSystemBlueprintAsync(),
            "evolve_system" => await EvolveSystemAsync(args, confirmed),
            "manage_automation_rule" => await ManageAutomationRuleAsync(args, confirmed),
            "simulate_financial_scenario" => await SimulateFinancialScenarioAsync(args),
            "run_dynamic_analytics" => await RunDynamicAnalyticsAsync(args),
            "get_business_intelligence" => await GetBusinessIntelligenceAsync(args),
            "get_client_dossier" => await GetClientDossierAsync(args),
            "execute_batch_actions" => await ExecuteBatchActionsAsync(args, callerRole, fromUntrustedSource),
            "manage_theme_and_appearance" => await ManageThemeAndAppearanceAsync(args),
            "manage_custom_capability" => await ManageCustomCapabilityAsync(args, confirmed),
            "search_records" => await SearchRecordsAsync(args),
            "save_memory" => await SaveMemoryToolAsync(args),
            "recall_memory" => await RecallMemoryToolAsync(args),
            "manage_memory" => await ManageMemoryToolAsync(args, confirmed),
            "manage_contract_templates" => await ManageContractTemplatesAsync(args, confirmed),
            "get_project_profitability" => await GetProjectProfitabilityAsync(args),
            "prepare_whatsapp_message" => await PrepareWhatsAppMessageAsync(args),
            "navigate_tab" => NavigateTabTool(args),
            "add_client" => await AddClientAsync(args),
            "update_client" => await UpdateClientAsync(args),
            "manage_team_member" => await ManageTeamMemberAsync(args, confirmed),
            "manage_contract" => await ManageContractAsync(args, confirmed),
            "add_contract" or "create_contract" => await ManageContractAsync(ZaidJsonHelper.ToActionJson("add", args), confirmed),
            "update_contract_status" => await ManageContractAsync(ZaidJsonHelper.ToActionJson("update_status", args), confirmed),
            "manage_lead" => await ManageLeadAsync(args, confirmed),
            "add_lead" => await ManageLeadAsync(ZaidJsonHelper.ToActionJson("add", args), confirmed),
            "manage_task" => await ManageTaskAsync(args, confirmed),
            "add_task" or "create_task" => await ManageTaskAsync(ZaidJsonHelper.ToActionJson("add", args), confirmed),
            "update_task_status" => await ManageTaskAsync(ZaidJsonHelper.ToActionJson("set_status", args), confirmed),
            "manage_check" => await ManageCheckAsync(args, confirmed),
            "add_check" => await ManageCheckAsync(ZaidJsonHelper.ToActionJson("add", args), confirmed),
            "clear_bank_check" when confirmed => await ManageCheckAsync(ZaidJsonHelper.ToActionJson("clear", args), true),
            "bounce_bank_check" when confirmed => await ManageCheckAsync(ZaidJsonHelper.ToActionJson("bounce", args), true),
            "manage_payment" => await ManagePaymentAsync(args, confirmed),
            "add_payment" or "record_payment" => await ManagePaymentAsync(ZaidJsonHelper.ToActionJson("add", args), confirmed),
            "manage_expense" => await ManageExpenseAsync(args, confirmed),
            "add_expense" => await ManageExpenseAsync(ZaidJsonHelper.ToActionJson("add", args), confirmed),
            "manage_subscription" => await ManageSubscriptionAsync(args, confirmed),
            "add_subscription" => await ManageSubscriptionAsync(ZaidJsonHelper.ToActionJson("add", args), confirmed),
            "manage_cloud_portal" => await ManageCloudPortalAsync(args, confirmed),
            "export_document" or "export_pdf" => await ExportDocumentAsync(args),
            "manage_system_settings" => await ManageSystemSettingsAsync(args, confirmed),
            "check_system_updates" => await CheckSystemUpdatesAsync(args),
            "delete_record" when confirmed => await DispatchDeleteRecordAsync(args),
            "delete_client" when confirmed => await DeleteClientAsync(args),
            "delete_contract" when confirmed => await DeleteContractAsync(args),
            "delete_task" when confirmed => await DeleteTaskAsync(args),
            "delete_check" when confirmed => await DeleteCheckAsync(args),
            "delete_payment" when confirmed => await DeletePaymentAsync(args),
            "delete_expense" when confirmed => await DeleteExpenseAsync(args),
            "delete_subscription" when confirmed => await DeleteSubscriptionAsync(args),
            "delete_lead" when confirmed => await DeleteLeadAsync(args),
            "delete_memory" when confirmed => await DeleteMemoryToolAsync(args),
            _ => Fail($"الأداة غير معروفة أو غير مسموحة: {toolName}")
        };
    }

    private async Task<ZaidToolExecutionResult> BuildConfirmationResultAsync(string toolName, JsonElement args, bool fromUntrustedSource = false)
    {
        var fn = toolName.ToLowerInvariant();
        var action = ZaidJsonHelper.GetStr(args, "action").ToLowerInvariant();
        string title;
        string summary;
        string danger = "danger";

        if (fn is "clear_bank_check" || (fn == "manage_check" && action == "clear"))
        {
            var chk = await ResolveCheckAsync(args);
            if (chk == null) return Fail("لم أجد الشيك المطلوب لصرفه.");
            title = $"تحصيل وصرف شيك #{chk.CheckNumber}";
            summary = $"تحصيل الشيك ({chk.BankName} - {CurrencyHelper.FormatIls(chk.Amount)}) وتقييد دفعة مؤكدة للعميل تلقائياً.";
            danger = "warning";
        }
        else if (fn == "manage_team_member" && action == "set_pin")
        {
            var tm = await ResolveTeamMemberAsync(args);
            if (tm == null) return Fail("لم أجد عضو الفريق المطلوب.");
            title = $"تعيين/تغيير رمز الدخول PIN لـ {tm.FullName}";
            summary = $"تحديث رمز دخول العضو ({tm.Role.ToArabic()}) بـ 6 أرقام مشفرة.";
            danger = "warning";
        }
        else if (fn == "manage_team_member" && action is "add" or "update" or "toggle_active")
        {
            var wantsAdmin = ZaidJsonHelper.GetStr(args, "role").Equals("Admin", StringComparison.OrdinalIgnoreCase) ||
                             ZaidJsonHelper.GetBool(args, false, "full_permissions", "is_co_admin");
            var pinSupplied = !string.IsNullOrWhiteSpace(ZaidJsonHelper.GetStr(args, "pin"));
            var name = ZaidJsonHelper.GetStr(args, "full_name", "member_name");
            if (string.IsNullOrWhiteSpace(name) && action != "add")
            {
                var tm = await ResolveTeamMemberAsync(args);
                if (tm == null) return Fail("لم أجد عضو الفريق المطلوب.");
                name = tm.FullName;
            }
            var customTitle = ZaidJsonHelper.GetStr(args, "custom_role_title", "role");
            if (action == "toggle_active")
            {
                title = $"تغيير حالة تفعيل حساب العضو ({name})";
                summary = "تفعيل أو تعطيل صلاحية دخول عضو الفريق للنظام.";
                danger = "warning";
            }
            else if (wantsAdmin)
            {
                title = action == "add" ? $"إنشاء حساب نائب مدير / صلاحيات كاملة ({name})" : $"ترقية «{name}» لصلاحيات مدير كاملة";
                summary = $"منح صلاحيات كاملة ({(string.IsNullOrWhiteSpace(customTitle) || customTitle.Equals("Admin", StringComparison.OrdinalIgnoreCase) ? "نائب المدير" : customTitle)})"
                          + (pinSupplied ? " مع تعيين رمز PIN شخصي مشفّر للظهور على شاشة تسجيل الدخول." : " — يرجى التأكيد الصريح.");
                danger = "danger";
            }
            else
            {
                title = action == "add" ? $"إنشاء حساب فريق وتعيين PIN ({name})" : $"تحديث رمز PIN لعضو الفريق ({name})";
                summary = "إنشاء أو تعديل رمز الدخول الشخصي (PIN) لعضو الفريق على شاشة تسجيل الدخول — يتطلب موافقة المدير العام.";
                danger = "warning";
            }
        }
        else if (fn == "manage_cloud_portal" && action == "send_chat_message")
        {
            var msgText = ZaidJsonHelper.GetStr(args, "message");
            title = "إرسال رسالة محادثة سحابية باسم المدير العام";
            summary = msgText.Length > 120 ? msgText[..120] + "..." : msgText;
            danger = "warning";
        }
        else if (fn == "manage_system_settings" && action == "update_settings")
        {
            title = "تحديث إعدادات النظام والوكالة";
            summary = "تعديل إعدادات الوكالة والمظهر المحفوظة محلياً.";
            danger = "warning";
        }
        else if (fn == "check_system_updates")
        {
            return Fail("تم حظر الفحص أمنياً: لا يُسمح إلا بقناة التحديثات الرسمية المعتمدة.");
        }
        else if (fn is "bounce_bank_check" || (fn == "manage_check" && action == "bounce"))
        {
            var chk = await ResolveCheckAsync(args);
            if (chk == null) return Fail("لم أجد الشيك المطلوب.");
            title = $"تسجيل شيك مرتجع #{chk.CheckNumber}";
            summary = $"تحديث الشيك ({chk.BankName} - {CurrencyHelper.FormatIls(chk.Amount)}) إلى شيك مرتجع.";
        }
        else if (fn == "manage_check" &&
                 (action is "revert" or "in_vault" or "return_to_vault" or "un_clear" or "set_status" ||
                  (action == "update" && !string.IsNullOrWhiteSpace(ZaidJsonHelper.GetStr(args, "status")))))
        {
            var chk = await ResolveCheckAsync(args);
            if (chk == null) return Fail("لم أجد الشيك المطلوب.");
            var targetStatus = action is "in_vault" or "return_to_vault" or "un_clear"
                ? CheckStatus.InVault
                : ParseCheckStatusOrDefault(args, CheckStatus.InVault);
            title = $"تعديل/إرجاع حالة الشيك #{chk.CheckNumber} إلى «{targetStatus.ToArabic()}»";
            summary = chk.Status == CheckStatus.Cleared && targetStatus != CheckStatus.Cleared
                ? $"سيتم إرجاع الشيك ({chk.BankName} - {CurrencyHelper.FormatIls(chk.Amount)}) من مصروف إلى {targetStatus.ToArabic()} وعكس الدفعة المرتبطة تلقائياً."
                : $"سيتم تغيير حالة الشيك ({chk.BankName} - {CurrencyHelper.FormatIls(chk.Amount)}) إلى {targetStatus.ToArabic()}.";
            danger = "warning";
        }
        else if ((fn is "update_contract_status" || fn == "manage_contract") && action is "update_status" or "")
        {
            var ct = await ResolveContractAsync(args);
            if (ct == null) return Fail("لم أجد العقد المطلوب.");
            var st = ZaidJsonHelper.GetStr(args, "status");
            title = $"تغيير حالة عقد: {ct.Title}";
            summary = $"رقم {ct.ContractNumber} -> ({st})";
            danger = st.Equals("Cancelled", StringComparison.OrdinalIgnoreCase) ? "danger" : "warning";
        }
        else if (fn == "manage_cloud_portal")
        {
            var email = ZaidJsonHelper.GetStr(args, "email");
            title = action switch
            {
                "provision_account" => $"إنشاء/ربط حساب بوابة سحابي ({email})",
                "update_profile" => $"تحديث حساب بوابة سحابي ({(string.IsNullOrWhiteSpace(email) ? ZaidJsonHelper.GetStr(args, "full_name", "target_user_id") : email)})",
                "toggle_account" => "تغيير حالة حساب بوابة سحابي",
                "reset_password" => "إعادة تعيين كلمة مرور حساب بوابة",
                "review_advance" => $"{(ZaidJsonHelper.GetBool(args, true, "approve") ? "اعتماد" : "رفض")} طلب سلفة سحابي",
                _ => "إجراء سحابي حساس"
            };
            summary = $"تنفيذ {action} عبر Supabase Admin API.";
            danger = "warning";
        }
        else if (fn == "manage_system_settings" && action == "create_backup")
        {
            title = "إنشاء نسخة احتياطية مشفرة (.agb)";
            summary = "تشفير وضغط قاعدة البيانات بالكامل وحفظها في مجلد backups.";
            danger = "warning";
        }
        else if (fn == "evolve_system" && action == "delete_extension")
        {
            var targetKey = ZaidJsonHelper.GetStr(args, "key", "title", "extension_id");
            title = $"حذف تطوير/إضافة من هيكل النظام ({targetKey})";
            summary = "سيتم إزالة التطوير الديناميكي من الواجهة وقاعدة البيانات مع تسجيل نسخة احتياطية للتراجع.";
            danger = "danger";
        }
        else if (fn == "evolve_system" && action == "rollback_revision")
        {
            var revId = ZaidJsonHelper.GetStr(args, "revision_id", "id");
            title = "التراجع الفوري عن تطوير سابق في النظام";
            summary = $"سيتم استعادة الحالة السابقة للنظام حسب سجل التعديل ({revId}).";
            danger = "warning";
        }
        else if (fn == "manage_automation_rule" && action == "delete")
        {
            var targetKey = ZaidJsonHelper.GetStr(args, "key", "title");
            title = $"حذف قاعدة الأتمتة التلقائية ({targetKey})";
            summary = "سيتم حذف القاعدة وإيقاف تنفيذها التلقائي عند الأحداث.";
            danger = "danger";
        }
        else if (fn == "manage_memory" && action == "delete")
        {
            var mem = await _memorySvc.ResolveMemoryAsync(ZaidJsonHelper.GetGuid(args, "memory_id", "id"), ZaidJsonHelper.GetStr(args, "query", "key"));
            if (mem == null) return Fail("لم أجد الذاكرة المطلوب حذفها.");
            title = $"حذف ذاكرة دائمة: {mem.Key}";
            summary = mem.Content.Length > 120 ? mem.Content[..120] + "..." : mem.Content;
            danger = "warning";
        }
        else if (fn == "manage_contract_templates" && action == "delete")
        {
            var tplQuery = ZaidJsonHelper.GetStr(args, "template_key", "key", "name");
            title = $"حذف قالب باقة العقد ({tplQuery})";
            summary = "سيتم إزالة القالب المخصص من مكتبة قوالب العقود (القوالب المدمجة محمية).";
            danger = "warning";
        }
        else if (fromUntrustedSource && action != "delete")
        {
            var amountVal = ZaidJsonHelper.GetDecimal(args, "amount", "total_amount", "cost", "total_price");
            var amtText = amountVal > 0 ? $" بمبلغ {CurrencyHelper.FormatIls(amountVal)}" : "";
            var labelText = ZaidJsonHelper.GetStr(args, "client_name", "title", "service_name", "check_number", "key", "name");
            var suffix = string.IsNullOrWhiteSpace(labelText) ? "" : $" ({labelText})";
            danger = "warning";
            (title, summary) = fn switch
            {
                "manage_payment" or "add_payment" or "record_payment" => (
                    $"تأكيد قيد دفعة مستخرجة من صورة{suffix}",
                    $"سيتم تسجيل دفعة مالية{amtText}{suffix} بعد مراجعتك (حماية ضد حقن الأوامر من المرفقات)."),
                "manage_expense" or "add_expense" => (
                    $"تأكيد قيد مصروف مستخرج من صورة{suffix}",
                    $"سيتم تسجيل مصروف{amtText}{suffix} في السجل المالي بعد موافقتك."),
                "manage_check" or "add_check" => (
                    $"تأكيد قيد/تعديل شيك مستخرج من صورة{suffix}",
                    $"سيتم حفظ بيانات الشيك{amtText}{suffix} في حافظة الشيكات بعد موافقتك."),
                "manage_subscription" or "add_subscription" => (
                    $"تأكيد قيد اشتراك مستخرج من صورة{suffix}",
                    $"سيتم حفظ الاشتراك{amtText}{suffix} بعد موافقتك."),
                "manage_contract" or "add_contract" or "create_contract" or "manage_contract_templates" => (
                    $"تأكيد إنشاء/تعديل عقد من مرفق{suffix}",
                    $"سيتم حفظ/تطبيق بيانات العقد{amtText}{suffix} بعد مراجعتك الصريحة."),
                "save_memory" or "manage_memory" => (
                    $"تأكيد حفظ/تعديل ذاكرة من مرفق{suffix}",
                    $"سيتم حفظ المعلومة في الذاكرة الدائمة{suffix} فقط بعد موافقتك الصريحة."),
                _ => (
                    $"تأكيد إجراء مستخرج من مرفق ({fn})",
                    $"تأكيد تنفيذ ({fn}/{action}){amtText}{suffix} بعد المراجعة الأمنية للمرفق.")
            };
        }
        else
        {
            var ent = ResolveDeleteEntityType(fn, args);
            (title, summary) = await BuildDeleteSummaryAsync(ent, args);
            if (string.IsNullOrEmpty(title)) return Fail(summary);
        }

        var pending = new ZaidPendingAction
        {
            ToolName = toolName,
            TitleArabic = title,
            SummaryArabic = summary,
            DangerLevel = danger,
            ArgumentsJson = args.GetRawText(),
            Status = "pending"
        };

        return new ZaidToolExecutionResult(
            Executed: false,
            RequiresConfirmation: true,
            Message: $"بطاقة تأكيد جاهزة: {title} — بانتظار كبستك للتنفيذ.",
            PendingAction: pending);
    }

    private static string ResolveDeleteEntityType(string fn, JsonElement args)
    {
        if (fn == "delete_record") return ZaidJsonHelper.GetStr(args, "entity_type").ToLowerInvariant();
        if (fn.StartsWith("delete_", StringComparison.Ordinal)) return fn["delete_".Length..];
        if (fn.StartsWith("manage_", StringComparison.Ordinal))
        {
            var domain = fn["manage_".Length..];
            return domain == "cloud_portal" ? "cloud" : domain;
        }
        return "";
    }

    private async Task<(string Title, string Summary)> BuildDeleteSummaryAsync(string entity, JsonElement args)
    {
        switch (entity)
        {
            case "client":
                var cl = await ResolveClientAsync(args);
                return cl == null ? ("", "لم أجد العميل المطلوب حذفه.") : ($"حذف العميل: {cl.FullName}", cl.CompanyName);
            case "contract":
                var ct = await ResolveContractAsync(args);
                return ct == null ? ("", "لم أجد العقد المطلوب حذفه.") : ($"حذف العقد: {ct.Title}", $"{ct.ContractNumber} • {CurrencyHelper.FormatIls(ct.TotalAmount)}");
            case "task":
                var tk = await ResolveTaskAsync(args);
                return tk == null ? ("", "لم أجد المهمة المطلوبة.") : ($"حذف المهمة: {tk.Title}", tk.Status.ToArabic());
            case "check":
                var chk = await ResolveCheckAsync(args);
                return chk == null ? ("", "لم أجد الشيك المطلوب.") : ($"حذف الشيك #{chk.CheckNumber}", $"{chk.BankName} • {CurrencyHelper.FormatIls(chk.Amount)}");
            case "payment":
                var pay = await ResolvePaymentAsync(args);
                return pay == null ? ("", "لم أجد السند المطلوب.") : ($"حذف سند قبض بقيمة {CurrencyHelper.FormatIls(pay.Amount)}", pay.Notes);
            case "expense":
                var exp = await ResolveExpenseAsync(args);
                return exp == null ? ("", "لم أجد المصروف المطلوب.") : ($"حذف المصروف: {exp.Title}", CurrencyHelper.FormatIls(exp.Amount));
            case "subscription":
                var sub = await ResolveSubscriptionAsync(args);
                return sub == null ? ("", "لم أجد الاشتراك المطلوب.") : ($"حذف الاشتراك: {sub.ServiceName}", CurrencyHelper.FormatIls(sub.Cost));
            case "lead":
                var ld = await ResolveLeadAsync(args);
                return ld == null ? ("", "لم أجد الفرصة المطلوبة.") : ($"حذف الفرصة: {ld.ProjectTitle}", ld.FullName);
            case "team_member":
                var tm = await ResolveTeamMemberAsync(args);
                if (tm == null) return ("", "لم أجد عضو الفريق المطلوب.");
                var linkedTasksCount = await _db.TaskItems.CountAsync(t => t.AssignedToUserId == tm.Id);
                var tmSummary = linkedTasksCount > 0
                    ? $"{tm.Role.ToArabic()} • سيتم نقل {linkedTasksCount} مهمة تلقائياً للمدير العام قبل الحذف النهائي"
                    : tm.Role.ToArabic();
                return ($"حذف عضو الفريق: {tm.FullName}", tmSummary);
            case "memory":
                var mem = await ResolveMemoryAsync(args);
                return mem == null ? ("", "لم أجد المعلومة المطلوبة.") : ($"مسح الذكرى: {mem.Key}", mem.Content);
            default:
                return ("", $"نوع السجل غير مدعوم للحذف: {entity}");
        }
    }

    private async Task<ZaidToolExecutionResult> DispatchDeleteRecordAsync(JsonElement args)
    {
        var ent = ZaidJsonHelper.GetStr(args, "entity_type").ToLowerInvariant();
        return ent switch
        {
            "client" => await DeleteClientAsync(args),
            "contract" => await DeleteContractAsync(args),
            "task" => await DeleteTaskAsync(args),
            "check" => await DeleteCheckAsync(args),
            "payment" => await DeletePaymentAsync(args),
            "expense" => await DeleteExpenseAsync(args),
            "subscription" => await DeleteSubscriptionAsync(args),
            "lead" => await DeleteLeadAsync(args),
            "team_member" => await DeleteTeamMemberAsync(args),
            "memory" => await DeleteMemoryToolAsync(args),
            _ => Fail($"نوع سجل غير مدعوم للحذف: {ent}")
        };
    }

    private async Task<ZaidToolExecutionResult> GetAgencyOverviewAsync()
    {
        var clients = await _db.Clients.AsNoTracking().ToListAsync();
        var contracts = await _db.Contracts.AsNoTracking().ToListAsync();
        var tasks = await _db.TaskItems.Include(t => t.AssignedToUser).AsNoTracking().ToListAsync();
        var checks = await _db.BankChecks.AsNoTracking().ToListAsync();
        var payments = await _db.PaymentRecords.AsNoTracking().Where(p => p.IsConfirmed).ToListAsync();
        var expenses = await _db.CompanyExpenses.AsNoTracking().ToListAsync();
        var subs = await _db.SubscriptionItems.AsNoTracking().Where(s => s.IsActive).ToListAsync();
        var leads = await _db.LeadProposals.AsNoTracking().ToListAsync();
        var members = await _db.TeamMembers.AsNoTracking().ToListAsync();
        var ledger = FinancialLedgerService.Compute(clients, contracts, payments);

        var overview = JsonSerializer.SerializeToElement(new
        {
            clients_count = clients.Count,
            total_agreed_deals_ils = ledger.TotalAgreedDeals,
            outstanding_debt_ils = ledger.TotalOutstandingDebt,
            advance_credit_ils = ledger.TotalAdvanceCredit,
            contracts_total = contracts.Count,
            contracts_active = contracts.Count(c => c.Status == ContractStatus.Active),
            contracts_cancelled = contracts.Count(c => c.Status == ContractStatus.Cancelled),
            team_active_count = members.Count(m => m.IsActive),
            tasks_open = tasks.Count(t => t.Status != TaskItemStatus.Completed),
            tasks_overdue = tasks.Count(t => t.Status != TaskItemStatus.Completed && t.Deadline < DateTime.Now),
            checks_in_vault = checks.Count(ch => ch.Status == CheckStatus.InVault),
            checks_due_soon_or_overdue = checks.Count(ch => ch.IsDueSoon || ch.IsOverdue),
            confirmed_payments_ils = ledger.TotalConfirmedPaid,
            expenses_ils = expenses.Sum(e => e.Amount),
            active_subscriptions = subs.Count,
            open_leads = leads.Count(l => l.Status is not "converted" and not "archived"),
            cloud_connected = _cloud?.IsConnected ?? false,
            memories_count = await _db.ZaidMemoryItems.CountAsync()
        });
        return Ok("تم جلب ملخص أرقام الوكالة الحية.", payload: overview);
    }

    private async Task<ZaidToolExecutionResult> GetBusinessIntelligenceAsync(JsonElement args)
    {
        var focus = ZaidJsonHelper.GetStr(args, "focus").ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(focus)) focus = "full";

        var clients = await _db.Clients.AsNoTracking().ToListAsync();
        var contracts = await _db.Contracts.Include(c => c.Client).Include(c => c.GeneratedTasks).ThenInclude(t => t.AssignedToUser).AsNoTracking().ToListAsync();
        var payments = await _db.PaymentRecords.AsNoTracking().Where(p => p.IsConfirmed).ToListAsync();
        var checks = await _db.BankChecks.Include(c => c.Client).AsNoTracking().ToListAsync();
        var tasks = await _db.TaskItems.Include(t => t.AssignedToUser).AsNoTracking().ToListAsync();
        var members = await _db.TeamMembers.AsNoTracking().ToListAsync();
        var expenses = await _db.CompanyExpenses.AsNoTracking().ToListAsync();
        var subs = await _db.SubscriptionItems.AsNoTracking().ToListAsync();
        var leads = await _db.LeadProposals.AsNoTracking().ToListAsync();

        var ledger = FinancialLedgerService.Compute(clients, contracts, payments);
        var radar = ZaidIntelligenceService.Analyze(clients, contracts, payments, checks, tasks, members, expenses, subs, leads);
        var workloads = AgencyOperationsHelper.ComputeMemberWorkloads(members, tasks);

        var bag = new Dictionary<string, object>
        {
            ["executive_summary"] = radar.ExecutiveSummaryArabic
        };

        if (focus is "full" or "financial_health")
        {
            bag["financial_health"] = new
            {
                total_agreed_ils = radar.TotalAgreedDeals,
                total_collected_ils = radar.TotalConfirmedPaid,
                outstanding_debt_ils = radar.TotalOutstandingDebt,
                advance_credit_ils = radar.TotalAdvanceCredit,
                collection_rate_pct = radar.CollectionRatePercent,
                current_month_inflow_ils = radar.CurrentMonthCashInflow,
                current_month_expenses_ils = radar.CurrentMonthExpenses,
                active_monthly_payroll_remaining_ils = radar.ActiveMonthlyPayrollRemaining,
                monthly_subscriptions_ils = radar.MonthlySubscriptionsCost,
                estimated_monthly_net_margin_ils = radar.EstimatedMonthlyNetMargin,
                current_liquid_cash_ils = radar.CurrentLiquidCash,
                monthly_burn_ils = radar.MonthlyBurnRate,
                projected_cashflow_30d_ils = radar.ProjectedCashflow30Days,
                projected_cashflow_60d_ils = radar.ProjectedCashflow60Days,
                projected_cashflow_90d_ils = radar.ProjectedCashflow90Days,
                cashflow_runway_days = radar.CashflowRunwayDays,
                profit_erosion_alerts = radar.ProfitErosionAlerts
            };
        }

        if (focus is "full" or "collections_priority")
        {
            bag["collections_priority"] = clients
                .Select(cl =>
                {
                    var sum = ledger.GetClient(cl.Id);
                    var pendingChecks = checks.Count(ch => ch.ClientId == cl.Id && ch.Status is CheckStatus.InVault or CheckStatus.Deposited);
                    return new
                    {
                        cl.Id,
                        cl.FullName,
                        cl.CompanyName,
                        cl.Phone,
                        outstanding_debt_ils = sum.OutstandingDebt,
                        total_paid_ils = sum.TotalPaid,
                        pending_checks_count = pendingChecks
                    };
                })
                .Where(x => x.outstanding_debt_ils > 0m)
                .OrderByDescending(x => x.outstanding_debt_ils)
                .Take(8)
                .ToList();
        }

        if (focus is "full" or "contract_profitability")
        {
            bag["contract_profitability"] = contracts
                .Where(c => c.Status != ContractStatus.Cancelled)
                .Select(c =>
                {
                    var ce = ledger.GetContract(c.Id);
                    return new
                    {
                        c.ContractNumber,
                        c.Title,
                        client = c.Client?.FullName,
                        agreed_ils = ce.AgreedAmount,
                        effective_paid_ils = ce.EffectivePaid,
                        remaining_ils = ce.RemainingBalance,
                        labor_cost_ils = FinancialLedgerService.RoundMoney(c.ActualLaborCost),
                        net_profit_ils = FinancialLedgerService.RoundMoney(c.ActualNetProfit),
                        margin_pct = c.ProfitMarginPercentage,
                        low_margin_warning = c.ProfitMarginPercentage < 35m
                    };
                })
                .OrderBy(x => x.margin_pct)
                .Take(10)
                .ToList();
        }

        if (focus is "full" or "team_capacity")
        {
            bag["team_capacity"] = workloads.Select(w => new
            {
                w.MemberId,
                w.FullName,
                w.RoleLabel,
                w.OpenTasksCount,
                w.EstimatedOpenHours,
                w.ActualLoggedHours,
                w.LoadPercent,
                availability = w.LoadPercent >= 85 ? "مضغوط" : w.LoadPercent <= 35 ? "متاح" : "متوازن"
            }).ToList();
        }

        if (focus is "full" or "alerts")
        {
            bag["alerts"] = radar.Alerts.Select(a => new { a.Category, a.Severity, a.TitleArabic, a.DetailArabic, a.TargetTab }).ToList();
        }

        return Ok("تم إعداد تحليل الذكاء التنفيذي للوكالة.", payload: JsonSerializer.SerializeToElement(bag));
    }

    private async Task<ZaidToolExecutionResult> GetClientDossierAsync(JsonElement args)
    {
        var client = await ResolveClientAsync(args);
        if (client == null) return Fail("لم أجد العميل المطلوب.");

        var allContracts = await _db.Contracts.Include(c => c.GeneratedTasks).Include(c => c.Payments).AsNoTracking().Where(c => c.ClientId == client.Id).OrderByDescending(c => c.CreatedAt).ToListAsync();
        var allPayments = await _db.PaymentRecords.AsNoTracking().Where(p => p.ClientId == client.Id && p.IsConfirmed).OrderByDescending(p => p.PaymentDate).ToListAsync();
        var allChecks = await _db.BankChecks.AsNoTracking().Where(ch => ch.ClientId == client.Id).OrderBy(ch => ch.DueDate).ToListAsync();
        var ledger = FinancialLedgerService.Compute([client], allContracts, allPayments);
        var cSum = ledger.GetClient(client.Id);
        var portalBase = (_cloud?.Config.WebPortalBaseUrl is { Length: > 0 } u ? u : "https://vivid-pulsee.netlify.app").TrimEnd('/');

        var dossier = JsonSerializer.SerializeToElement(new
        {
            client = new
            {
                client.Id,
                client.FullName,
                client.CompanyName,
                client.Phone,
                client.Email,
                client.Address,
                client.Notes,
                brand_colors = client.BrandColors,
                brand_fonts = client.BrandFonts,
                brand_links = client.BrandLinks
            },
            financials = new
            {
                total_agreed_ils = cSum.TotalAgreedDeals,
                total_paid_ils = cSum.TotalPaid,
                outstanding_debt_ils = cSum.OutstandingDebt,
                advance_credit_ils = cSum.AdvanceCredit
            },
            contracts = allContracts.Select(c =>
            {
                var ce = ledger.GetContract(c.Id);
                return new
                {
                    c.Id,
                    c.ContractNumber,
                    c.Title,
                    status = c.Status.ToArabic(),
                    agreed_ils = ce.AgreedAmount,
                    paid_ils = ce.EffectivePaid,
                    remaining_ils = ce.RemainingBalance,
                    progress_pct = c.ProgressPercentage,
                    portal_track_url = $"{portalBase}/?track={c.TrackingToken}",
                    open_tasks = c.GeneratedTasks.Count(t => t.Status != TaskItemStatus.Completed)
                };
            }),
            checks = allChecks.Select(ch => new
            {
                ch.CheckNumber,
                ch.BankName,
                ch.Amount,
                due_date = ch.DueDate.ToString("yyyy-MM-dd"),
                status = ch.Status.ToArabic(),
                is_overdue = ch.IsOverdue,
                is_due_soon = ch.IsDueSoon
            }),
            recent_payments = allPayments.Take(10).Select(p => new
            {
                p.Amount,
                method = p.Method.ToArabic(),
                date = p.PaymentDate.ToString("yyyy-MM-dd"),
                p.ReferenceNumber,
                p.Notes
            })
        });

        return Ok($"تم تجهيز الملف الشامل (360°) للعميل «{client.FullName}».", payload: dossier);
    }

    private async Task<ZaidToolExecutionResult> SearchRecordsAsync(JsonElement args)
    {
        var entity = ZaidJsonHelper.GetStr(args, "entity_type", "type").ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(entity)) entity = "all";
        var q = ZaidJsonHelper.GetStr(args, "query", "q");
        bool Match(string? text) => string.IsNullOrWhiteSpace(q) || (!string.IsNullOrEmpty(text) && text.Contains(q, StringComparison.OrdinalIgnoreCase));

        var bag = new Dictionary<string, object>();
        AgencyLedgerSnapshot? lazyLedger = null;
        async Task<AgencyLedgerSnapshot> GetLedgerAsync()
        {
            if (lazyLedger != null) return lazyLedger;
            var lc = await _db.Clients.AsNoTracking().ToListAsync();
            var lk = await _db.Contracts.AsNoTracking().ToListAsync();
            var lp = await _db.PaymentRecords.AsNoTracking().Where(p => p.IsConfirmed).ToListAsync();
            return lazyLedger = FinancialLedgerService.Compute(lc, lk, lp);
        }

        if (entity is "all" or "clients")
        {
            var ledger = await GetLedgerAsync();
            bag["clients"] = (await _db.Clients.OrderByDescending(c => c.CreatedAt).ToListAsync())
                .Where(c => Match(c.FullName) || Match(c.CompanyName) || Match(c.Phone)).Take(12)
                .Select(c =>
                {
                    var s = ledger.GetClient(c.Id);
                    return new { c.Id, c.FullName, c.CompanyName, c.Phone, c.Email, TotalAgreedDeals = s.TotalAgreedDeals, TotalPaid = s.TotalPaid, BalanceDue = s.OutstandingDebt, AdvanceCredit = s.AdvanceCredit };
                }).ToList();
        }
        if (entity is "all" or "contracts")
        {
            var ledger = await GetLedgerAsync();
            bag["contracts"] = (await _db.Contracts.Include(c => c.Client).OrderByDescending(c => c.CreatedAt).ToListAsync())
                .Where(c => Match(c.Title) || Match(c.ContractNumber) || Match(c.Client?.FullName)).Take(12)
                .Select(c =>
                {
                    var ce = ledger.GetContract(c.Id);
                    return new { c.Id, c.ContractNumber, c.Title, client = c.Client?.FullName, TotalAmount = ce.AgreedAmount, EffectivePaid = ce.EffectivePaid, RemainingBalance = ce.RemainingBalance, status = c.Status.ToString() };
                }).ToList();
        }
        if (entity is "all" or "tasks")
        {
            bag["tasks"] = (await _db.TaskItems.Include(t => t.AssignedToUser).OrderByDescending(t => t.CreatedAt).ToListAsync())
                .Where(t => Match(t.Title) || Match(t.Description) || Match(t.AssignedToUser?.FullName)).Take(12)
                .Select(t => new { t.Id, t.Title, assigned = t.AssignedToUser?.FullName, status = t.Status.ToString(), t.ProgressPercentage, t.IsTimerRunning }).ToList();
        }
        if (entity is "all" or "checks")
        {
            bag["checks"] = (await _db.BankChecks.Include(c => c.Client).OrderByDescending(c => c.CreatedAt).ToListAsync())
                .Where(c => Match(c.CheckNumber) || Match(c.BankName) || Match(c.DrawerName) || Match(c.Client?.FullName)).Take(12)
                .Select(c => new { c.Id, c.CheckNumber, c.BankName, c.Amount, status = c.Status.ToString(), due = c.DueDate.ToString("yyyy-MM-dd"), client = c.Client?.FullName }).ToList();
        }
        if (entity is "payments")
        {
            bag["payments"] = (await _db.PaymentRecords.Include(p => p.Client).OrderByDescending(p => p.PaymentDate).ToListAsync())
                .Where(p => Match(p.ReferenceNumber) || Match(p.Notes) || Match(p.Client?.FullName)).Take(12)
                .Select(p => new { p.Id, client = p.Client?.FullName, p.Amount, method = p.Method.ToString(), date = p.PaymentDate.ToString("yyyy-MM-dd"), p.ReferenceNumber }).ToList();
        }
        if (entity is "expenses")
        {
            bag["expenses"] = (await _db.CompanyExpenses.OrderByDescending(e => e.ExpenseDate).ToListAsync())
                .Where(e => Match(e.Title) || Match(e.ReceiptReferenceOrNote)).Take(12)
                .Select(e => new { e.Id, e.Title, e.Amount, category = e.Category.ToString(), date = e.ExpenseDate.ToString("yyyy-MM-dd") }).ToList();
        }
        if (entity is "subscriptions")
        {
            bag["subscriptions"] = (await _db.SubscriptionItems.OrderBy(s => s.NextRenewalDate).ToListAsync())
                .Where(s => Match(s.ServiceName) || Match(s.Notes)).Take(12)
                .Select(s => new { s.Id, s.ServiceName, s.Cost, cycle = s.Cycle.ToString(), renewal = s.NextRenewalDate.ToString("yyyy-MM-dd"), s.IsActive }).ToList();
        }
        if (entity is "leads")
        {
            bag["leads"] = (await _db.LeadProposals.OrderByDescending(l => l.CreatedAt).ToListAsync())
                .Where(l => Match(l.FullName) || Match(l.ProjectTitle) || Match(l.CompanyName)).Take(12)
                .Select(l => new { l.Id, l.FullName, l.CompanyName, l.ProjectTitle, l.ProposedAmount, l.Status }).ToList();
        }
        if (entity is "all" or "team_members")
        {
            bag["team_members"] = (await _db.TeamMembers.ToListAsync())
                .Where(m => Match(m.FullName) || Match(m.Username)).Take(15)
                .Select(m => new { m.Id, m.FullName, m.Username, role = m.Role.ToArabic(), m.MonthlyRateOrSalary, m.Phone, m.IsActive }).ToList();
        }
        if (entity == "audit_logs" && _auditSvc != null)
        {
            bag["audit_logs"] = _auditSvc.GetRecentLogs(15)
                .Where(a => Match(a.EventType) || Match(a.Details) || Match(a.ActorName))
                .Select(a => new { a.TimestampUtc, a.EventType, a.ActorName, a.Details, a.Severity }).ToList();
        }
        if (entity == "chat_rooms" && _cloud != null && _cloud.IsConnected)
        {
            bag["chat_rooms"] = (await _cloud.GetChatRoomsAsync()).Take(15);
        }
        if (entity == "advances" && _cloud != null && _cloud.IsConnected)
        {
            bag["advances"] = (await _cloud.GetAdvanceRequestsAsync()).Take(15);
        }

        return Ok("تم استخراج السجلات المطلوبة.", payload: JsonSerializer.SerializeToElement(bag));
    }

    private async Task<ZaidToolExecutionResult> SaveMemoryToolAsync(JsonElement args)
    {
        var key = ZaidJsonHelper.GetStr(args, "key");
        var content = ZaidJsonHelper.GetStr(args, "content");
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(content)) return Fail("المفتاح والمحتوى مطلوبان.");
        var saved = await _memorySvc.SaveMemoryAsync(ZaidJsonHelper.GetStr(args, "category"), key, content, ZaidJsonHelper.GetInt(args, 4, "importance"));
        return Ok($"حفظت المعلومة بذاكرتي: «{saved.Key}»", payload: new { saved.Id, saved.Key });
    }

    private async Task<ZaidToolExecutionResult> RecallMemoryToolAsync(JsonElement args)
    {
        var rows = await _memorySvc.RecallMemoriesAsync(ZaidJsonHelper.GetStr(args, "query"), 15);
        return Ok($"تم استرجاع {rows.Count} ذكريات.", payload: rows.Select(r => new { r.Id, r.Category, r.Key, r.Content, r.Importance }));
    }

    private static ZaidToolExecutionResult NavigateTabTool(JsonElement args)
    {
        var tab = ZaidJsonHelper.GetStr(args, "tab");
        if (string.IsNullOrWhiteSpace(tab)) return Fail("يرجى تحديد الشاشة.");
        return Ok($"جاري فتح شاشة {tab}.", visualStep: new ZaidVisualStep(tab, null, null, [], "انتقال زيد", $"فتح {tab}"));
    }

    private async Task<ZaidToolExecutionResult> AddClientAsync(JsonElement args)
    {
        var fullName = ZaidJsonHelper.GetStr(args, "full_name", "name");
        if (string.IsNullOrWhiteSpace(fullName)) return Fail("اسم العميل مطلوب.");

        var client = new Client
        {
            FullName = fullName,
            CompanyName = ZaidJsonHelper.GetStr(args, "company_name", "company"),
            Phone = ZaidJsonHelper.GetStr(args, "phone"),
            Email = ZaidJsonHelper.GetStr(args, "email"),
            Address = ZaidJsonHelper.GetStr(args, "address"),
            Notes = ZaidJsonHelper.GetStr(args, "notes"),
            BrandColors = ZaidJsonHelper.GetStr(args, "brand_colors"),
            BrandFonts = ZaidJsonHelper.GetStr(args, "brand_fonts"),
            BrandLinks = ZaidJsonHelper.GetStr(args, "brand_links")
        };
        _db.Clients.Add(client);
        await _db.SaveChangesAsync();
        await SaveOptionalCustomFieldsAsync("client", client.Id, args);

        var autoReport = await _engine.TriggerEventAsync(new AutomationEventContext(
            "client_created", Title: client.FullName, ClientId: client.Id, ClientName: client.FullName));
        var autoSuffix = autoReport.Logs.Count > 0 ? $" | {string.Join(" • ", autoReport.Logs)}" : "";

        var fields = new List<ZaidVisualField>
        {
            new("[data-zaid-field='client-fullname']", "الاسم", client.FullName),
            new("[data-zaid-field='client-company']", "الشركة", client.CompanyName),
            new("[data-zaid-field='client-phone']", "الهاتف", client.Phone),
            new("[data-zaid-field='client-email']", "البريد", client.Email),
            new("[data-zaid-field='client-address']", "العنوان", client.Address)
        }.Where(f => !string.IsNullOrWhiteSpace(f.Value)).ToList();

        return Ok($"تم إضافة العميل «{client.FullName}» بنجاح.{autoSuffix}",
            new ZaidVisualStep("Clients", "[data-zaid-open='add-client']", "[data-zaid-submit='save-client']", fields, "زيد أضاف عميل ✅", $"تم تسجيل {client.FullName}", client.Id),
            new { client_id = client.Id, client.FullName, automations_triggered = autoReport.MatchedRulesCount });
    }

    private async Task<ZaidToolExecutionResult> UpdateClientAsync(JsonElement args)
    {
        var client = await ResolveClientAsync(args);
        if (client == null) return Fail("لم أجد العميل المطلوب.");
        ApplyIfNotEmpty(ZaidJsonHelper.GetStr(args, "full_name"), v => client.FullName = v);
        ApplyIfNotEmpty(ZaidJsonHelper.GetStr(args, "company_name"), v => client.CompanyName = v);
        ApplyIfNotEmpty(ZaidJsonHelper.GetStr(args, "phone"), v => client.Phone = v);
        ApplyIfNotEmpty(ZaidJsonHelper.GetStr(args, "email"), v => client.Email = v);
        ApplyIfNotEmpty(ZaidJsonHelper.GetStr(args, "address"), v => client.Address = v);
        ApplyIfNotEmpty(ZaidJsonHelper.GetStr(args, "notes"), v => client.Notes = v);
        await _db.SaveChangesAsync();
        await SaveOptionalCustomFieldsAsync("client", client.Id, args);
        return Ok($"تم تحديث بيانات العميل «{client.FullName}».",
            new ZaidVisualStep("Clients", null, null, [], "تحديث عميل ✅", client.FullName, SearchSelector: "[data-zaid-search='clients']", SearchText: client.FullName));
    }

    private async Task<ZaidToolExecutionResult> ManageTeamMemberAsync(JsonElement args, bool confirmed)
    {
        var action = ZaidJsonHelper.GetStr(args, "action").ToLowerInvariant();
        if (action == "delete")
            return confirmed ? await DeleteTeamMemberAsync(args) : await BuildConfirmationResultAsync("manage_team_member", args);

        if (action == "add")
        {
            var fullName = ZaidJsonHelper.GetStr(args, "full_name");
            if (string.IsNullOrWhiteSpace(fullName)) return Fail("الاسم الكامل للعضو مطلوب.");
            var roleStr = ZaidJsonHelper.GetStr(args, "role");
            var customTitleArg = ZaidJsonHelper.GetStr(args, "custom_role_title");
            var wantsFullAdmin = roleStr.Equals("Admin", StringComparison.OrdinalIgnoreCase) ||
                                 ZaidJsonHelper.GetBool(args, false, "full_permissions", "is_co_admin");
            var pin = ZaidJsonHelper.GetStr(args, "pin");
            if ((wantsFullAdmin || !string.IsNullOrWhiteSpace(pin)) && !confirmed)
                return await BuildConfirmationResultAsync("manage_team_member", args);

            var salary = ZaidJsonHelper.GetDecimal(args, "monthly_salary", "salary");
            var effectiveRoleTitleInput = !string.IsNullOrWhiteSpace(customTitleArg)
                ? customTitleArg
                : (wantsFullAdmin && (string.IsNullOrWhiteSpace(roleStr) || roleStr.Equals("Admin", StringComparison.OrdinalIgnoreCase))
                    ? "نائب المدير"
                    : roleStr);

            // حل المنصب: يدعم المناصب الأساسية + المخصصة + إنشاء منصب جديد حياً على الشاشات فوراً إن لم يكن موجوداً!
            var roleRes = await _extSvc.ResolveRoleAssignmentAsync(effectiveRoleTitleInput);
            bool autoCreatedRole = false;
            if (!roleRes.MatchedKnownRole && !string.IsNullOrWhiteSpace(effectiveRoleTitleInput) &&
                !effectiveRoleTitleInput.Equals("Admin", StringComparison.OrdinalIgnoreCase))
            {
                var createdRole = await _extSvc.UpsertCustomRoleAsync(new CustomRoleDefinition
                {
                    TitleAr = effectiveRoleTitleInput.Trim(),
                    TitleEn = ZaidJsonHelper.GetStr(args, "role_en"),
                    ColorHex = string.IsNullOrWhiteSpace(ZaidJsonHelper.GetStr(args, "role_color_hex"))
                        ? (wantsFullAdmin ? "#1E293B" : "#0F766E")
                        : ZaidJsonHelper.GetStr(args, "role_color_hex"),
                    Icon = string.IsNullOrWhiteSpace(ZaidJsonHelper.GetStr(args, "role_icon"))
                        ? (wantsFullAdmin ? "👑" : "✦")
                        : ZaidJsonHelper.GetStr(args, "role_icon"),
                    DefaultMonthlySalary = salary > 0 ? salary : 5000m,
                    BasePermissionRole = wantsFullAdmin
                        ? RoleType.ProjectManager
                        : AgencyDynamicExtensionService.SanitizeNonAdminBaseRole(ZaidJsonHelper.GetStr(args, "base_role"), RoleType.Developer),
                    Department = wantsFullAdmin ? "الإدارة العليا" : "عمليات الوكالة",
                    Description = wantsFullAdmin ? "منصب إداري تنفيذي مخصص" : "منصب ديناميكي أُنشئ تلقائياً بواسطة زيد"
                }, actor: "ZaidAi", reason: $"إنشاء منصب جديد تلقائياً عند إضافة {fullName}");

                roleRes = new RoleResolutionResult(
                    createdRole.BasePermissionRole,
                    createdRole.Key,
                    createdRole.TitleAr,
                    createdRole.ColorHex,
                    createdRole.Icon,
                    createdRole.DefaultMonthlySalary,
                    IsCustomRole: true,
                    MatchedKnownRole: true);
                autoCreatedRole = true;
            }

            var username = ZaidJsonHelper.GetStr(args, "username");
            if (string.IsNullOrWhiteSpace(username) || username.Equals("admin", StringComparison.OrdinalIgnoreCase))
                username = $"member_{Guid.NewGuid():N}"[..12];
            if (await _db.TeamMembers.AnyAsync(m => m.Username.ToLower() == username.ToLower()))
                username = $"{username}_{Guid.NewGuid():N}"[..Math.Min(username.Length + 5, 24)];

            var pwHash = _security != null ? _security.HashPassword(Guid.NewGuid().ToString("N")) : "";

            var member = new TeamMember
            {
                FullName = fullName,
                Username = username,
                PasswordHash = pwHash,
                Role = (wantsFullAdmin && confirmed) ? RoleType.Admin : (roleRes.BaseRole == RoleType.Admin ? RoleType.Developer : roleRes.BaseRole),
                CustomRoleKey = roleRes.IsCustomRole ? roleRes.CustomRoleKey : string.Empty,
                CustomRoleTitle = roleRes.IsCustomRole ? roleRes.CustomRoleTitle : (wantsFullAdmin && !string.IsNullOrWhiteSpace(effectiveRoleTitleInput) ? effectiveRoleTitleInput.Trim() : string.Empty),
                Phone = ZaidJsonHelper.GetStr(args, "phone"),
                Email = ZaidJsonHelper.GetStr(args, "email"),
                MonthlyRateOrSalary = salary > 0 ? salary : roleRes.DefaultMonthlySalary,
                IsActive = true
            };
            _db.TeamMembers.Add(member);
            await _db.SaveChangesAsync();
            await SaveOptionalCustomFieldsAsync("team_member", member.Id, args);

            var pinMsg = string.Empty;
            if (!string.IsNullOrWhiteSpace(pin) && _teamAuth != null)
            {
                if (!confirmed)
                {
                    return await BuildConfirmationResultAsync("manage_team_member", args);
                }
                var pinRes = _teamAuth.SetMemberAccessPin(member.Id, pin, RoleType.Admin);
                pinMsg = pinRes.Success
                    ? " • تم تفعيل رمز PIN الشخصي بنجاح وسيظهر الحساب فوراً على شاشة تسجيل الدخول!"
                    : $" • تنبيه PIN: {pinRes.Message}";
            }

            var fields = new List<ZaidVisualField>
            {
                new("[data-zaid-field='member-name']", "اسم العضو", member.FullName),
                new("[data-zaid-field='member-salary']", "الراتب", member.MonthlyRateOrSalary.ToString(CultureInfo.InvariantCulture)),
                new("[data-zaid-field='member-phone']", "الهاتف", member.Phone),
                new("[data-zaid-field='member-email']", "البريد", member.Email)
            }.Where(f => !string.IsNullOrWhiteSpace(f.Value)).ToList();

            var roleExtra = autoCreatedRole
                ? $" (وأنشأت منصب «{member.DisplayRoleTitle}» حياً بالنظام وظهر فوراً بكل الشاشات!)"
                : string.Empty;
            var fullPermNote = member.Role == RoleType.Admin ? " [صلاحيات إدارة كاملة ✓]" : string.Empty;

            return Ok($"تمت إضافة الكادر «{member.FullName}» ({member.DisplayRoleTitle}){fullPermNote}{roleExtra}{pinMsg}",
                new ZaidVisualStep("Tasks", "[data-zaid-open='add-member']", "[data-zaid-submit='save-member']", fields, "عضو فريق جديد ✅", member.FullName, member.Id),
                new { member_id = member.Id, member.FullName, member.Username, role_title = member.DisplayRoleTitle, custom_role_key = member.CustomRoleKey, full_permissions = member.Role == RoleType.Admin, auto_created_role = autoCreatedRole });
        }

        var existing = await ResolveTeamMemberAsync(args);
        if (existing == null) return Fail("لم أجد عضو الفريق المطلوب.");

        if (action == "set_pin")
        {
            if (!confirmed) return await BuildConfirmationResultAsync("manage_team_member", args);
            if (_teamAuth == null) return Fail("خدمة تعيين PIN غير متاحة.");
            var pinRes = _teamAuth.SetMemberAccessPin(existing.Id, ZaidJsonHelper.GetStr(args, "pin"), RoleType.Admin);
            return pinRes.Success
                ? Ok($"تم تعيين رمز الدخول للعضو {existing.FullName} بنجاح.", new ZaidVisualStep("Tasks", "[data-zaid-subtab='team']", null, [], "تحديث PIN ✅", existing.FullName))
                : Fail(pinRes.Message);
        }

        if (action == "toggle_active")
        {
            var nextActive = ZaidJsonHelper.GetBool(args, !existing.IsActive, "is_active");
            if (!nextActive)
            {
                var roster = await _db.TeamMembers.AsNoTracking().ToListAsync();
                var guard = AgencyOperationsHelper.EvaluateTeamMemberProtection(roster, existing, TeamMemberMutationKind.Deactivate);
                if (!guard.Allowed) return Fail(guard.Reason);
            }
            existing.IsActive = nextActive;
            await _db.SaveChangesAsync();
            return Ok($"تم {(existing.IsActive ? "تفعيل" : "تعطيل")} العضو «{existing.FullName}».",
                new ZaidVisualStep("Tasks", "[data-zaid-subtab='team']", null, [], "تحديث حالة عضو ✅", existing.FullName));
        }

        if (action == "update")
        {
            var requestedRoleRaw = ZaidJsonHelper.GetStr(args, "role");
            var customTitleArg = ZaidJsonHelper.GetStr(args, "custom_role_title");
            var wantsFullAdmin = requestedRoleRaw.Equals("Admin", StringComparison.OrdinalIgnoreCase) ||
                                 ZaidJsonHelper.GetBool(args, false, "full_permissions", "is_co_admin");
            var pin = ZaidJsonHelper.GetStr(args, "pin");
            if ((wantsFullAdmin || !string.IsNullOrWhiteSpace(pin)) && !confirmed)
                return await BuildConfirmationResultAsync("manage_team_member", args);

            if (wantsFullAdmin)
            {
                existing.Role = RoleType.Admin;
                var deputyTitle = !string.IsNullOrWhiteSpace(customTitleArg)
                    ? customTitleArg.Trim()
                    : (!string.IsNullOrWhiteSpace(requestedRoleRaw) && !requestedRoleRaw.Equals("Admin", StringComparison.OrdinalIgnoreCase)
                        ? requestedRoleRaw.Trim()
                        : (string.IsNullOrWhiteSpace(existing.CustomRoleTitle) ? "نائب المدير" : existing.CustomRoleTitle));
                var roleRes = await _extSvc.ResolveRoleAssignmentAsync(deputyTitle);
                if (!roleRes.MatchedKnownRole && !deputyTitle.Equals("Admin", StringComparison.OrdinalIgnoreCase))
                {
                    var created = await _extSvc.UpsertCustomRoleAsync(new CustomRoleDefinition
                    {
                        TitleAr = deputyTitle,
                        ColorHex = "#1E293B",
                        Icon = "👑",
                        DefaultMonthlySalary = existing.MonthlyRateOrSalary > 0 ? existing.MonthlyRateOrSalary : 6000m,
                        BasePermissionRole = RoleType.ProjectManager,
                        Department = "الإدارة العليا"
                    }, actor: "ZaidAi", reason: $"ترقية {existing.FullName} إلى {deputyTitle}");
                    existing.CustomRoleKey = created.Key;
                    existing.CustomRoleTitle = created.TitleAr;
                }
                else
                {
                    existing.CustomRoleKey = roleRes.IsCustomRole ? roleRes.CustomRoleKey : existing.CustomRoleKey;
                    existing.CustomRoleTitle = deputyTitle;
                }
            }
            else if (!string.IsNullOrWhiteSpace(requestedRoleRaw))
            {
                var roleRes = await _extSvc.ResolveRoleAssignmentAsync(requestedRoleRaw);
                if (!roleRes.MatchedKnownRole)
                {
                    var created = await _extSvc.UpsertCustomRoleAsync(new CustomRoleDefinition
                    {
                        TitleAr = requestedRoleRaw.Trim(),
                        ColorHex = ZaidJsonHelper.GetStr(args, "role_color_hex"),
                        Icon = ZaidJsonHelper.GetStr(args, "role_icon"),
                        DefaultMonthlySalary = existing.MonthlyRateOrSalary > 0 ? existing.MonthlyRateOrSalary : 5000m,
                        BasePermissionRole = RoleType.Developer
                    }, actor: "ZaidAi", reason: $"إنشاء منصب جديد عند تعديل {existing.FullName}");
                    roleRes = new RoleResolutionResult(created.BasePermissionRole, created.Key, created.TitleAr, created.ColorHex, created.Icon, created.DefaultMonthlySalary, true, true);
                }

                if (roleRes.BaseRole != existing.Role)
                {
                    var roster = await _db.TeamMembers.AsNoTracking().ToListAsync();
                    var guard = AgencyOperationsHelper.EvaluateTeamMemberProtection(roster, existing, TeamMemberMutationKind.UpdateRole, requestedNewRole: roleRes.BaseRole);
                    if (!guard.Allowed) return Fail(guard.Reason);
                    existing.Role = roleRes.BaseRole;
                }
                existing.CustomRoleKey = roleRes.IsCustomRole ? roleRes.CustomRoleKey : string.Empty;
                existing.CustomRoleTitle = roleRes.IsCustomRole ? roleRes.CustomRoleTitle : string.Empty;
            }
            ApplyIfNotEmpty(ZaidJsonHelper.GetStr(args, "full_name"), v => existing.FullName = v);
            ApplyIfNotEmpty(ZaidJsonHelper.GetStr(args, "phone"), v => existing.Phone = v);
            ApplyIfNotEmpty(ZaidJsonHelper.GetStr(args, "email"), v => existing.Email = v);
            var sal = ZaidJsonHelper.GetDecimal(args, "monthly_salary", "salary");
            if (sal > 0) existing.MonthlyRateOrSalary = sal;
            await _db.SaveChangesAsync();
            await SaveOptionalCustomFieldsAsync("team_member", existing.Id, args);

            var pinMsg = string.Empty;
            if (!string.IsNullOrWhiteSpace(pin) && _teamAuth != null)
            {
                var pinRes = _teamAuth.SetMemberAccessPin(existing.Id, pin, RoleType.Admin);
                pinMsg = pinRes.Success
                    ? " • تم تعيين رمز PIN الشخصي وظهور الحساب على شاشة تسجيل الدخول!"
                    : $" • تنبيه PIN: {pinRes.Message}";
            }

            return Ok($"تم تحديث بيانات العضو «{existing.FullName}» ({existing.DisplayRoleTitle}){(existing.Role == RoleType.Admin ? " [صلاحيات إدارة كاملة ✓]" : "")}{pinMsg}.",
                new ZaidVisualStep("Tasks", "[data-zaid-subtab='team']", null, [], "تحديث كادر ✅", existing.FullName));
        }

        return Fail($"إجراء فريق غير معروف: {action}");
    }

    private async Task<ZaidToolExecutionResult> ManageContractAsync(JsonElement args, bool confirmed)
    {
        var action = ZaidJsonHelper.GetStr(args, "action").ToLowerInvariant();
        if (action == "delete")
            return confirmed ? await DeleteContractAsync(args) : await BuildConfirmationResultAsync("manage_contract", args);

        if (action is "add" or "create")
        {
            var client = await ResolveClientAsync(args);
            if (client == null) return Fail("يرجى تحديد اسم أو معرف عميل لربط العقد.");
            var title = ZaidJsonHelper.GetStr(args, "title");
            if (string.IsNullOrWhiteSpace(title)) return Fail("عنوان العقد مطلوب.");

            var parsedItems = new List<ContractItem>();
            if (args.TryGetProperty("items", out var itemsEl) && itemsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var it in itemsEl.EnumerateArray())
                {
                    var itTitle = ZaidJsonHelper.GetStr(it, "title", "name");
                    var itAmt = ZaidJsonHelper.GetDecimal(it, "amount", "price");
                    if (!string.IsNullOrWhiteSpace(itTitle) && itAmt > 0)
                    {
                        var itemRoleRes = await _extSvc.ResolveRoleAssignmentAsync(ZaidJsonHelper.GetStr(it, "role"));
                        parsedItems.Add(new ContractItem
                        {
                            Title = itTitle,
                            Description = ZaidJsonHelper.GetStr(it, "description"),
                            TargetRole = itemRoleRes.BaseRole == RoleType.Admin ? RoleType.Developer : itemRoleRes.BaseRole,
                            CustomRoleKey = itemRoleRes.IsCustomRole ? itemRoleRes.CustomRoleKey : string.Empty,
                            CustomRoleTitle = itemRoleRes.IsCustomRole ? itemRoleRes.CustomRoleTitle : string.Empty,
                            Price = itAmt,
                            EstimatedHours = Math.Max(1, ZaidJsonHelper.GetInt(it, 6, "estimated_hours"))
                        });
                    }
                }
            }

            var amount = ZaidJsonHelper.GetDecimal(args, "total_amount", "amount");
            if (amount <= 0 && parsedItems.Count > 0)
            {
                amount = parsedItems.Sum(i => i.Price);
            }
            if (amount <= 0) return Fail("قيمة العقد (> 0) أو بنود العقد مطلوبة.");

            var days = Math.Max(1, ZaidJsonHelper.GetInt(args, 30, "delivery_days"));
            var contract = new Contract
            {
                ClientId = client.Id,
                Title = title,
                TotalAmount = amount,
                StartDate = DateTime.Now,
                DeliveryDeadline = DateTime.Now.AddDays(days),
                Status = ContractStatus.Active,
                IsRetainer = ZaidJsonHelper.GetBool(args, false, "is_retainer"),
                ProjectScope = ZaidJsonHelper.GetStr(args, "project_scope", "scope")
            };
            if (parsedItems.Count > 0)
            {
                foreach (var pi in parsedItems)
                {
                    pi.ContractId = contract.Id;
                    contract.Items.Add(pi);
                }
            }
            else
            {
                contract.Items.Add(new ContractItem { ContractId = contract.Id, Title = title, Description = contract.ProjectScope, TargetRole = RoleType.Developer, Price = amount, EstimatedHours = 12 });
            }
            _db.Contracts.Add(contract);
            await _db.SaveChangesAsync();
            await SaveOptionalCustomFieldsAsync("contract", contract.Id, args);

            var tasksCreated = 0;
            if (ZaidJsonHelper.GetBool(args, false, "decompose_to_tasks"))
                tasksCreated = await new ContractService(_db).DecomposeContractToTasksAsync(contract.Id);

            var autoReport = await _engine.TriggerEventAsync(new AutomationEventContext(
                "contract_created",
                Title: contract.Title,
                Amount: contract.TotalAmount,
                ClientId: client.Id,
                ClientName: client.FullName,
                ContractId: contract.Id,
                ContractTitle: contract.Title));
            var autoSuffix = autoReport.Logs.Count > 0 ? $" | {string.Join(" • ", autoReport.Logs)}" : "";

            return Ok($"تم إنشاء العقد «{contract.Title}» ({contract.ContractNumber}) بقيمة {CurrencyHelper.FormatIls(contract.TotalAmount)}" +
                      (tasksCreated > 0 ? $" وتفكيك {tasksCreated} مهمة." : ".") + autoSuffix,
                new ZaidVisualStep("Contracts", "[data-zaid-open='add-contract']", "[data-zaid-submit='save-contract']",
                    [new("[data-zaid-field='contract-title']", "عنوان المشروع", contract.Title)], "عقد جديد ✅", $"{contract.ContractNumber} • {client.FullName}", contract.Id),
                new { contract_id = contract.Id, contract.ContractNumber, tasksCreated, automations_triggered = autoReport.MatchedRulesCount, automation_tasks = autoReport.TasksCreatedCount });
        }

        var existing = await ResolveContractAsync(args);
        if (existing == null) return Fail("لم أجد العقد المطلوب.");

        if (action == "decompose_to_tasks")
        {
            var cnt = await new ContractService(_db).DecomposeContractToTasksAsync(existing.Id);
            return Ok($"تم تفكيك العقد «{existing.Title}» إلى {cnt} مهمة عمل.",
                new ZaidVisualStep("Tasks", null, null, [], "تفكيك العقد ✅", $"{cnt} مهام جديدة", null, "[data-zaid-search='tasks']", existing.Title));
        }

        if (action == "update_status")
        {
            var stRaw = ZaidJsonHelper.GetStr(args, "status").Trim().ToLowerInvariant();
            ContractStatus st;
            if (stRaw is "cancelled" or "ملغي" or "ملغى") st = ContractStatus.Cancelled;
            else if (stRaw is "completed" or "مكتمل" or "مسلم") st = ContractStatus.Completed;
            else if (stRaw is "active" or "نشط" or "ساري") st = ContractStatus.Active;
            else if (stRaw is "draft" or "مسودة") st = ContractStatus.Draft;
            else if (!Enum.TryParse(stRaw, true, out st))
                return Fail("حالة العقد غير صالحة.");

            if (st is ContractStatus.Cancelled or ContractStatus.Completed && !confirmed)
                return await BuildConfirmationResultAsync("manage_contract", args);
            existing.Status = st;
            await _db.SaveChangesAsync();
            return Ok($"تم تحويل حالة العقد {existing.ContractNumber} إلى {st.ToArabic()}.",
                new ZaidVisualStep("Contracts", null, null, [], "تحديث عقد ✅", existing.Title, existing.Id, "[data-zaid-search='contracts']", existing.Title));
        }

        if (action == "update")
        {
            ApplyIfNotEmpty(ZaidJsonHelper.GetStr(args, "title"), v => existing.Title = v);
            ApplyIfNotEmpty(ZaidJsonHelper.GetStr(args, "project_scope", "scope"), v => existing.ProjectScope = v);
            var amt = ZaidJsonHelper.GetDecimal(args, "total_amount", "amount");
            if (amt > 0) existing.TotalAmount = amt;
            var days = ZaidJsonHelper.GetInt(args, 0, "delivery_days");
            if (days > 0) existing.DeliveryDeadline = DateTime.Now.AddDays(days);
            await _db.SaveChangesAsync();
            return Ok($"تم تعديل العقد «{existing.Title}».",
                new ZaidVisualStep("Contracts", null, null, [], "تعديل عقد ✅", existing.Title, existing.Id, "[data-zaid-search='contracts']", existing.Title));
        }

        return Fail($"إجراء عقد غير معروف: {action}");
    }

    private async Task<ZaidToolExecutionResult> ManageLeadAsync(JsonElement args, bool confirmed)
    {
        var action = ZaidJsonHelper.GetStr(args, "action").ToLowerInvariant();
        if (action == "delete")
            return confirmed ? await DeleteLeadAsync(args) : await BuildConfirmationResultAsync("manage_lead", args);

        if (action == "add")
        {
            var fullName = ZaidJsonHelper.GetStr(args, "full_name");
            var proj = ZaidJsonHelper.GetStr(args, "project_title");
            if (string.IsNullOrWhiteSpace(fullName) || string.IsNullOrWhiteSpace(proj)) return Fail("الاسم وعنوان المشروع مطلوبان.");
            var lead = new LeadProposal
            {
                FullName = fullName,
                CompanyName = ZaidJsonHelper.GetStr(args, "company_name"),
                Phone = ZaidJsonHelper.GetStr(args, "phone"),
                ProjectTitle = proj,
                ProposedAmount = ZaidJsonHelper.GetDecimal(args, "proposed_amount"),
                Scope = ZaidJsonHelper.GetStr(args, "scope"),
                Status = "new"
            };
            _db.LeadProposals.Add(lead);
            await _db.SaveChangesAsync();
            var leadFields = new List<ZaidVisualField>
            {
                new("[data-zaid-field='lead-fullname']", "الاسم", lead.FullName),
                new("[data-zaid-field='lead-company']", "الشركة", lead.CompanyName),
                new("[data-zaid-field='lead-phone']", "الهاتف", lead.Phone),
                new("[data-zaid-field='lead-title']", "عنوان العرض", lead.ProjectTitle),
                new("[data-zaid-field='lead-amount']", "القيمة", lead.ProposedAmount.ToString(CultureInfo.InvariantCulture))
            }.Where(f => !string.IsNullOrWhiteSpace(f.Value)).ToList();

            return Ok($"تم إضافة الفرصة «{lead.ProjectTitle}» للعميل {lead.FullName}.",
                new ZaidVisualStep("Contracts", "[data-zaid-open='open-leads']", "[data-zaid-submit='save-lead']", leadFields, "عرض سعر جديد ✅", lead.ProjectTitle, lead.Id),
                new { lead_id = lead.Id });
        }

        var existing = await ResolveLeadAsync(args);
        if (existing == null) return Fail("لم أجد الفرصة المطلوبة.");

        if (action == "convert_to_contract")
        {
            if (string.Equals(existing.Status, "converted", StringComparison.OrdinalIgnoreCase))
            {
                return Fail($"العرض «{existing.ProjectTitle}» محوّل إلى عميل وعقد مسبقاً ولا يمكن تكرار التحويل.");
            }
            var (client, contract) = AgencyOperationsHelper.ConvertLeadToClientAndContract(existing);
            _db.Clients.Add(client);
            _db.Contracts.Add(contract);
            await _db.SaveChangesAsync();
            return Ok($"تم تحويل العرض إلى العميل «{client.FullName}» + العقد «{contract.Title}» ({contract.ContractNumber}).",
                new ZaidVisualStep("Contracts", null, null, [], "تحويل عرض لعقد ✅", contract.Title, contract.Id, "[data-zaid-search='contracts']", contract.ContractNumber),
                new { client_id = client.Id, contract_id = contract.Id });
        }

        if (action == "update")
        {
            ApplyIfNotEmpty(ZaidJsonHelper.GetStr(args, "status"), v => existing.Status = v);
            ApplyIfNotEmpty(ZaidJsonHelper.GetStr(args, "project_title"), v => existing.ProjectTitle = v);
            var amt = ZaidJsonHelper.GetDecimal(args, "proposed_amount");
            if (amt > 0) existing.ProposedAmount = amt;
            existing.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
            return Ok($"تم تحديث العرض «{existing.ProjectTitle}».",
                new ZaidVisualStep("Contracts", "[data-zaid-open='open-leads']", null, [], "تحديث عرض سعر ✅", existing.ProjectTitle));
        }

        return Fail($"إجراء فرصة غير معروف: {action}");
    }

    private async Task<ZaidToolExecutionResult> ManageTaskAsync(JsonElement args, bool confirmed)
    {
        var action = ZaidJsonHelper.GetStr(args, "action").ToLowerInvariant();
        if (action == "delete")
            return confirmed ? await DeleteTaskAsync(args) : await BuildConfirmationResultAsync("manage_task", args);

        if (action is "add" or "create")
        {
            var title = ZaidJsonHelper.GetStr(args, "title");
            if (string.IsNullOrWhiteSpace(title)) return Fail("عنوان المهمة مطلوب.");
            var member = await ResolveTeamMemberAsync(args, "assigned_to")
                         ?? (await _db.TeamMembers.Where(m => m.IsActive).ToListAsync()).FirstOrDefault(m => m.Role != RoleType.Admin)
                         ?? await _db.TeamMembers.FirstOrDefaultAsync();
            if (member == null) return Fail("لا يوجد عضو فريق نشط.");

            var prio = Enum.TryParse<TaskPriority>(ZaidJsonHelper.GetStr(args, "priority"), true, out var pr) ? pr : TaskPriority.Medium;
            var task = new TaskItem
            {
                Title = title,
                Description = ZaidJsonHelper.GetStr(args, "description"),
                AssignedToUserId = member.Id,
                ContractId = (await ResolveContractAsync(args))?.Id,
                Priority = prio,
                Deadline = DateTime.Now.AddDays(Math.Max(1, ZaidJsonHelper.GetInt(args, 7, "deadline_days"))),
                EstimatedHours = ZaidJsonHelper.GetDecimal(args, "estimated_hours") is > 0 and var h ? h : 4m,
                DeliverableLinkOrNotes = ZaidJsonHelper.GetStr(args, "deliverable_link")
            };
            _db.TaskItems.Add(task);
            await _db.SaveChangesAsync();

            var fields = new List<ZaidVisualField>
            {
                new("[data-zaid-field='task-title']", "العنوان", task.Title),
                new("[data-zaid-field='task-desc']", "الوصف", task.Description),
                new("[data-zaid-field='task-hours']", "الساعات", task.EstimatedHours.ToString(CultureInfo.InvariantCulture))
            }.Where(f => !string.IsNullOrWhiteSpace(f.Value)).ToList();

            return Ok($"تم تكليف المهمة «{task.Title}» للعضو {member.FullName}.",
                new ZaidVisualStep("Tasks", "[data-zaid-open='add-task']", "[data-zaid-submit='save-task']", fields, "مهمة جديدة ✅", $"{task.Title} -> {member.FullName}", task.Id),
                new { task_id = task.Id });
        }

        var existing = await ResolveTaskAsync(args);
        if (existing == null) return Fail("لم أجد المهمة المطلوبة.");

        if (action == "start_timer")
        {
            AgencyOperationsHelper.StartTaskStopwatch(existing, DateTime.UtcNow);
            await _db.SaveChangesAsync();
            return Ok($"تم تشغيل ساعة الوقت للمهمة «{existing.Title}».", new ZaidVisualStep("Tasks", null, null, [], "تشغيل العداد ⏱️", existing.Title, SearchSelector: "[data-zaid-search='tasks']", SearchText: existing.Title));
        }
        if (action == "stop_timer")
        {
            var added = AgencyOperationsHelper.StopTaskStopwatch(existing, DateTime.UtcNow);
            await _db.SaveChangesAsync();
            return Ok($"تم إيقاف العداد (+{added:0.##} ساعة) للمهمة «{existing.Title}».", new ZaidVisualStep("Tasks", null, null, [], "إيقاف العداد ⏱️", existing.Title, SearchSelector: "[data-zaid-search='tasks']", SearchText: existing.Title));
        }
        if (action == "add_revision")
        {
            existing.CurrentRevisionsCount += 1;
            await _db.SaveChangesAsync();
            return Ok($"تم تسجيل جولة تعديل #{existing.CurrentRevisionsCount} للمهمة «{existing.Title}».", new ZaidVisualStep("Tasks", null, null, [], "جولة تعديل جديدة ✅", existing.Title, SearchSelector: "[data-zaid-search='tasks']", SearchText: existing.Title));
        }
        if (action is "set_status" or "update")
        {
            if (Enum.TryParse<TaskItemStatus>(ZaidJsonHelper.GetStr(args, "status"), true, out var st))
            {
                existing.Status = st;
                if (st == TaskItemStatus.Completed)
                {
                    existing.ProgressPercentage = 100;
                    existing.CompletedAt = DateTime.Now;
                    if (existing.IsTimerRunning) AgencyOperationsHelper.StopTaskStopwatch(existing, DateTime.UtcNow);
                }
                else
                {
                    existing.CompletedAt = null;
                }
            }
            if (Enum.TryParse<TaskPriority>(ZaidJsonHelper.GetStr(args, "priority"), true, out var nextPrio))
            {
                existing.Priority = nextPrio;
            }
            var prog = ZaidJsonHelper.GetInt(args, -1, "progress_percentage");
            if (prog >= 0) existing.ProgressPercentage = Math.Clamp(prog, 0, 100);
            ApplyIfNotEmpty(ZaidJsonHelper.GetStr(args, "title"), v => existing.Title = v);
            ApplyIfNotEmpty(ZaidJsonHelper.GetStr(args, "description"), v => existing.Description = v);
            ApplyIfNotEmpty(ZaidJsonHelper.GetStr(args, "deliverable_link"), v => existing.DeliverableLinkOrNotes = v);

            var reassignNote = "";
            var assignedToId = ZaidJsonHelper.GetGuid(args, "assigned_to_user_id", "assignee_id", "member_id");
            var assignedToQuery = ZaidJsonHelper.GetStr(args, "assigned_to", "assignee", "member_name");
            if (assignedToId.HasValue || !string.IsNullOrWhiteSpace(assignedToQuery))
            {
                TeamMember? newAssignee = assignedToId.HasValue
                    ? await _db.TeamMembers.FirstOrDefaultAsync(m => m.Id == assignedToId.Value)
                    : ZaidPersonaHelper.FuzzyFindBestMatch(assignedToQuery, await _db.TeamMembers.ToListAsync(), m => m.FullName, m => m.Username);
                if (newAssignee == null)
                {
                    return Fail($"لم أجد عضو الفريق «{assignedToQuery}» لنقل المهمة إليه.");
                }
                existing.AssignedToUserId = newAssignee.Id;
                reassignNote = $" • تم إسنادها إلى {newAssignee.FullName}";
            }

            if (ZaidJsonHelper.GetGuid(args, "contract_id").HasValue || !string.IsNullOrWhiteSpace(ZaidJsonHelper.GetStr(args, "contract_title")))
            {
                var nextCtr = await ResolveContractAsync(args);
                if (nextCtr != null) existing.ContractId = nextCtr.Id;
            }

            await _db.SaveChangesAsync();
            await SaveOptionalCustomFieldsAsync("task", existing.Id, args);
            var autoSuffix = "";
            if (existing.Status == TaskItemStatus.Completed)
            {
                var autoRep = await _engine.TriggerEventAsync(new AutomationEventContext(
                    "task_completed", Title: existing.Title, ContractId: existing.ContractId));
                if (autoRep.Logs.Count > 0) autoSuffix = $" | {string.Join(" • ", autoRep.Logs)}";
            }
            return Ok($"تم تحديث المهمة «{existing.Title}» ({existing.Status.ToArabic()} - {existing.ProgressPercentage}%){reassignNote}.{autoSuffix}",
                new ZaidVisualStep("Tasks", null, null, [], "تحديث مهمة ✅", existing.Title, SearchSelector: "[data-zaid-search='tasks']", SearchText: existing.Title),
                new { task_id = existing.Id, assigned_to_user_id = existing.AssignedToUserId, status = existing.Status.ToString() });
        }

        return Fail($"إجراء مهمة غير معروف: {action}");
    }

    private async Task<ZaidToolExecutionResult> ManageCheckAsync(JsonElement args, bool confirmed)
    {
        var action = ZaidJsonHelper.GetStr(args, "action").ToLowerInvariant();
        if ((action is "clear" or "bounce" or "delete" or "revert" or "in_vault" or "return_to_vault" or "un_clear" or "set_status" ||
             (action == "update" && !string.IsNullOrWhiteSpace(ZaidJsonHelper.GetStr(args, "status")))) && !confirmed)
            return await BuildConfirmationResultAsync("manage_check", args);

        if (action == "delete") return await DeleteCheckAsync(args);
        if (action == "clear") return await ClearCheckAsync(args);
        if (action == "bounce") return await BounceCheckAsync(args);

        if (action == "add")
        {
            var client = await ResolveClientAsync(args);
            if (client == null) return Fail("يرجى تحديد العميل المرتبط بالشيك.");
            var num = ZaidJsonHelper.GetStr(args, "check_number");
            var bank = ZaidJsonHelper.GetStr(args, "bank_name");
            var amount = ZaidJsonHelper.GetDecimal(args, "amount");
            if (string.IsNullOrWhiteSpace(num) || string.IsNullOrWhiteSpace(bank) || amount <= 0) return Fail("رقم الشيك والبنك والمبلغ مطلوبة.");

            var dueStr = ZaidJsonHelper.GetStr(args, "due_date");
            var due = ZaidJsonHelper.TryParseFlexibleDate(dueStr, out var d) ? d : DateTime.Now.AddDays(Math.Max(0, ZaidJsonHelper.GetInt(args, 30, "due_days")));
            var rec = ZaidJsonHelper.TryParseFlexibleDate(ZaidJsonHelper.GetStr(args, "received_date"), out var rd) ? rd : DateTime.Now;
            var linkedCtr = await ResolveContractForClientAsync(args, client.Id);
            var chk = new BankCheck
            {
                ClientId = client.Id,
                ContractId = linkedCtr?.Id,
                CheckNumber = num,
                BankName = bank,
                BranchName = ZaidJsonHelper.GetStr(args, "branch_name"),
                DrawerName = string.IsNullOrWhiteSpace(ZaidJsonHelper.GetStr(args, "drawer_name")) ? client.FullName : ZaidJsonHelper.GetStr(args, "drawer_name"),
                Amount = amount,
                ReceivedDate = rec,
                DueDate = due,
                Notes = ZaidJsonHelper.GetStr(args, "notes")
            };
            _db.BankChecks.Add(chk);
            await _db.SaveChangesAsync();

            var fields = new List<ZaidVisualField>
            {
                new("[data-zaid-field='check-drawer']", "الساحب", chk.DrawerName),
                new("[data-zaid-field='check-number']", "رقم الشيك", chk.CheckNumber),
                new("[data-zaid-field='check-amount']", "المبلغ", chk.Amount.ToString(CultureInfo.InvariantCulture)),
                new("[data-zaid-field='check-bank']", "البنك", chk.BankName)
            };
            return Ok($"تم قيد الشيك #{chk.CheckNumber} ({chk.BankName}) بقيمة {CurrencyHelper.FormatIls(chk.Amount)}.",
                new ZaidVisualStep("Checks", "[data-zaid-open='add-check']", "[data-zaid-submit='save-check']", fields, "قيد شيك ✅", $"#{chk.CheckNumber}", chk.Id),
                new { check_id = chk.Id, chk.CheckNumber });
        }

        var existing = await ResolveCheckAsync(args);
        if (existing == null) return Fail("لم أجد الشيك المطلوب.");

        if (action == "deposit")
        {
            if (existing.Status == CheckStatus.Cleared)
            {
                AgencyOperationsHelper.ReverseCheckPayment(_db, existing, CheckStatus.Deposited, "إرجاع الشيك للإيداع البنكي");
            }
            else
            {
                existing.Status = CheckStatus.Deposited;
            }
            await _db.SaveChangesAsync();
            return Ok($"تم إيداع الشيك #{existing.CheckNumber} بالبنك للتحصيل.", new ZaidVisualStep("Checks", null, null, [], "إيداع شيك ✅", existing.CheckNumber, SearchSelector: "[data-zaid-search='checks']", SearchText: existing.CheckNumber));
        }

        if (action is "revert" or "in_vault" or "return_to_vault" or "un_clear" or "set_status")
        {
            var targetStatus = action is "in_vault" or "return_to_vault" or "un_clear"
                ? CheckStatus.InVault
                : ParseCheckStatusOrDefault(args, CheckStatus.InVault);

            if (targetStatus == CheckStatus.Cleared)
            {
                var payment = AgencyOperationsHelper.ClearCheckToPayment(_db, existing);
                await _db.SaveChangesAsync();
                return Ok(
                    payment != null
                        ? $"تم تحصيل الشيك #{existing.CheckNumber} وتقييد دفعة {CurrencyHelper.FormatIls(existing.Amount)}."
                        : $"الشيك #{existing.CheckNumber} محصّل ومقيد مسبقاً.",
                    new ZaidVisualStep("Checks", null, null, [], "تحصيل شيك ✅", existing.CheckNumber, SearchSelector: "[data-zaid-search='checks']", SearchText: existing.CheckNumber));
            }
            if (targetStatus == CheckStatus.Bounced)
            {
                return await BounceCheckAsync(args);
            }

            var reason = ZaidJsonHelper.GetStr(args, "notes", "reason");
            var reversed = existing.Status == CheckStatus.Cleared
                ? AgencyOperationsHelper.ReverseCheckPayment(_db, existing, targetStatus, string.IsNullOrWhiteSpace(reason) ? "إرجاع لحالة غير مستلم" : reason)
                : AgencyOperationsHelper.UpdateCheckWithSync(_db, existing, existing, targetStatus, reason);
            await _db.SaveChangesAsync();
            var revNote = reversed > 0 ? $" وتم عكس {reversed} دفعة مرتبطة تلقائياً لاستعادة الرصيد الصحيح." : "";
            return Ok(
                $"تم إرجاع الشيك #{existing.CheckNumber} إلى «{targetStatus.ToArabic()}».{revNote}",
                new ZaidVisualStep("Checks", null, null, [], "تحديث حالة شيك ✅", existing.CheckNumber, SearchSelector: "[data-zaid-search='checks']", SearchText: existing.CheckNumber),
                new { check_id = existing.Id, status = targetStatus.ToString(), reversed_payments = reversed });
        }

        if (action == "update")
        {
            var clientOverride = !string.IsNullOrWhiteSpace(ZaidJsonHelper.GetStr(args, "client_id", "client_name"))
                ? await ResolveClientAsync(args)
                : null;
            var targetClientId = clientOverride?.Id ?? existing.ClientId;

            Guid? targetContractId = existing.ContractId;
            if (!string.IsNullOrWhiteSpace(ZaidJsonHelper.GetStr(args, "contract_id", "contract_title", "contract_number")))
            {
                var ctr = await ResolveContractForClientAsync(args, targetClientId);
                targetContractId = ctr?.Id;
            }

            var updated = new BankCheck
            {
                ClientId = targetClientId,
                ContractId = targetContractId,
                CheckNumber = string.IsNullOrWhiteSpace(ZaidJsonHelper.GetStr(args, "new_check_number"))
                    ? existing.CheckNumber
                    : ZaidJsonHelper.GetStr(args, "new_check_number"),
                BankName = string.IsNullOrWhiteSpace(ZaidJsonHelper.GetStr(args, "bank_name"))
                    ? existing.BankName
                    : ZaidJsonHelper.GetStr(args, "bank_name"),
                BranchName = string.IsNullOrWhiteSpace(ZaidJsonHelper.GetStr(args, "branch_name"))
                    ? existing.BranchName
                    : ZaidJsonHelper.GetStr(args, "branch_name"),
                DrawerName = string.IsNullOrWhiteSpace(ZaidJsonHelper.GetStr(args, "drawer_name"))
                    ? existing.DrawerName
                    : ZaidJsonHelper.GetStr(args, "drawer_name"),
                Amount = ZaidJsonHelper.GetDecimal(args, "amount") > 0m
                    ? ZaidJsonHelper.GetDecimal(args, "amount")
                    : existing.Amount,
                ReceivedDate = ZaidJsonHelper.TryParseFlexibleDate(ZaidJsonHelper.GetStr(args, "received_date"), out var nrd)
                    ? nrd
                    : existing.ReceivedDate,
                DueDate = ZaidJsonHelper.TryParseFlexibleDate(ZaidJsonHelper.GetStr(args, "due_date"), out var nd)
                    ? nd
                    : existing.DueDate,
                Notes = string.IsNullOrWhiteSpace(ZaidJsonHelper.GetStr(args, "notes"))
                    ? existing.Notes
                    : ZaidJsonHelper.GetStr(args, "notes")
            };

            var statusRaw = ZaidJsonHelper.GetStr(args, "status");
            var desiredStatus = !string.IsNullOrWhiteSpace(statusRaw)
                ? ParseCheckStatusOrDefault(args, existing.Status)
                : existing.Status;

            var reversed = AgencyOperationsHelper.UpdateCheckWithSync(_db, existing, updated, desiredStatus);
            await _db.SaveChangesAsync();
            var statusSuffix = !string.IsNullOrWhiteSpace(statusRaw) ? $" ({desiredStatus.ToArabic()})" : "";
            var revSuffix = reversed > 0 ? $" مع عكس {reversed} دفعة مرتبطة" : "";
            return Ok(
                $"تم تعديل الشيك #{existing.CheckNumber}{statusSuffix}{revSuffix}.",
                new ZaidVisualStep("Checks", null, null, [], "تعديل شيك ✅", existing.CheckNumber, SearchSelector: "[data-zaid-search='checks']", SearchText: existing.CheckNumber),
                new { check_id = existing.Id, status = existing.Status.ToString(), reversed_payments = reversed });
        }

        return Fail($"إجراء شيك غير معروف: {action}");
    }

    private static CheckStatus ParseCheckStatusOrDefault(JsonElement args, CheckStatus fallback)
    {
        var raw = ZaidJsonHelper.GetStr(args, "status", "target_status").Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        if (Enum.TryParse<CheckStatus>(raw, ignoreCase: true, out var direct)) return direct;
        var norm = ZaidPersonaHelper.NormalizeArabic(raw);
        if (norm.Contains("خزنه") || norm.Contains("غير مستلم") || norm.Contains("غير مصروف") ||
            norm.Contains("مش مستلم") || norm.Contains("لم يصرف") || norm.Contains("انتظار") ||
            raw is "in_vault" or "invault" or "vault" or "uncollected" or "pending")
            return CheckStatus.InVault;
        if (norm.Contains("مودع") || norm.Contains("ايداع") || raw is "deposited" or "deposit")
            return CheckStatus.Deposited;
        if (norm.Contains("مصروف") || norm.Contains("مستلم") || norm.Contains("محصل") || raw is "cleared" or "clear" or "collected")
            return CheckStatus.Cleared;
        if (norm.Contains("مرتجع") || norm.Contains("راجع") || norm.Contains("مرفوض") || raw is "bounced" or "bounce" or "returned")
            return CheckStatus.Bounced;
        return fallback;
    }

    private async Task<ZaidToolExecutionResult> ManagePaymentAsync(JsonElement args, bool confirmed)
    {
        var action = ZaidJsonHelper.GetStr(args, "action").ToLowerInvariant();
        if (action == "delete")
            return confirmed ? await DeletePaymentAsync(args) : await BuildConfirmationResultAsync("manage_payment", args);

        if (action is "add" or "record" or "create")
        {
            var client = await ResolveClientAsync(args);
            if (client == null) return Fail("يرجى تحديد العميل دافع المبلغ.");
            var amount = ZaidJsonHelper.GetDecimal(args, "amount");
            if (amount <= 0) return Fail("المبلغ يجب أن يكون أكبر من صفر.");
            var method = Enum.TryParse<PaymentMethod>(ZaidJsonHelper.GetStr(args, "method"), true, out var pm) ? pm : PaymentMethod.Cash;
            var linkedCtr = await ResolveContractForClientAsync(args, client.Id);
            var payment = new PaymentRecord
            {
                ClientId = client.Id,
                ContractId = linkedCtr?.Id,
                Amount = amount,
                Method = method,
                ReferenceNumber = ZaidJsonHelper.GetStr(args, "reference_number"),
                Notes = ZaidJsonHelper.GetStr(args, "notes"),
                IsConfirmed = true
            };
            _db.PaymentRecords.Add(payment);
            await _db.SaveChangesAsync();

            var autoRep = await _engine.TriggerEventAsync(new AutomationEventContext(
                "payment_recorded",
                Title: $"دفعة {CurrencyHelper.FormatIls(payment.Amount)} من {client.FullName}",
                Amount: payment.Amount,
                ClientId: client.Id,
                ClientName: client.FullName,
                ContractId: linkedCtr?.Id,
                ContractTitle: linkedCtr?.Title ?? ""));
            var autoSuffix = autoRep.Logs.Count > 0 ? $" | {string.Join(" • ", autoRep.Logs)}" : "";

            var fields = new List<ZaidVisualField>
            {
                new("[data-zaid-field='payment-amount']", "المبلغ", payment.Amount.ToString(CultureInfo.InvariantCulture)),
                new("[data-zaid-field='payment-ref']", "المرجع", payment.ReferenceNumber),
                new("[data-zaid-field='payment-notes']", "البيان", payment.Notes)
            }.Where(f => !string.IsNullOrWhiteSpace(f.Value)).ToList();

            return Ok($"تم قيد سند قبض بمبلغ {CurrencyHelper.FormatIls(payment.Amount)} من {client.FullName}.{autoSuffix}",
                new ZaidVisualStep("Clients", "[data-zaid-open='add-payment']", "[data-zaid-submit='save-payment']", fields, "سند قبض ✅", CurrencyHelper.FormatIls(payment.Amount), payment.Id),
                new { payment_id = payment.Id, automations_triggered = autoRep.MatchedRulesCount });
        }

        var existing = await ResolvePaymentAsync(args);
        if (existing == null) return Fail("لم أجد الدفعة المطلوبة.");
        if (action == "update")
        {
            var amt = ZaidJsonHelper.GetDecimal(args, "amount");
            if (amt > 0)
            {
                existing.Amount = amt;
                if (existing.BankCheckId.HasValue)
                {
                    var linkedChk = await _db.BankChecks.FirstOrDefaultAsync(ch => ch.Id == existing.BankCheckId.Value);
                    if (linkedChk != null) linkedChk.Amount = amt;
                }
            }
            ApplyIfNotEmpty(ZaidJsonHelper.GetStr(args, "notes"), v => existing.Notes = v);
            ApplyIfNotEmpty(ZaidJsonHelper.GetStr(args, "reference_number"), v => existing.ReferenceNumber = v);
            await _db.SaveChangesAsync();
            var clientQuery = ZaidJsonHelper.GetStr(args, "client_name", "name");
            var searchText = !string.IsNullOrWhiteSpace(clientQuery) ? clientQuery : existing.ReferenceNumber;
            return Ok($"تم تحديث سند القبض ({CurrencyHelper.FormatIls(existing.Amount)}).",
                new ZaidVisualStep("Clients", null, null, [], "تعديل دفعة ✅", CurrencyHelper.FormatIls(existing.Amount), existing.Id, "[data-zaid-search='clients']", string.IsNullOrWhiteSpace(searchText) ? null : searchText));
        }
        return Fail($"إجراء دفع غير معروف: {action}");
    }

    private async Task<ZaidToolExecutionResult> ManageExpenseAsync(JsonElement args, bool confirmed)
    {
        var action = ZaidJsonHelper.GetStr(args, "action").ToLowerInvariant();
        if (action == "delete")
            return confirmed ? await DeleteExpenseAsync(args) : await BuildConfirmationResultAsync("manage_expense", args);

        if (action == "add")
        {
            var title = ZaidJsonHelper.GetStr(args, "title");
            var amount = ZaidJsonHelper.GetDecimal(args, "amount");
            if (string.IsNullOrWhiteSpace(title) || amount <= 0) return Fail("بيان المصروف والمبلغ مطلوبان.");
            var cat = Enum.TryParse<ExpenseCategory>(ZaidJsonHelper.GetStr(args, "category"), true, out var c) ? c : ExpenseCategory.Other;
            var method = Enum.TryParse<PaymentMethod>(ZaidJsonHelper.GetStr(args, "payment_method"), true, out var m) ? m : PaymentMethod.Cash;
            var mem = await ResolveTeamMemberAsync(args, "team_member_name");
            var exp = new CompanyExpense
            {
                Title = title,
                Amount = amount,
                Category = cat,
                PaymentMethod = method,
                TeamMemberId = mem?.Id,
                ReceiptReferenceOrNote = ZaidJsonHelper.GetStr(args, "notes")
            };
            _db.CompanyExpenses.Add(exp);
            await _db.SaveChangesAsync();
            return Ok($"تم قيد المصروف «{exp.Title}» بمبلغ {CurrencyHelper.FormatIls(exp.Amount)}.",
                new ZaidVisualStep("Finance", "[data-zaid-open='add-expense']", "[data-zaid-submit='save-expense']",
                    [new("[data-zaid-field='expense-amount']", "المبلغ", exp.Amount.ToString(CultureInfo.InvariantCulture)), new("[data-zaid-field='expense-title']", "البيان", exp.Title)],
                    "قيد مصروف ✅", exp.Title, exp.Id),
                new { expense_id = exp.Id });
        }

        var existing = await ResolveExpenseAsync(args);
        if (existing == null) return Fail("لم أجد المصروف المطلوب.");
        if (action == "update")
        {
            ApplyIfNotEmpty(ZaidJsonHelper.GetStr(args, "title"), v => existing.Title = v);
            var amt = ZaidJsonHelper.GetDecimal(args, "amount");
            if (amt > 0) existing.Amount = amt;
            ApplyIfNotEmpty(ZaidJsonHelper.GetStr(args, "notes"), v => existing.ReceiptReferenceOrNote = v);
            await _db.SaveChangesAsync();
            return Ok($"تم تعديل المصروف «{existing.Title}».",
                new ZaidVisualStep("Finance", null, null, [], "تعديل مصروف ✅", existing.Title, existing.Id, "[data-zaid-search='expenses']", existing.Title));
        }
        return Fail($"إجراء مصروف غير معروف: {action}");
    }

    private async Task<ZaidToolExecutionResult> ManageSubscriptionAsync(JsonElement args, bool confirmed)
    {
        var action = ZaidJsonHelper.GetStr(args, "action").ToLowerInvariant();
        if (action == "delete")
            return confirmed ? await DeleteSubscriptionAsync(args) : await BuildConfirmationResultAsync("manage_subscription", args);

        if (action == "add")
        {
            var name = ZaidJsonHelper.GetStr(args, "service_name");
            var cost = ZaidJsonHelper.GetDecimal(args, "cost");
            if (string.IsNullOrWhiteSpace(name) || cost <= 0) return Fail("اسم الخدمة والتكلفة مطلوبان.");
            var sub = new SubscriptionItem
            {
                ServiceName = name,
                Cost = cost,
                Cycle = ZaidJsonHelper.GetStr(args, "cycle").Equals("Yearly", StringComparison.OrdinalIgnoreCase) ? BillingCycle.Yearly : BillingCycle.Monthly,
                NextRenewalDate = DateTime.Now.AddDays(Math.Max(1, ZaidJsonHelper.GetInt(args, 30, "renewal_days"))),
                PaymentCardOrMethod = string.IsNullOrWhiteSpace(ZaidJsonHelper.GetStr(args, "payment_method")) ? "بطاقة الشركة" : ZaidJsonHelper.GetStr(args, "payment_method"),
                Notes = ZaidJsonHelper.GetStr(args, "notes")
            };
            _db.SubscriptionItems.Add(sub);
            await _db.SaveChangesAsync();
            return Ok($"تم إضافة اشتراك «{sub.ServiceName}» ({CurrencyHelper.FormatIls(sub.Cost)}).",
                new ZaidVisualStep("Finance", "[data-zaid-open='add-sub']", "[data-zaid-submit='save-sub']",
                    [new("[data-zaid-field='sub-name']", "الخدمة", sub.ServiceName), new("[data-zaid-field='sub-cost']", "التكلفة", sub.Cost.ToString(CultureInfo.InvariantCulture))],
                    "اشتراك جديد ✅", sub.ServiceName, sub.Id),
                new { subscription_id = sub.Id });
        }

        var existing = await ResolveSubscriptionAsync(args);
        if (existing == null) return Fail("لم أجد الاشتراك المطلوب.");

        if (action == "renew")
        {
            existing.NextRenewalDate = existing.Cycle == BillingCycle.Yearly ? existing.NextRenewalDate.AddYears(1) : existing.NextRenewalDate.AddMonths(1);
            if (existing.Cost > 0m)
            {
                _db.CompanyExpenses.Add(new CompanyExpense
                {
                    Title = $"تجديد اشتراك: {existing.ServiceName}",
                    Category = ExpenseCategory.SoftwareSubscription,
                    Amount = existing.Cost,
                    ExpenseDate = DateTime.Now,
                    PaymentMethod = PaymentMethod.CreditCard,
                    ReceiptReferenceOrNote = $"تجديد تلقائي ({existing.Cycle.ToArabic()}) عبر زيد — {existing.PaymentCardOrMethod}"
                });
            }
            await _db.SaveChangesAsync();
            return Ok($"تم تجديد اشتراك «{existing.ServiceName}» وقيد مصروفه ({CurrencyHelper.FormatIls(existing.Cost)}) حتى {existing.NextRenewalDate:yyyy/MM/dd}.",
                new ZaidVisualStep("Finance", null, null, [], "تجديد اشتراك ✅", existing.ServiceName, existing.Id, "[data-zaid-search='subscriptions']", existing.ServiceName));
        }
        if (action == "toggle_active")
        {
            existing.IsActive = ZaidJsonHelper.GetBool(args, !existing.IsActive, "is_active");
            await _db.SaveChangesAsync();
            return Ok($"تم {(existing.IsActive ? "تفعيل" : "إيقاف")} اشتراك «{existing.ServiceName}».",
                new ZaidVisualStep("Finance", null, null, [], "حالة اشتراك ✅", existing.ServiceName, existing.Id, "[data-zaid-search='subscriptions']", existing.ServiceName));
        }
        if (action == "update")
        {
            ApplyIfNotEmpty(ZaidJsonHelper.GetStr(args, "service_name"), v => existing.ServiceName = v);
            var c = ZaidJsonHelper.GetDecimal(args, "cost");
            if (c > 0) existing.Cost = c;
            ApplyIfNotEmpty(ZaidJsonHelper.GetStr(args, "notes"), v => existing.Notes = v);
            await _db.SaveChangesAsync();
            return Ok($"تم تحديث اشتراك «{existing.ServiceName}».",
                new ZaidVisualStep("Finance", null, null, [], "تعديل اشتراك ✅", existing.ServiceName, existing.Id, "[data-zaid-search='subscriptions']", existing.ServiceName));
        }
        return Fail($"إجراء اشتراك غير معروف: {action}");
    }

    private async Task<ZaidToolExecutionResult> ManageCloudPortalAsync(JsonElement args, bool confirmed)
    {
        if (_cloud == null || !await _cloud.TryRestoreSessionAsync() && !_cloud.IsConnected)
            return Fail("جلسة السحابة غير متصلة حالياً. سجّل دخول الأدمن من تبويب إدارة البوابة أولاً.");

        var action = ZaidJsonHelper.GetStr(args, "action").ToLowerInvariant();
        if (action is "provision_account" or "update_profile" or "toggle_account" or "reset_password" or "review_advance" or "send_chat_message" && !confirmed)
            return await BuildConfirmationResultAsync("manage_cloud_portal", args);

        switch (action)
        {
            case "sync_now":
                var sync = await _cloud.SyncWithCloudAsync(_db);
                return sync.Success ? Ok(sync.Message, new ZaidVisualStep("CloudAdmin", null, null, [], "مزامنة سحابية ✅", sync.Message)) : Fail(sync.Message);
            case "list_profiles":
                return Ok("تم جلب حسابات البوابة.", payload: await _cloud.ListPortalProfilesAsync());
            case "list_advances":
                return Ok("تم جلب طلبات السلف السحابية.", payload: await _cloud.GetAdvanceRequestsAsync());
            case "list_chat_rooms":
                return Ok("تم جلب غرف المحادثة السحابية.", payload: await _cloud.GetChatRoomsAsync());
            case "send_chat_message":
                var roomId = ZaidJsonHelper.GetGuid(args, "room_id");
                var msg = ZaidJsonHelper.GetStr(args, "message");
                if (!roomId.HasValue || string.IsNullOrWhiteSpace(msg)) return Fail("معرف الغرفة ونص الرسالة مطلوبان.");
                var sendRes = await _cloud.SendAdminMessageAsync(roomId.Value, msg, "المدير العام (عبر زيد)");
                return sendRes.Success ? Ok(sendRes.Message) : Fail(sendRes.Message);
            case "create_chat_group":
                var title = ZaidJsonHelper.GetStr(args, "room_title");
                if (string.IsNullOrWhiteSpace(title)) return Fail("اسم الجروب مطلوب.");
                var grpRes = await _cloud.CreateTeamGroupAsync(title, null, []);
                return grpRes.Success ? Ok(grpRes.Message) : Fail(grpRes.Message);
            case "provision_account" when confirmed:
            {
                var email = ZaidJsonHelper.GetStr(args, "email");
                var pw = ZaidJsonHelper.GetStr(args, "password");
                var full = ZaidJsonHelper.GetStr(args, "full_name");
                var role = ZaidJsonHelper.GetStr(args, "role");

                // ✅ SECURITY FIX (H-06): رفض الكتابة الصامتة فوق حساب قائم؛ يجب استخدام update_profile أو reset_password صراحةً
                var existingProfiles = await _cloud.ListPortalProfilesAsync();
                var existingByEmail = existingProfiles.FirstOrDefault(p =>
                    !string.IsNullOrWhiteSpace(email) &&
                    p.Email.Equals(email.Trim(), StringComparison.OrdinalIgnoreCase));
                if (existingByEmail != null)
                {
                    return Fail($"الحساب ({existingByEmail.Email}) مسجّل مسبقاً في البوابة بدور ({existingByEmail.Role}). لأسباب أمنية استخدم update_profile أو reset_password بشكل صريح.");
                }

                Guid? linkedId = null;
                var linkName = ZaidJsonHelper.GetStr(args, "linked_entity_name").Trim();
                if (!string.IsNullOrWhiteSpace(linkName))
                {
                    if (role == "client")
                    {
                        var allClients = await _db.Clients.AsNoTracking().ToListAsync();
                        var exact = allClients.Where(c => c.FullName.Trim().Equals(linkName, StringComparison.OrdinalIgnoreCase)).ToList();
                        if (exact.Count == 1) linkedId = exact[0].Id;
                        else
                        {
                            var partial = allClients.Where(c => c.FullName.Contains(linkName, StringComparison.OrdinalIgnoreCase)).ToList();
                            if (partial.Count == 1) linkedId = partial[0].Id;
                            else if (partial.Count > 1) return Fail($"يوجد أكثر من عميل يطابق الاسم «{linkName}» — يرجى تحديد الاسم الكامل بدقة منعاً لربط حساب بعميل خاطئ.");
                        }
                    }
                    else if (role == "team_member")
                    {
                        var allMembers = await _db.TeamMembers.AsNoTracking().ToListAsync();
                        var exact = allMembers.Where(m => m.FullName.Trim().Equals(linkName, StringComparison.OrdinalIgnoreCase)).ToList();
                        if (exact.Count == 1) linkedId = exact[0].Id;
                        else
                        {
                            var partial = allMembers.Where(m => m.FullName.Contains(linkName, StringComparison.OrdinalIgnoreCase)).ToList();
                            if (partial.Count == 1) linkedId = partial[0].Id;
                            else if (partial.Count > 1) return Fail($"يوجد أكثر من موظف يطابق الاسم «{linkName}» — يرجى تحديد الاسم الكامل بدقة.");
                        }
                    }
                }
                var prov = await _cloud.ProvisionPortalUserAsync(email, pw, full, role, linkedId);
                return prov.Success ? Ok(prov.Message) : Fail(prov.Message);
            }
            case "update_profile" when confirmed:
            {
                var targetId = ZaidJsonHelper.GetGuid(args, "target_user_id", "id");
                var emailArg = ZaidJsonHelper.GetStr(args, "email");
                var fullArg = ZaidJsonHelper.GetStr(args, "full_name");
                var roleArg = ZaidJsonHelper.GetStr(args, "role");
                var pwArg = ZaidJsonHelper.GetStr(args, "password", "new_password");
                bool? activeArg = args.TryGetProperty("is_active", out var actEl) && actEl.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? actEl.GetBoolean()
                    : null;

                if (!targetId.HasValue)
                {
                    var profs = await _cloud.ListPortalProfilesAsync();
                    var hit = profs.FirstOrDefault(p =>
                        (!string.IsNullOrWhiteSpace(emailArg) && p.Email.Equals(emailArg.Trim(), StringComparison.OrdinalIgnoreCase)) ||
                        (!string.IsNullOrWhiteSpace(fullArg) && p.FullName.Contains(fullArg.Trim(), StringComparison.OrdinalIgnoreCase)));
                    targetId = hit?.Id;
                }
                if (!targetId.HasValue) return Fail("لم أجد الحساب السحابي المطلوب لتحديثه.");

                var updRes = await _cloud.UpdatePortalProfileAsync(targetId.Value, roleArg, fullArg, pwArg, activeArg);
                if (updRes.Success) return Ok(updRes.Message);
                if (!string.IsNullOrWhiteSpace(pwArg))
                {
                    var pwRes = await _cloud.ResetPortalPasswordAsync(targetId.Value, pwArg);
                    if (pwRes.Success)
                        return Ok("تم تحديث كلمة مرور الحساب السحابي بنجاح (ولترقية الدور سحابياً أعد نشر دالة admin-manage-users).");
                }
                return Fail(updRes.Message);
            }
            case "toggle_account" when confirmed:
                var uid = ZaidJsonHelper.GetGuid(args, "target_user_id");
                if (!uid.HasValue) return Fail("معرف المستخدم السحابي مطلوب.");
                var tog = await _cloud.TogglePortalUserActiveAsync(uid.Value, ZaidJsonHelper.GetBool(args, true, "is_active"));
                return tog.Success ? Ok(tog.Message) : Fail(tog.Message);
            case "reset_password" when confirmed:
                var rid = ZaidJsonHelper.GetGuid(args, "target_user_id");
                if (!rid.HasValue) return Fail("معرف المستخدم السحابي مطلوب.");
                var rst = await _cloud.ResetPortalPasswordAsync(rid.Value, ZaidJsonHelper.GetStr(args, "password"));
                return rst.Success ? Ok(rst.Message) : Fail(rst.Message);
            case "review_advance" when confirmed:
                var advId = ZaidJsonHelper.GetGuid(args, "advance_id");
                if (!advId.HasValue) return Fail("معرف طلب السلفة مطلوب.");
                var rev = await _cloud.ReviewAdvanceRequestAsync(advId.Value, ZaidJsonHelper.GetBool(args, true, "approve"), ZaidJsonHelper.GetStr(args, "admin_note"), _db);
                return rev.Success ? Ok(rev.Message) : Fail(rev.Message);
            default:
                return Fail($"إجراء سحابي غير معروف: {action}");
        }
    }

    private async Task<ZaidToolExecutionResult> ExportDocumentAsync(JsonElement args)
    {
        var type = ZaidJsonHelper.GetStr(args, "report_type").ToLowerInvariant();
        var q = ZaidJsonHelper.GetStr(args, "query");

        if (type is "client_statement" or "client_statement_pdf" or "monthly_digest_pdf")
        {
            var clients = await _db.Clients.Include(c => c.Contracts).ThenInclude(c => c.Payments).Include(c => c.Payments).ToListAsync();
            var client = clients.FirstOrDefault(c => c.FullName.Contains(q, StringComparison.OrdinalIgnoreCase) || c.CompanyName.Contains(q, StringComparison.OrdinalIgnoreCase));
            if (client == null) return Fail($"لم أجد عميلاً مطابقاً لـ «{q}».");

            if (type == "monthly_digest_pdf")
            {
                var yr = ZaidJsonHelper.GetInt(args, DateTime.Now.Year, "year");
                var mo = Math.Clamp(ZaidJsonHelper.GetInt(args, DateTime.Now.Month, "month"), 1, 12);
                var contractIds = client.Contracts.Select(c => c.Id).ToHashSet();
                var allClientTasks = await _db.TaskItems
                    .Where(t => t.ContractId.HasValue && contractIds.Contains(t.ContractId.Value))
                    .ToListAsync();
                var monthTasks = allClientTasks
                    .Where(t => (t.CompletedAt.HasValue && t.CompletedAt.Value.Year == yr && t.CompletedAt.Value.Month == mo) ||
                                (!t.CompletedAt.HasValue && t.Deadline.Year == yr && t.Deadline.Month == mo))
                    .ToList();
                var monthPayments = client.Payments
                    .Where(p => p.IsConfirmed && p.Amount > 0m && p.PaymentDate.Year == yr && p.PaymentDate.Month == mo)
                    .ToList();
                var bytes = _pdfSvc.GenerateMonthlyClientDigestPdf(_agencyInfo, client, yr, mo, monthTasks, monthPayments);
                return new ZaidToolExecutionResult(true, false, $"تم توليد التقرير الشهري PDF للعميل {client.FullName}.",
                    GeneratedPdf: new ZaidGeneratedPdf($"Digest_{yr:0000}{mo:00}.pdf", Convert.ToBase64String(bytes)));
            }

            var stBytes = _pdfSvc.GenerateClientStatementPdf(_agencyInfo, client);
            return new ZaidToolExecutionResult(true, false, $"تم توليد كشف حساب PDF للعميل {client.FullName}.",
                GeneratedPdf: new ZaidGeneratedPdf($"Statement_{DateTime.Now:yyyyMMdd}.pdf", Convert.ToBase64String(stBytes)));
        }
        if (type is "contract" or "contract_pdf" or "client_portal_html")
        {
            var contract = (await _db.Contracts.Include(c => c.Client).Include(c => c.Items).Include(c => c.GeneratedTasks).Include(c => c.Payments).ToListAsync())
                .FirstOrDefault(c => c.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || c.ContractNumber.Contains(q, StringComparison.OrdinalIgnoreCase));
            if (contract == null) return Fail($"لم أجد عقداً مطابقاً لـ «{q}».");
            if (type == "client_portal_html")
            {
                var cContracts = await _db.Contracts.AsNoTracking().Where(c => c.ClientId == contract.ClientId).ToListAsync();
                var cPayments = await _db.PaymentRecords.AsNoTracking().Where(p => p.ClientId == contract.ClientId && p.IsConfirmed).ToListAsync();
                var cLedger = FinancialLedgerService.Compute(contract.Client != null ? [contract.Client] : [], cContracts, cPayments);
                var cEntry = cLedger.GetContract(contract.Id);
                var html = new ClientPortalExportService().GenerateStandaloneHtml(contract, _agencyInfo, cEntry.EffectivePaid, cEntry.RemainingBalance);
                return new ZaidToolExecutionResult(true, false, $"تم توليد بوابة العميل المستقلة HTML للعقد {contract.ContractNumber}.",
                    GeneratedPdf: new ZaidGeneratedPdf($"Portal_{contract.ContractNumber}.html", Convert.ToBase64String(Encoding.UTF8.GetBytes(html)), "text/html"));
            }
            var langRaw = ZaidJsonHelper.GetStr(args, "language", "lang");
            var lang = DocumentLanguageExtensions.ParseDocumentLanguage(langRaw);
            var cBytes = _pdfSvc.GenerateContractPdf(_agencyInfo, contract, lang);
            return new ZaidToolExecutionResult(true, false, $"تم توليد عقد PDF رقم {contract.ContractNumber} ({lang.ToArabicLabel()}) وحفظه في خانة الملفات.",
                GeneratedPdf: new ZaidGeneratedPdf($"Contract_{contract.ContractNumber}_{lang.ToCode()}.pdf", Convert.ToBase64String(cBytes)));
        }
        if (type is "payment_invoice" or "payment_invoice_pdf")
        {
            var pay = (await _db.PaymentRecords.Include(p => p.Client).Include(p => p.Contract).OrderByDescending(p => p.PaymentDate).ToListAsync())
                .FirstOrDefault(p => (!string.IsNullOrWhiteSpace(p.ReferenceNumber) && p.ReferenceNumber.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                                     (p.Client != null && p.Client.FullName.Contains(q, StringComparison.OrdinalIgnoreCase)));
            if (pay == null) return Fail($"لم أجد دفعة مطابقة لـ «{q}».");
            var bytes = _pdfSvc.GeneratePaymentInvoicePdf(_agencyInfo, pay);
            return new ZaidToolExecutionResult(true, false, $"تم توليد الفاتورة الضريبية PDF ({CurrencyHelper.FormatIls(pay.Amount)}).",
                GeneratedPdf: new ZaidGeneratedPdf($"Invoice_{pay.PaymentDate:yyyyMMdd}.pdf", Convert.ToBase64String(bytes)));
        }
        if (type == "whatsapp_link")
        {
            var kind = ZaidJsonHelper.GetStr(args, "whatsapp_kind").ToLowerInvariant();
            if (kind == "check_due")
            {
                var chk = (await _db.BankChecks.Include(c => c.Client).ToListAsync())
                    .FirstOrDefault(c => c.CheckNumber.Equals(q, StringComparison.OrdinalIgnoreCase) ||
                                         ZaidPersonaHelper.ContainsNormalized(c.CheckNumber, q) ||
                                         ZaidPersonaHelper.ContainsNormalized(c.Client?.FullName, q));
                if (chk?.Client == null || string.IsNullOrWhiteSpace(chk.Client.Phone))
                    return Fail($"لم أجد شيكاً أو رقم هاتف عميل مطابقاً لـ «{q}».");
                var cMsg = chk.Status == CheckStatus.Bounced
                    ? WhatsAppService.GenerateCheckBouncedAlertMessage(chk.Client, chk)
                    : WhatsAppService.GenerateCheckDueReminderMessage(chk.Client, chk);
                var cUrl = WhatsAppService.CreateWhatsAppUrl(chk.Client.Phone, cMsg);
                return Ok($"جهزت رسالة ورابط واتساب للشيك #{chk.CheckNumber} ({chk.Client.FullName}) — الرابط جاهز في الرد.", payload: new { url = cUrl, msg = cMsg, check_number = chk.CheckNumber });
            }

            if (kind == "payment")
            {
                var pay = (await _db.PaymentRecords.Include(p => p.Client).Where(p => p.IsConfirmed).OrderByDescending(p => p.PaymentDate).ToListAsync())
                    .FirstOrDefault(p => ZaidPersonaHelper.ContainsNormalized(p.ReferenceNumber, q) ||
                                         ZaidPersonaHelper.ContainsNormalized(p.Client?.FullName, q));
                if (pay?.Client == null || string.IsNullOrWhiteSpace(pay.Client.Phone))
                    return Fail($"لم أجد سند قبض ورقم هاتف مطابقاً لـ «{q}».");
                await _db.Entry(pay.Client).Collection(cl => cl.Contracts).LoadAsync();
                await _db.Entry(pay.Client).Collection(cl => cl.Payments).LoadAsync();
                var pMsg = WhatsAppService.GeneratePaymentReceiptMessage(pay.Client, pay);
                var pUrl = WhatsAppService.CreateWhatsAppUrl(pay.Client.Phone, pMsg);
                return Ok($"جهزت إيصال واتساب للدفعة ({CurrencyHelper.FormatIls(pay.Amount)}) — الرابط جاهز في الرد.", payload: new { url = pUrl, msg = pMsg });
            }

            if (kind == "contract")
            {
                var ctr = (await _db.Contracts.Include(c => c.Client).ToListAsync())
                    .FirstOrDefault(c => c.ContractNumber.Equals(q, StringComparison.OrdinalIgnoreCase) ||
                                         ZaidPersonaHelper.ContainsNormalized(c.Title, q) ||
                                         ZaidPersonaHelper.ContainsNormalized(c.Client?.FullName, q));
                if (ctr?.Client == null || string.IsNullOrWhiteSpace(ctr.Client.Phone))
                    return Fail($"لم أجد عقداً ورقم هاتف مطابقاً لـ «{q}».");
                var portalBase = (_cloud?.Config.WebPortalBaseUrl is { Length: > 0 } u ? u : "https://vivid-pulsee.netlify.app").TrimEnd('/');
                var kMsg = $"{WhatsAppService.GenerateContractApprovedMessage(ctr.Client, ctr)}\n\nرابط المتابعة المباشر:\n{portalBase}/?track={ctr.TrackingToken}";
                var kUrl = WhatsAppService.CreateWhatsAppUrl(ctr.Client.Phone, kMsg);
                return Ok($"جهزت رسالة اعتماد ورابط بوابة للعقد {ctr.ContractNumber} — الرابط جاهز في الرد.", payload: new { url = kUrl, msg = kMsg });
            }

            var client = (await _db.Clients.Include(c => c.Contracts).Include(c => c.Payments).ToListAsync())
                .FirstOrDefault(c => ZaidPersonaHelper.ContainsNormalized(c.FullName, q) || ZaidPersonaHelper.ContainsNormalized(c.CompanyName, q));
            if (client == null || string.IsNullOrWhiteSpace(client.Phone)) return Fail($"لم أجد عميلاً برقمه لـ «{q}».");
            var msg = WhatsAppService.GenerateOverdueDebtReminderMessage(client);
            var url = WhatsAppService.CreateWhatsAppUrl(client.Phone, msg);
            return Ok($"جهزت رسالة ورابط واتساب للعميل {client.FullName} (المتبقي {CurrencyHelper.FormatIls(client.OutstandingDebt)}) — الرابط جاهز في الرد.", payload: new { url, msg, outstanding_debt_ils = client.OutstandingDebt });
        }

        return Fail($"نوع المستند غير مدعوم: {type}");
    }

    private Task<ZaidToolExecutionResult> ManageSystemSettingsAsync(JsonElement args, bool confirmed)
    {
        var action = ZaidJsonHelper.GetStr(args, "action").ToLowerInvariant();
        if (action == "get")
        {
            return Task.FromResult(Ok("تم قراءة إعدادات النظام الحالية.", payload: _onGetSettings?.Invoke() ?? _agencyInfo));
        }

        if (action == "create_backup")
        {
            if (!confirmed) return BuildConfirmationResultAsync("manage_system_settings", args);
            if (_security == null) return Task.FromResult(Fail("خدمة التشفير غير متاحة."));
            var rootDir = !string.IsNullOrWhiteSpace(_storageOptions?.SqliteDbPath)
                ? (Path.GetDirectoryName(_storageOptions.SqliteDbPath) ?? DatabasePathResolver.GetDefaultCanonicalRoot())
                : (_storageOptions?.PrimaryDirectory ?? DatabasePathResolver.GetDefaultCanonicalRoot());
            var path = new BackupService(_db).CreateEncryptedBackup(rootDir, _security, _storageOptions?.SqliteDbPath);
            return Task.FromResult(string.IsNullOrEmpty(path)
                ? Fail("تعذر العثور على قاعدة البيانات لإنشاء النسخة.")
                : Ok($"تم إنشاء نسخة احتياطية مشفرة بنجاح: {Path.GetFileName(path)}", payload: new { path }));
        }

        if (action == "update")
        {
            if (_onGetLocalSettings != null && _onSaveLocalSettings != null)
            {
                var ls = _onGetLocalSettings();
                if (args.TryGetProperty("magic_cursor_enabled", out var mc) && mc.ValueKind is JsonValueKind.True or JsonValueKind.False) ls.MagicCursorEnabled = mc.GetBoolean();
                if (args.TryGetProperty("keyboard_sound_enabled", out var ks) && ks.ValueKind is JsonValueKind.True or JsonValueKind.False) ls.KeyboardSoundEnabled = ks.GetBoolean();
                _onSaveLocalSettings(ls);
            }
            var summary = _onUpdateSettings?.Invoke(args) ?? "تم حفظ تفضيلات زيد.";
            return Task.FromResult(Ok(summary, new ZaidVisualStep("Settings", null, null, [], "تحديث الإعدادات ✅", summary)));
        }

        return Task.FromResult(Fail($"إجراء إعدادات غير معروف: {action}"));
    }

    private async Task<ZaidToolExecutionResult> ClearCheckAsync(JsonElement args)
    {
        var check = await ResolveCheckAsync(args);
        if (check == null) return Fail("لم أجد الشيك.");
        var payment = AgencyOperationsHelper.ClearCheckToPayment(_db, check);
        await _db.SaveChangesAsync();
        return Ok(payment != null ? $"تم صرف الشيك #{check.CheckNumber} وقيد {CurrencyHelper.FormatIls(check.Amount)}." : $"تم تأكيد الشيك #{check.CheckNumber} مسبقاً.",
            new ZaidVisualStep("Checks", null, null, [], "صرف شيك ✅", $"#{check.CheckNumber}"));
    }

    private async Task<ZaidToolExecutionResult> BounceCheckAsync(JsonElement args)
    {
        var check = await ResolveCheckAsync(args);
        if (check == null) return Fail("لم أجد الشيك.");
        var reversed = AgencyOperationsHelper.BounceCheckWithReversal(_db, check, ZaidJsonHelper.GetStr(args, "reason", "notes"));
        await _db.SaveChangesAsync();
        var autoRep = await _engine.TriggerEventAsync(new AutomationEventContext(
            "check_bounced",
            Title: $"شيك #{check.CheckNumber} ({check.BankName})",
            Amount: check.Amount,
            ClientId: check.ClientId,
            ClientName: check.Client?.FullName ?? check.DrawerName,
            ContractId: check.ContractId));
        var extra = reversed > 0 ? " وتم إلغاء الدفعة المرتبطة به تلقائياً." : "";
        var autoSuffix = autoRep.Logs.Count > 0 ? $" | {string.Join(" • ", autoRep.Logs)}" : "";
        return Ok($"تم تسجيل الشيك #{check.CheckNumber} كمرتجع.{extra}{autoSuffix}", new ZaidVisualStep("Checks", null, null, [], "شيك مرتجع ⚠️", $"#{check.CheckNumber}"));
    }

    private async Task<ZaidToolExecutionResult> DeleteClientAsync(JsonElement args)
    {
        var cl = await ResolveClientAsync(args);
        if (cl == null) return Fail("لم أجد العميل.");
        var res = AgencyOperationsHelper.DeleteClientSafely(_db, cl);
        if (!res.Ok) return Fail(res.Message);
        await _db.SaveChangesAsync();
        return Ok(res.Message);
    }

    private async Task<ZaidToolExecutionResult> DeleteContractAsync(JsonElement args)
    {
        var ct = await ResolveContractAsync(args);
        if (ct == null) return Fail("لم أجد العقد.");
        var res = AgencyOperationsHelper.DeleteContractSafely(_db, ct);
        if (!res.Ok) return Fail(res.Message);
        await _db.SaveChangesAsync();
        return Ok(res.Message);
    }

    private async Task<ZaidToolExecutionResult> DeleteTaskAsync(JsonElement args)
    {
        var tk = await ResolveTaskAsync(args);
        if (tk == null) return Fail("لم أجد المهمة.");
        _db.TaskItems.Remove(tk);
        await _db.SaveChangesAsync();
        return Ok($"تم حذف المهمة «{tk.Title}» نهائياً.");
    }

    private async Task<ZaidToolExecutionResult> DeleteCheckAsync(JsonElement args)
    {
        var chk = await ResolveCheckAsync(args);
        if (chk == null) return Fail("لم أجد الشيك.");
        AgencyOperationsHelper.DeleteCheckWithReversal(_db, chk);
        await _db.SaveChangesAsync();
        return Ok($"تم حذف الشيك #{chk.CheckNumber} نهائياً.");
    }

    private async Task<ZaidToolExecutionResult> DeletePaymentAsync(JsonElement args)
    {
        var pay = await ResolvePaymentAsync(args);
        if (pay == null) return Fail("لم أجد سند القبض.");
        AgencyOperationsHelper.DeletePaymentWithCheckReversal(_db, pay);
        await _db.SaveChangesAsync();
        return Ok($"تم حذف سند القبض ({CurrencyHelper.FormatIls(pay.Amount)}) نهائياً.");
    }

    private async Task<ZaidToolExecutionResult> DeleteExpenseAsync(JsonElement args)
    {
        var exp = await ResolveExpenseAsync(args);
        if (exp == null) return Fail("لم أجد المصروف.");
        _db.CompanyExpenses.Remove(exp);
        await _db.SaveChangesAsync();
        return Ok($"تم حذف المصروف «{exp.Title}» نهائياً.");
    }

    private async Task<ZaidToolExecutionResult> DeleteSubscriptionAsync(JsonElement args)
    {
        var sub = await ResolveSubscriptionAsync(args);
        if (sub == null) return Fail("لم أجد الاشتراك.");
        _db.SubscriptionItems.Remove(sub);
        await _db.SaveChangesAsync();
        return Ok($"تم حذف الاشتراك «{sub.ServiceName}» نهائياً.");
    }

    private async Task<ZaidToolExecutionResult> DeleteLeadAsync(JsonElement args)
    {
        var ld = await ResolveLeadAsync(args);
        if (ld == null) return Fail("لم أجد الفرصة.");
        _db.LeadProposals.Remove(ld);
        await _db.SaveChangesAsync();
        return Ok($"تم حذف الفرصة «{ld.ProjectTitle}» نهائياً.");
    }

    private async Task<ZaidToolExecutionResult> DeleteTeamMemberAsync(JsonElement args)
    {
        var tm = await ResolveTeamMemberAsync(args);
        if (tm == null) return Fail("لم أجد العضو.");

        Guid? reassignId = ZaidJsonHelper.GetGuid(args, "reassign_to_id", "reassign_to_user_id");
        if (!reassignId.HasValue)
        {
            var reassignName = ZaidJsonHelper.GetStr(args, "reassign_to", "reassign_to_name");
            if (!string.IsNullOrWhiteSpace(reassignName))
            {
                var foundTarget = ZaidPersonaHelper.FuzzyFindBestMatch(
                    reassignName,
                    await _db.TeamMembers.AsNoTracking().Where(m => m.Id != tm.Id).ToListAsync(),
                    m => m.FullName,
                    m => m.Username);
                reassignId = foundTarget?.Id;
            }
        }

        var delRes = AgencyOperationsHelper.DeleteTeamMemberSafely(_db, tm, reassignId);
        if (!delRes.Ok) return Fail(delRes.Message);
        await _db.SaveChangesAsync();
        return Ok(delRes.Message, payload: new { deleted_member_id = tm.Id, reassigned_tasks = delRes.ReassignedTasks, reassigned_to = delRes.ReassignedToName });
    }

    private async Task<ZaidToolExecutionResult> DeleteMemoryToolAsync(JsonElement args)
    {
        var mem = await ResolveMemoryAsync(args);
        if (mem == null) return Fail("لم أجد المعلومة.");
        await _memorySvc.DeleteMemoryAsync(mem.Id);
        return Ok($"تم نسيان «{mem.Key}».");
    }

    private async Task<Client?> ResolveClientAsync(JsonElement args)
    {
        var id = ZaidJsonHelper.GetGuid(args, "client_id", "id");
        if (id.HasValue && await _db.Clients.FirstOrDefaultAsync(c => c.Id == id.Value) is { } found) return found;
        var name = ZaidJsonHelper.GetStr(args, "client_name", "full_name", "name", "query");
        return string.IsNullOrWhiteSpace(name)
            ? null
            : ZaidPersonaHelper.FuzzyFindBestMatch(name, await _db.Clients.ToListAsync(), c => c.FullName, c => c.CompanyName);
    }

    private async Task<Contract?> ResolveContractAsync(JsonElement args)
    {
        var id = ZaidJsonHelper.GetGuid(args, "contract_id", "id");
        if (id.HasValue && await _db.Contracts.Include(c => c.Client).FirstOrDefaultAsync(c => c.Id == id.Value) is { } found) return found;
        var title = ZaidJsonHelper.GetStr(args, "contract_title", "contract_number", "title", "query");
        if (string.IsNullOrWhiteSpace(title)) return null;
        var list = await _db.Contracts.Include(c => c.Client).ToListAsync();
        return list.FirstOrDefault(c => c.ContractNumber.Equals(title, StringComparison.OrdinalIgnoreCase))
               ?? ZaidPersonaHelper.FuzzyFindBestMatch(title, list, c => c.Title, c => c.ContractNumber);
    }

    private async Task<Contract?> ResolveContractForClientAsync(JsonElement args, Guid clientId)
    {
        var id = ZaidJsonHelper.GetGuid(args, "contract_id");
        var clientContracts = await _db.Contracts
            .Where(c => c.ClientId == clientId && c.Status != ContractStatus.Cancelled)
            .OrderBy(c => c.StartDate)
            .ThenBy(c => c.CreatedAt)
            .ToListAsync();
        if (id.HasValue && clientContracts.FirstOrDefault(c => c.Id == id.Value) is { } foundById) return foundById;

        var title = ZaidJsonHelper.GetStr(args, "contract_title", "contract_number");
        if (!string.IsNullOrWhiteSpace(title))
        {
            return clientContracts.FirstOrDefault(c => c.ContractNumber.Equals(title, StringComparison.OrdinalIgnoreCase))
                   ?? ZaidPersonaHelper.FuzzyFindBestMatch(title, clientContracts, c => c.Title, c => c.ContractNumber);
        }

        // إن لم يحدد عقد بعينه، يُربط تلقائياً بأقدم عقد مفتوح لهذا العميل فقط أو يُترك عاماً (null ليوزعه المحرك FIFO)
        var allPays = await _db.PaymentRecords.AsNoTracking().Where(p => p.ClientId == clientId && p.IsConfirmed).ToListAsync();
        var ledger = FinancialLedgerService.Compute([], clientContracts, allPays);
        return clientContracts.FirstOrDefault(c => ledger.GetContract(c.Id).RemainingBalance > 0m);
    }

    private async Task<TaskItem?> ResolveTaskAsync(JsonElement args)
    {
        var id = ZaidJsonHelper.GetGuid(args, "task_id", "id");
        if (id.HasValue && await _db.TaskItems.FirstOrDefaultAsync(t => t.Id == id.Value) is { } found) return found;
        var title = ZaidJsonHelper.GetStr(args, "task_title", "title", "query");
        return string.IsNullOrWhiteSpace(title) ? null : ZaidPersonaHelper.FuzzyFindBestMatch(title, await _db.TaskItems.ToListAsync(), t => t.Title);
    }

    private async Task<BankCheck?> ResolveCheckAsync(JsonElement args)
    {
        var id = ZaidJsonHelper.GetGuid(args, "check_id", "id");
        if (id.HasValue && await _db.BankChecks.FirstOrDefaultAsync(c => c.Id == id.Value) is { } found) return found;
        var num = ZaidJsonHelper.GetStr(args, "check_number", "query");
        if (string.IsNullOrWhiteSpace(num)) return null;
        var all = await _db.BankChecks.Include(c => c.Client).ToListAsync();
        return all.FirstOrDefault(c => c.CheckNumber.Equals(num, StringComparison.OrdinalIgnoreCase))
               ?? ZaidPersonaHelper.FuzzyFindBestMatch(num, all, c => c.CheckNumber, c => c.Client?.FullName);
    }

    private async Task<PaymentRecord?> ResolvePaymentAsync(JsonElement args)
    {
        var id = ZaidJsonHelper.GetGuid(args, "payment_id", "id");
        if (id.HasValue && await _db.PaymentRecords.Include(p => p.Client).FirstOrDefaultAsync(p => p.Id == id.Value) is { } found) return found;
        var q = ZaidJsonHelper.GetStr(args, "query", "reference_number", "client_name");
        return string.IsNullOrWhiteSpace(q) ? null : ZaidPersonaHelper.FuzzyFindBestMatch(
            q,
            await _db.PaymentRecords.Include(p => p.Client).OrderByDescending(p => p.PaymentDate).ToListAsync(),
            p => p.ReferenceNumber,
            p => p.Client?.FullName ?? p.Notes);
    }

    private async Task<CompanyExpense?> ResolveExpenseAsync(JsonElement args)
    {
        var id = ZaidJsonHelper.GetGuid(args, "expense_id", "id");
        if (id.HasValue && await _db.CompanyExpenses.FirstOrDefaultAsync(e => e.Id == id.Value) is { } found) return found;
        var title = ZaidJsonHelper.GetStr(args, "query", "title");
        return string.IsNullOrWhiteSpace(title) ? null : ZaidPersonaHelper.FuzzyFindBestMatch(title, await _db.CompanyExpenses.OrderByDescending(e => e.ExpenseDate).ToListAsync(), e => e.Title);
    }

    private async Task<SubscriptionItem?> ResolveSubscriptionAsync(JsonElement args)
    {
        var id = ZaidJsonHelper.GetGuid(args, "subscription_id", "id");
        if (id.HasValue && await _db.SubscriptionItems.FirstOrDefaultAsync(s => s.Id == id.Value) is { } found) return found;
        var name = ZaidJsonHelper.GetStr(args, "service_name", "name", "query");
        return string.IsNullOrWhiteSpace(name) ? null : ZaidPersonaHelper.FuzzyFindBestMatch(name, await _db.SubscriptionItems.ToListAsync(), s => s.ServiceName);
    }

    private async Task<LeadProposal?> ResolveLeadAsync(JsonElement args)
    {
        var id = ZaidJsonHelper.GetGuid(args, "lead_id", "id");
        if (id.HasValue && await _db.LeadProposals.FirstOrDefaultAsync(l => l.Id == id.Value) is { } found) return found;
        var q = ZaidJsonHelper.GetStr(args, "query", "full_name", "project_title");
        return string.IsNullOrWhiteSpace(q) ? null : ZaidPersonaHelper.FuzzyFindBestMatch(q, await _db.LeadProposals.ToListAsync(), l => l.FullName, l => l.ProjectTitle);
    }

    private async Task<TeamMember?> ResolveTeamMemberAsync(JsonElement args, string extraKey = "member_name")
    {
        var id = ZaidJsonHelper.GetGuid(args, "member_id", "id");
        if (id.HasValue && await _db.TeamMembers.FirstOrDefaultAsync(m => m.Id == id.Value) is { } found) return found;
        var q = ZaidJsonHelper.GetStr(args, extraKey, "full_name", "member_name", "username", "query");
        return string.IsNullOrWhiteSpace(q) ? null : ZaidPersonaHelper.FuzzyFindBestMatch(q, await _db.TeamMembers.ToListAsync(), m => m.FullName, m => m.Username);
    }

    private async Task<ZaidMemoryItem?> ResolveMemoryAsync(JsonElement args)
    {
        var id = ZaidJsonHelper.GetGuid(args, "memory_id", "id");
        if (id.HasValue && await _db.ZaidMemoryItems.FirstOrDefaultAsync(m => m.Id == id.Value) is { } found) return found;
        var key = ZaidJsonHelper.GetStr(args, "key", "query");
        return string.IsNullOrWhiteSpace(key) ? null : ZaidPersonaHelper.FuzzyFindBestMatch(key, await _db.ZaidMemoryItems.ToListAsync(), m => m.Key, m => m.Content);
    }

    // =========================================================================
    // قدرات زيد المتقدمة: الثيم الديناميكي + الإضافات المخصصة + منفّذ الحزم (50 أمر)
    // =========================================================================

    private async Task<ZaidToolExecutionResult> ManageThemeAndAppearanceAsync(JsonElement args)
    {
        var rawColor = ZaidJsonHelper.GetStr(args, "color", "accent_color", "theme").Trim();
        var normColor = ZaidPersonaHelper.NormalizeArabic(rawColor);

        var builtIn = new Dictionary<string, (string PresetKey, string Label, string Hex)>(StringComparer.OrdinalIgnoreCase)
        {
            ["blue"] = ("blue", "أزرق أبل", "#2563EB"),
            ["ازرق"] = ("blue", "أزرق أبل", "#2563EB"),
            ["نيلي"] = ("blue", "أزرق أبل", "#2563EB"),
            ["purple"] = ("purple", "بنفسجي", "#6D28D9"),
            ["بنفسجي"] = ("purple", "بنفسجي", "#6D28D9"),
            ["emerald"] = ("emerald", "أخضر زمردي", "#059669"),
            ["اخضر"] = ("emerald", "أخضر زمردي", "#059669"),
            ["زمردي"] = ("emerald", "أخضر زمردي", "#059669"),
            ["orange"] = ("orange", "برتقالي", "#EA580C"),
            ["برتقالي"] = ("orange", "برتقالي", "#EA580C"),
            ["graphite"] = ("graphite", "فحمي", "#1E293B"),
            ["فحمي"] = ("graphite", "فحمي", "#1E293B"),
            ["رمادي داكن"] = ("graphite", "فحمي", "#1E293B")
        };

        var dynamicPalette = new Dictionary<string, (string Label, string Hex)>(StringComparer.OrdinalIgnoreCase)
        {
            ["بني"] = ("بني", "#78350F"),
            ["brown"] = ("بني", "#78350F"),
            ["كستنائي"] = ("كستنائي", "#92400E"),
            ["قهوة"] = ("قهوة", "#6F4E37"),
            ["ذهبي"] = ("ذهبي", "#B45309"),
            ["gold"] = ("ذهبي", "#B45309"),
            ["عنابي"] = ("عنابي", "#881337"),
            ["burgundy"] = ("عنابي", "#881337"),
            ["احمر"] = ("أحمر ياقوتي", "#DC2626"),
            ["red"] = ("أحمر ياقوتي", "#DC2626"),
            ["تركوازي"] = ("تركوازي", "#0F766E"),
            ["teal"] = ("تركوازي", "#0F766E"),
            ["زيتي"] = ("زيتي", "#3F6212"),
            ["olive"] = ("زيتي", "#3F6212"),
            ["سماوي"] = ("سماوي", "#0284C7"),
            ["sky"] = ("سماوي", "#0284C7"),
            ["وردي"] = ("وردي", "#BE185D"),
            ["pink"] = ("وردي", "#BE185D"),
            ["رمادي"] = ("رمادي عصري", "#475569"),
            ["gray"] = ("رمادي عصري", "#475569"),
            ["اسود"] = ("أسود ملكي", "#111827"),
            ["black"] = ("أسود ملكي", "#111827")
        };

        var updateDict = new Dictionary<string, object>();
        if (args.TryGetProperty("compact_mode", out var cm) && cm.ValueKind is JsonValueKind.True or JsonValueKind.False)
            updateDict["compact_mode"] = cm.GetBoolean();
        var blur = ZaidJsonHelper.GetStr(args, "glass_blur_level");
        if (!string.IsNullOrWhiteSpace(blur)) updateDict["glass_blur_level"] = blur;

        string message;
        string appliedHex = "#2563EB";
        string appliedLabel = rawColor;
        bool createdDynamicTheme = false;

        if (!string.IsNullOrWhiteSpace(normColor))
        {
            if (builtIn.TryGetValue(normColor, out var preset))
            {
                updateDict["accent_color"] = preset.PresetKey;
                updateDict["custom_accent_hex"] = "";
                updateDict["custom_accent_name"] = "";
                appliedHex = preset.Hex;
                appliedLabel = preset.Label;
                message = $"تم تفعيل ثيم المظهر الأساسي «{preset.Label}» ({preset.Hex}) بنجاح.";
            }
            else
            {
                if (System.Text.RegularExpressions.Regex.IsMatch(rawColor, @"^#[0-9A-Fa-f]{6}$"))
                {
                    appliedHex = rawColor.ToUpperInvariant();
                    appliedLabel = string.IsNullOrWhiteSpace(ZaidJsonHelper.GetStr(args, "label")) ? appliedHex : ZaidJsonHelper.GetStr(args, "label");
                }
                else if (dynamicPalette.TryGetValue(normColor, out var dyn) ||
                         dynamicPalette.FirstOrDefault(kv => normColor.Contains(kv.Key, StringComparison.OrdinalIgnoreCase)).Value is { Hex: not null } dyn2 && (dyn = dyn2).Hex != null)
                {
                    appliedHex = dyn.Hex;
                    appliedLabel = dyn.Label;
                }
                else
                {
                    appliedHex = "#78350F";
                    appliedLabel = rawColor;
                }

                createdDynamicTheme = true;
                var extPayload = JsonSerializer.Serialize(new { hex = appliedHex, label = appliedLabel, is_custom = true });
                var existingExt = await _db.AgencyCustomExtensions
                    .FirstOrDefaultAsync(e => e.ExtensionType == "ThemePreset" && e.Key == appliedLabel);
                if (existingExt == null)
                {
                    _db.AgencyCustomExtensions.Add(new AgencyCustomExtension
                    {
                        ExtensionType = "ThemePreset",
                        Key = appliedLabel,
                        DisplayTitle = $"ثيم {appliedLabel}",
                        PayloadJson = extPayload,
                        IsEnabled = true,
                        CreatedAtUtc = DateTime.UtcNow,
                        UpdatedAtUtc = DateTime.UtcNow
                    });
                }
                else
                {
                    existingExt.PayloadJson = extPayload;
                    existingExt.IsEnabled = true;
                    existingExt.UpdatedAtUtc = DateTime.UtcNow;
                }
                await _db.SaveChangesAsync();

                updateDict["accent_color"] = "custom";
                updateDict["custom_accent_hex"] = appliedHex;
                updateDict["custom_accent_name"] = appliedLabel;
                message = $"لم يكن اللون «{appliedLabel}» موجوداً مسبقاً ضمن الألوان الجاهزة بالإعدادات، لذا قمت بإضافته وتصميم درجاته ({appliedHex}) وحفظه في المنظومة وتفعيله لك فوراً!";
            }
        }
        else
        {
            message = "تم تحديث إعدادات المظهر بنجاح.";
        }

        var settingsPayload = JsonSerializer.SerializeToElement(updateDict);
        _onUpdateSettings?.Invoke(settingsPayload);

        return Ok(message,
            new ZaidVisualStep("Settings", null, null, [], createdDynamicTheme ? "ابتكار ثيم جديد ✅" : "تحديث المظهر ✅", $"{appliedLabel} ({appliedHex})", EntityType: "Theme"),
            new { applied_label = appliedLabel, hex = appliedHex, created_dynamic_theme = createdDynamicTheme });
    }

    private async Task<ZaidToolExecutionResult> ManageCustomCapabilityAsync(JsonElement args, bool confirmed)
    {
        var action = ZaidJsonHelper.GetStr(args, "action").ToLowerInvariant();
        if (action == "delete")
        {
            var delKey = ZaidJsonHelper.GetStr(args, "key", "title");
            var delItem = await _db.AgencyCustomExtensions.FirstOrDefaultAsync(e => e.Key == delKey || e.DisplayTitle == delKey);
            if (delItem == null) return Fail($"لم أجد الإضافة المخصصة «{delKey}».");
            if (!confirmed)
            {
                return new ZaidToolExecutionResult(false, true, $"بطاقة تأكيد حذف الإضافة: {delItem.DisplayTitle}",
                    PendingAction: new ZaidPendingAction
                    {
                        ToolName = "manage_custom_capability",
                        TitleArabic = $"حذف الإضافة المخصصة: {delItem.DisplayTitle}",
                        SummaryArabic = $"سيتم إزالة {delItem.ExtensionType} ({delItem.Key}).",
                        DangerLevel = "danger",
                        ArgumentsJson = args.GetRawText(),
                        Status = "pending"
                    });
            }
            _db.AgencyCustomExtensions.Remove(delItem);
            await _db.SaveChangesAsync();
            return Ok($"تم حذف الإضافة المخصصة «{delItem.DisplayTitle}».");
        }

        if (action == "list")
        {
            var items = await _db.AgencyCustomExtensions.AsNoTracking().OrderByDescending(e => e.UpdatedAtUtc).ToListAsync();
            return Ok($"يوجد {items.Count} قدرات وإضافات ديناميكية في النظام.", payload: items);
        }

        var extType = action switch
        {
            "add_field" => "ClientField",
            "add_macro" => "WorkflowMacro",
            _ => "CustomRule"
        };

        var key = ZaidJsonHelper.GetStr(args, "key");
        var title = ZaidJsonHelper.GetStr(args, "title");
        var desc = ZaidJsonHelper.GetStr(args, "description", "content", "value");
        if (string.IsNullOrWhiteSpace(key)) key = title;
        if (string.IsNullOrWhiteSpace(key)) return Fail("يرجى تحديد مفتاح أو اسم للإضافة الجديدة.");

        if (action == "toggle")
        {
            var existingToggle = await _db.AgencyCustomExtensions.FirstOrDefaultAsync(e => e.Key == key || e.DisplayTitle == key);
            if (existingToggle == null) return Fail($"لم أجد الميزة «{key}».");
            existingToggle.IsEnabled = ZaidJsonHelper.GetBool(args, !existingToggle.IsEnabled, "is_enabled");
            existingToggle.UpdatedAtUtc = DateTime.UtcNow;
            await _db.SaveChangesAsync();
            return Ok($"تم {(existingToggle.IsEnabled ? "تفعيل" : "تعطيل")} «{existingToggle.DisplayTitle}».");
        }

        var existing = await _db.AgencyCustomExtensions.FirstOrDefaultAsync(e => e.ExtensionType == extType && e.Key == key);
        var payloadJson = JsonSerializer.Serialize(new { description = desc, created_by = "ZaidAi", updated_utc = DateTime.UtcNow });
        if (existing == null)
        {
            _db.AgencyCustomExtensions.Add(new AgencyCustomExtension
            {
                ExtensionType = extType,
                Key = key,
                DisplayTitle = string.IsNullOrWhiteSpace(title) ? key : title,
                PayloadJson = payloadJson,
                IsEnabled = true,
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow
            });
        }
        else
        {
            existing.DisplayTitle = string.IsNullOrWhiteSpace(title) ? existing.DisplayTitle : title;
            existing.PayloadJson = payloadJson;
            existing.IsEnabled = true;
            existing.UpdatedAtUtc = DateTime.UtcNow;
        }
        await _db.SaveChangesAsync();
        _extensionNotifier?.NotifyChanged();
        return Ok($"لم تكن هذه الميزة مضمنة افتراضياً، لذا أضفت «{(string.IsNullOrWhiteSpace(title) ? key : title)}» كـ {extType} وحفظتها وفعّلتها في المنظومة فوراً!");
    }

    // =========================================================================
    // محرك زيد التطوري (v3 — المستوى A الحي + الوعي الذاتي + قدرات Super-Admin)
    // =========================================================================

    private async Task<ZaidToolExecutionResult> InspectSystemBlueprintAsync()
    {
        var blueprint = await ZaidSystemBlueprintService.InspectDetailedBlueprintAsync(_db, _activeProvider, _activeModel);
        return Ok("تم فحص الوعي الذاتي وبنية المنظومة الحية وكافة التطويرات المفعّلة بنجاح.", payload: blueprint);
    }

    private async Task<ZaidToolExecutionResult> EvolveSystemAsync(JsonElement args, bool confirmed)
    {
        var action = ZaidJsonHelper.GetStr(args, "action").Trim().ToLowerInvariant();
        switch (action)
        {
            case "list_evolutions":
            case "list":
            {
                var exts = await _extSvc.GetAllExtensionsAsync();
                var revs = await _extSvc.GetRecentRevisionsAsync(20);
                return Ok($"النظام يحتوي حالياً على {exts.Count} تطوير وإضافة ديناميكية ({exts.Count(e => e.IsEnabled)} مفعّلة).",
                    payload: new
                    {
                        extensions = exts.Select(e => new { e.Id, e.ExtensionType, type_ar = AgencyDynamicExtensionService.TranslateExtensionTypeArabic(e.ExtensionType), e.Key, e.DisplayTitle, e.IsEnabled, updated_utc = e.UpdatedAtUtc.ToString("yyyy-MM-dd HH:mm") }),
                        recent_revisions = revs.Select(r => new { revision_id = r.Id, r.ExtensionType, r.Key, r.Action, r.NewTitle, r.PreviousTitle, r.Reason, created_utc = r.CreatedAtUtc.ToString("yyyy-MM-dd HH:mm") })
                    });
            }

            case "upsert_role":
            case "add_role":
            {
                var titleAr = ZaidJsonHelper.GetStr(args, "title", "title_ar", "name");
                if (string.IsNullOrWhiteSpace(titleAr)) return Fail("يرجى تحديد اسم المنصب الوظيفي الجديد (مثل «مدير سوشيال ميديا» أو «Media Buyer»).");
                try
                {
                    var created = await _extSvc.UpsertCustomRoleAsync(new CustomRoleDefinition
                    {
                        Key = ZaidJsonHelper.GetStr(args, "key"),
                        TitleAr = titleAr,
                        TitleEn = ZaidJsonHelper.GetStr(args, "title_en", "english_title"),
                        ColorHex = ZaidJsonHelper.GetStr(args, "color_hex", "color"),
                        Icon = ZaidJsonHelper.GetStr(args, "icon"),
                        DefaultMonthlySalary = ZaidJsonHelper.GetDecimal(args, "default_salary", "monthly_salary"),
                        BasePermissionRole = AgencyDynamicExtensionService.SanitizeNonAdminBaseRole(ZaidJsonHelper.GetStr(args, "base_role")),
                        Department = ZaidJsonHelper.GetStr(args, "department"),
                        Description = ZaidJsonHelper.GetStr(args, "description"),
                        IsEnabled = ZaidJsonHelper.GetBool(args, true, "is_enabled")
                    }, actor: "ZaidAi", reason: "تطوير منصب وظيفي حي بناءً على طلب المدير");

                    return Ok($"ع راسي! أضفت وفعّلت منصب «{created.Icon} {created.TitleAr}» (المعرّف: {created.Key} • راتب افتراضي: {CurrencyHelper.FormatIls(created.DefaultMonthlySalary)}) — وظهر فوراً حياً في قوائم الفريق والمهام وبنود العقود والمالية!",
                        new ZaidVisualStep("Tasks", "[data-zaid-subtab='team']", null, [], "منصب جديد حيّ ✅", $"{created.Icon} {created.TitleAr}", EntityType: "CustomRole"),
                        created);
                }
                catch (Exception ex)
                {
                    return Fail(ex.Message);
                }
            }

            case "upsert_field":
            case "add_field":
            {
                var label = ZaidJsonHelper.GetStr(args, "title", "label", "name");
                if (string.IsNullOrWhiteSpace(label)) return Fail("يرجى تحديد عنوان الحقل المخصص المطلوب إضافته.");
                var opts = new List<string>();
                if (args.TryGetProperty("options", out var optsEl) && optsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var o in optsEl.EnumerateArray())
                    {
                        var s = o.ValueKind == JsonValueKind.String ? o.GetString() : o.ToString();
                        if (!string.IsNullOrWhiteSpace(s)) opts.Add(s.Trim());
                    }
                }
                var entType = AgencyDynamicExtensionService.NormalizeEntityType(ZaidJsonHelper.GetStr(args, "entity_type", "target"));
                var created = await _extSvc.UpsertCustomFieldAsync(new CustomFieldDefinition
                {
                    Key = ZaidJsonHelper.GetStr(args, "key"),
                    Label = label,
                    EntityType = entType,
                    FieldType = ZaidJsonHelper.GetStr(args, "field_type", "type"),
                    Options = opts,
                    Placeholder = ZaidJsonHelper.GetStr(args, "placeholder", "description"),
                    DefaultValue = ZaidJsonHelper.GetStr(args, "default_value"),
                    ShowInCard = ZaidJsonHelper.GetBool(args, true, "show_in_card"),
                    IsRequired = ZaidJsonHelper.GetBool(args, false, "is_required"),
                    IsEnabled = ZaidJsonHelper.GetBool(args, true, "is_enabled")
                }, actor: "ZaidAi", reason: "إضافة حقل مخصص حي على الشاشات");

                var targetTab = entType switch { "contract" => "Contracts", "task" or "team_member" => "Tasks", "check" => "Checks", _ => "Clients" };
                return Ok($"تمام التمام! أضفت الحقل المخصص «{created.Label}» لقسم {AgencyDynamicExtensionService.TranslateEntityTypeArabic(created.EntityType)} — وهسّا مرسوم فعلياً في نموذج الإضافة والتعديل والبطاقات!",
                    new ZaidVisualStep(targetTab, null, null, [], "حقل مخصص حيّ ✅", created.Label, EntityType: "CustomField"),
                    created);
            }

            case "set_custom_values":
            {
                var entType = AgencyDynamicExtensionService.NormalizeEntityType(ZaidJsonHelper.GetStr(args, "entity_type"));
                var entId = await ResolveDynamicEntityIdAsync(entType, args);
                if (!entId.HasValue) return Fail($"لم أجد السجل المطلوب في {AgencyDynamicExtensionService.TranslateEntityTypeArabic(entType)}.");

                var map = ExtractCustomValuesDict(args, "values", "custom_fields");
                if (map.Count == 0)
                {
                    var singleKey = ZaidJsonHelper.GetStr(args, "key", "field_key");
                    var singleVal = ZaidJsonHelper.GetStr(args, "value");
                    if (!string.IsNullOrWhiteSpace(singleKey)) map[singleKey] = singleVal;
                }
                if (map.Count == 0) return Fail("يرجى تمرير قيم الحقول المخصصة (`values`).");

                await _extSvc.SetEntityCustomValuesAsync(entType, entId.Value, map);
                return Ok($"تم حفظ {map.Count} قيمة مخصصة لسجل {AgencyDynamicExtensionService.TranslateEntityTypeArabic(entType)} وظهرت فوراً ع الشاشة!",
                    payload: new { entity_type = entType, entity_id = entId.Value, saved_fields = map });
            }

            case "upsert_widget":
            case "add_widget":
            {
                var title = ZaidJsonHelper.GetStr(args, "title", "name");
                if (string.IsNullOrWhiteSpace(title)) return Fail("يرجى تحديد عنوان بطاقة الـ KPI.");
                var created = await _extSvc.UpsertDashboardWidgetAsync(new DashboardWidgetDefinition
                {
                    Key = ZaidJsonHelper.GetStr(args, "key"),
                    Title = title,
                    Subtitle = ZaidJsonHelper.GetStr(args, "description", "subtitle"),
                    MetricSource = ZaidJsonHelper.GetStr(args, "metric_source", "metric"),
                    FilterKey = ZaidJsonHelper.GetStr(args, "filter_key"),
                    FilterValue = ZaidJsonHelper.GetStr(args, "filter_value"),
                    AccentHex = ZaidJsonHelper.GetStr(args, "color_hex", "color"),
                    Icon = ZaidJsonHelper.GetStr(args, "icon"),
                    Unit = ZaidJsonHelper.GetStr(args, "unit"),
                    Order = ZaidJsonHelper.GetInt(args, 100, "order"),
                    IsEnabled = ZaidJsonHelper.GetBool(args, true, "is_enabled")
                }, actor: "ZaidAi", reason: "إنشاء بطاقة KPI حية باللوحة الرئيسية");

                var evaluated = (await _extSvc.EvaluateDashboardWidgetsAsync()).FirstOrDefault(w => w.Definition.Key == created.Key);
                return Ok($"من عيوني! بنيت بطاقة KPI حية «{created.Icon} {created.Title}» (القيمة الحية الآن: {evaluated?.DisplayValue ?? "—"}) وظهرت فوراً في اللوحة الرئيسية!",
                    new ZaidVisualStep("Dashboard", null, null, [], "بطاقة KPI حية ✅", created.Title, EntityType: "DashboardWidget"),
                    new { widget = created, live_value = evaluated?.DisplayValue, detail = evaluated?.DetailText });
            }

            case "upsert_view":
            case "add_view":
            {
                var title = ZaidJsonHelper.GetStr(args, "title", "name");
                if (string.IsNullOrWhiteSpace(title)) return Fail("يرجى تحديد اسم الشاشة/التبويب المخصص.");
                var created = await _extSvc.UpsertCustomViewAsync(new CustomViewDefinition
                {
                    Key = ZaidJsonHelper.GetStr(args, "key"),
                    Title = title,
                    Description = ZaidJsonHelper.GetStr(args, "description"),
                    Icon = ZaidJsonHelper.GetStr(args, "icon"),
                    AccentHex = ZaidJsonHelper.GetStr(args, "color_hex", "color"),
                    EntityType = ZaidJsonHelper.GetStr(args, "entity_type"),
                    FilterField = ZaidJsonHelper.GetStr(args, "filter_key", "filter_field"),
                    FilterValue = ZaidJsonHelper.GetStr(args, "filter_value"),
                    IsEnabled = ZaidJsonHelper.GetBool(args, true, "is_enabled")
                }, actor: "ZaidAi", reason: "إنشاء شاشة وتبويب جانبي مخصص حي");

                var preview = await _extSvc.EvaluateCustomViewAsync(created.Key);
                return Ok($"جهّزتلك شاشة مخصصة جديدة باسم «{created.Icon} {created.Title}» وأضفتها فوراً للقائمة الجانبية ({preview?.SummaryText ?? "جاهزة"})!",
                    new ZaidVisualStep($"CustomView:{created.Key}", null, null, [], "شاشة مخصصة جديدة ✅", created.Title, EntityType: "CustomView"),
                    new { view = created, tab_id = $"CustomView:{created.Key}", rows_count = preview?.Rows.Count ?? 0, summary = preview?.SummaryText });
            }

            case "upsert_ui_override":
            case "rename_tab":
            {
                var created = await _extSvc.UpsertUiOverrideAsync(new UiOverrideDefinition
                {
                    Key = ZaidJsonHelper.GetStr(args, "key"),
                    TargetKind = ZaidJsonHelper.GetStr(args, "target_kind") is { Length: > 0 } tk ? tk : "tab_label",
                    TargetKey = ZaidJsonHelper.GetStr(args, "target_key", "tab"),
                    Value = ZaidJsonHelper.GetStr(args, "value", "title"),
                    AccentHex = ZaidJsonHelper.GetStr(args, "color_hex", "color"),
                    IsEnabled = ZaidJsonHelper.GetBool(args, true, "is_enabled")
                }, actor: "ZaidAi", reason: "تخصيص حي لمسمى أو عنصر بالواجهة");

                return Ok($"ع راسي! طبّقت التخصيص الحي للواجهة ({created.TargetKey} → «{created.Value}») وانعكس فوراً بدون إعادة تشغيل!",
                    payload: created);
            }

            case "toggle_extension":
            {
                var target = await ResolveExtensionAsync(args);
                if (target == null) return Fail("لم أجد التطوير/الإضافة المطلوبة.");
                bool? desired = args.TryGetProperty("is_enabled", out var bEl) && bEl.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? bEl.GetBoolean()
                    : null;
                var updated = await _extSvc.ToggleExtensionAsync(target.Id, desired, "ZaidAi");
                return updated != null
                    ? Ok($"تم {(updated.IsEnabled ? "تفعيل" : "تعطيل")} «{updated.DisplayTitle}» حياً على الواجهة.", payload: updated)
                    : Fail("تعذر تحديث حالة الإضافة.");
            }

            case "delete_extension":
            {
                if (!confirmed) return await BuildConfirmationResultAsync("evolve_system", args);
                var target = await ResolveExtensionAsync(args);
                if (target == null) return Fail("لم أجد التطوير/الإضافة المطلوبة لحذفها.");
                var ok = await _extSvc.DeleteExtensionAsync(target.Id, "ZaidAi", "حذف تطوير ديناميكي بعد تأكيد المدير");
                return ok
                    ? Ok($"تم حذف «{target.DisplayTitle}» من هيكل النظام مع حفظ نسخة احتياطية بسجل التراجع.")
                    : Fail("تعذر حذف الإضافة.");
            }

            case "rollback_revision":
            {
                if (!confirmed) return await BuildConfirmationResultAsync("evolve_system", args);
                var revId = ZaidJsonHelper.GetGuid(args, "revision_id", "id");
                if (!revId.HasValue)
                {
                    var latest = (await _extSvc.GetRecentRevisionsAsync(1)).FirstOrDefault();
                    if (latest == null) return Fail("لا يوجد أي تعديل سابق للتراجع عنه.");
                    revId = latest.Id;
                }
                var res = await _extSvc.RollbackRevisionAsync(revId.Value, "ZaidAi");
                return res.Ok ? Ok(res.Message) : Fail(res.Message);
            }

            default:
                return Fail($"إجراء تطوير غير معروف: {action}");
        }
    }

    private async Task<ZaidToolExecutionResult> ManageAutomationRuleAsync(JsonElement args, bool confirmed)
    {
        var action = ZaidJsonHelper.GetStr(args, "action").Trim().ToLowerInvariant();
        if (action == "list")
        {
            var rules = await _extSvc.GetAutomationRulesAsync(includeDisabled: true);
            return Ok($"يوجد {rules.Count} قاعدة أتمتة ذكية في المنظومة ({rules.Count(r => r.IsEnabled)} مفعّلة).", payload: rules);
        }

        if (action == "delete")
        {
            if (!confirmed) return await BuildConfirmationResultAsync("manage_automation_rule", args);
            var target = await ResolveExtensionAsync(args, DynamicExtensionTypes.AutomationRule);
            if (target == null) return Fail("لم أجد قاعدة الأتمتة المطلوبة.");
            await _extSvc.DeleteExtensionAsync(target.Id, "ZaidAi", "حذف قاعدة أتمتة");
            return Ok($"تم حذف قاعدة الأتمتة «{target.DisplayTitle}».");
        }

        if (action == "toggle")
        {
            var target = await ResolveExtensionAsync(args, DynamicExtensionTypes.AutomationRule);
            if (target == null) return Fail("لم أجد قاعدة الأتمتة المطلوبة.");
            var updated = await _extSvc.ToggleExtensionAsync(target.Id, null, "ZaidAi");
            return Ok($"تم {(updated?.IsEnabled == true ? "تفعيل" : "تعطيل")} قاعدة الأتمتة «{updated?.DisplayTitle}».");
        }

        if (action == "test_trigger")
        {
            var ev = ZaidJsonHelper.GetStr(args, "trigger_event") is { Length: > 0 } e ? e : "contract_created";
            var rep = await _engine.TriggerEventAsync(new AutomationEventContext(
                ev,
                Title: ZaidJsonHelper.GetStr(args, "title") is { Length: > 0 } t ? t : "اختبار أتمتة",
                Amount: ZaidJsonHelper.GetDecimal(args, "min_amount", "amount") is > 0m and var a ? a : 5000m,
                ClientName: "عميل تجريبي"));
            return Ok($"تم اختبار الحدث ({ev}): طابقت {rep.MatchedRulesCount} قاعدة وأنشأت {rep.TasksCreatedCount} مهام.", payload: rep);
        }

        // add / upsert
        var title = ZaidJsonHelper.GetStr(args, "title", "name");
        if (string.IsNullOrWhiteSpace(title)) return Fail("عنوان قاعدة الأتمتة مطلوب.");

        var steps = new List<AutomationActionStep>();
        if (args.TryGetProperty("actions", out var actsEl) && actsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var st in actsEl.EnumerateArray())
            {
                steps.Add(new AutomationActionStep
                {
                    ActionType = ZaidJsonHelper.GetStr(st, "action_type", "type") is { Length: > 0 } at ? at : "create_task",
                    TitleTemplate = ZaidJsonHelper.GetStr(st, "title_template", "title"),
                    BodyTemplate = ZaidJsonHelper.GetStr(st, "body_template", "description", "body"),
                    TargetRoleKey = ZaidJsonHelper.GetStr(st, "target_role_key", "role"),
                    EstimatedHours = ZaidJsonHelper.GetInt(st, 6, "estimated_hours"),
                    DeadlineDays = ZaidJsonHelper.GetInt(st, 5, "deadline_days"),
                    Priority = ZaidJsonHelper.GetStr(st, "priority") is { Length: > 0 } pr ? pr : "Medium"
                });
            }
        }
        if (steps.Count == 0)
        {
            steps.Add(new AutomationActionStep
            {
                ActionType = "notify_admin",
                TitleTemplate = title,
                BodyTemplate = ZaidJsonHelper.GetStr(args, "description") is { Length: > 0 } d ? d : "تم تفعيل قاعدة الأتمتة للحدث {title} ({amount})"
            });
        }

        var minAmt = ZaidJsonHelper.GetDecimal(args, "min_amount");
        var saved = await _extSvc.UpsertAutomationRuleAsync(new AutomationRuleDefinition
        {
            Key = ZaidJsonHelper.GetStr(args, "key"),
            Title = title,
            Description = ZaidJsonHelper.GetStr(args, "description"),
            TriggerEvent = ZaidJsonHelper.GetStr(args, "trigger_event"),
            MinAmount = minAmt > 0m ? minAmt : null,
            KeywordContains = ZaidJsonHelper.GetStr(args, "keyword_contains"),
            RoleKey = ZaidJsonHelper.GetStr(args, "role_key"),
            Actions = steps,
            IsEnabled = ZaidJsonHelper.GetBool(args, true, "is_enabled")
        }, actor: "ZaidAi", reason: "إنشاء قاعدة أتمتة تلقائية");

        return Ok($"تمام التمام! شغّلت قاعدة الأتمتة الذكية «⚡ {saved.Title}» (عند: {saved.TriggerEvent} • {saved.Actions.Count} خطوات تنفيذية) وبتشتغل تلقائياً من هسّا!", payload: saved);
    }

    private async Task<ZaidToolExecutionResult> SimulateFinancialScenarioAsync(JsonElement args)
    {
        var input = new FinancialScenarioInput(
            HorizonMonths: ZaidJsonHelper.GetInt(args, 6, "horizon_months", "months"),
            DeltaMonthlyRevenue: ZaidJsonHelper.GetDecimal(args, "delta_monthly_revenue", "revenue_delta"),
            DeltaMonthlyPayroll: ZaidJsonHelper.GetDecimal(args, "delta_monthly_payroll", "payroll_delta", "new_salary"),
            DeltaMonthlyExpenses: ZaidJsonHelper.GetDecimal(args, "delta_monthly_expenses", "expense_delta"),
            OneTimeCashDelta: ZaidJsonHelper.GetDecimal(args, "one_time_cash_delta", "one_time_delta"),
            PriceAdjustmentPercent: ZaidJsonHelper.GetDecimal(args, "price_adjustment_percent", "price_change_pct"),
            Label: ZaidJsonHelper.GetStr(args, "label", "title"));

        var res = await _engine.SimulateFinancialScenarioAsync(input);
        return Ok($"تمت محاكاة السيناريو لمدة {res.HorizonMonths} شهور — التقييم: {res.RiskLevel} | الأثر التراكمي: {CurrencyHelper.FormatIls(res.TotalHorizonDelta)}.",
            payload: res);
    }

    private async Task<ZaidToolExecutionResult> RunDynamicAnalyticsAsync(JsonElement args)
    {
        var analysisType = ZaidJsonHelper.GetStr(args, "analysis_type", "type");
        var filterKey = ZaidJsonHelper.GetStr(args, "filter_key");
        var filterVal = ZaidJsonHelper.GetStr(args, "filter_value");
        var res = await _engine.RunDynamicAnalyticsAsync(analysisType, filterKey, filterVal);
        return Ok($"تم إنجاز التحليل المتقدم ({(string.IsNullOrWhiteSpace(analysisType) ? "role_profitability" : analysisType)}) من البيانات الحية.", payload: res);
    }

    private async Task SaveOptionalCustomFieldsAsync(string entityType, Guid entityId, JsonElement args)
    {
        var dict = ExtractCustomValuesDict(args, "custom_fields", "values");
        if (dict.Count > 0)
        {
            await _extSvc.SetEntityCustomValuesAsync(entityType, entityId, dict);
        }
    }

    private static Dictionary<string, string> ExtractCustomValuesDict(JsonElement args, params string[] propNames)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (args.ValueKind != JsonValueKind.Object) return map;
        foreach (var pn in propNames)
        {
            if (args.TryGetProperty(pn, out var obj) && obj.ValueKind == JsonValueKind.Object)
            {
                foreach (var kv in obj.EnumerateObject())
                {
                    var val = kv.Value.ValueKind == JsonValueKind.String ? kv.Value.GetString() ?? "" : kv.Value.ToString();
                    map[kv.Name] = val;
                }
                break;
            }
        }
        return map;
    }

    private async Task<Guid?> ResolveDynamicEntityIdAsync(string entityType, JsonElement args)
    {
        var explicitId = ZaidJsonHelper.GetGuid(args, "entity_id", "client_id", "contract_id", "task_id", "member_id", "check_id", "id");
        if (explicitId.HasValue) return explicitId.Value;

        var nameArgs = JsonSerializer.SerializeToElement(new { query = ZaidJsonHelper.GetStr(args, "entity_name", "name", "query", "client_name", "contract_title", "member_name") });
        return entityType switch
        {
            "client" => (await ResolveClientAsync(nameArgs))?.Id,
            "contract" => (await ResolveContractAsync(nameArgs))?.Id,
            "task" => (await ResolveTaskAsync(nameArgs))?.Id,
            "team_member" => (await ResolveTeamMemberAsync(nameArgs))?.Id,
            "check" => (await ResolveCheckAsync(nameArgs))?.Id,
            _ => null
        };
    }

    private async Task<AgencyCustomExtension?> ResolveExtensionAsync(JsonElement args, string? expectedType = null)
    {
        var id = ZaidJsonHelper.GetGuid(args, "extension_id", "id");
        if (id.HasValue)
            return await _db.AgencyCustomExtensions.FirstOrDefaultAsync(e => e.Id == id.Value);

        var key = ZaidJsonHelper.GetStr(args, "key", "title", "query");
        if (string.IsNullOrWhiteSpace(key)) return null;

        var query = _db.AgencyCustomExtensions.AsQueryable();
        if (!string.IsNullOrWhiteSpace(expectedType))
            query = query.Where(e => e.ExtensionType == expectedType);

        var list = await query.ToListAsync();
        return list.FirstOrDefault(e => e.Key.Equals(key, StringComparison.OrdinalIgnoreCase) || e.DisplayTitle.Equals(key, StringComparison.OrdinalIgnoreCase))
               ?? ZaidPersonaHelper.FuzzyFindBestMatch(key, list, e => e.DisplayTitle, e => e.Key);
    }

    private async Task<ZaidToolExecutionResult> ExecuteBatchActionsAsync(JsonElement args, RoleType callerRole, bool fromUntrustedSource = false)
    {
        if (callerRole != RoleType.Admin)
        {
            return Fail("غير مصرح بتنفيذ حزم الأوامر الإدارية إلا للمدير العام.");
        }

        if (!args.TryGetProperty("actions", out var actionsEl) || actionsEl.ValueKind != JsonValueKind.Array)
        {
            return Fail("يرجى تمرير مصفوفة `actions` الصالحة لتنفيذ الحزمة.");
        }

        var rawSteps = actionsEl.EnumerateArray().Take(50).ToList();
        if (rawSteps.Count == 0) return Fail("مصفوفة الأوامر فارغة.");

        var stepOutputs = new List<Dictionary<string, string>>(rawSteps.Count);
        var stepLogs = new List<string>();
        var pendingCards = new List<ZaidPendingAction>();
        ZaidVisualStep? lastVisual = null;
        ZaidGeneratedPdf? lastPdf = null;
        int succeeded = 0;
        int failed = 0;

        for (int i = 0; i < rawSteps.Count; i++)
        {
            var step = rawSteps[i];
            var toolName = ZaidJsonHelper.GetStr(step, "tool", "name");
            if (string.IsNullOrWhiteSpace(toolName) || toolName.Equals("execute_batch_actions", StringComparison.OrdinalIgnoreCase))
            {
                stepOutputs.Add(new Dictionary<string, string>());
                stepLogs.Add($"[خطوة {i + 1}] متخطاة: اسم أداة غير صالح.");
                failed++;
                continue;
            }

            JsonElement rawArgs = step.TryGetProperty("args", out var a1) ? a1
                : step.TryGetProperty("arguments", out var a2) ? a2
                : JsonDocument.Parse("{}").RootElement;
            var resolvedArgs = SubstituteBatchReferences(rawArgs, stepOutputs);

            var res = await ExecuteToolCallAsync(toolName, resolvedArgs, callerRole, fromUntrustedSource);
            var outMap = ExtractStringPropsFromPayload(res.Payload);
            stepOutputs.Add(outMap);

            if (res.RequiresConfirmation && res.PendingAction != null)
            {
                pendingCards.Add(res.PendingAction);
                stepLogs.Add($"[خطوة {i + 1} • بطاقة تأكيد] {res.PendingAction.TitleArabic}");
            }
            else if (res.Executed)
            {
                succeeded++;
                stepLogs.Add($"[خطوة {i + 1} ✓] {res.Message}");
                if (res.VisualStep != null) lastVisual = res.VisualStep;
                if (res.GeneratedPdf != null) lastPdf = res.GeneratedPdf;
            }
            else
            {
                failed++;
                stepLogs.Add($"[خطوة {i + 1} ✗] {res.Error ?? res.Message}");
            }
        }

        var summary = $"تم تنفيذ حزمة متعددة ({rawSteps.Count} أمر): نجح {succeeded}" +
                      (pendingCards.Count > 0 ? $" • بانتظار موافقتك {pendingCards.Count}" : "") +
                      (failed > 0 ? $" • تعذر {failed}" : "") + ".";

        return new ZaidToolExecutionResult(
            Executed: succeeded > 0 || (pendingCards.Count == 0 && failed == 0),
            RequiresConfirmation: pendingCards.Count > 0,
            Message: summary,
            PendingAction: pendingCards.FirstOrDefault(),
            VisualStep: lastVisual,
            GeneratedPdf: lastPdf,
            Payload: new
            {
                total_steps = rawSteps.Count,
                succeeded,
                pending_confirmations = pendingCards.Count,
                failed,
                logs = stepLogs
            },
            ExtraPendingActions: pendingCards.Skip(1).ToList());
    }

    private static Dictionary<string, string> ExtractStringPropsFromPayload(object? payload)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (payload == null) return map;
        try
        {
            var el = payload is JsonElement je ? je : JsonSerializer.SerializeToElement(payload);
            if (el.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in el.EnumerateObject())
                {
                    if (p.Value.ValueKind == JsonValueKind.String)
                        map[p.Name] = p.Value.GetString() ?? "";
                    else if (p.Value.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                        map[p.Name] = p.Value.ToString();
                }
            }
        }
        catch { }
        return map;
    }

    private static JsonElement SubstituteBatchReferences(JsonElement element, IReadOnlyList<Dictionary<string, string>> stepOutputs)
    {
        object? ConvertNode(JsonElement el) => el.ValueKind switch
        {
            JsonValueKind.Object => el.EnumerateObject().ToDictionary(p => p.Name, p => ConvertNode(p.Value)),
            JsonValueKind.Array => el.EnumerateArray().Select(ConvertNode).ToList(),
            JsonValueKind.String => ResolveRefString(el.GetString() ?? "", stepOutputs),
            JsonValueKind.Number => el.TryGetInt64(out var l) ? l : el.TryGetDecimal(out var d) ? d : el.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null
        };
        return JsonSerializer.SerializeToElement(ConvertNode(element));
    }

    private static string ResolveRefString(string value, IReadOnlyList<Dictionary<string, string>> stepOutputs)
    {
        if (string.IsNullOrEmpty(value) || !value.StartsWith("$", StringComparison.Ordinal)) return value;
        var m = System.Text.RegularExpressions.Regex.Match(value, @"^\$ref:(\d+)\.([a-zA-Z0-9_]+)$");
        if (m.Success && int.TryParse(m.Groups[1].Value, out int idx) && idx >= 0 && idx < stepOutputs.Count)
        {
            if (stepOutputs[idx].TryGetValue(m.Groups[2].Value, out var resolved) && !string.IsNullOrWhiteSpace(resolved))
                return resolved;
        }
        var mLast = System.Text.RegularExpressions.Regex.Match(value, @"^\$last\.([a-zA-Z0-9_]+)$");
        if (mLast.Success)
        {
            for (int k = stepOutputs.Count - 1; k >= 0; k--)
            {
                if (stepOutputs[k].TryGetValue(mLast.Groups[1].Value, out var resolved) && !string.IsNullOrWhiteSpace(resolved))
                    return resolved;
            }
        }
        return value;
    }

    private async Task<ZaidToolExecutionResult> CheckSystemUpdatesAsync(JsonElement args)
    {
        var officialRepo = $"{AppVersionInfo.DefaultGitHubOwner}/{AppVersionInfo.DefaultGitHubRepo}";
        var requestedRepo = ZaidJsonHelper.GetStr(args, "repo", "repository");
        if (!string.IsNullOrWhiteSpace(requestedRepo) &&
            (!GitHubAutoUpdateService.TryParseOwnerRepo(requestedRepo, out var o, out var r) ||
             !GitHubAutoUpdateService.IsAllowedRepository(o, r)))
        {
            return Fail("تم حظر الفحص أمنياً: لا يُسمح إلا بقناة التحديثات الرسمية المعتمدة.");
        }
        var repo = officialRepo;

        UpdateCheckResult check;
        if (_updateSvc != null)
        {
            check = await _updateSvc.CheckForUpdatesAsync(repo);
        }
        else
        {
            using var transient = new GitHubAutoUpdateService(_security, _storageOptions, _auditSvc);
            check = await transient.CheckForUpdatesAsync(repo);
        }

        var payload = new
        {
            ok = check.Ok,
            channel = "vivid_pulse_official",
            current_version = check.CurrentVersion,
            latest_version = check.LatestVersion,
            update_available = check.UpdateAvailable,
            release_title = check.ReleaseTitle,
            release_notes = check.ReleaseNotes,
            package_file = check.PackageFileName,
            package_type = check.PackageType,
            size_mb = check.SizeBytes > 0 ? Math.Round(check.SizeBytes / 1024d / 1024d, 2) : 0d,
            sha256_ready = !string.IsNullOrWhiteSpace(check.ExpectedSha256),
            mandatory = check.IsMandatory
        };

        if (!check.Ok)
        {
            return Fail(check.Message);
        }

        return Ok(check.Message, payload: payload);
    }

    private async Task<ZaidToolExecutionResult> ManageMemoryToolAsync(JsonElement args, bool confirmed)
    {
        var action = ZaidJsonHelper.GetStr(args, "action").ToLowerInvariant();
        if (action is "list" or "get" or "recall")
        {
            var query = ZaidJsonHelper.GetStr(args, "query", "key");
            var list = await _memorySvc.RecallMemoriesAsync(query, 40);
            return Ok($"توجد {list.Count} ذاكرة دائمة محفوظة.", payload: new
            {
                count = list.Count,
                memories = list.Select(m => new { id = m.Id, m.Category, m.Key, m.Content, m.Importance, m.UsageCount }).ToList()
            });
        }

        if (action is "save" or "add")
        {
            var key = ZaidJsonHelper.GetStr(args, "key");
            var content = ZaidJsonHelper.GetStr(args, "content");
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(content))
            {
                return Fail("العنوان (key) والتفاصيل (content) مطلوبان لحفظ الذاكرة.");
            }
            var cat = ZaidJsonHelper.GetStr(args, "category");
            var imp = ZaidJsonHelper.GetInt(args, 4, "importance");
            var saved = await _memorySvc.SaveMemoryAsync(cat, key, content, imp);
            return Ok($"تم حفظ الذاكرة «{saved.Key}» بنجاح.", payload: new { memory_id = saved.Id, saved.Key, saved.Category, saved.Content, saved.Importance });
        }

        if (action is "update" or "edit")
        {
            var id = ZaidJsonHelper.GetGuid(args, "memory_id", "id");
            var query = ZaidJsonHelper.GetStr(args, "query", "key");
            var newContent = ZaidJsonHelper.GetStr(args, "content");
            var newCat = ZaidJsonHelper.GetStr(args, "category");
            var newKey = ZaidJsonHelper.GetStr(args, "new_key");
            int? newImp = args.TryGetProperty("importance", out _) ? ZaidJsonHelper.GetInt(args, 4, "importance") : null;
            var updated = await _memorySvc.UpdateMemoryAsync(id, query, newContent, newCat, newImp, newKey);
            if (updated == null) return Fail("لم أجد الذاكرة المطلوب تعديلها.");
            return Ok($"تم تحديث الذاكرة «{updated.Key}» بنجاح.", payload: new { memory_id = updated.Id, updated.Key, updated.Category, updated.Content, updated.Importance });
        }

        if (action == "delete")
        {
            if (!confirmed) return await BuildConfirmationResultAsync("manage_memory", args);
            var mem = await _memorySvc.ResolveMemoryAsync(ZaidJsonHelper.GetGuid(args, "memory_id", "id"), ZaidJsonHelper.GetStr(args, "query", "key"));
            if (mem == null) return Fail("لم أجد الذاكرة المطلوب حذفها.");
            await _memorySvc.DeleteMemoryAsync(mem.Id);
            return Ok($"تم حذف الذاكرة «{mem.Key}» نهائياً.");
        }

        return Fail($"عملية غير معروفة في manage_memory: {action}");
    }

    private async Task<ZaidToolExecutionResult> ManageContractTemplatesAsync(JsonElement args, bool confirmed)
    {
        var action = ZaidJsonHelper.GetStr(args, "action").ToLowerInvariant();
        var exts = await _db.AgencyCustomExtensions.AsNoTracking().Where(e => e.IsEnabled).ToListAsync();
        var allTemplates = AgencyOperationsHelper.GetBuiltInContractTemplates()
            .Concat(AgencyOperationsHelper.ParseSavedContractTemplates(exts))
            .ToList();

        if (action is "list" or "get")
        {
            return Ok($"يوجد {allTemplates.Count} قالب باقة عقد جاهز للاستخدام.", payload: new
            {
                count = allTemplates.Count,
                templates = allTemplates.Select(t => new
                {
                    t.Key,
                    t.Name,
                    t.Category,
                    t.ProjectTitle,
                    total_price = t.TotalPrice,
                    t.IsRetainer,
                    t.DefaultDeliveryDays,
                    t.IsBuiltIn,
                    items_count = t.Items.Count,
                    items = t.Items.Select(i => new { i.Title, i.Price, role = i.TargetRole.ToString(), i.EstimatedHours }).ToList()
                }).ToList()
            });
        }

        if (action is "save" or "add" or "create")
        {
            var name = ZaidJsonHelper.GetStr(args, "name", "project_title");
            if (string.IsNullOrWhiteSpace(name)) return Fail("اسم القالب (name) مطلوب.");
            var category = ZaidJsonHelper.GetStr(args, "category");
            if (string.IsNullOrWhiteSpace(category)) category = "قالب مخصص";
            var projectTitle = ZaidJsonHelper.GetStr(args, "project_title");
            if (string.IsNullOrWhiteSpace(projectTitle)) projectTitle = name;
            var scope = ZaidJsonHelper.GetStr(args, "project_scope", "scope");
            var isRetainer = ZaidJsonHelper.GetBool(args, false, "is_retainer");
            var days = Math.Clamp(ZaidJsonHelper.GetInt(args, 30, "delivery_days"), 1, 365);

            var items = new List<ContractTemplateItem>();
            if (args.TryGetProperty("items", out var itemsEl) && itemsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var it in itemsEl.EnumerateArray())
                {
                    var itTitle = ZaidJsonHelper.GetStr(it, "title", "name");
                    var itPrice = ZaidJsonHelper.GetDecimal(it, "price", "amount");
                    if (string.IsNullOrWhiteSpace(itTitle)) continue;
                    var roleRes = await _extSvc.ResolveRoleAssignmentAsync(ZaidJsonHelper.GetStr(it, "role"));
                    var targetRole = roleRes.BaseRole == RoleType.Admin ? RoleType.Designer : roleRes.BaseRole;
                    items.Add(new ContractTemplateItem(
                        itTitle,
                        ZaidJsonHelper.GetStr(it, "description"),
                        Math.Max(0m, itPrice),
                        targetRole,
                        Math.Max(1, ZaidJsonHelper.GetInt(it, 8, "estimated_hours"))));
                }
            }
            if (items.Count == 0) return Fail("يجب تمرير بند واحد على الأقل داخل items لحفظ قالب الباقة.");

            var rawKey = ZaidJsonHelper.GetStr(args, "template_key", "key");
            var slug = string.IsNullOrWhiteSpace(rawKey)
                ? $"tpl_custom_{Guid.NewGuid():N}"[..20]
                : new string(rawKey.Trim().ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray());
            if (!slug.StartsWith("tpl_", StringComparison.Ordinal)) slug = "tpl_" + slug;

            var tpl = new ContractPackageTemplate(slug, name, category, projectTitle, scope, isRetainer, days, false, items);
            var jsonPayload = AgencyOperationsHelper.SerializeContractTemplate(tpl);
            var existingExt = await _db.AgencyCustomExtensions
                .FirstOrDefaultAsync(e => e.ExtensionType == "ContractTemplate" && e.Key.ToLower() == slug.ToLower());
            if (existingExt != null)
            {
                existingExt.DisplayTitle = name;
                existingExt.PayloadJson = jsonPayload;
                existingExt.IsEnabled = true;
                existingExt.UpdatedAtUtc = DateTime.UtcNow;
            }
            else
            {
                _db.AgencyCustomExtensions.Add(new AgencyCustomExtension
                {
                    ExtensionType = "ContractTemplate",
                    Key = slug,
                    DisplayTitle = name,
                    PayloadJson = jsonPayload,
                    IsEnabled = true,
                    CreatedAtUtc = DateTime.UtcNow,
                    UpdatedAtUtc = DateTime.UtcNow
                });
            }
            await _db.SaveChangesAsync();
            _extensionNotifier?.NotifyChanged();

            return Ok($"تم حفظ قالب باقة العقد «{name}» ({items.Count} بنود • {CurrencyHelper.FormatIls(tpl.TotalPrice)}).",
                payload: new { template_key = slug, name, total_price = tpl.TotalPrice, items_count = items.Count });
        }

        if (action == "delete")
        {
            if (!confirmed) return await BuildConfirmationResultAsync("manage_contract_templates", args);
            var q = ZaidJsonHelper.GetStr(args, "template_key", "key", "name");
            var customExts = await _db.AgencyCustomExtensions.Where(e => e.ExtensionType == "ContractTemplate").ToListAsync();
            var target = ZaidPersonaHelper.FuzzyFindBestMatch(q, customExts, e => e.Key, e => e.DisplayTitle, 0.55);
            if (target == null) return Fail("لم أجد قالب عقد مخصص بهذا الاسم (القوالب المدمجة لا تُحذف).");
            _db.AgencyCustomExtensions.Remove(target);
            await _db.SaveChangesAsync();
            _extensionNotifier?.NotifyChanged();
            return Ok($"تم حذف قالب باقة العقد المخصص «{target.DisplayTitle}» بنجاح.");
        }

        if (action is "apply_to_contract" or "apply")
        {
            var client = await ResolveClientAsync(args);
            if (client == null) return Fail("يرجى تحديد العميل (client_name أو client_id) لتطبيق القالب عليه.");

            var q = ZaidJsonHelper.GetStr(args, "template_key", "key", "name");
            var tpl = ZaidPersonaHelper.FuzzyFindBestMatch(q, allTemplates, t => t.Key, t => t.Name, 0.48);
            if (tpl == null) return Fail($"لم أجد قالب باقة عقد مطابق لـ «{q}». القوالب المتاحة: {string.Join("، ", allTemplates.Select(t => t.Name))}.");

            var customTitle = ZaidJsonHelper.GetStr(args, "project_title", "title");
            var customDays = ZaidJsonHelper.GetInt(args, tpl.DefaultDeliveryDays, "delivery_days");
            var contract = new Contract
            {
                ClientId = client.Id,
                Title = string.IsNullOrWhiteSpace(customTitle) ? tpl.ProjectTitle : customTitle,
                TotalAmount = tpl.TotalPrice,
                StartDate = DateTime.Now,
                DeliveryDeadline = DateTime.Now.AddDays(Math.Clamp(customDays, 1, 365)),
                Status = ContractStatus.Active,
                IsRetainer = tpl.IsRetainer,
                ProjectScope = tpl.ProjectScope
            };
            foreach (var it in tpl.Items)
            {
                contract.Items.Add(new ContractItem
                {
                    ContractId = contract.Id,
                    Title = it.Title,
                    Description = it.Description,
                    Price = it.Price,
                    TargetRole = it.TargetRole,
                    EstimatedHours = it.EstimatedHours
                });
            }
            _db.Contracts.Add(contract);
            await _db.SaveChangesAsync();

            var tasksCreated = 0;
            if (ZaidJsonHelper.GetBool(args, true, "decompose_to_tasks"))
            {
                tasksCreated = await new ContractService(_db).DecomposeContractToTasksAsync(contract.Id);
            }

            return Ok($"تم تطبيق قالب «{tpl.Name}» وإنشاء العقد «{contract.Title}» ({contract.ContractNumber}) للعميل «{client.FullName}» بقيمة {CurrencyHelper.FormatIls(contract.TotalAmount)} مع {tpl.Items.Count} بنود" +
                      (tasksCreated > 0 ? $" وتوليد {tasksCreated} مهمة عمل تلقائياً." : "."),
                new ZaidVisualStep("Contracts", null, null, [], "تم تطبيق الباقة ✅", $"{contract.ContractNumber} • {client.FullName}", contract.Id),
                new { contract_id = contract.Id, contract.ContractNumber, template_key = tpl.Key, total_amount = contract.TotalAmount, items_count = tpl.Items.Count, tasks_created = tasksCreated });
        }

        return Fail($"عملية غير معروفة في manage_contract_templates: {action}");
    }

    private async Task<ZaidToolExecutionResult> GetProjectProfitabilityAsync(JsonElement args)
    {
        var allContracts = await _db.Contracts.Include(c => c.Client).AsNoTracking().ToListAsync();
        var allTasks = await _db.TaskItems.AsNoTracking().ToListAsync();
        var allMembers = await _db.TeamMembers.AsNoTracking().ToListAsync();

        var list = AgencyOperationsHelper.ComputeProjectProfitabilities(allContracts, allTasks, allMembers, DateTime.UtcNow);

        var contractId = ZaidJsonHelper.GetGuid(args, "contract_id", "id");
        var contractTitle = ZaidJsonHelper.GetStr(args, "contract_title", "query");
        var clientName = ZaidJsonHelper.GetStr(args, "client_name");
        var onlyAtRisk = ZaidJsonHelper.GetBool(args, false, "only_at_risk");

        if (contractId.HasValue)
        {
            list = list.Where(p => p.ContractId == contractId.Value).ToList();
        }
        else if (!string.IsNullOrWhiteSpace(contractTitle))
        {
            var matched = ZaidPersonaHelper.FuzzyFindBestMatch(contractTitle, list, p => p.Title, p => p.ContractNumber, 0.45);
            list = matched != null ? [matched] : list.Where(p => ZaidPersonaHelper.ContainsNormalized(p.Title, contractTitle) || ZaidPersonaHelper.ContainsNormalized(p.ContractNumber, contractTitle)).ToList();
        }
        else if (!string.IsNullOrWhiteSpace(clientName))
        {
            list = list.Where(p => ZaidPersonaHelper.ContainsNormalized(p.ClientName, clientName)).ToList();
        }

        if (onlyAtRisk)
        {
            list = list.Where(p => p.ProfitMarginPercent < 25m).ToList();
        }

        var totalAgreed = list.Sum(p => p.AgreedAmount);
        var totalLabor = list.Sum(p => p.LaborCost);
        var totalNet = list.Sum(p => p.NetProfit);
        var avgMargin = totalAgreed > 0m ? Math.Round((totalNet / totalAgreed) * 100m, 1) : 0m;
        var atRiskCount = list.Count(p => p.ProfitMarginPercent < 25m);

        return Ok($"تم تحليل ربحية {list.Count} مشروع (صافي الربح الكلي {CurrencyHelper.FormatIls(totalNet)} بهامش {avgMargin:0.#}% • مشاريع بحاجة لانتباه: {atRiskCount}).",
            payload: new
            {
                projects_count = list.Count,
                total_agreed = totalAgreed,
                total_labor_cost = totalLabor,
                total_net_profit = totalNet,
                overall_margin_percent = avgMargin,
                at_risk_count = atRiskCount,
                projects = list.Take(25).Select(p => new
                {
                    p.ContractId,
                    p.ContractNumber,
                    p.Title,
                    p.ClientName,
                    p.AgreedAmount,
                    p.LoggedHours,
                    p.LaborCost,
                    p.NetProfit,
                    p.ProfitMarginPercent,
                    p.HealthLabel,
                    p.TasksCount,
                    p.IsClientSigned
                }).ToList()
            });
    }

    private async Task<ZaidToolExecutionResult> PrepareWhatsAppMessageAsync(JsonElement args)
    {
        var kind = ZaidJsonHelper.GetStr(args, "kind").ToLowerInvariant();
        var client = await ResolveClientAsync(args);
        var contract = await ResolveContractAsync(args);
        if (client == null && contract != null)
        {
            client = await _db.Clients.Include(c => c.Contracts).Include(c => c.Payments).FirstOrDefaultAsync(c => c.Id == contract.ClientId);
        }
        else if (client != null)
        {
            client = await _db.Clients.Include(c => c.Contracts).Include(c => c.Payments).FirstOrDefaultAsync(c => c.Id == client.Id) ?? client;
        }

        string msgText;
        string phone = client?.Phone ?? string.Empty;

        switch (kind)
        {
            case "contract_summary":
            {
                contract ??= client?.Contracts?.OrderByDescending(c => c.CreatedAt).FirstOrDefault();
                if (contract == null) return Fail("لم أجد عقداً لتجهيز رسالة الملخص له.");
                var allClients = client != null ? new List<Client> { client } : [];
                var allCtrs = new List<Contract> { contract };
                var allPays = await _db.PaymentRecords.AsNoTracking().Where(p => p.ClientId == contract.ClientId && p.IsConfirmed && p.Amount > 0m).ToListAsync();
                var remaining = FinancialLedgerService.Compute(allClients, allCtrs, allPays).GetContract(contract.Id).RemainingBalance;
                var trackingUrl = !string.IsNullOrWhiteSpace(contract.TrackingToken)
                    ? $"https://vivid-pulsee.netlify.app/?track={Uri.EscapeDataString(contract.TrackingToken)}"
                    : null;
                msgText = WhatsAppService.GenerateContractSummaryWithTrackingMessage(_agencyInfo.AgencyName, client, contract, trackingUrl, remaining);
                break;
            }
            case "quote_proposal":
            {
                var pTitle = ZaidJsonHelper.GetStr(args, "project_title", "title");
                var amt = ZaidJsonHelper.GetDecimal(args, "amount", "total_amount");
                var days = ZaidJsonHelper.GetInt(args, 14, "validity_days");
                var cName = client?.FullName ?? ZaidJsonHelper.GetStr(args, "client_name");
                if (string.IsNullOrWhiteSpace(pTitle)) pTitle = "المشروع المقترح";
                msgText = WhatsAppService.GenerateQuoteProposalMessage(_agencyInfo.AgencyName, cName, pTitle, amt, days);
                break;
            }
            case "payment_receipt":
            {
                if (client == null) return Fail("يرجى تحديد العميل لتجهيز إيصال الدفعة.");
                var latestPay = await _db.PaymentRecords.AsNoTracking()
                    .Where(p => p.ClientId == client.Id && p.IsConfirmed)
                    .OrderByDescending(p => p.PaymentDate)
                    .FirstOrDefaultAsync();
                if (latestPay == null) return Fail($"لا توجد دفعة مؤكدة للعميل «{client.FullName}».");
                msgText = WhatsAppService.GeneratePaymentReceiptMessage(client, latestPay);
                break;
            }
            case "debt_reminder":
            {
                if (client == null) return Fail("يرجى تحديد العميل لتجهيز تذكير الذمة.");
                msgText = WhatsAppService.GenerateOverdueDebtReminderMessage(client);
                break;
            }
            case "check_due":
            case "check_bounced":
            {
                var chk = await ResolveCheckAsync(args);
                if (chk == null && client != null)
                {
                    chk = await _db.BankChecks.AsNoTracking()
                        .Where(c => c.ClientId == client.Id && c.Status != CheckStatus.Cleared)
                        .OrderBy(c => c.DueDate)
                        .FirstOrDefaultAsync();
                }
                if (chk == null) return Fail("لم أجد الشيك المطلوب لتجهيز تنبيه الواتساب.");
                client ??= await _db.Clients.AsNoTracking().FirstOrDefaultAsync(c => c.Id == chk.ClientId);
                phone = client?.Phone ?? phone;
                msgText = kind == "check_bounced"
                    ? WhatsAppService.GenerateCheckBouncedAlertMessage(client!, chk)
                    : WhatsAppService.GenerateCheckDueReminderMessage(client!, chk);
                break;
            }
            case "custom":
            {
                var custom = ZaidJsonHelper.GetStr(args, "custom_message", "message");
                if (string.IsNullOrWhiteSpace(custom)) return Fail("يرجى تمرير نص الرسالة في custom_message.");
                msgText = custom;
                break;
            }
            default:
                return Fail($"نوع رسالة واتساب غير معروف: {kind}. استخدم contract_summary, quote_proposal, payment_receipt, debt_reminder, check_due, check_bounced, أو custom.");
        }

        var url = WhatsAppService.CreateWhatsAppUrl(phone, msgText);
        var label = string.IsNullOrWhiteSpace(client?.FullName) ? "فتح محادثة واتساب" : $"إرسال عبر واتساب إلى {client.FullName}";
        return Ok($"تم تجهيز رسالة واتساب جاهزة للنقر لـ {(client?.FullName ?? "العميل")}.",
            payload: new
            {
                kind,
                client_name = client?.FullName ?? "",
                phone,
                message_text = msgText,
                whatsapp_url = url,
                markdown_link = $"[{label}]({url})"
            });
    }

    private static void ApplyIfNotEmpty(string value, Action<string> setter)
    {
        if (!string.IsNullOrWhiteSpace(value)) setter(value);
    }

    private static ZaidToolExecutionResult Ok(string message, ZaidVisualStep? visualStep = null, object? payload = null) =>
        new(Executed: true, RequiresConfirmation: false, Message: message, VisualStep: visualStep, Payload: payload);

    private static ZaidToolExecutionResult Fail(string error) =>
        new(Executed: false, RequiresConfirmation: false, Message: error, Error: error);
}
