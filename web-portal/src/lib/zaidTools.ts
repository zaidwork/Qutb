import {
  revertCheckStatusSupabase,
  settleCheckToPaymentSupabase,
  updateCheckDetailsSupabase,
} from '../components/AdminOperationsSection';
import {
  allocateClientPaymentsToContracts,
  billingCycleLabel,
  calculateAgencyFinancialSummary,
  calculateClientFinancials,
  calculateContractProfitability,
  calculateExpenseSummary,
  computeTeamWorkload,
  contractStatusLabel,
  formatIls,
  generateSecureTrackingToken,
  generateStrongPortalPassword,
  normalizeCustomPortalEmail,
  parseCustomFields,
  parseCustomRoles,
  parseMemberCustomRoleMap,
  parsePositiveMoney,
  roundMoney,
  safeDateSlice,
  sanitizeHexColor,
  suggestPortalEmail,
  taskStatusLabel,
} from './portalLogic';
import { invokeAdminManageUsers, invokeZaidAiProxy, supabase } from './supabase';
import {
  buildStoredImagePreviewsJson,
  buildThreadTitleFromContent,
  buildZaidLiveSnapshot,
  buildZaidSystemPrompt,
  extractLearnableFacts,
  fuzzyFindBestMatch,
  isSensitiveZaidToolInvocation,
  isUntrustedSourceZaidWriteInvocation,
  nextZaidAckPhrase,
  normalizeArabic,
  parseFlexibleNumber,
  rankRelevantMemories,
  sanitizeExtensionKey,
  stripReasoningTags,
  stripToolMarkupForDisplay,
  tryExtractInlineToolCalls,
  ZAID_MOBILE_TOOL_DEFINITIONS,
} from './zaidEngine';
import type {
  AdvanceRequestRow,
  AgencyCustomExtensionRow,
  BankCheckRow,
  ClientRow,
  CompanyExpenseRow,
  ContractRow,
  EntityCustomValueRow,
  LeadProposalRow,
  PaymentRecordRow,
  Profile,
  SubscriptionItemRow,
  TaskItemRow,
  TeamMemberRow,
  ZaidChatMessageRow,
  ZaidImageAttachment,
  ZaidMemoryCategory,
  ZaidMemoryRow,
  ZaidPendingAction,
  ZaidVerbosity,
} from '../types/portal';

const CANONICAL_PORTAL_URL = 'https://vivid-pulsee.netlify.app';

export interface ZaidToolContext {
  profile: Profile;
  clients: ClientRow[];
  members: TeamMemberRow[];
  contracts: ContractRow[];
  tasks: TaskItemRow[];
  payments: PaymentRecordRow[];
  checks: BankCheckRow[];
  expenses: CompanyExpenseRow[];
  subscriptions: SubscriptionItemRow[];
  advances: AdvanceRequestRow[];
  leads: LeadProposalRow[];
  profiles: Profile[];
  extensions: AgencyCustomExtensionRow[];
  customValues: EntityCustomValueRow[];
  memories: ZaidMemoryRow[];
  onReloadAll: () => Promise<void>;
  onReloadZaidState: () => Promise<void>;
  onNavigateTab: (tab: string) => void;
}

export interface ZaidToolResult {
  executed: boolean;
  requiresConfirmation?: boolean;
  message: string;
  error?: string;
  pendingAction?: ZaidPendingAction;
  extraPendingActions?: ZaidPendingAction[];
  payload?: Record<string, unknown>;
}

/**
 * يجلب نسخة حيّة فورية من جداول Supabase ويحدّث كائن السياق (ctx) في مكانه،
 * حتى لا يقرأ زيد بيانات قديمة (Stale React Snapshot) أثناء جولات التنفيذ المتعددة.
 */
export async function refreshToolContextFromSupabase(ctx: ZaidToolContext): Promise<void> {
  const results = await Promise.allSettled([
    supabase.from('clients').select('*').order('created_at', { ascending: false }),
    supabase.from('team_members').select('*').order('full_name', { ascending: true }),
    supabase.from('contracts').select('*').order('created_at', { ascending: false }),
    supabase.from('task_items').select('*').order('created_at', { ascending: false }),
    supabase.from('payment_records').select('*').order('payment_date', { ascending: false }),
    supabase.from('bank_checks').select('*').order('due_date', { ascending: true }),
    supabase.from('company_expenses').select('*').order('expense_date', { ascending: false }),
    supabase.from('subscription_items').select('*').order('next_renewal_date', { ascending: true }),
    supabase.from('advance_requests').select('*').order('created_at', { ascending: false }),
    supabase.from('lead_proposals').select('*').order('created_at', { ascending: false }),
    supabase.from('profiles').select('*').order('created_at', { ascending: false }),
    supabase.from('agency_custom_extensions').select('*').order('updated_at', { ascending: false }),
    supabase.from('entity_custom_values').select('*').order('updated_at', { ascending: false }),
    supabase
      .from('zaid_memories')
      .select('*')
      .order('importance', { ascending: false })
      .order('last_used_at', { ascending: false }),
  ]);

  const pick = <T,>(idx: number): T[] | null => {
    const r = results[idx];
    if (r && r.status === 'fulfilled' && !r.value.error && Array.isArray(r.value.data)) {
      return r.value.data as T[];
    }
    return null;
  };

  const nextClients = pick<ClientRow>(0);
  if (nextClients) ctx.clients = nextClients;
  const nextMembers = pick<TeamMemberRow>(1);
  if (nextMembers) ctx.members = nextMembers;
  const nextContracts = pick<ContractRow>(2);
  if (nextContracts) ctx.contracts = nextContracts;
  const nextTasks = pick<TaskItemRow>(3);
  if (nextTasks) ctx.tasks = nextTasks;
  const nextPayments = pick<PaymentRecordRow>(4);
  if (nextPayments) ctx.payments = nextPayments;
  const nextChecks = pick<BankCheckRow>(5);
  if (nextChecks) ctx.checks = nextChecks;
  const nextExpenses = pick<CompanyExpenseRow>(6);
  if (nextExpenses) ctx.expenses = nextExpenses;
  const nextSubs = pick<SubscriptionItemRow>(7);
  if (nextSubs) ctx.subscriptions = nextSubs;
  const nextAdvances = pick<AdvanceRequestRow>(8);
  if (nextAdvances) ctx.advances = nextAdvances;
  const nextLeads = pick<LeadProposalRow>(9);
  if (nextLeads) ctx.leads = nextLeads;
  const nextProfiles = pick<Profile>(10);
  if (nextProfiles) ctx.profiles = nextProfiles;
  const nextExts = pick<AgencyCustomExtensionRow>(11);
  if (nextExts) ctx.extensions = nextExts;
  const nextCustomVals = pick<EntityCustomValueRow>(12);
  if (nextCustomVals) ctx.customValues = nextCustomVals;
  const nextMemories = pick<ZaidMemoryRow>(13);
  if (nextMemories) ctx.memories = nextMemories;
}

async function syncAfterMutation(ctx: ZaidToolContext, zaidOnly = false): Promise<void> {
  try {
    await refreshToolContextFromSupabase(ctx);
  } catch { /* ignore transient refresh errors */ }
  try {
    const reloadFn = zaidOnly ? ctx.onReloadZaidState : ctx.onReloadAll;
    await reloadFn();
  } catch { /* ignore UI reload callback errors after committed DB mutation */ }
}

function getStr(args: Record<string, unknown>, ...keys: string[]): string {
  for (const k of keys) {
    const val = args[k];
    if (typeof val === 'string' && val.trim()) return val.trim();
    if (typeof val === 'number' || typeof val === 'boolean') return String(val);
  }
  return '';
}

function getBool(args: Record<string, unknown>, fallback: boolean, ...keys: string[]): boolean {
  for (const k of keys) {
    const val = args[k];
    if (typeof val === 'boolean') return val;
    if (typeof val === 'string') {
      const lower = val.trim().toLowerCase();
      if (['true', '1', 'yes', 'نعم', 'صح'].includes(lower)) return true;
      if (['false', '0', 'no', 'لا'].includes(lower)) return false;
    }
  }
  return fallback;
}

function getInt(args: Record<string, unknown>, fallback: number, ...keys: string[]): number {
  for (const k of keys) {
    if (args[k] !== undefined && args[k] !== null && args[k] !== '') {
      const n = Math.round(parseFlexibleNumber(args[k], NaN));
      if (Number.isFinite(n)) return n;
    }
  }
  return fallback;
}

function getNum(args: Record<string, unknown>, fallback: number, ...keys: string[]): number {
  for (const k of keys) {
    if (args[k] !== undefined && args[k] !== null && args[k] !== '') {
      const n = parseFlexibleNumber(args[k], NaN);
      if (Number.isFinite(n)) return n;
    }
  }
  return fallback;
}

function parseContractStatusNum(raw: string): number | null {
  const s = normalizeArabic(raw);
  if (!s) return null;
  if (s === '1' || s.includes('draft') || s.includes('مسود')) return 1;
  if (s === '2' || s.includes('active') || s.includes('نشط') || s.includes('ساري')) return 2;
  if (s === '3' || s.includes('complete') || s.includes('مكتمل') || s.includes('مسلم')) return 3;
  if (s === '4' || s.includes('cancel') || s.includes('ملغ')) return 4;
  return null;
}

function parseCheckStatusNum(raw: string): 1 | 2 | 3 | 4 | null {
  const s = normalizeArabic(raw);
  if (!s) return null;
  if (s === '1' || s.includes('vault') || s.includes('خزن') || s.includes('غير مستلم')) return 1;
  if (s === '2' || s.includes('deposit') || s.includes('مودع')) return 2;
  if (s === '3' || s.includes('clear') || s.includes('مصروف') || s.includes('محصل')) return 3;
  if (s === '4' || s.includes('bounce') || s.includes('مرتجع')) return 4;
  return null;
}

function parseTaskStatusNum(raw: string): number | null {
  const s = normalizeArabic(raw);
  if (!s) return null;
  if (s === '1' || s.includes('pending') || s.includes('قيد الانتظار') || s.includes('معلق')) return 1;
  if (s === '2' || s.includes('progress') || s.includes('جاري') || s.includes('قيد التنفيذ')) return 2;
  if (s === '3' || s.includes('review') || s.includes('مراجع')) return 3;
  if (s === '4' || s.includes('complete') || s.includes('منجز') || s.includes('مكتمل')) return 4;
  if (s === '5' || s.includes('block') || s.includes('متوقف')) return 5;
  return null;
}

function parseTaskPriorityNum(raw: string): number {
  const s = normalizeArabic(raw);
  if (s === '4' || s.includes('urgent') || s.includes('عاجل')) return 4;
  if (s === '3' || s.includes('high') || s.includes('عالي')) return 3;
  if (s === '1' || s.includes('low') || s.includes('منخفض')) return 1;
  return 2;
}

function parsePaymentMethodNum(raw: string): number {
  const s = normalizeArabic(raw);
  if (s === '1' || s.includes('cash') || s.includes('نقد')) return 1;
  if (s === '2' || s.includes('bank') || s.includes('تحويل')) return 2;
  if (s === '3' || s.includes('bit') || s.includes('بيت')) return 3;
  if (s === '4' || s.includes('check') || s.includes('شيك')) return 4;
  if (s === '5' || s.includes('card') || s.includes('بطاق')) return 5;
  return 2;
}

function parseExpenseCategoryNum(raw: string): number {
  const s = normalizeArabic(raw);
  if (s === '1' || s.includes('salary') || s.includes('advance') || s.includes('راتب') || s.includes('سلف')) return 1;
  if (s === '2' || s.includes('soft') || s.includes('sub') || s.includes('اشتراك') || s.includes('برمج')) return 2;
  if (s === '3' || s.includes('office') || s.includes('equip') || s.includes('مكتب') || s.includes('معدات')) return 3;
  if (s === '4' || s.includes('market') || s.includes('تسويق') || s.includes('اعلان')) return 4;
  return 5;
}

function parseRoleTypeNum(raw: string): number {
  const s = normalizeArabic(raw);
  if (s === '1' || s.includes('admin') || s.includes('مدير عام')) return 1;
  if (s === '3' || s.includes('design') || s.includes('مصمم')) return 3;
  if (s === '4' || s.includes('video') || s.includes('مونتاج') || s.includes('فيديو')) return 4;
  if (s === '5' || s.includes('manager') || s.includes('مشرف') || s.includes('مدير مشاريع')) return 5;
  return 2;
}

function resolveClient(args: Record<string, unknown>, ctx: ZaidToolContext): ClientRow | undefined {
  const id = getStr(args, 'client_id', 'id');
  if (id) {
    const direct = ctx.clients.find((c) => c.id === id);
    if (direct) return direct;
  }
  const q = getStr(args, 'client_name', 'query', 'full_name');
  return fuzzyFindBestMatch(q, ctx.clients, (c) => c.full_name, (c) => c.company_name);
}

function resolveContract(args: Record<string, unknown>, ctx: ZaidToolContext): ContractRow | undefined {
  const id = getStr(args, 'contract_id', 'id');
  if (id) {
    const direct = ctx.contracts.find((c) => c.id === id);
    if (direct) return direct;
  }
  const q = getStr(args, 'contract_title', 'contract_number', 'query', 'title');
  return fuzzyFindBestMatch(q, ctx.contracts, (c) => c.title, (c) => c.contract_number);
}

function resolveTask(args: Record<string, unknown>, ctx: ZaidToolContext): TaskItemRow | undefined {
  const id = getStr(args, 'task_id', 'id');
  if (id) {
    const direct = ctx.tasks.find((t) => t.id === id);
    if (direct) return direct;
  }
  const q = getStr(args, 'task_title', 'query', 'title');
  return fuzzyFindBestMatch(q, ctx.tasks, (t) => t.title, (t) => t.description);
}

function resolveCheck(args: Record<string, unknown>, ctx: ZaidToolContext): BankCheckRow | undefined {
  const id = getStr(args, 'check_id', 'id');
  if (id) {
    const direct = ctx.checks.find((c) => c.id === id);
    if (direct) return direct;
  }
  const num = getStr(args, 'check_number', 'query');
  if (num) {
    const exact = ctx.checks.find((c) => c.check_number.toLowerCase() === num.toLowerCase());
    if (exact) return exact;
  }
  return fuzzyFindBestMatch(num, ctx.checks, (c) => c.check_number, (c) => `${c.drawer_name} ${c.bank_name}`);
}

function resolveMember(args: Record<string, unknown>, ctx: ZaidToolContext): TeamMemberRow | undefined {
  const id = getStr(args, 'member_id', 'team_member_id', 'id');
  if (id) {
    const direct = ctx.members.find((m) => m.id === id);
    if (direct) return direct;
  }
  const q = getStr(args, 'member_name', 'assigned_to', 'team_member_name', 'query', 'full_name', 'username');
  return fuzzyFindBestMatch(q, ctx.members, (m) => m.full_name, (m) => m.username);
}

export async function upsertZaidMemoryRow(
  category: ZaidMemoryCategory,
  key: string,
  content: string,
  importance = 3,
  existingMemories?: readonly ZaidMemoryRow[]
): Promise<{ ok: boolean; row?: ZaidMemoryRow; error?: string }> {
  const cleanKey = key.trim();
  const cleanContent = content.trim();
  if (!cleanKey || !cleanContent) {
    return { ok: false, error: 'المفتاح والمحتوى مطلوبان لحفظ الذاكرة.' };
  }

  const boundedImp = Math.max(1, Math.min(5, Math.round(importance)));
  const nowIso = new Date().toISOString();

  let match = existingMemories?.find((m) => m.key.toLowerCase() === cleanKey.toLowerCase());
  if (!match) {
    const { data: found } = await supabase
      .from('zaid_memories')
      .select('*')
      .ilike('key', cleanKey)
      .limit(1)
      .maybeSingle();
    if (found && String(found.key ?? '').toLowerCase() === cleanKey.toLowerCase()) {
      match = found as ZaidMemoryRow;
    }
  }

  if (match) {
    const { data, error } = await supabase
      .from('zaid_memories')
      .update({
        category,
        content: cleanContent,
        importance: Math.max(match.importance, boundedImp),
        usage_count: (match.usage_count || 1) + 1,
        last_used_at: nowIso,
      })
      .eq('id', match.id)
      .select()
      .single();
    if (error) return { ok: false, error: error.message };
    return { ok: true, row: data as ZaidMemoryRow };
  }

  const { data, error } = await supabase
    .from('zaid_memories')
    .insert({
      id: crypto.randomUUID(),
      category,
      key: cleanKey,
      content: cleanContent,
      importance: boundedImp,
      usage_count: 1,
      created_at: nowIso,
      last_used_at: nowIso,
    })
    .select()
    .single();
  if (error) return { ok: false, error: error.message };
  return { ok: true, row: data as ZaidMemoryRow };
}

function buildPendingActionCard(
  toolName: string,
  args: Record<string, unknown>,
  ctx: ZaidToolContext,
  fromUntrustedSource = false
): ZaidPendingAction {
  const fn = toolName.toLowerCase();
  const action = getStr(args, 'action').toLowerCase();
  let titleArabic = 'تأكيد عملية حساسة';
  let summaryArabic = `سيتم تنفيذ الأداة ${toolName} بالمعطيات المحددة.`;
  let dangerLevel: 'warning' | 'danger' = 'warning';

  if (fn === 'delete_record' || action === 'delete' || fn.startsWith('delete_')) {
    dangerLevel = 'danger';
    const ent = getStr(args, 'entity_type') || fn.replace('delete_', '');
    const q = getStr(args, 'query', 'check_number', 'contract_title', 'client_name', 'member_name', 'service_name', 'id');
    titleArabic = `تأكيد حذف (${ent})`;
    summaryArabic = `سيتم حذف السجل [${q || 'المحدد'}] نهائياً بعد موافقتك.`;
  } else if (fn === 'manage_check' && action === 'add' && fromUntrustedSource) {
    const num = getStr(args, 'check_number') || 'جديد';
    const amt = parseFlexibleNumber(args.amount, 0);
    titleArabic = `تأكيد قيد شيك مستخرج من صورة (#${num})`;
    summaryArabic = `قيد الشيك${amt > 0 ? ` بمبلغ ${formatIls(amt)}` : ''} بعد مراجعتك (درع حماية المرفقات).`;
  } else if (fn === 'manage_check') {
    const chk = resolveCheck(args, ctx);
    const num = chk?.check_number || getStr(args, 'check_number') || 'المحدد';
    const amt = chk ? formatIls(chk.amount) : '';
    if (action === 'clear' || getStr(args, 'status').toLowerCase() === 'cleared') {
      titleArabic = `تأكيد تحصيل الشيك #${num}`;
      summaryArabic = `تحصيل الشيك ${amt} وقيد دفعة مالية مؤكدة ذرّياً لصالح العميل.`;
    } else if (action === 'bounce' || getStr(args, 'status').toLowerCase() === 'bounced') {
      dangerLevel = 'danger';
      titleArabic = `تأكيد تسجيل ارتجاع الشيك #${num}`;
      summaryArabic = `تحديث حالة الشيك ${amt} إلى مرتجع وعكس أي دفعة مرتبطة به.`;
    } else {
      titleArabic = `تأكيد تعديل حالة الشيك #${num}`;
      summaryArabic = `تغيير حالة الشيك ${amt} وعكس القيود المؤكدة المرتبطة به ذرّياً إن وُجدت.`;
    }
  } else if (fn === 'manage_contract') {
    const ctr = resolveContract(args, ctx);
    dangerLevel = 'danger';
    titleArabic = `تأكيد تغيير حالة العقد (${ctr?.title || getStr(args, 'contract_title') || 'المحدد'})`;
    summaryArabic = `تحويل حالة العقد إلى (${getStr(args, 'status')}).`;
  } else if (fn === 'manage_cloud_portal') {
    const targetEmail = getStr(args, 'email', 'target_user_id');
    if (action === 'provision_account') {
      titleArabic = 'تأكيد إنشاء حساب بوابة سحابي';
      summaryArabic = `إنشاء حساب دخول (${getStr(args, 'role') || 'client'}) للبريد: ${targetEmail}`;
    } else if (action === 'reset_password') {
      dangerLevel = 'danger';
      titleArabic = 'تأكيد إعادة تعيين كلمة مرور البوابة';
      summaryArabic = `تغيير كلمة المرور لحساب ${targetEmail || 'المستخدم المحدد'}.`;
    } else if (action === 'review_advance') {
      titleArabic = getBool(args, false, 'approve') ? 'تأكيد اعتماد صرف سلفة' : 'تأكيد رفض طلب سلفة';
      summaryArabic = `مراجعة طلب السلفة (${getStr(args, 'advance_id') || 'المحدد'}) وتسجيل المصروف عند الموافقة.`;
    } else if (action === 'send_chat_message') {
      titleArabic = 'تأكيد إرسال رسالة في دردشة البوابة';
      summaryArabic = `إرسال الرسالة: «${getStr(args, 'message').slice(0, 80)}»`;
    } else {
      titleArabic = `تأكيد إدارة البوابة (${action})`;
      summaryArabic = `تنفيذ إجراء (${action}) على حساب البوابة ${targetEmail}.`;
    }
  } else if (fn === 'manage_team_member') {
    const m = resolveMember(args, ctx);
    dangerLevel = 'danger';
    titleArabic = 'تأكيد تعديل صلاحيات أو حالة عضو فريق';
    summaryArabic = `تطبيق إجراء (${action}) على العضو (${m?.full_name || getStr(args, 'full_name', 'member_name')}).`;
  } else if (fn === 'evolve_system') {
    dangerLevel = 'danger';
    titleArabic = 'تأكيد حذف تطوير مخصص';
    summaryArabic = `حذف الإضافة (${getStr(args, 'key', 'extension_id', 'title')}).`;
  } else if (fromUntrustedSource) {
    const amt = parseFlexibleNumber(args.amount ?? args.total_amount ?? args.cost ?? args.total_price, 0);
    const label = getStr(args, 'client_name', 'title', 'service_name', 'key', 'name');
    const amtStr = amt > 0 ? ` بمبلغ ${formatIls(amt)}` : '';
    const lblStr = label ? ` (${label})` : '';
    if (fn === 'manage_payment' || fn === 'add_payment' || fn === 'record_payment') {
      titleArabic = `تأكيد تسجيل دفعة مستخرجة من صورة${lblStr}`;
      summaryArabic = `قيد دفعة مالية${amtStr}${lblStr} بعد مراجعتك (درع حماية المرفقات).`;
    } else if (fn === 'manage_expense' || fn === 'add_expense') {
      titleArabic = `تأكيد تسجيل مصروف مستخرج من صورة${lblStr}`;
      summaryArabic = `قيد مصروف${amtStr}${lblStr} بعد موافقتك الصريحة.`;
    } else if (fn === 'save_memory' || fn === 'manage_memory') {
      titleArabic = `تأكيد حفظ/تعديل ذاكرة من مرفق${lblStr}`;
      summaryArabic = `حفظ المعلومة في الذاكرة الدائمة${lblStr} بعد موافقتك فقط.`;
    } else {
      titleArabic = `تأكيد إجراء مستخرج من مرفق (${fn})`;
      summaryArabic = `تنفيذ (${fn}/${action || 'write'})${amtStr}${lblStr} بعد المراجعة الأمنية.`;
    }
  }

  return {
    actionId: crypto.randomUUID().slice(0, 10),
    toolName,
    titleArabic,
    summaryArabic,
    dangerLevel,
    argumentsJson: JSON.stringify(args),
    status: 'pending',
  };
}

export async function executeZaidToolCall(
  toolName: string,
  args: Record<string, unknown>,
  ctx: ZaidToolContext,
  confirmed = false,
  fromUntrustedSource = false
): Promise<ZaidToolResult> {
  // Fail-closed strict Admin authorization guard
  if (!ctx.profile || ctx.profile.role !== 'admin' || !ctx.profile.is_active) {
    return {
      executed: false,
      message: 'مرفوض أمنياً: المساعد التنفيذي زيد مخصص للمدير العام النشط فقط.',
      error: 'Admin access required',
    };
  }

  const fn = String(toolName ?? '').trim();
  const action = getStr(args, 'action').toLowerCase();

  if (!confirmed && isSensitiveZaidToolInvocation(fn, args)) {
    const pendingAction = buildPendingActionCard(fn, args, ctx, false);
    return {
      executed: false,
      requiresConfirmation: true,
      message: `بانتظار تأكيدك: ${pendingAction.titleArabic}`,
      pendingAction,
    };
  }
  if (!confirmed && fromUntrustedSource && isUntrustedSourceZaidWriteInvocation(fn, args)) {
    const pendingAction = buildPendingActionCard(fn, args, ctx, true);
    return {
      executed: false,
      requiresConfirmation: true,
      message: `بانتظار تأكيدك: ${pendingAction.titleArabic}`,
      pendingAction,
    };
  }

  const nowIso = new Date().toISOString();

  switch (fn) {
    case 'get_agency_overview': {
      const fin = calculateAgencyFinancialSummary(ctx.clients, ctx.contracts, ctx.payments);
      const exp = calculateExpenseSummary(ctx.expenses, ctx.subscriptions);
      const overdue = ctx.tasks.filter((t) => t.status !== 4 && safeDateSlice(t.deadline, '9999-99-99') < nowIso.slice(0, 10)).length;
      const pendingChecks = ctx.checks.filter((c) => c.status === 1 || c.status === 2);
      const pendingChecksSum = roundMoney(pendingChecks.reduce((s, c) => s + c.amount, 0));
      return {
        executed: true,
        message: 'تم جلب ملخص الوكالة الحي من السحابة.',
        payload: {
          clients_count: ctx.clients.length,
          active_contracts: ctx.contracts.filter((c) => c.status === 2).length,
          total_agreed: fin.totalAgreed,
          total_collected: fin.totalPaid,
          outstanding_debt: fin.totalOutstandingDebt,
          advance_credit: fin.totalAdvanceCredit,
          open_tasks: ctx.tasks.filter((t) => t.status !== 4).length,
          overdue_tasks: overdue,
          pending_checks_count: pendingChecks.length,
          pending_checks_value: pendingChecksSum,
          total_expenses: exp.totalExpenses,
          monthly_subscriptions_run_rate: exp.monthlySubscriptions,
          pending_advances: ctx.advances.filter((a) => a.status === 'pending').length,
        },
      };
    }

    case 'inspect_system_blueprint': {
      const roles = parseCustomRoles(ctx.extensions);
      const fields = parseCustomFields(ctx.extensions);
      return {
        executed: true,
        message: 'تم فحص بنية المنظومة السحابية والتطويرات الحية.',
        payload: {
          platform: 'Mobile PWA + Desktop Hybrid (.NET 10 / React 19 / Supabase Postgres 17)',
          canonical_url: CANONICAL_PORTAL_URL,
          memories_count: ctx.memories.length,
          custom_roles: roles,
          custom_fields: fields,
          total_extensions: ctx.extensions.length,
          tools_available: ZAID_MOBILE_TOOL_DEFINITIONS.length,
        },
      };
    }

    case 'get_business_intelligence': {
      const fin = calculateAgencyFinancialSummary(ctx.clients, ctx.contracts, ctx.payments);
      const exp = calculateExpenseSummary(ctx.expenses, ctx.subscriptions);
      const alloc = allocateClientPaymentsToContracts(ctx.contracts, ctx.payments);
      const payroll = roundMoney(ctx.members.filter((m) => m.is_active).reduce((s, m) => s + (m.monthly_rate_or_salary || 0), 0));
      const memberRateMap = new Map(
        ctx.members.map((m) => [m.id, m.monthly_rate_or_salary > 0 ? m.monthly_rate_or_salary / 160 : 50])
      );
      const profitList = ctx.contracts
        .filter((c) => c.status !== 4)
        .slice(0, 10)
        .map((c) => {
          const p = calculateContractProfitability(
            c.total_amount,
            ctx.tasks
              .filter((t) => t.contract_id === c.id)
              .map((t) => ({
                actual_hours_spent: t.actual_hours_spent,
                hourly_rate: memberRateMap.get(t.assigned_to_user_id),
                is_timer_running: t.is_timer_running,
                timer_started_at: t.timer_started_at,
              })),
            c.status
          );
          const paidAmt = alloc.get(c.id)?.effectivePaid ?? 0;
          return { title: c.title, total: c.total_amount, paid: paidAmt, labor_cost: p.laborCost, net: p.netProfit, margin_pct: p.marginPct };
        });
      const debtors = ctx.clients
        .map((cl) => {
          const cf = calculateClientFinancials(
            ctx.contracts.filter((c) => c.client_id === cl.id),
            ctx.payments.filter((p) => p.client_id === cl.id)
          );
          return { clientId: cl.id, fullName: cl.full_name, ...cf };
        })
        .filter((c) => c.remainingBalance > 0)
        .sort((a, b) => b.remainingBalance - a.remainingBalance)
        .slice(0, 8);
      return {
        executed: true,
        message: 'تم إعداد تقرير ذكاء الأعمال والربحية وأولويات التحصيل.',
        payload: {
          net_month_estimate: roundMoney(fin.totalPaid - exp.totalExpenses - payroll - exp.monthlySubscriptions),
          monthly_burn_rate: roundMoney(payroll + exp.monthlySubscriptions + exp.totalExpenses),
          collections_priority: debtors,
          contract_profitability: profitList,
          workload: computeTeamWorkload(ctx.members, ctx.tasks),
        },
      };
    }

    case 'run_dynamic_analytics': {
      const type = getStr(args, 'analysis_type').toLowerCase();
      const customRoles = parseCustomRoles(ctx.extensions);
      const roleMap = parseMemberCustomRoleMap(ctx.extensions);
      if (type === 'role_profitability') {
        const grouped: Record<string, { role: string; members: number; payroll: number }> = {};
        for (const m of ctx.members.filter((x) => x.is_active)) {
          const key = roleMap[m.id]?.title || m.custom_role_title || customRoles.find((r) => r.key === m.custom_role_key)?.titleAr || `Role ${m.role_type}`;
          grouped[key] ??= { role: key, members: 0, payroll: 0 };
          grouped[key].members += 1;
          grouped[key].payroll = roundMoney(grouped[key].payroll + (m.monthly_rate_or_salary || 0));
        }
        return { executed: true, message: 'تحليل تكلفة وحجم المناصب جاهز.', payload: { roles: Object.values(grouped) } };
      }
      const fin = calculateAgencyFinancialSummary(ctx.clients, ctx.contracts, ctx.payments);
      const upcomingChecks = roundMoney(
        ctx.checks.filter((c) => c.status === 1 || c.status === 2).reduce((s, c) => s + c.amount, 0)
      );
      return {
        executed: true,
        message: 'تم تشغيل التحليلات الحرة على البيانات الحية.',
        payload: {
          analysis_type: type || 'cashflow_forecast_90d',
          expected_collections: fin.totalOutstandingDebt,
          pending_checks_inflow: upcomingChecks,
          active_extensions: ctx.extensions.length,
        },
      };
    }

    case 'simulate_financial_scenario': {
      const months = Math.max(1, Math.min(24, getInt(args, 6, 'horizon_months')));
      const deltaRev = getNum(args, 0, 'delta_monthly_revenue');
      const deltaPay = getNum(args, 0, 'delta_monthly_payroll');
      const deltaExp = getNum(args, 0, 'delta_monthly_expenses');
      const oneTime = getNum(args, 0, 'one_time_cash_delta');
      const pricePct = getNum(args, 0, 'price_adjustment_percent');
      const exp = calculateExpenseSummary(ctx.expenses, ctx.subscriptions);
      const basePayroll = roundMoney(ctx.members.filter((m) => m.is_active).reduce((s, m) => s + (m.monthly_rate_or_salary || 0), 0));
      const monthlyActiveRevenue = roundMoney(
        ctx.contracts.filter((c) => c.status === 2 && c.is_retainer).reduce((s, c) => s + c.total_amount, 0)
      );
      const baseNetMonthly = roundMoney(monthlyActiveRevenue - basePayroll - exp.monthlySubscriptions);
      const adjustedRev = roundMoney(monthlyActiveRevenue * (1 + pricePct / 100) + deltaRev);
      const newNetMonthly = roundMoney(adjustedRev - (basePayroll + deltaPay) - (exp.monthlySubscriptions + deltaExp));
      const horizonImpact = roundMoney((newNetMonthly - baseNetMonthly) * months + oneTime);
      return {
        executed: true,
        message: `تمت محاكاة السيناريو المالي لمدة ${months} أشهر.`,
        payload: {
          label: getStr(args, 'label') || 'محاكاة مالية',
          months,
          baseline_monthly_retainer_net: baseNetMonthly,
          projected_monthly_net: newNetMonthly,
          cumulative_net_delta: horizonImpact,
        },
      };
    }

    case 'get_client_dossier': {
      const client = resolveClient(args, ctx);
      if (!client) return { executed: false, message: 'لم يتم العثور على العميل المطلوب.', error: 'Client not found' };
      const cContracts = ctx.contracts.filter((c) => c.client_id === client.id);
      const cPayments = ctx.payments.filter((p) => p.client_id === client.id);
      const fin = calculateClientFinancials(cContracts, cPayments);
      const cIds = new Set(cContracts.map((c) => c.id));
      const cTasks = ctx.tasks.filter((t) => t.contract_id && cIds.has(t.contract_id));
      const cChecks = ctx.checks.filter((c) => c.client_id === client.id);
      const portalUrl = cContracts[0]?.tracking_token
        ? `${CANONICAL_PORTAL_URL}/?track=${encodeURIComponent(cContracts[0].tracking_token)}`
        : CANONICAL_PORTAL_URL;
      return {
        executed: true,
        message: `تم تجهيز ملف العميل الشامل (${client.full_name}).`,
        payload: {
          client,
          financials: fin,
          contracts: cContracts,
          checks: cChecks,
          tasks: cTasks,
          portal_url: portalUrl,
        },
      };
    }

    case 'search_records': {
      const ent = getStr(args, 'entity_type').toLowerCase() || 'all';
      const q = getStr(args, 'query');
      const match = (s: string) => (!q ? true : normalizeArabic(s).includes(normalizeArabic(q)));
      const out: Record<string, unknown> = {};
      if (ent === 'all' || ent === 'clients') out.clients = ctx.clients.filter((c) => match(`${c.full_name} ${c.company_name} ${c.phone}`)).slice(0, 15);
      if (ent === 'all' || ent === 'contracts') out.contracts = ctx.contracts.filter((c) => match(`${c.contract_number} ${c.title}`)).slice(0, 15);
      if (ent === 'all' || ent === 'tasks') out.tasks = ctx.tasks.filter((t) => match(`${t.title} ${t.description}`)).slice(0, 15);
      if (ent === 'all' || ent === 'checks') out.checks = ctx.checks.filter((c) => match(`${c.check_number} ${c.bank_name} ${c.drawer_name}`)).slice(0, 15);
      if (ent === 'all' || ent === 'payments') out.payments = ctx.payments.filter((p) => match(`${p.reference_number} ${p.notes}`)).slice(0, 15);
      if (ent === 'all' || ent === 'expenses') out.expenses = ctx.expenses.filter((e) => match(`${e.title} ${e.notes}`)).slice(0, 15);
      if (ent === 'all' || ent === 'subscriptions') out.subscriptions = ctx.subscriptions.filter((s) => match(s.service_name)).slice(0, 15);
      if (ent === 'all' || ent === 'leads') out.leads = ctx.leads.filter((l) => match(`${l.full_name} ${l.project_title}`)).slice(0, 15);
      if (ent === 'all' || ent === 'team_members') out.team_members = ctx.members.filter((m) => match(`${m.full_name} ${m.username}`)).slice(0, 15);
      if (ent === 'all' || ent === 'advances') out.advances = ctx.advances.filter((a) => match(a.reason)).slice(0, 15);
      return { executed: true, message: 'تم البحث في سجلات النظام.', payload: out };
    }

    case 'save_memory': {
      const catRaw = getStr(args, 'category').toLowerCase();
      const validCats: ZaidMemoryCategory[] = ['preference', 'client_note', 'workflow', 'fact', 'correction'];
      const cat = validCats.includes(catRaw as ZaidMemoryCategory) ? (catRaw as ZaidMemoryCategory) : 'preference';
      const key = getStr(args, 'key') || `mem_${Date.now().toString(36)}`;
      const content = getStr(args, 'content');
      const imp = getInt(args, 3, 'importance');
      const res = await upsertZaidMemoryRow(cat, key, content, imp, ctx.memories);
      if (!res.ok) return { executed: false, message: res.error ?? 'تعذر حفظ الذاكرة.', error: res.error };
      await syncAfterMutation(ctx, true);
      return { executed: true, message: `تم حفظ القاعدة في الذاكرة الموحدة: ${key}`, payload: { memory: res.row } };
    }

    case 'recall_memory': {
      const q = getStr(args, 'query');
      const matches = q
        ? ctx.memories.filter(
            (m) =>
              normalizeArabic(m.key).includes(normalizeArabic(q)) ||
              normalizeArabic(m.content).includes(normalizeArabic(q))
          )
        : ctx.memories.slice(0, 20);
      return { executed: true, message: `تم استرجاع ${matches.length} ذكرى من الذاكرة الموحدة.`, payload: { memories: matches } };
    }

    case 'navigate_tab': {
      const rawTab = getStr(args, 'tab').toLowerCase();
      const map: Record<string, string> = {
        dashboard: 'overview',
        overview: 'overview',
        zaid: 'zaid',
        zaidai: 'zaid',
        contracts: 'projects',
        checks: 'projects',
        tasks: 'projects',
        projects: 'projects',
        clients: 'directory',
        directory: 'directory',
        finance: 'expenses',
        expenses: 'expenses',
        advances: 'advances',
        cloudadmin: 'accounts',
        accounts: 'accounts',
        chat: 'chat',
      };
      const target = map[rawTab] ?? 'overview';
      ctx.onNavigateTab(target);
      return { executed: true, message: `تم فتح تبويب (${target}) الآن.` };
    }

    case 'add_client': {
      const fullName = getStr(args, 'full_name');
      if (!fullName) return { executed: false, message: 'اسم العميل مطلوب.', error: 'Missing full_name' };
      const id = crypto.randomUUID();
      const companyName = getStr(args, 'company_name');
      const phone = getStr(args, 'phone');
      const email = getStr(args, 'email') || suggestPortalEmail(fullName, 'client');
      const address = getStr(args, 'address');
      const notes = getStr(args, 'notes');
      const { error } = await supabase.from('clients').insert({
        id,
        full_name: fullName,
        company_name: companyName,
        phone,
        email,
        address,
        notes,
        created_at: nowIso,
        updated_at: nowIso,
      });
      if (error) return { executed: false, message: error.message, error: error.message };
      await syncAfterMutation(ctx);
      return {
        executed: true,
        message: `تمت إضافة العميل (${fullName}) بنجاح.`,
        payload: { client_id: id, full_name: fullName, company_name: companyName, phone, email },
      };
    }

    case 'update_client': {
      const client = resolveClient(args, ctx);
      if (!client) return { executed: false, message: 'العميل غير موجود.', error: 'Client not found' };
      const patch = {
        full_name: getStr(args, 'full_name') || client.full_name,
        company_name: args.company_name !== undefined ? getStr(args, 'company_name') : client.company_name,
        phone: args.phone !== undefined ? getStr(args, 'phone') : client.phone,
        email: args.email !== undefined ? getStr(args, 'email') : client.email,
        address: args.address !== undefined ? getStr(args, 'address') : client.address,
        notes: args.notes !== undefined ? getStr(args, 'notes') : client.notes,
        updated_at: nowIso,
      };
      const { error } = await supabase.from('clients').update(patch).eq('id', client.id);
      if (error) return { executed: false, message: error.message, error: error.message };
      await syncAfterMutation(ctx);
      return {
        executed: true,
        message: `تم تحديث بيانات العميل (${patch.full_name}).`,
        payload: { client_id: client.id, full_name: patch.full_name, company_name: patch.company_name, phone: patch.phone, email: patch.email },
      };
    }

    case 'manage_team_member': {
      if (action === 'delete') {
        const m = resolveMember(args, ctx);
        if (!m) return { executed: false, message: 'عضو الفريق غير موجود.', error: 'Member not found' };
        if (m.username.toLowerCase() === 'admin') {
          return { executed: false, message: 'لا يمكن حذف حساب المدير العام الأساسي (admin) لحماية صلاحيات المنظومة.', error: 'Protected primary admin' };
        }
        const activeOtherAdmins = ctx.members.filter((x) => x.id !== m.id && x.role_type === 1 && x.is_active).length;
        if (m.role_type === 1 && (m.is_active || activeOtherAdmins === 0)) {
          return {
            executed: false,
            message: activeOtherAdmins === 0
              ? 'لا يمكن حذف حساب المدير العام الوحيد النشط في المنظومة.'
              : 'لا يمكن حذف حساب مدير عام نشط مباشرة؛ عطّله أو عدّل منصبه أولاً.',
            error: 'Protected active admin',
          };
        }

        const linkedTasks = ctx.tasks.filter((t) => t.assigned_to_user_id === m.id);
        let reassignedCount = 0;
        let reassignedToName = '';
        if (linkedTasks.length > 0) {
          const reassignId = getStr(args, 'reassign_to_id', 'reassign_to_user_id');
          const reassignName = getStr(args, 'reassign_to', 'reassign_to_name');
          const others = ctx.members.filter((x) => x.id !== m.id);
          const recipient =
            (reassignId && others.find((x) => x.id === reassignId)) ||
            (reassignName && fuzzyFindBestMatch(reassignName, others, (x) => x.full_name, (x) => x.username)) ||
            others.find((x) => x.is_active && x.username.toLowerCase() === 'admin') ||
            others.find((x) => x.is_active && x.role_type === 1) ||
            others.find((x) => x.is_active);
          if (!recipient) {
            return { executed: false, message: `لا يوجد عضو نشط آخر لنقل مهام (${m.full_name}) إليه قبل الحذف.`, error: 'No reassign target' };
          }
          const { error: moveErr } = await supabase
            .from('task_items')
            .update({ assigned_to_user_id: recipient.id, updated_at: nowIso })
            .eq('assigned_to_user_id', m.id);
          if (moveErr) return { executed: false, message: moveErr.message, error: moveErr.message };
          reassignedCount = linkedTasks.length;
          reassignedToName = recipient.full_name;
        }

        const { error } = await supabase.from('team_members').delete().eq('id', m.id);
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx);
        const moveNote = reassignedCount > 0 ? ` (تم نقل ${reassignedCount} مهمة تلقائياً إلى ${reassignedToName})` : '';
        return {
          executed: true,
          message: `تم حذف العضو (${m.full_name}) نهائياً${moveNote}.`,
          payload: { deleted_member_id: m.id, full_name: m.full_name, reassigned_tasks: reassignedCount, reassigned_to: reassignedToName },
        };
      }

      if (action === 'add') {
        const fullName = getStr(args, 'full_name');
        if (!fullName) return { executed: false, message: 'الاسم الكامل للعضو مطلوب.', error: 'Missing full_name' };
        const id = crypto.randomUUID();
        const roleRaw = getStr(args, 'role') || 'Developer';
        const roleNum = parseRoleTypeNum(roleRaw);
        const salary = Math.max(0, getNum(args, 0, 'monthly_salary', 'salary'));
        const username = getStr(args, 'username') || fullName.replace(/\s+/g, '.').toLowerCase().slice(0, 24);
        const phone = getStr(args, 'phone');
        const email = getStr(args, 'email') || suggestPortalEmail(username, 'team_member');
        const customTitle = getStr(args, 'custom_role_title');
        const isActive = getBool(args, true, 'is_active');
        const { error } = await supabase.from('team_members').insert({
          id,
          full_name: fullName,
          username,
          role_type: roleNum,
          custom_role_key: customTitle ? sanitizeExtensionKey(customTitle, 'role') : '',
          custom_role_title: customTitle,
          phone,
          email,
          monthly_rate_or_salary: salary,
          is_active: isActive,
          created_at: nowIso,
          updated_at: nowIso,
        });
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx);
        return {
          executed: true,
          message: `تمت إضافة عضو الفريق (${fullName}) براتب ${formatIls(salary)} بنجاح.`,
          payload: {
            member_id: id,
            full_name: fullName,
            role_type: roleNum,
            custom_role_title: customTitle,
            monthly_rate_or_salary: salary,
            phone,
            email,
            is_active: isActive,
          },
        };
      }

      const member = resolveMember(args, ctx);
      if (!member) return { executed: false, message: 'عضو الفريق غير موجود.', error: 'Member not found' };
      const nextActive = action === 'toggle_active' ? !member.is_active : getBool(args, member.is_active, 'is_active');
      const roleStr = getStr(args, 'role');
      const customTitle = getStr(args, 'custom_role_title');
      const hasSalaryArg = args.monthly_salary !== undefined || args.salary !== undefined;
      const nextSalary = hasSalaryArg
        ? Math.max(0, getNum(args, member.monthly_rate_or_salary, 'monthly_salary', 'salary'))
        : member.monthly_rate_or_salary;
      const patch = {
        full_name: getStr(args, 'full_name') || member.full_name,
        phone: args.phone !== undefined ? getStr(args, 'phone') : member.phone,
        email: args.email !== undefined ? getStr(args, 'email') : member.email,
        role_type: roleStr ? parseRoleTypeNum(roleStr) : member.role_type,
        custom_role_title: customTitle || member.custom_role_title || '',
        monthly_rate_or_salary: nextSalary,
        is_active: nextActive,
        updated_at: nowIso,
      };
      const { error } = await supabase.from('team_members').update(patch).eq('id', member.id);
      if (error) return { executed: false, message: error.message, error: error.message };
      await syncAfterMutation(ctx);
      return {
        executed: true,
        message: `تم تحديث بيانات العضو (${patch.full_name}) — الراتب: ${formatIls(patch.monthly_rate_or_salary)}.`,
        payload: {
          member_id: member.id,
          full_name: patch.full_name,
          role_type: patch.role_type,
          custom_role_title: patch.custom_role_title,
          monthly_rate_or_salary: patch.monthly_rate_or_salary,
          phone: patch.phone,
          email: patch.email,
          is_active: patch.is_active,
        },
      };
    }

    case 'manage_contract':
    case 'update_contract_status': {
      if (action === 'delete') {
        const ctr = resolveContract(args, ctx);
        if (!ctr) return { executed: false, message: 'العقد غير موجود.', error: 'Contract not found' };
        const { error } = await supabase.from('contracts').delete().eq('id', ctr.id);
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx);
        return { executed: true, message: `تم حذف العقد (${ctr.contract_number}).` };
      }

      if (action === 'add') {
        const client = resolveClient(args, ctx);
        const title = getStr(args, 'title', 'contract_title');
        const total = parsePositiveMoney(String(args.total_amount ?? ''));
        if (!client || !title || !total) {
          return { executed: false, message: 'لإضافة عقد يلزم: العميل، العنوان، ومبلغ أكبر من صفر.', error: 'Missing required fields' };
        }
        const id = crypto.randomUUID();
        const token = generateSecureTrackingToken();
        const contractNum = `CNT-${nowIso.slice(0, 10).replace(/-/g, '')}-${token.slice(0, 5).toUpperCase()}`;
        const days = Math.max(1, getInt(args, 30, 'delivery_days'));
        const deadlineIso = new Date(Date.now() + days * 86400000).toISOString();
        const isRetainer = getBool(args, false, 'is_retainer');
        const statusNum = parseContractStatusNum(getStr(args, 'status')) ?? 2;
        const { error } = await supabase.from('contracts').insert({
          id,
          contract_number: contractNum,
          title,
          client_id: client.id,
          total_amount: total,
          start_date: nowIso,
          delivery_deadline: deadlineIso,
          status: statusNum,
          project_scope: getStr(args, 'project_scope'),
          tracking_token: token,
          is_retainer: isRetainer,
          billing_day: 1,
          next_billing_date: isRetainer ? new Date(Date.now() + 30 * 86400000).toISOString() : null,
          created_at: nowIso,
          updated_at: nowIso,
        });
        if (error) return { executed: false, message: error.message, error: error.message };
        let createdTasks = 0;
        if (getBool(args, false, 'decompose_to_tasks') && ctx.members.some((m) => m.is_active)) {
          const assignee = ctx.members.find((m) => m.is_active)!;
          const { error: tErr } = await supabase.from('task_items').insert({
            id: crypto.randomUUID(),
            title: `تنفيذ وتسليم: ${title}`,
            description: getStr(args, 'project_scope') || title,
            contract_id: id,
            assigned_to_user_id: assignee.id,
            deadline: deadlineIso,
            estimated_hours: 8,
            actual_hours_spent: 0,
            progress_percentage: 0,
            status: 1,
            priority: 2,
            max_free_revisions: 3,
            current_revisions_count: 0,
            client_approved: false,
            created_at: nowIso,
            updated_at: nowIso,
          });
          if (!tErr) createdTasks = 1;
        }
        await syncAfterMutation(ctx);
        return {
          executed: true,
          message: `تم إنشاء العقد (${contractNum}: ${title}) للعميل ${client.full_name} بمبلغ ${formatIls(total)}${createdTasks ? ' وتوليد المهمة الأساسية.' : '.'}`,
          payload: { contract_id: id, contract_number: contractNum, title, client_id: client.id, total_amount: total, status: statusNum },
        };
      }

      const ctr = resolveContract(args, ctx);
      if (!ctr) return { executed: false, message: 'العقد غير موجود.', error: 'Contract not found' };

      if (action === 'decompose_to_tasks') {
        if (ctr.status === 4) return { executed: false, message: 'لا يمكن تفكيك عقد ملغى إلى مهام.', error: 'Cancelled contract' };
        const activeMem = ctx.members.find((m) => m.is_active);
        if (!activeMem) return { executed: false, message: 'لا يوجد أعضاء فريق نشطون لتعيين المهام.', error: 'No active members' };
        const { error: tErr } = await supabase.from('task_items').insert({
          id: crypto.randomUUID(),
          title: `مرحلة تنفيذ: ${ctr.title}`,
          description: ctr.project_scope || ctr.title,
          contract_id: ctr.id,
          assigned_to_user_id: activeMem.id,
          deadline: ctr.delivery_deadline,
          estimated_hours: 8,
          actual_hours_spent: 0,
          progress_percentage: 0,
          status: 1,
          priority: 2,
          max_free_revisions: 3,
          current_revisions_count: 0,
          client_approved: false,
          created_at: nowIso,
          updated_at: nowIso,
        });
        if (tErr) return { executed: false, message: tErr.message, error: tErr.message };
        await syncAfterMutation(ctx);
        return { executed: true, message: `تم توليد مهمة تنفيذ للعقد (${ctr.title}) وتعيينها لـ ${activeMem.full_name}.` };
      }

      const nextStatus = parseContractStatusNum(getStr(args, 'status')) ?? ctr.status;
      const nextAmt = args.total_amount !== undefined ? parsePositiveMoney(String(args.total_amount)) ?? ctr.total_amount : ctr.total_amount;
      const nextTitle = getStr(args, 'title') || ctr.title;
      const { error } = await supabase
        .from('contracts')
        .update({
          title: nextTitle,
          total_amount: nextAmt,
          status: nextStatus,
          project_scope: args.project_scope !== undefined ? getStr(args, 'project_scope') : ctr.project_scope,
          updated_at: nowIso,
        })
        .eq('id', ctr.id);
      if (error) return { executed: false, message: error.message, error: error.message };
      await syncAfterMutation(ctx);
      return {
        executed: true,
        message: `تم تحديث العقد (${ctr.contract_number}) إلى حالة (${contractStatusLabel(nextStatus)}) بمبلغ ${formatIls(nextAmt)}.`,
        payload: { contract_id: ctr.id, contract_number: ctr.contract_number, title: nextTitle, total_amount: nextAmt, status: nextStatus },
      };
    }

    case 'manage_lead': {
      const id = getStr(args, 'lead_id', 'id');
      const q = getStr(args, 'query', 'full_name', 'project_title');
      const lead = (id && ctx.leads.find((l) => l.id === id)) || fuzzyFindBestMatch(q, ctx.leads, (l) => l.full_name, (l) => l.project_title);

      if (action === 'delete') {
        if (!lead) return { executed: false, message: 'الفرصة غير موجودة.', error: 'Lead not found' };
        const { error } = await supabase.from('lead_proposals').delete().eq('id', lead.id);
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx);
        return { executed: true, message: `تم حذف الفرصة (${lead.project_title}).` };
      }

      if (action === 'add') {
        const fullName = getStr(args, 'full_name');
        const projectTitle = getStr(args, 'project_title');
        if (!fullName || !projectTitle) return { executed: false, message: 'الاسم وعنوان المشروع مطلوبان.', error: 'Missing fields' };
        const lid = crypto.randomUUID();
        const amt = Math.max(0, getNum(args, 0, 'proposed_amount'));
        const { error } = await supabase.from('lead_proposals').insert({
          id: lid,
          full_name: fullName,
          company_name: getStr(args, 'company_name'),
          phone: getStr(args, 'phone'),
          email: getStr(args, 'email'),
          project_title: projectTitle,
          proposed_amount: amt,
          scope: getStr(args, 'scope'),
          status: 'new',
          created_at: nowIso,
          updated_at: nowIso,
        });
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx);
        return { executed: true, message: `تمت إضافة عرض السعر (${projectTitle}) للعميل ${fullName}.`, payload: { lead_id: lid } };
      }

      if (!lead) return { executed: false, message: 'عرض السعر غير موجود.', error: 'Lead not found' };
      if (action === 'convert_to_contract') {
        if (lead.status === 'converted') return { executed: false, message: 'هذه الفرصة محولة إلى عقد مسبقاً.', error: 'Already converted' };
        let cl = ctx.clients.find((c) => normalizeArabic(c.full_name) === normalizeArabic(lead.full_name));
        let cid = cl?.id ?? '';
        if (!cl) {
          cid = crypto.randomUUID();
          const { error: clErr } = await supabase.from('clients').insert({
            id: cid,
            full_name: lead.full_name,
            company_name: lead.company_name,
            phone: lead.phone,
            email: lead.email || suggestPortalEmail(lead.full_name, 'client'),
            created_at: nowIso,
            updated_at: nowIso,
          });
          if (clErr) return { executed: false, message: clErr.message, error: clErr.message };
        }
        const ctrId = crypto.randomUUID();
        const token = generateSecureTrackingToken();
        const ctrNum = `CNT-${nowIso.slice(0, 10).replace(/-/g, '')}-${token.slice(0, 5).toUpperCase()}`;
        const { error: cErr } = await supabase.from('contracts').insert({
          id: ctrId,
          contract_number: ctrNum,
          title: lead.project_title,
          client_id: cid,
          total_amount: Math.max(1, lead.proposed_amount || 1000),
          start_date: nowIso,
          delivery_deadline: new Date(Date.now() + 30 * 86400000).toISOString(),
          status: 2,
          project_scope: lead.scope,
          tracking_token: token,
          created_at: nowIso,
          updated_at: nowIso,
        });
        if (cErr) return { executed: false, message: cErr.message, error: cErr.message };
        await supabase.from('lead_proposals').update({ status: 'converted', updated_at: nowIso }).eq('id', lead.id);
        await syncAfterMutation(ctx);
        return { executed: true, message: `تم تحويل عرض (${lead.project_title}) إلى عقد رسمي (${ctrNum}).`, payload: { client_id: cid, contract_id: ctrId } };
      }

      const { error } = await supabase
        .from('lead_proposals')
        .update({ status: getStr(args, 'status') || lead.status, updated_at: nowIso })
        .eq('id', lead.id);
      if (error) return { executed: false, message: error.message, error: error.message };
      await syncAfterMutation(ctx);
      return { executed: true, message: `تم تحديث عرض السعر (${lead.project_title}).` };
    }

    case 'manage_task': {
      if (action === 'delete') {
        const t = resolveTask(args, ctx);
        if (!t) return { executed: false, message: 'المهمة غير موجودة.', error: 'Task not found' };
        const { error } = await supabase.from('task_items').delete().eq('id', t.id);
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx);
        return { executed: true, message: `تم حذف المهمة (${t.title}).` };
      }

      if (action === 'add') {
        const title = getStr(args, 'title', 'task_title');
        const assignee = resolveMember(args, ctx) || ctx.members.find((m) => m.is_active);
        if (!title || !assignee) return { executed: false, message: 'عنوان المهمة وعضو فريق نشط مطلوبان.', error: 'Missing task title or assignee' };
        const ctr = resolveContract(args, ctx);
        const days = Math.max(1, getInt(args, 7, 'deadline_days'));
        const id = crypto.randomUUID();
        const { error } = await supabase.from('task_items').insert({
          id,
          title,
          description: getStr(args, 'description'),
          contract_id: ctr?.id ?? null,
          assigned_to_user_id: assignee.id,
          deadline: new Date(Date.now() + days * 86400000).toISOString(),
          estimated_hours: Math.max(0.5, getNum(args, 6, 'estimated_hours')),
          actual_hours_spent: 0,
          progress_percentage: 0,
          status: parseTaskStatusNum(getStr(args, 'status')) ?? 1,
          priority: parseTaskPriorityNum(getStr(args, 'priority')),
          deliverable_link_or_notes: getStr(args, 'deliverable_link'),
          max_free_revisions: 3,
          current_revisions_count: 0,
          client_approved: false,
          created_at: nowIso,
          updated_at: nowIso,
        });
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx);
        return { executed: true, message: `تمت إضافة المهمة (${title}) وتعيينها لـ ${assignee.full_name}.`, payload: { task_id: id } };
      }

      const task = resolveTask(args, ctx);
      if (!task) return { executed: false, message: 'المهمة غير موجودة.', error: 'Task not found' };

      if (action === 'start_timer' || action === 'stop_timer') {
        const { data, error } = await supabase.rpc('toggle_task_stopwatch_atomic', { p_task_id: task.id });
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx);
        const running = Boolean((data as { running?: boolean })?.running);
        return { executed: true, message: running ? `تم تشغيل مؤقت المهمة (${task.title}).` : `تم إيقاف مؤقت المهمة (${task.title}) وحفظ الساعات ذرّياً.` };
      }

      const nextStatus = parseTaskStatusNum(getStr(args, 'status')) ?? task.status;
      const nextPct =
        args.progress_percentage !== undefined
          ? Math.max(0, Math.min(100, getInt(args, task.progress_percentage, 'progress_percentage')))
          : nextStatus === 4
            ? 100
            : task.progress_percentage;
      const nextPriority = getStr(args, 'priority') ? parseTaskPriorityNum(getStr(args, 'priority')) : task.priority;

      let nextAssigneeId = task.assigned_to_user_id;
      let reassignNote = '';
      const assigneeHint = getStr(args, 'assigned_to_user_id', 'assigned_to', 'assignee', 'member_name', 'member_id');
      if (assigneeHint) {
        const newAssignee = resolveMember(
          {
            member_id: getStr(args, 'assigned_to_user_id', 'member_id'),
            assigned_to: getStr(args, 'assigned_to', 'assignee', 'member_name'),
          },
          ctx
        );
        if (!newAssignee) {
          return { executed: false, message: `لم أجد عضو الفريق (${assigneeHint}) لنقل المهمة إليه.`, error: 'Assignee not found' };
        }
        nextAssigneeId = newAssignee.id;
        reassignNote = ` • تم إسنادها إلى ${newAssignee.full_name}`;
      }

      const nextTitle = getStr(args, 'title') || task.title;
      const nextDesc = args.description !== undefined ? getStr(args, 'description') : task.description;
      const { error } = await supabase
        .from('task_items')
        .update({
          title: nextTitle,
          description: nextDesc,
          assigned_to_user_id: nextAssigneeId,
          priority: nextPriority,
          status: nextStatus,
          progress_percentage: nextPct,
          deliverable_link_or_notes: getStr(args, 'deliverable_link') || task.deliverable_link_or_notes,
          current_revisions_count: action === 'add_revision' ? task.current_revisions_count + 1 : task.current_revisions_count,
          updated_at: nowIso,
        })
        .eq('id', task.id);
      if (error) return { executed: false, message: error.message, error: error.message };
      await syncAfterMutation(ctx);
      return {
        executed: true,
        message: `تم تحديث المهمة (${nextTitle}) إلى (${taskStatusLabel(nextStatus)})${reassignNote}.`,
        payload: { task_id: task.id, title: nextTitle, assigned_to_user_id: nextAssigneeId, status: nextStatus, progress_percentage: nextPct },
      };
    }

    case 'manage_check': {
      if (action === 'add') {
        const client = resolveClient(args, ctx);
        const amt = parsePositiveMoney(String(args.amount ?? ''));
        const num = getStr(args, 'check_number');
        const bank = getStr(args, 'bank_name') || 'بنك فلسطين';
        if (!client || !amt || !num) {
          return { executed: false, message: 'لقيد شيك يلزم: العميل، رقم الشيك، ومبلغ أكبر من صفر.', error: 'Missing check fields' };
        }
        const ctr = resolveContract(args, ctx);
        const validCtrId = ctr && ctr.client_id === client.id && ctr.status !== 4 ? ctr.id : null;
        const days = Math.max(0, getInt(args, 14, 'due_days'));
        const dueDateIso = getStr(args, 'due_date') ? new Date(getStr(args, 'due_date')).toISOString() : new Date(Date.now() + days * 86400000).toISOString();
        const id = crypto.randomUUID();
        const { error } = await supabase.from('bank_checks').insert({
          id,
          check_number: num,
          bank_name: bank,
          branch_name: getStr(args, 'branch_name'),
          drawer_name: getStr(args, 'drawer_name') || client.full_name,
          amount: amt,
          issue_date: nowIso,
          due_date: dueDateIso,
          status: parseCheckStatusNum(getStr(args, 'status')) ?? 1,
          client_id: client.id,
          contract_id: validCtrId,
          notes: getStr(args, 'notes'),
          updated_at: nowIso,
        });
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx);
        return { executed: true, message: `تم قيد الشيك #${num} بمبلغ ${formatIls(amt)} للعميل ${client.full_name}.`, payload: { check_id: id } };
      }

      const chk = resolveCheck(args, ctx);
      if (!chk) return { executed: false, message: 'الشيك المطلوب غير موجود.', error: 'Check not found' };

      if (action === 'delete') {
        const linkedConfirmed = ctx.payments.some((p) => p.bank_check_id === chk.id && p.is_confirmed);
        if (linkedConfirmed) {
          return { executed: false, message: 'لا يمكن حذف شيك محصّل قبل إرجاعه وعكس الدفعة المرتبطة به.', error: 'Check has confirmed payment' };
        }
        const { error } = await supabase.from('bank_checks').delete().eq('id', chk.id);
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx);
        return { executed: true, message: `تم حذف الشيك #${chk.check_number}.` };
      }

      if (action === 'clear') {
        const res = await settleCheckToPaymentSupabase(chk, ctx.payments, ctx.contracts);
        if (res.ok) await syncAfterMutation(ctx);
        return { executed: res.ok, message: res.msg, error: res.ok ? undefined : res.msg };
      }

      if (action === 'deposit') {
        const res = await revertCheckStatusSupabase(chk, 2, ctx.payments);
        if (res.ok) await syncAfterMutation(ctx);
        return { executed: res.ok, message: res.msg, error: res.ok ? undefined : res.msg };
      }

      if (['bounce', 'revert', 'in_vault', 'return_to_vault', 'un_clear', 'set_status'].includes(action)) {
        const targetStatus: 1 | 2 | 3 | 4 =
          action === 'bounce'
            ? 4
            : action === 'in_vault' || action === 'return_to_vault'
              ? 1
              : parseCheckStatusNum(getStr(args, 'status')) ?? 1;
        if (targetStatus === 3) {
          const res = await settleCheckToPaymentSupabase(chk, ctx.payments, ctx.contracts);
          if (res.ok) await syncAfterMutation(ctx);
          return { executed: res.ok, message: res.msg, error: res.ok ? undefined : res.msg };
        }
        const res = await revertCheckStatusSupabase(chk, targetStatus as 1 | 2 | 4, ctx.payments, getStr(args, 'notes'));
        if (res.ok) await syncAfterMutation(ctx);
        return { executed: res.ok, message: res.msg, error: res.ok ? undefined : res.msg };
      }

      const nextStatus = parseCheckStatusNum(getStr(args, 'status')) ?? (chk.status as 1 | 2 | 3 | 4);
      const nextAmt = args.amount !== undefined ? parsePositiveMoney(String(args.amount)) ?? chk.amount : chk.amount;
      const res = await updateCheckDetailsSupabase(
        chk,
        {
          check_number: getStr(args, 'new_check_number') || chk.check_number,
          bank_name: getStr(args, 'bank_name') || chk.bank_name,
          branch_name: getStr(args, 'branch_name') || chk.branch_name,
          drawer_name: getStr(args, 'drawer_name') || chk.drawer_name,
          amount: nextAmt,
          due_date: getStr(args, 'due_date') || chk.due_date,
          status: nextStatus,
          contract_id: resolveContract(args, ctx)?.id ?? chk.contract_id,
          notes: getStr(args, 'notes') || chk.notes,
        },
        ctx.payments,
        ctx.contracts
      );
      if (res.ok) await syncAfterMutation(ctx);
      return { executed: res.ok, message: res.msg, error: res.ok ? undefined : res.msg };
    }

    case 'manage_payment': {
      const id = getStr(args, 'payment_id', 'id');
      if (action === 'delete') {
        const pay = (id && ctx.payments.find((p) => p.id === id)) || fuzzyFindBestMatch(getStr(args, 'query'), ctx.payments, (p) => p.reference_number, (p) => p.notes);
        if (!pay) return { executed: false, message: 'الدفعة غير موجودة.', error: 'Payment not found' };
        const { error } = await supabase.from('payment_records').delete().eq('id', pay.id);
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx);
        return { executed: true, message: `تم حذف الدفعة (${formatIls(pay.amount)}).` };
      }
      if (action === 'add') {
        const client = resolveClient(args, ctx);
        const amt = parsePositiveMoney(String(args.amount ?? ''));
        if (!client || !amt) return { executed: false, message: 'العميل والمبلغ أكبر من صفر مطلوبان.', error: 'Invalid payment' };
        const ctr = resolveContract(args, ctx);
        const validCtrId = ctr && ctr.client_id === client.id && ctr.status !== 4 ? ctr.id : null;
        const pid = crypto.randomUUID();
        const { error } = await supabase.from('payment_records').insert({
          id: pid,
          client_id: client.id,
          contract_id: validCtrId,
          amount: amt,
          payment_date: nowIso,
          method: parsePaymentMethodNum(getStr(args, 'method')),
          reference_number: getStr(args, 'reference_number') || `PAY-${Date.now().toString(36).toUpperCase()}`,
          notes: getStr(args, 'notes'),
          is_confirmed: true,
          updated_at: nowIso,
        });
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx);
        return { executed: true, message: `تم تسجيل سند قبض بمبلغ ${formatIls(amt)} للعميل ${client.full_name}.`, payload: { payment_id: pid } };
      }
      const pay = (id && ctx.payments.find((p) => p.id === id)) || fuzzyFindBestMatch(getStr(args, 'query'), ctx.payments, (p) => p.reference_number);
      if (!pay) return { executed: false, message: 'الدفعة غير موجودة.', error: 'Payment not found' };
      const amt = args.amount !== undefined ? parsePositiveMoney(String(args.amount)) ?? pay.amount : pay.amount;
      const { error } = await supabase
        .from('payment_records')
        .update({ amount: amt, notes: getStr(args, 'notes') || pay.notes, updated_at: nowIso })
        .eq('id', pay.id);
      if (error) return { executed: false, message: error.message, error: error.message };
      await syncAfterMutation(ctx);
      return { executed: true, message: `تم تحديث سند القبض (${formatIls(amt)}).` };
    }

    case 'manage_expense': {
      const id = getStr(args, 'expense_id', 'id');
      const exp = (id && ctx.expenses.find((e) => e.id === id)) || fuzzyFindBestMatch(getStr(args, 'query', 'title'), ctx.expenses, (e) => e.title);
      if (action === 'delete') {
        if (!exp) return { executed: false, message: 'المصروف غير موجود.', error: 'Expense not found' };
        const { error } = await supabase.from('company_expenses').delete().eq('id', exp.id);
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx);
        return { executed: true, message: `تم حذف المصروف (${exp.title}).` };
      }
      if (action === 'add') {
        const title = getStr(args, 'title');
        const amt = parsePositiveMoney(String(args.amount ?? ''));
        if (!title || !amt) return { executed: false, message: 'بيان المصروف ومبلغ أكبر من صفر مطلوبان.', error: 'Invalid expense' };
        const member = resolveMember(args, ctx);
        const eid = crypto.randomUUID();
        const { error } = await supabase.from('company_expenses').insert({
          id: eid,
          title,
          category: parseExpenseCategoryNum(getStr(args, 'category')),
          amount: amt,
          expense_date: nowIso,
          team_member_id: member?.id ?? null,
          notes: getStr(args, 'notes'),
          created_at: nowIso,
          updated_at: nowIso,
        });
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx);
        return { executed: true, message: `تم قيد المصروف (${title}) بمبلغ ${formatIls(amt)}.`, payload: { expense_id: eid } };
      }
      if (!exp) return { executed: false, message: 'المصروف غير موجود.', error: 'Expense not found' };
      const amt = args.amount !== undefined ? parsePositiveMoney(String(args.amount)) ?? exp.amount : exp.amount;
      const { error } = await supabase
        .from('company_expenses')
        .update({ title: getStr(args, 'title') || exp.title, amount: amt, notes: getStr(args, 'notes') || exp.notes, updated_at: nowIso })
        .eq('id', exp.id);
      if (error) return { executed: false, message: error.message, error: error.message };
      await syncAfterMutation(ctx);
      return { executed: true, message: `تم تحديث المصروف (${exp.title}).` };
    }

    case 'manage_subscription': {
      const id = getStr(args, 'subscription_id', 'id');
      const sub = (id && ctx.subscriptions.find((s) => s.id === id)) || fuzzyFindBestMatch(getStr(args, 'service_name', 'query'), ctx.subscriptions, (s) => s.service_name);
      if (action === 'delete') {
        if (!sub) return { executed: false, message: 'الاشتراك غير موجود.', error: 'Subscription not found' };
        const { error } = await supabase.from('subscription_items').delete().eq('id', sub.id);
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx);
        return { executed: true, message: `تم حذف الاشتراك (${sub.service_name}).` };
      }
      if (action === 'add') {
        const name = getStr(args, 'service_name');
        const cost = parsePositiveMoney(String(args.cost ?? ''));
        if (!name || !cost) return { executed: false, message: 'اسم الخدمة والتكلفة أكبر من صفر مطلوبان.', error: 'Invalid subscription' };
        const cycle = normalizeArabic(getStr(args, 'cycle')).includes('year') || normalizeArabic(getStr(args, 'cycle')).includes('سنو') ? 2 : 1;
        const days = Math.max(1, getInt(args, cycle === 2 ? 365 : 30, 'renewal_days'));
        const sid = crypto.randomUUID();
        const { error } = await supabase.from('subscription_items').insert({
          id: sid,
          service_name: name,
          cost,
          cycle,
          next_renewal_date: new Date(Date.now() + days * 86400000).toISOString(),
          payment_card_or_method: getStr(args, 'payment_method') || 'بطاقة الشركة',
          alert_days_before: 5,
          is_active: getBool(args, true, 'is_active'),
          notes: getStr(args, 'notes'),
          created_at: nowIso,
          updated_at: nowIso,
        });
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx);
        return { executed: true, message: `تمت إضافة اشتراك (${name}) بتكلفة ${formatIls(cost)} (${billingCycleLabel(cycle)}).`, payload: { subscription_id: sid } };
      }
      if (!sub) return { executed: false, message: 'الاشتراك غير موجود.', error: 'Subscription not found' };
      if (action === 'renew') {
        const nextMs = (sub.cycle === 2 ? 365 : 30) * 86400000;
        const { error } = await supabase
          .from('subscription_items')
          .update({ next_renewal_date: new Date(Date.now() + nextMs).toISOString(), updated_at: nowIso })
          .eq('id', sub.id);
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx);
        return { executed: true, message: `تم تجديد اشتراك (${sub.service_name}).` };
      }
      const nextActive = action === 'toggle_active' ? !sub.is_active : getBool(args, sub.is_active, 'is_active');
      const { error } = await supabase.from('subscription_items').update({ is_active: nextActive, updated_at: nowIso }).eq('id', sub.id);
      if (error) return { executed: false, message: error.message, error: error.message };
      await syncAfterMutation(ctx);
      return { executed: true, message: `تم تحديث اشتراك (${sub.service_name}).` };
    }

    case 'manage_cloud_portal': {
      if (action === 'list_profiles') {
        return { executed: true, message: 'تم جلب حسابات البوابة.', payload: { profiles: ctx.profiles } };
      }
      if (action === 'list_advances') {
        return { executed: true, message: 'تم جلب طلبات السلف.', payload: { advances: ctx.advances } };
      }
      if (action === 'list_chat_rooms') {
        const { data, error } = await supabase.from('chat_rooms').select('*').order('created_at', { ascending: false });
        if (error) return { executed: false, message: error.message, error: error.message };
        return { executed: true, message: 'تم جلب غرف الدردشة.', payload: { rooms: data ?? [] } };
      }
      if (action === 'review_advance') {
        const advId = getStr(args, 'advance_id') || ctx.advances.find((a) => a.status === 'pending')?.id;
        if (!advId) return { executed: false, message: 'لا يوجد طلب سلفة محدد أو معلق.', error: 'Advance not found' };
        const approve = getBool(args, true, 'approve');
        const { data, error } = await supabase.rpc('review_advance_request', {
          p_request_id: advId,
          p_approve: approve,
          p_admin_note: getStr(args, 'admin_note') || (approve ? 'تمت الموافقة عبر زيد AI' : 'تم الاعتذار حالياً'),
        });
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx);
        return { executed: true, message: (data as { message?: string })?.message || (approve ? 'تم اعتماد السلفة وقيدها كمصروف.' : 'تم رفض طلب السلفة.') };
      }
      if (action === 'provision_account') {
        const roleRaw = getStr(args, 'role') || 'client';
        const role = roleRaw === 'admin' || roleRaw === 'team_member' ? roleRaw : 'client';
        const entName = getStr(args, 'linked_entity_name', 'full_name');
        const matchedClient = role === 'client' ? fuzzyFindBestMatch(entName, ctx.clients, (c) => c.full_name) : undefined;
        const matchedMember = role === 'team_member' ? fuzzyFindBestMatch(entName, ctx.members, (m) => m.full_name) : undefined;
        const email = normalizeCustomPortalEmail(getStr(args, 'email') || suggestPortalEmail(entName || 'user', role), role);
        const password = getStr(args, 'password') || generateStrongPortalPassword(12);
        if (!email || password.length < 8) return { executed: false, message: 'البريد وكلمة مرور من 8+ أحرف مطلوبان.', error: 'Invalid credentials' };
        const res = await invokeAdminManageUsers({
          action: 'provision_user',
          email,
          password,
          full_name: getStr(args, 'full_name') || matchedClient?.full_name || matchedMember?.full_name || email,
          role,
          linked_entity_id: matchedClient?.id ?? matchedMember?.id ?? null,
          must_change_password: false,
        });
        if (res.ok) await syncAfterMutation(ctx);
        return { executed: res.ok, message: res.ok ? `تم إنشاء حساب البوابة (${email}).` : res.message ?? 'فشل إنشاء الحساب.', error: res.ok ? undefined : res.message };
      }
      if (action === 'toggle_account' || action === 'reset_password' || action === 'update_profile') {
        const q = getStr(args, 'target_user_id', 'email', 'full_name');
        const prof = ctx.profiles.find((p) => p.id === q || p.email.toLowerCase() === q.toLowerCase()) || fuzzyFindBestMatch(q, ctx.profiles, (p) => p.full_name, (p) => p.email);
        if (!prof) return { executed: false, message: 'لم يتم العثور على الحساب المطلوب.', error: 'Profile not found' };
        if (action === 'toggle_account') {
          const res = await invokeAdminManageUsers({
            action: 'toggle_active',
            target_user_id: prof.id,
            is_active: args.is_active !== undefined ? getBool(args, !prof.is_active, 'is_active') : !prof.is_active,
          });
          if (res.ok) await syncAfterMutation(ctx);
          return { executed: res.ok, message: res.message ?? 'تم تحديث حالة الحساب.' };
        }
        if (action === 'reset_password') {
          const newPwd = getStr(args, 'password') || generateStrongPortalPassword(12);
          if (newPwd.length < 8) return { executed: false, message: 'كلمة المرور يجب أن تكون 8 أحرف على الأقل.', error: 'Weak password' };
          const res = await invokeAdminManageUsers({ action: 'reset_password', target_user_id: prof.id, new_password: newPwd });
          return { executed: res.ok, message: res.ok ? `تم تحديث كلمة المرور لحساب ${prof.email}.` : res.message ?? 'فشل التحديث.' };
        }
        const res = await invokeAdminManageUsers({
          action: 'update_profile',
          target_user_id: prof.id,
          full_name: getStr(args, 'full_name') || prof.full_name,
          role: getStr(args, 'role') || prof.role,
        });
        if (res.ok) await syncAfterMutation(ctx);
        return { executed: res.ok, message: res.message ?? 'تم تحديث الحساب.' };
      }
      if (action === 'send_chat_message') {
        const roomId = getStr(args, 'room_id');
        const body = getStr(args, 'message');
        if (!roomId || !body) return { executed: false, message: 'معرف الغرفة ونص الرسالة مطلوبان.', error: 'Missing room or message' };
        const { error } = await supabase.from('chat_messages').insert({
          id: crypto.randomUUID(),
          room_id: roomId,
          sender_id: ctx.profile.id,
          sender_name: ctx.profile.full_name,
          sender_role: 'admin',
          body,
        });
        if (error) return { executed: false, message: error.message, error: error.message };
        return { executed: true, message: 'تم إرسال الرسالة إلى غرفة الدردشة.' };
      }
      if (action === 'create_chat_group') {
        const title = getStr(args, 'room_title');
        if (!title) return { executed: false, message: 'عنوان الجروب مطلوب.', error: 'Missing title' };
        const { data, error } = await supabase
          .from('chat_rooms')
          .insert({ room_type: 'team_group', title, created_by: ctx.profile.id })
          .select()
          .single();
        if (error || !data) return { executed: false, message: error?.message ?? 'تعذر إنشاء الجروب.' };
        await supabase.from('chat_room_members').insert({ room_id: data.id, user_id: ctx.profile.id });
        return { executed: true, message: `تم إنشاء جروب (${title}).`, payload: { room_id: data.id } };
      }
      return { executed: false, message: `أمر بوابة غير مدعوم: ${action}`, error: 'Unsupported action' };
    }

    case 'evolve_system': {
      if (action === 'list_evolutions' || action === 'list') {
        return { executed: true, message: `يوجد ${ctx.extensions.length} تطوير مسجّل.`, payload: { extensions: ctx.extensions } };
      }
      if (action === 'toggle_extension') {
        const id = getStr(args, 'extension_id');
        const ext = (id && ctx.extensions.find((e) => e.id === id)) || ctx.extensions.find((e) => e.key.toLowerCase() === getStr(args, 'key').toLowerCase());
        if (!ext) return { executed: false, message: 'الإضافة غير موجودة.', error: 'Extension not found' };
        const nextEnabled = args.is_enabled !== undefined ? getBool(args, !ext.is_enabled, 'is_enabled') : !ext.is_enabled;
        const { error } = await supabase.from('agency_custom_extensions').update({ is_enabled: nextEnabled, updated_at: nowIso }).eq('id', ext.id);
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx);
        return { executed: true, message: `تم ${nextEnabled ? 'تفعيل' : 'إيقاف'} التطوير (${ext.display_title}).` };
      }
      if (action === 'delete_extension') {
        const id = getStr(args, 'extension_id');
        const ext = (id && ctx.extensions.find((e) => e.id === id)) || ctx.extensions.find((e) => e.key.toLowerCase() === getStr(args, 'key').toLowerCase());
        if (!ext) return { executed: false, message: 'الإضافة غير موجودة.', error: 'Extension not found' };
        const { error } = await supabase.from('agency_custom_extensions').delete().eq('id', ext.id);
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx);
        return { executed: true, message: `تم حذف الإضافة (${ext.display_title}).` };
      }
      if (action === 'upsert_role') {
        const title = getStr(args, 'title');
        if (!title) return { executed: false, message: 'الاسم العربي للمنصب مطلوب.', error: 'Missing title' };
        const key = sanitizeExtensionKey(getStr(args, 'key') || title, 'role');
        const payload = {
          key,
          titleAr: title,
          titleEn: getStr(args, 'title_en') || key,
          colorHex: sanitizeHexColor(getStr(args, 'color_hex'), '#0F766E'),
          icon: getStr(args, 'icon') || '✦',
          defaultMonthlySalary: Math.max(0, getNum(args, 5000, 'default_salary')),
        };
        const existing = ctx.extensions.find((e) => e.extension_type === 'CustomRole' && e.key.toLowerCase() === key.toLowerCase());
        const { error } = await supabase.from('agency_custom_extensions').upsert(
          {
            id: existing?.id ?? crypto.randomUUID(),
            extension_type: 'CustomRole',
            key,
            display_title: title,
            payload_json: JSON.stringify(payload),
            is_enabled: true,
            updated_at: nowIso,
          },
          { onConflict: 'extension_type,key' }
        );
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx);
        return { executed: true, message: `تم تطوير منصب وظيفي حي جديد: ${title}.` };
      }
      if (action === 'upsert_field') {
        const title = getStr(args, 'title');
        if (!title) return { executed: false, message: 'عنوان الحقل مطلوب.', error: 'Missing title' };
        const key = sanitizeExtensionKey(getStr(args, 'key') || title, 'field');
        const ent = getStr(args, 'entity_type').toLowerCase() || 'client';
        const payload = {
          key,
          label: title,
          entityType: ent,
          fieldType: getStr(args, 'field_type') || 'text',
          showInCard: getBool(args, true, 'show_in_card'),
        };
        const existing = ctx.extensions.find((e) => e.extension_type === 'CustomField' && e.key.toLowerCase() === key.toLowerCase());
        const { error } = await supabase.from('agency_custom_extensions').upsert(
          {
            id: existing?.id ?? crypto.randomUUID(),
            extension_type: 'CustomField',
            key,
            display_title: title,
            payload_json: JSON.stringify(payload),
            is_enabled: true,
            updated_at: nowIso,
          },
          { onConflict: 'extension_type,key' }
        );
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx);
        return { executed: true, message: `تم إنشاء حقل مخصص (${title}) لـ (${ent}).` };
      }
      if (action === 'set_custom_values') {
        const entType = getStr(args, 'entity_type').toLowerCase() || 'client';
        const clientOrMemId =
          getStr(args, 'entity_id') ||
          (entType === 'client' ? resolveClient({ client_name: getStr(args, 'entity_name') }, ctx)?.id : resolveMember({ member_name: getStr(args, 'entity_name') }, ctx)?.id) ||
          '';
        const valuesObj = args.values && typeof args.values === 'object' ? (args.values as Record<string, unknown>) : {};
        if (!clientOrMemId || Object.keys(valuesObj).length === 0) {
          return { executed: false, message: 'معرف السجل وقاموس القيم مطلوبان.', error: 'Missing entity_id or values' };
        }
        const rows = Object.entries(valuesObj).map(([fieldKey, val]) => ({
          id: crypto.randomUUID(),
          entity_type: entType,
          entity_id: clientOrMemId,
          field_key: fieldKey,
          field_value: String(val ?? ''),
          updated_at: nowIso,
        }));
        const { error } = await supabase.from('entity_custom_values').upsert(rows, { onConflict: 'entity_type,entity_id,field_key' });
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx);
        return { executed: true, message: `تم حفظ ${rows.length} قيمة حقل مخصص بنجاح.` };
      }
      return { executed: false, message: `إجراء evolve_system غير معروف: ${action}`, error: 'Unknown action' };
    }

    case 'manage_automation_rule': {
      const rules = ctx.extensions.filter((e) => e.extension_type === 'AutomationRule');
      if (action === 'list') return { executed: true, message: `يوجد ${rules.length} قاعدة أتمتة.`, payload: { rules } };
      const key = sanitizeExtensionKey(getStr(args, 'key', 'title'), 'auto');
      if (action === 'delete') {
        const r = rules.find((x) => x.key.toLowerCase() === key.toLowerCase());
        if (!r) return { executed: false, message: 'القاعدة غير موجودة.', error: 'Not found' };
        const { error } = await supabase.from('agency_custom_extensions').delete().eq('id', r.id);
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx);
        return { executed: true, message: `تم حذف قاعدة الأتمتة (${r.display_title}).` };
      }
      const title = getStr(args, 'title') || key;
      const existing = rules.find((x) => x.key.toLowerCase() === key.toLowerCase());
      const { error } = await supabase.from('agency_custom_extensions').upsert(
        {
          id: existing?.id ?? crypto.randomUUID(),
          extension_type: 'AutomationRule',
          key,
          display_title: title,
          payload_json: JSON.stringify({
            trigger_event: getStr(args, 'trigger_event') || 'contract_created',
            description: getStr(args, 'description'),
          }),
          is_enabled: action === 'toggle' && existing ? !existing.is_enabled : getBool(args, true, 'is_enabled'),
          updated_at: nowIso,
        },
        { onConflict: 'extension_type,key' }
      );
      if (error) return { executed: false, message: error.message, error: error.message };
      await syncAfterMutation(ctx);
      return { executed: true, message: `تم حفظ قاعدة الأتمتة (${title}).` };
    }

    case 'export_document': {
      const type = getStr(args, 'report_type').toLowerCase();
      const q = getStr(args, 'query');
      if (type === 'tracking_link') {
        const ctr = resolveContract({ query: q }, ctx);
        const url = ctr?.tracking_token ? `${CANONICAL_PORTAL_URL}/?track=${encodeURIComponent(ctr.tracking_token)}` : CANONICAL_PORTAL_URL;
        return { executed: true, message: 'تم تجهيز رابط التتبع الرسمي للعميل.', payload: { tracking_url: url, contract: ctr?.contract_number ?? '' } };
      }
      const client = resolveClient({ query: q }, ctx);
      if (!client) return { executed: false, message: 'لم يتم العثور على العميل.', error: 'Client not found' };
      const summary = calculateClientFinancials(
        ctx.contracts.filter((c) => c.client_id === client.id),
        ctx.payments.filter((p) => p.client_id === client.id)
      );
      if (type === 'whatsapp_link') {
        const digits = client.phone.replace(/\D/g, '');
        const msg = `مرحباً أستاذ ${client.full_name}، هذا تذكير ودّي بمتابعة حسابكم في Vivid Pulse.\nالرصيد المتبقي: ${formatIls(summary.remainingBalance)}\nالبوابة: ${CANONICAL_PORTAL_URL}`;
        const url = digits
          ? `https://api.whatsapp.com/send?phone=${digits}&text=${encodeURIComponent(msg)}`
          : `https://api.whatsapp.com/send?text=${encodeURIComponent(msg)}`;
        return { executed: true, message: `تم تجهيز رابط واتساب للعميل (${client.full_name}).`, payload: { whatsapp_url: url } };
      }
      return { executed: true, message: `تم تجهيز ملخص كشف حساب العميل (${client.full_name}).`, payload: { client: client.full_name, summary } };
    }

    case 'manage_memory': {
      const validCats: ZaidMemoryCategory[] = ['preference', 'client_note', 'workflow', 'fact', 'correction'];
      if (action === 'list') {
        const q = getStr(args, 'query');
        const list = q ? rankRelevantMemories(ctx.memories, q, 30) : ctx.memories.slice(0, 30);
        return {
          executed: true,
          message: `يوجد ${list.length} ذكرى محفوظة في الذاكرة الموحدة.`,
          payload: { memories: list.map((m) => ({ id: m.id, category: m.category, key: m.key, content: m.content, importance: m.importance })) },
        };
      }
      if (action === 'save' || action === 'add') {
        const catRaw = getStr(args, 'category').toLowerCase();
        const cat = validCats.includes(catRaw as ZaidMemoryCategory) ? (catRaw as ZaidMemoryCategory) : 'preference';
        const key = getStr(args, 'key') || `mem_${Date.now().toString(36)}`;
        const content = getStr(args, 'content');
        const imp = getInt(args, 3, 'importance');
        const res = await upsertZaidMemoryRow(cat, key, content, imp, ctx.memories);
        if (!res.ok) return { executed: false, message: res.error ?? 'تعذر حفظ الذكرى.', error: res.error };
        await syncAfterMutation(ctx, true);
        return { executed: true, message: `تم حفظ القاعدة في الذاكرة الموحدة: ${key}`, payload: { memory: res.row } };
      }
      const memId = getStr(args, 'memory_id', 'id');
      const memQuery = getStr(args, 'query', 'key');
      const target =
        (memId && ctx.memories.find((m) => m.id === memId)) ||
        fuzzyFindBestMatch(memQuery, ctx.memories, (m) => m.key, (m) => m.content);
      if (!target) {
        return { executed: false, message: 'لم يتم العثور على الذكرى المطلوبة.', error: 'Memory not found' };
      }
      if (action === 'delete') {
        const { error } = await supabase.from('zaid_memories').delete().eq('id', target.id);
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx, true);
        return { executed: true, message: `تم حذف الذكرى (${target.key}) من الذاكرة الموحدة.` };
      }
      if (action === 'update') {
        const nextContent = getStr(args, 'content') || target.content;
        const nextKey = getStr(args, 'key') || target.key;
        const catRaw = getStr(args, 'category').toLowerCase();
        const nextCat = validCats.includes(catRaw as ZaidMemoryCategory) ? (catRaw as ZaidMemoryCategory) : target.category;
        const nextImp = args.importance !== undefined ? Math.max(1, Math.min(5, getInt(args, target.importance, 'importance'))) : target.importance;
        const { error } = await supabase
          .from('zaid_memories')
          .update({ key: nextKey, content: nextContent, category: nextCat, importance: nextImp, last_used_at: nowIso })
          .eq('id', target.id);
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx, true);
        return { executed: true, message: `تم تحديث الذكرى (${nextKey}) بنجاح.` };
      }
      return { executed: false, message: `إجراء غير مدعوم لإدارة الذاكرة: ${action}`, error: 'Unsupported action' };
    }

    case 'manage_contract_templates': {
      const builtInTemplates = [
        { key: 'social_media_retainer', name: 'باقة إدارة سوشيال ميديا شهرية', total_price: 4500, delivery_days: 30, is_retainer: true, description: 'إدارة حسابات، خطة محتوى، تصاميم وريلز شهرية' },
        { key: 'brand_identity_full', name: 'باقة هوية بصرية كاملة', total_price: 6500, delivery_days: 21, is_retainer: false, description: 'شعار، دليل ألوان وخطوط، قرطاسية وهوية سوشيال ميديا' },
        { key: 'website_ecommerce_pro', name: 'باقة متجر إلكتروني وموقع احترافي', total_price: 12000, delivery_days: 35, is_retainer: false, description: 'تصميم UI/UX، تطوير كامل، بوابة دفع وتدريب لوحة التحكم' },
      ];
      const customExts = ctx.extensions.filter((e) => e.extension_type === 'ContractTemplate' && e.is_enabled);
      const customTemplates = customExts.map((e) => {
        try {
          const parsed = JSON.parse(e.payload_json || '{}') as Record<string, unknown>;
          return {
            id: e.id,
            key: e.key,
            name: String(parsed.name || e.display_title || e.key),
            total_price: parseFlexibleNumber(parsed.total_price ?? parsed.TotalPrice, 0),
            delivery_days: Math.max(1, Math.round(parseFlexibleNumber(parsed.delivery_days ?? parsed.DeliveryDays, 30))),
            is_retainer: Boolean(parsed.is_retainer ?? parsed.IsRetainer ?? false),
            description: String(parsed.description ?? parsed.Description ?? ''),
            is_custom: true,
          };
        } catch {
          return { id: e.id, key: e.key, name: e.display_title, total_price: 0, delivery_days: 30, is_retainer: false, description: '', is_custom: true };
        }
      });
      const allTemplates = [...builtInTemplates.map((t) => ({ ...t, id: '', is_custom: false })), ...customTemplates];

      if (action === 'list') {
        return { executed: true, message: `يوجد ${allTemplates.length} قالب باقة عقد متاح.`, payload: { templates: allTemplates } };
      }
      if (action === 'save') {
        const name = getStr(args, 'name', 'title');
        const key = sanitizeExtensionKey(getStr(args, 'key') || name, 'tpl');
        const price = parsePositiveMoney(String(args.total_price ?? '')) ?? 0;
        if (!name || price <= 0) {
          return { executed: false, message: 'لحفظ قالب عقد يلزم الاسم والسعر الإجمالي (أكبر من صفر).', error: 'Missing template fields' };
        }
        const existing = customExts.find((e) => e.key.toLowerCase() === key.toLowerCase());
        const { error } = await supabase.from('agency_custom_extensions').upsert(
          {
            id: existing?.id ?? crypto.randomUUID(),
            extension_type: 'ContractTemplate',
            key,
            display_title: name,
            payload_json: JSON.stringify({
              name,
              description: getStr(args, 'description'),
              total_price: price,
              delivery_days: Math.max(1, getInt(args, 30, 'delivery_days')),
              is_retainer: getBool(args, false, 'is_retainer'),
            }),
            is_enabled: true,
            updated_at: nowIso,
          },
          { onConflict: 'extension_type,key' }
        );
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx);
        return { executed: true, message: `تم حفظ قالب الباقة (${name}) بقيمة ${formatIls(price)}.`, payload: { key, name, total_price: price } };
      }
      if (action === 'delete') {
        const keyQ = getStr(args, 'key', 'name');
        const ext = customExts.find((e) => e.key.toLowerCase() === keyQ.toLowerCase()) || fuzzyFindBestMatch(keyQ, customExts, (e) => e.display_title, (e) => e.key);
        if (!ext) return { executed: false, message: 'القالب المخصص غير موجود أو أنه قالب أساسي مدمج.', error: 'Template not found' };
        const { error } = await supabase.from('agency_custom_extensions').delete().eq('id', ext.id);
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx);
        return { executed: true, message: `تم حذف قالب العقد (${ext.display_title}).` };
      }
      if (action === 'apply') {
        const keyQ = getStr(args, 'key', 'name');
        const tpl = allTemplates.find((t) => t.key.toLowerCase() === keyQ.toLowerCase()) || fuzzyFindBestMatch(keyQ, allTemplates, (t) => t.name, (t) => t.key);
        const client = resolveClient(args, ctx);
        if (!tpl || !client) {
          return { executed: false, message: 'يرجى تحديد قالب صالح وعميل موجود لتطبيق الباقة.', error: 'Missing template or client' };
        }
        const finalPrice = parsePositiveMoney(String(args.total_price ?? '')) ?? tpl.total_price;
        const contractTitle = getStr(args, 'title') || tpl.name;
        return executeZaidToolCall(
          'manage_contract',
          {
            action: 'add',
            client_id: client.id,
            title: contractTitle,
            total_amount: finalPrice,
            delivery_days: tpl.delivery_days,
            project_scope: tpl.description,
            is_retainer: tpl.is_retainer,
            decompose_to_tasks: true,
          },
          ctx,
          true,
          false
        );
      }
      return { executed: false, message: `إجراء غير مدعوم لقوالب العقود: ${action}`, error: 'Unsupported action' };
    }

    case 'get_project_profitability': {
      const onlyActive = getBool(args, false, 'only_active');
      const query = getStr(args, 'query');
      const contractId = getStr(args, 'contract_id');
      const memberRateMap = new Map(
        ctx.members.map((m) => [m.id, m.monthly_rate_or_salary > 0 ? Math.round((m.monthly_rate_or_salary / 160) * 100) / 100 : 50])
      );
      const clientNameMap = new Map(ctx.clients.map((c) => [c.id, c.full_name]));
      let list = ctx.contracts.filter((c) => c.status !== 4);
      if (onlyActive) list = list.filter((c) => c.status === 2);
      if (contractId) {
        list = list.filter((c) => c.id === contractId);
      } else if (query) {
        const qNorm = normalizeArabic(query);
        list = list.filter((c) => {
          const clName = clientNameMap.get(c.client_id) ?? '';
          return normalizeArabic(`${c.title} ${c.contract_number} ${clName}`).includes(qNorm);
        });
      }

      const items = list.slice(0, 25).map((c) => {
        const cTasks = ctx.tasks.filter((t) => t.contract_id === c.id);
        const prof = calculateContractProfitability(
          c.total_amount,
          cTasks.map((t) => ({
            actual_hours_spent: t.actual_hours_spent,
            hourly_rate: memberRateMap.get(t.assigned_to_user_id),
            is_timer_running: t.is_timer_running,
            timer_started_at: t.timer_started_at,
          })),
          c.status
        );
        return {
          contract_id: c.id,
          contract_number: c.contract_number,
          title: c.title,
          client_name: clientNameMap.get(c.client_id) ?? '—',
          agreed_amount: c.total_amount,
          logged_hours: prof.loggedHours,
          labor_cost: prof.laborCost,
          net_profit: prof.netProfit,
          margin_percent: prof.marginPct,
          has_running_timer: cTasks.some((t) => t.is_timer_running),
        };
      });
      const totalAgreed = roundMoney(items.reduce((s, x) => s + x.agreed_amount, 0));
      const totalLabor = roundMoney(items.reduce((s, x) => s + x.labor_cost, 0));
      const totalNet = roundMoney(totalAgreed - totalLabor);
      return {
        executed: true,
        message: `تم تحليل ربحية ${items.length} مشروع (شاملة المؤقتات الشغالة). صافي الربح: ${formatIls(totalNet)}.`,
        payload: { count: items.length, total_agreed: totalAgreed, total_labor_cost: totalLabor, total_net_profit: totalNet, projects: items },
      };
    }

    case 'prepare_whatsapp_message': {
      const kind = (getStr(args, 'kind') || 'general').toLowerCase();
      const client = resolveClient(args, ctx);
      if (!client) {
        return { executed: false, message: 'لم يتم العثور على العميل لتجهيز رسالة واتساب.', error: 'Client not found' };
      }
      const digits = (client.phone || '').replace(/\D/g, '');
      const summary = calculateClientFinancials(
        ctx.contracts.filter((c) => c.client_id === client.id),
        ctx.payments.filter((p) => p.client_id === client.id)
      );
      const customNote = getStr(args, 'custom_note');
      let messageText = `مرحباً أستاذ ${client.full_name}، تحياتنا من فريق Vivid Pulse.`;
      if (kind === 'debt') {
        messageText = `مرحباً أستاذ ${client.full_name}، نودّ تذكيركم بلطف بكشف حسابكم الحالي في Vivid Pulse.\nإجمالي التعاقدات: ${formatIls(summary.totalAgreed)}\nالمدفوع: ${formatIls(summary.totalPaid)}\nالرصيد المتبقي: ${formatIls(summary.remainingBalance)}\nيمكنكم المتابعة عبر البوابة: ${CANONICAL_PORTAL_URL}`;
      } else if (kind === 'contract') {
        const ctr = resolveContract(args, ctx) ?? ctx.contracts.find((c) => c.client_id === client.id && c.status !== 4);
        const trackUrl = ctr?.tracking_token ? `${CANONICAL_PORTAL_URL}/?track=${encodeURIComponent(ctr.tracking_token)}` : CANONICAL_PORTAL_URL;
        messageText = `مرحباً أستاذ ${client.full_name}، هذا ملخص مشروعكم «${ctr?.title ?? 'المشروع النشط'}» في Vivid Pulse.\nقيمة العقد: ${formatIls(ctr?.total_amount ?? 0)}\nرابط التتبع المباشر: ${trackUrl}`;
      } else if (kind === 'check') {
        const chkNum = getStr(args, 'check_number');
        const chk = ctx.checks.find((ch) => ch.client_id === client.id && (!chkNum || ch.check_number === chkNum));
        messageText = chk
          ? `مرحباً أستاذ ${client.full_name}، تذكير بخصوص الشيك رقم #${chk.check_number} (${chk.bank_name}) بمبلغ ${formatIls(chk.amount)} المستحق بتاريخ ${safeDateSlice(chk.due_date)}.`
          : `مرحباً أستاذ ${client.full_name}، نود متابعة تفاصيل الشيكات المستحقة في حسابكم لدى Vivid Pulse.`;
      }
      if (customNote) messageText += `\n${customNote}`;
      const url = digits
        ? `https://api.whatsapp.com/send?phone=${digits}&text=${encodeURIComponent(messageText)}`
        : `https://api.whatsapp.com/send?text=${encodeURIComponent(messageText)}`;
      return {
        executed: true,
        message: `تم تجهيز رسالة ورابط واتساب للعميل (${client.full_name}).`,
        payload: { client_name: client.full_name, phone: client.phone, kind, message_text: messageText, whatsapp_url: url },
      };
    }

    case 'delete_record':
    case 'delete_client':
    case 'delete_contract':
    case 'delete_task':
    case 'delete_check':
    case 'delete_expense':
    case 'delete_subscription':
    case 'delete_lead':
    case 'delete_memory': {
      const ent = fn.startsWith('delete_') && fn !== 'delete_record' ? fn.replace('delete_', '') : getStr(args, 'entity_type').toLowerCase();
      if (ent === 'memory') {
        const id = getStr(args, 'id');
        const q = getStr(args, 'query');
        const mem = (id && ctx.memories.find((m) => m.id === id)) || fuzzyFindBestMatch(q, ctx.memories, (m) => m.key, (m) => m.content);
        if (!mem) return { executed: false, message: 'الذكرى غير موجودة.', error: 'Memory not found' };
        const { error } = await supabase.from('zaid_memories').delete().eq('id', mem.id);
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx, true);
        return { executed: true, message: `تم حذف الذكرى (${mem.key}) من الذاكرة الموحدة.` };
      }
      if (ent === 'client') {
        const cl = resolveClient(args, ctx);
        if (!cl) return { executed: false, message: 'العميل غير موجود.', error: 'Client not found' };
        const hasActiveContracts = ctx.contracts.some((c) => c.client_id === cl.id && c.status !== 4);
        const hasPayments = ctx.payments.some((p) => p.client_id === cl.id);
        const hasChecks = ctx.checks.some((ch) => ch.client_id === cl.id);
        if (hasActiveContracts || hasPayments || hasChecks) {
          return { executed: false, message: `لا يمكن حذف العميل (${cl.full_name}) لوجود عقود نشطة أو دفعات أو شيكات مرتبطة به.`, error: 'Client has financial history' };
        }
        const cancelledIds = ctx.contracts.filter((c) => c.client_id === cl.id && c.status === 4).map((c) => c.id);
        if (cancelledIds.length > 0) {
          await supabase.from('contracts').delete().in('id', cancelledIds);
        }
        const { error } = await supabase.from('clients').delete().eq('id', cl.id);
        if (error) return { executed: false, message: error.message, error: error.message };
        await syncAfterMutation(ctx);
        return { executed: true, message: `تم حذف العميل (${cl.full_name}) بنجاح.` };
      }
      const routeMap: Record<string, string> = {
        contract: 'manage_contract',
        task: 'manage_task',
        check: 'manage_check',
        payment: 'manage_payment',
        expense: 'manage_expense',
        subscription: 'manage_subscription',
        lead: 'manage_lead',
        team_member: 'manage_team_member',
      };
      const delegate = routeMap[ent];
      if (!delegate) return { executed: false, message: `نوع سجل غير مدعوم للحذف: ${ent}`, error: 'Unsupported delete entity' };
      return executeZaidToolCall(delegate, { ...args, action: 'delete' }, ctx, true);
    }

    case 'execute_batch_actions': {
      const list = Array.isArray(args.actions) ? (args.actions as Array<Record<string, unknown>>) : [];
      if (list.length === 0) return { executed: false, message: 'قائمة الخطوات فارغة.', error: 'Empty batch' };
      const bounded = list.slice(0, 25);
      const stepPayloads: Array<Record<string, unknown>> = [];
      const logs: string[] = [];
      const pending: ZaidPendingAction[] = [];

      const resolveRefs = (input: unknown): unknown => {
        if (typeof input === 'string' && (input.startsWith('$ref:') || input.startsWith('$last.'))) {
          let targetIdx = stepPayloads.length - 1;
          let propPath = '';
          if (input.startsWith('$last.')) {
            propPath = input.slice(6);
          } else {
            const dot = input.indexOf('.');
            if (dot > 5) {
              targetIdx = Number(input.slice(5, dot));
              propPath = input.slice(dot + 1);
            }
          }
          if (targetIdx >= 0 && targetIdx < stepPayloads.length && propPath) {
            const val = stepPayloads[targetIdx]?.[propPath];
            if (val !== undefined) return val;
          }
          return input;
        }
        if (Array.isArray(input)) return input.map(resolveRefs);
        if (input && typeof input === 'object') {
          const cloned: Record<string, unknown> = {};
          for (const [k, v] of Object.entries(input as Record<string, unknown>)) {
            cloned[k] = resolveRefs(v);
          }
          return cloned;
        }
        return input;
      };

      for (const step of bounded) {
        const subTool = String(step.tool ?? '').trim();
        if (!subTool || subTool === 'execute_batch_actions') continue;
        const resolvedArgs = resolveRefs(step.args && typeof step.args === 'object' ? step.args : {}) as Record<string, unknown>;
        const subRes = await executeZaidToolCall(subTool, resolvedArgs, ctx, confirmed, fromUntrustedSource);
        stepPayloads.push(subRes.payload ?? {});
        if (subRes.executed) logs.push(subRes.message);
        if (subRes.requiresConfirmation && subRes.pendingAction) pending.push(subRes.pendingAction);
      }

      return {
        executed: logs.length > 0,
        requiresConfirmation: pending.length > 0,
        message: `تم تنفيذ ${logs.length} من ${bounded.length} خطوات مترابطة${pending.length ? ` وعزل ${pending.length} خطوات حساسة للتأكيد` : ''}.`,
        pendingAction: pending[0],
        extraPendingActions: pending.slice(1),
        payload: { logs, steps_completed: logs.length },
      };
    }

    default:
      return { executed: false, message: `أداة غير معروفة: ${fn}`, error: `Unknown tool: ${fn}` };
  }
}

export async function runZaidConversationTurn(params: {
  prompt: string;
  threadId: string;
  history: ZaidChatMessageRow[];
  attachments: ZaidImageAttachment[];
  verbosity: ZaidVerbosity;
  ctx: ZaidToolContext;
  previousAck?: string | null;
  signal?: AbortSignal;
  onAck?: (ack: string) => void;
  onToolActivity?: (log: string) => void;
}): Promise<{
  ok: boolean;
  userMessage?: ZaidChatMessageRow;
  assistantMessage?: ZaidChatMessageRow;
  ackPhrase: string;
  needsSecretConfig?: boolean;
  error?: string;
}> {
  const { prompt, threadId, history, attachments, verbosity, ctx, signal } = params;
  const cleanPrompt = prompt.trim();
  const ack = nextZaidAckPhrase(params.previousAck);
  params.onAck?.(ack);

  if (!ctx.profile || ctx.profile.role !== 'admin' || !ctx.profile.is_active) {
    return { ok: false, ackPhrase: ack, error: 'المساعد زيد مخصص لحساب المدير العام النشط فقط.' };
  }

  const threadMeta = history.find((m) => m.thread_id === threadId);
  const existingTitle = threadMeta?.thread_title?.trim() || buildThreadTitleFromContent(cleanPrompt || 'تحليل صور');
  const existingPinned = history.some((m) => m.thread_id === threadId && m.is_pinned);
  const userMsgId = crypto.randomUUID();
  const nowIso = new Date().toISOString();

  const userRow: ZaidChatMessageRow = {
    id: userMsgId,
    thread_id: threadId,
    thread_title: existingTitle,
    is_pinned: existingPinned,
    role: 'user',
    ack_phrase: '',
    content: cleanPrompt || '[مرفق صور للتحليل]',
    provider_used: '',
    model_used: '',
    image_previews_json: buildStoredImagePreviewsJson(attachments),
    action_logs_json: '[]',
    pending_confirmations_json: '[]',
    created_at: nowIso,
  };

  await supabase.from('zaid_chat_messages').insert(userRow);

  // Create a mutable live context hydrated fresh from Supabase so every round
  // sees the exact up-to-date DB & memories (never a stale React render snapshot)
  const liveCtx: ZaidToolContext = { ...ctx };
  await refreshToolContextFromSupabase(liveCtx);

  // Auto-learning rules/corrections/preferences immediately saved to unified cloud memory
  const actionLogs: string[] = [];
  const learnedFacts = extractLearnableFacts(cleanPrompt);
  for (const fact of learnedFacts) {
    const saved = await upsertZaidMemoryRow(fact.category, fact.key, fact.content, fact.importance, liveCtx.memories);
    if (saved.ok && saved.row) {
      liveCtx.memories = [saved.row, ...liveCtx.memories.filter((m) => m.id !== saved.row!.id)];
      const chip = `🧠 تعلّمت وحفظت تلقائياً [${fact.category}]: ${fact.content}`;
      actionLogs.push(chip);
      params.onToolActivity?.(chip);
    }
  }

  const relevantMemories = rankRelevantMemories(liveCtx.memories, cleanPrompt, 40);
  const liveSnapshot = buildZaidLiveSnapshot(liveCtx);
  const systemPrompt = buildZaidSystemPrompt({
    adminName: liveCtx.profile.full_name,
    memories: relevantMemories,
    liveSnapshot,
    verbosity,
  });

  const llmMessages: Array<Record<string, unknown>> = [{ role: 'system', content: systemPrompt }];
  for (const h of history.slice(-20)) {
    let contentText = String(h.content ?? '').slice(0, 2000);
    if (h.role === 'assistant' && h.action_logs_json && h.action_logs_json !== '[]') {
      try {
        const acts = JSON.parse(h.action_logs_json) as string[];
        if (Array.isArray(acts) && acts.length > 0) {
          contentText = `${contentText}\n[سجل التنفيذ السابق: ${acts.slice(0, 6).join(' | ')}]`;
        }
      } catch { /* ignore */ }
    }
    llmMessages.push({ role: h.role, content: contentText });
  }

  if (attachments.length > 0) {
    const visionText = cleanPrompt
      ? `${cleanPrompt}\n\n[تعليمات الفحص البصري الدقيق: اقرأ كامل تفاصيل الصور المرفقة (شيكات/فواتير/إيصالات/عقود/تصاميم) بدقة عربية وعبرية وإنجليزية دون تخمين أي رقم غير واضح، ونفّذ الأدوات اللازمة إذا طُلب تسجيل أو تعديل.]`
      : 'افحص الصور المرفقة بخبرة عالية (شيك بنكي، فاتورة، إيصال تحويل/Bit، عقد، عرض سعر، أو تصميم/شعار): استخرج كافة الأرقام والأسماء والتواريخ والبنود بدقة في جدول مرتب مع مطابقة التفقيط للأرقام في الشيكات، ونفّذ الأدوات المناسبة في النظام مباشرةً إذا تضمنت معاملة واضحة:';
    const parts: Array<Record<string, unknown>> = [
      {
        type: 'text',
        text: visionText,
      },
      ...attachments.map((img) => ({ type: 'image_url', image_url: { url: img.dataUrl } })),
    ];
    llmMessages.push({ role: 'user', content: parts });
  } else {
    llmMessages.push({ role: 'user', content: cleanPrompt });
  }

  const pendingConfirmations: ZaidPendingAction[] = [];
  let providerUsed = 'cerebras';
  let modelUsed = '';
  let finalReply = '';
  let nudgesUsed = 0;
  let visionUnavailable = false;

  for (let round = 0; round < 12; round++) {
    if (signal?.aborted) {
      finalReply = '⏹️ تم إيقاف تنفيذ الطلب بناءً على طلبك.';
      break;
    }

    const resp = await invokeZaidAiProxy<{
      provider?: string;
      model?: string;
      vision_unavailable?: boolean;
      choice?: { message?: Record<string, unknown> };
    }>(
      {
        action: 'chat',
        messages: llmMessages,
        tools: ZAID_MOBILE_TOOL_DEFINITIONS,
        temperature: 0.2,
        max_tokens: verbosity === 'detailed' ? 4096 : verbosity === 'concise' ? 1600 : 2800,
      },
      signal
    );

    if (!resp.ok || !resp.choice?.message) {
      const errText = resp.needs_secret_config
        ? 'يا معلم البوابة شغّالة بس ضايل تحط مفاتيح الذكاء الاصطناعي (CEREBRAS_API_KEYS أو GROQ_API_KEYS) في Supabase Edge Function Secrets.'
        : `تعذر الوصول للذكاء الاصطناعي حالياً: ${resp.message ?? 'خطأ غير متوقع'}`;
      const errRow: ZaidChatMessageRow = {
        id: crypto.randomUUID(),
        thread_id: threadId,
        thread_title: existingTitle,
        is_pinned: existingPinned,
        role: 'assistant',
        ack_phrase: ack,
        content: errText,
        provider_used: providerUsed,
        model_used: modelUsed,
        image_previews_json: '[]',
        action_logs_json: JSON.stringify(actionLogs),
        pending_confirmations_json: JSON.stringify(pendingConfirmations),
        created_at: new Date().toISOString(),
      };
      await supabase.from('zaid_chat_messages').insert(errRow);
      return {
        ok: false,
        userMessage: userRow,
        assistantMessage: errRow,
        ackPhrase: ack,
        needsSecretConfig: resp.needs_secret_config,
        error: errText,
      };
    }

    if (resp.vision_unavailable) visionUnavailable = true;
    providerUsed = String(resp.provider ?? providerUsed);
    modelUsed = String(resp.model ?? modelUsed);

    const msgObj = resp.choice.message;
    const rawContent = typeof msgObj.content === 'string' ? msgObj.content : '';
    const strippedContent = stripReasoningTags(rawContent);
    const toolCallsRaw = Array.isArray(msgObj.tool_calls) ? (msgObj.tool_calls as Array<Record<string, unknown>>) : [];
    const inline = tryExtractInlineToolCalls(strippedContent);

    if (toolCallsRaw.length === 0 && inline.calls.length === 0) {
      const cleaned = stripToolMarkupForDisplay(strippedContent);
      const stalled =
        nudgesUsed < 1 &&
        ((attachments.length > 0 && !visionUnavailable && actionLogs.length === 0 && pendingConfirmations.length === 0) ||
          cleaned.includes('تم استخراج النص') ||
          !cleaned);
      if (stalled) {
        nudgesUsed += 1;
        if (cleaned) llmMessages.push({ role: 'assistant', content: cleaned });
        llmMessages.push({
          role: 'user',
          content: 'نفّذ الآن الأدوات (Tools) المناسبة لإتمام الطلب كاملاً أو قدّم الرد التنفيذي الكامل باللهجة الشامية.',
        });
        continue;
      }
      finalReply = cleaned || 'تم تنفيذ المطلوب بنجاح.';
      break;
    }

    const invocations: Array<{ callId: string; name: string; argsRaw: string }> =
      toolCallsRaw.length > 0
        ? toolCallsRaw.map((tc) => {
            const fnObj = (tc.function ?? {}) as Record<string, unknown>;
            const argsProp = fnObj.arguments;
            return {
              callId: String(tc.id ?? crypto.randomUUID().slice(0, 10)),
              name: String(fnObj.name ?? ''),
              argsRaw: typeof argsProp === 'string' ? argsProp : JSON.stringify(argsProp ?? {}),
            };
          })
        : inline.calls.map((c, idx) => ({
            callId: `inline_${round}_${idx}`,
            name: c.name,
            argsRaw: c.argumentsJson,
          }));

    const assistantToolCallMsg = invocations.map((inv) => ({
      id: inv.callId,
      type: 'function',
      function: { name: inv.name, arguments: inv.argsRaw },
    }));

    const toolMsgs: Array<Record<string, unknown>> = [];
    for (const inv of invocations) {
      let parsedArgs: Record<string, unknown> = {};
      try {
        const parsed = JSON.parse(inv.argsRaw || '{}');
        if (parsed && typeof parsed === 'object') parsedArgs = parsed as Record<string, unknown>;
      } catch {
        parsedArgs = {};
      }

      const execRes = await executeZaidToolCall(inv.name, parsedArgs, liveCtx, false, attachments.length > 0);
      if (execRes.executed) {
        actionLogs.push(execRes.message);
        params.onToolActivity?.(execRes.message);
      }
      if (execRes.requiresConfirmation && execRes.pendingAction) pendingConfirmations.push(execRes.pendingAction);
      if (execRes.extraPendingActions?.length) pendingConfirmations.push(...execRes.extraPendingActions);

      const payloadJson = JSON.stringify({
        executed: execRes.executed,
        requires_confirmation: execRes.requiresConfirmation ?? false,
        message: execRes.message,
        error: execRes.error ?? null,
        payload: round >= 6 ? undefined : execRes.payload ?? null,
      });

      toolMsgs.push({
        role: 'tool',
        tool_call_id: inv.callId,
        content: payloadJson.length > 4000 ? payloadJson.slice(0, 4000) : payloadJson,
      });
    }

    llmMessages.push({
      role: 'assistant',
      content: inline.cleanedContent || null,
      tool_calls: assistantToolCallMsg,
    });
    llmMessages.push(...toolMsgs);
  }

  if (!finalReply) {
    finalReply =
      actionLogs.length > 0
        ? `تم إنجاز الخطوات التالية:\n${actionLogs.map((l) => `- ${l}`).join('\n')}`
        : pendingConfirmations.length > 0
          ? 'جهّزتلك بطاقات التأكيد بالأسفل — اضغط تأكيد لتنفيذها فوراً.'
          : 'تمت المعالجة بنجاح.';
  }

  if (visionUnavailable && attachments.length > 0 && !signal?.aborted) {
    finalReply +=
      '\n\n> **ملاحظة حول الرؤية البصرية للصور:** تم عرض وحفظ صورك بوضوح في المحادثة، لكن مزود الذكاء الاصطناعي النشط حالياً نصّي فقط. لتفعيل تحليل الصور بصرياً أضف `GROQ_API_KEYS` في Supabase Secrets.';
  }

  const assistantRow: ZaidChatMessageRow = {
    id: crypto.randomUUID(),
    thread_id: threadId,
    thread_title: existingTitle,
    is_pinned: existingPinned,
    role: 'assistant',
    ack_phrase: ack,
    content: finalReply,
    provider_used: providerUsed,
    model_used: modelUsed,
    image_previews_json: '[]',
    action_logs_json: JSON.stringify(actionLogs),
    pending_confirmations_json: JSON.stringify(pendingConfirmations),
    created_at: new Date().toISOString(),
  };

  await supabase.from('zaid_chat_messages').insert(assistantRow);
  await Promise.allSettled([
    liveCtx.onReloadZaidState(),
    actionLogs.length > 0 ? liveCtx.onReloadAll() : Promise.resolve(),
  ]);

  return {
    ok: true,
    userMessage: userRow,
    assistantMessage: assistantRow,
    ackPhrase: ack,
  };
}
