import type {
  AgencyCustomExtensionRow,
  CustomFieldMeta,
  CustomRoleMeta,
  UserRole,
} from '../types/portal';

const SAFE_HEX_COLOR = /^#[0-9A-Fa-f]{6}$/;

export function sanitizeHexColor(hex: string | null | undefined, fallback = '#2563EB'): string {
  const trimmed = String(hex ?? '').trim();
  return SAFE_HEX_COLOR.test(trimmed) ? trimmed.toUpperCase() : fallback;
}

export function parseCustomRoles(extensions: AgencyCustomExtensionRow[]): CustomRoleMeta[] {
  const roles: CustomRoleMeta[] = [];
  for (const ext of extensions) {
    if (ext.extension_type !== 'CustomRole' || !ext.is_enabled) continue;
    try {
      const p = JSON.parse(ext.payload_json || '{}') as Record<string, unknown>;
      const titleAr = String(p.titleAr ?? p.TitleAr ?? ext.display_title ?? ext.key).replace(/[<>]/g, '').trim();
      if (!titleAr) continue;
      roles.push({
        key: String(p.key ?? p.Key ?? ext.key).trim(),
        titleAr,
        titleEn: String(p.titleEn ?? p.TitleEn ?? ext.key).replace(/[<>]/g, '').trim(),
        colorHex: sanitizeHexColor(String(p.colorHex ?? p.ColorHex ?? ''), '#0F766E'),
        icon: String(p.icon ?? p.Icon ?? '✦').replace(/[<>]/g, '').trim().slice(0, 6) || '✦',
        defaultMonthlySalary: Number(p.defaultMonthlySalary ?? p.DefaultMonthlySalary ?? 5000) || 5000,
        isEnabled: ext.is_enabled,
      });
    } catch { /* ignore malformed extension row */ }
  }
  return roles;
}

export function parseCustomFields(extensions: AgencyCustomExtensionRow[], entityType?: string): CustomFieldMeta[] {
  const fields: CustomFieldMeta[] = [];
  const normFilter = entityType ? entityType.trim().toLowerCase() : null;
  for (const ext of extensions) {
    if (!ext.is_enabled) continue;
    if (ext.extension_type === 'ClientField') {
      if (normFilter && normFilter !== 'client') continue;
      fields.push({
        key: ext.key,
        label: (ext.display_title || ext.key).replace(/[<>]/g, '').trim(),
        entityType: 'client',
        fieldType: 'text',
        showInCard: true,
        isEnabled: true,
      });
      continue;
    }
    if (ext.extension_type !== 'CustomField') continue;
    try {
      const p = JSON.parse(ext.payload_json || '{}') as Record<string, unknown>;
      const ent = String(p.entityType ?? p.EntityType ?? 'client').trim().toLowerCase();
      if (normFilter && ent !== normFilter) continue;
      fields.push({
        key: String(p.key ?? p.Key ?? ext.key).trim(),
        label: String(p.label ?? p.Label ?? ext.display_title ?? ext.key).replace(/[<>]/g, '').trim(),
        entityType: ent,
        fieldType: String(p.fieldType ?? p.FieldType ?? 'text').trim().toLowerCase(),
        showInCard: p.showInCard !== false && p.ShowInCard !== false,
        isEnabled: true,
      });
    } catch { /* ignore malformed extension row */ }
  }
  return fields;
}

export function parseMemberCustomRoleMap(
  extensions: AgencyCustomExtensionRow[]
): Record<string, { key: string; title: string }> {
  const row = extensions.find((e) => e.extension_type === 'MemberRoleMap' && e.is_enabled);
  if (!row) return {};
  try {
    const parsed = JSON.parse(row.payload_json || '{}') as Record<string, { key?: string; title?: string }>;
    const out: Record<string, { key: string; title: string }> = {};
    for (const [id, v] of Object.entries(parsed)) {
      if (v && (v.key || v.title)) {
        out[id] = {
          key: String(v.key ?? '').trim(),
          title: String(v.title ?? '').replace(/[<>]/g, '').trim(),
        };
      }
    }
    return out;
  } catch {
    return {};
  }
}

export function resolveMemberRoleBadge(
  member: { id: string; role_type: number; custom_role_key?: string; custom_role_title?: string },
  customRoles: CustomRoleMeta[] = [],
  memberRoleMap: Record<string, { key: string; title: string }> = {}
): { title: string; colorHex: string; icon: string; isCustom: boolean } {
  const mapped = memberRoleMap[member.id];
  const roleKey = (member.custom_role_key || mapped?.key || '').trim();
  const roleTitle = (member.custom_role_title || mapped?.title || '').replace(/[<>]/g, '').trim();

  if (roleKey) {
    const def = customRoles.find((r) => r.key.toLowerCase() === roleKey.toLowerCase());
    if (def) {
      return { title: def.titleAr, colorHex: def.colorHex, icon: def.icon, isCustom: true };
    }
  }
  if (roleTitle) {
    return { title: roleTitle, colorHex: '#0F766E', icon: '✦', isCustom: true };
  }

  const builtInMap: Record<number, { colorHex: string; icon: string }> = {
    1: { colorHex: '#1E293B', icon: '👑' },
    2: { colorHex: '#2563EB', icon: '💻' },
    3: { colorHex: '#7C3AED', icon: '🎨' },
    4: { colorHex: '#EA580C', icon: '🎬' },
    5: { colorHex: '#059669', icon: '📋' },
  };
  const bi = builtInMap[member.role_type] ?? { colorHex: '#2563EB', icon: '✦' };
  return { title: roleTypeLabel(member.role_type), colorHex: bi.colorHex, icon: bi.icon, isCustom: false };
}

export function formatIls(amount: number): string {
  const num = Number.isFinite(amount) ? amount : 0;
  return `${num.toLocaleString('en-US', { minimumFractionDigits: 0, maximumFractionDigits: 2 })} ₪`;
}

export function roundMoney(value: number): number {
  const num = Number(value);
  if (!Number.isFinite(num)) return 0;
  const sign = num < 0 ? -1 : 1;
  const scaled = Number(`${Math.abs(num)}e2`);
  return (sign * Math.round(scaled)) / 100;
}

export function safeDateSlice(iso: string | null | undefined, fallback = '—'): string {
  if (typeof iso !== 'string' || iso.trim().length < 10) return fallback;
  return iso.trim().slice(0, 10);
}

export function sanitizePortalFileName(name: string | null | undefined): string {
  const raw = String(name ?? '').replaceAll('..', '_').replace(/[\\/]/g, '_');
  const cleaned = raw.replace(/[^a-zA-Z0-9._-]/g, '_').replace(/^\.+/, '');
  return cleaned || `file_${Date.now()}`;
}

export function saveLocalDraft(key: string, value: string): void {
  try {
    if (typeof localStorage === 'undefined') return;
    if (!value) localStorage.removeItem(key);
    else localStorage.setItem(key, value);
  } catch { /* ignore storage quota/privacy errors */ }
}

export function loadLocalDraft(key: string): string {
  try {
    if (typeof localStorage === 'undefined') return '';
    return localStorage.getItem(key) ?? '';
  } catch {
    return '';
  }
}

export function clearLocalDraft(key: string): void {
  try {
    if (typeof localStorage === 'undefined') return;
    localStorage.removeItem(key);
  } catch { /* ignore */ }
}

export function subscribeOnlineVisibility(onSync: () => void): () => void {
  if (typeof window === 'undefined' || typeof document === 'undefined') {
    return () => undefined;
  }
  const handleOnline = () => onSync();
  const handleVisibility = () => {
    if (document.visibilityState === 'visible') onSync();
  };
  window.addEventListener('online', handleOnline);
  document.addEventListener('visibilitychange', handleVisibility);
  return () => {
    window.removeEventListener('online', handleOnline);
    document.removeEventListener('visibilitychange', handleVisibility);
  };
}

export function calculateClientFinancials(
  contracts: Array<{ total_amount: number; status?: number }>,
  payments: Array<{ amount: number; is_confirmed: boolean }>
): { totalAgreed: number; totalPaid: number; remainingBalance: number; advanceCredit: number } {
  const totalAgreed = roundMoney(
    contracts
      .filter((c) => c.status !== 4)
      .reduce((acc, c) => acc + Math.max(0, Number(c.total_amount) || 0), 0)
  );
  const totalPaid = roundMoney(
    payments
      .filter((p) => p.is_confirmed && Number(p.amount) > 0)
      .reduce((acc, p) => acc + (Number(p.amount) || 0), 0)
  );
  return {
    totalAgreed,
    totalPaid,
    remainingBalance: roundMoney(Math.max(0, totalAgreed - totalPaid)),
    advanceCredit: roundMoney(Math.max(0, totalPaid - totalAgreed)),
  };
}

export interface AllocatedContractFinancial {
  contractId: string;
  agreedAmount: number;
  directPaid: number;
  allocatedFromPool: number;
  effectivePaid: number;
  remainingBalance: number;
  isCancelled: boolean;
}

export function allocateClientPaymentsToContracts(
  contracts: Array<{
    id: string;
    client_id: string;
    total_amount: number;
    status?: number;
    start_date?: string | null;
    created_at?: string | null;
  }>,
  payments: Array<{
    client_id: string;
    contract_id?: string | null;
    amount: number;
    is_confirmed: boolean;
  }>
): Map<string, AllocatedContractFinancial> {
  const result = new Map<string, AllocatedContractFinancial>();
  const validPayments = payments.filter((p) => p.is_confirmed && Number(p.amount) > 0);
  const clientIds = new Set<string>();
  contracts.forEach((c) => clientIds.add(c.client_id));

  for (const clientId of clientIds) {
    const clientContracts = contracts
      .filter((c) => c.client_id === clientId)
      .sort((a, b) => {
        const da = Date.parse(a.start_date || a.created_at || '') || 0;
        const db = Date.parse(b.start_date || b.created_at || '') || 0;
        if (da !== db) return da - db;
        return a.id.localeCompare(b.id);
      });

    const activeSet = new Set(clientContracts.filter((c) => c.status !== 4).map((c) => c.id));
    const directMap = new Map<string, number>();
    clientContracts.forEach((c) => directMap.set(c.id, 0));

    let pool = 0;
    for (const p of validPayments) {
      if (p.client_id !== clientId) continue;
      const amt = roundMoney(Number(p.amount) || 0);
      if (p.contract_id && activeSet.has(p.contract_id)) {
        directMap.set(p.contract_id, roundMoney((directMap.get(p.contract_id) ?? 0) + amt));
      } else {
        pool = roundMoney(pool + amt);
      }
    }

    const cappedDirect = new Map<string, number>();
    for (const ctr of clientContracts) {
      if (ctr.status === 4) {
        cappedDirect.set(ctr.id, 0);
        continue;
      }
      const agreed = roundMoney(Math.max(0, Number(ctr.total_amount) || 0));
      const direct = directMap.get(ctr.id) ?? 0;
      if (direct > agreed) {
        cappedDirect.set(ctr.id, agreed);
        pool = roundMoney(pool + (direct - agreed));
      } else {
        cappedDirect.set(ctr.id, direct);
      }
    }

    for (const ctr of clientContracts) {
      if (ctr.status === 4) {
        const cancelledDirect = directMap.get(ctr.id) ?? 0;
        result.set(ctr.id, {
          contractId: ctr.id,
          agreedAmount: 0,
          directPaid: cancelledDirect,
          allocatedFromPool: 0,
          effectivePaid: cancelledDirect,
          remainingBalance: 0,
          isCancelled: true,
        });
        continue;
      }
      const agreed = roundMoney(Math.max(0, Number(ctr.total_amount) || 0));
      const basePaid = cappedDirect.get(ctr.id) ?? 0;
      const gap = roundMoney(Math.max(0, agreed - basePaid));
      const alloc = pool > 0 && gap > 0 ? roundMoney(Math.min(pool, gap)) : 0;
      pool = roundMoney(Math.max(0, pool - alloc));
      const effectivePaid = roundMoney(basePaid + alloc);
      result.set(ctr.id, {
        contractId: ctr.id,
        agreedAmount: agreed,
        directPaid: directMap.get(ctr.id) ?? 0,
        allocatedFromPool: alloc,
        effectivePaid,
        remainingBalance: roundMoney(Math.max(0, agreed - effectivePaid)),
        isCancelled: false,
      });
    }
  }

  return result;
}

export function calculateAgencyFinancialSummary(
  clients: Array<{ id: string }>,
  contracts: Array<{ id: string; client_id: string; total_amount: number; status?: number }>,
  payments: Array<{ client_id: string; contract_id?: string | null; amount: number; is_confirmed: boolean }>
): { totalAgreed: number; totalPaid: number; totalOutstandingDebt: number; totalAdvanceCredit: number } {
  const clientIds = new Set<string>(clients.map((c) => c.id));
  const contractsByClient = new Map<string, typeof contracts>();
  const paymentsByClient = new Map<string, typeof payments>();

  for (const c of contracts) {
    clientIds.add(c.client_id);
    const list = contractsByClient.get(c.client_id);
    if (list) list.push(c);
    else contractsByClient.set(c.client_id, [c]);
  }
  for (const p of payments) {
    clientIds.add(p.client_id);
    const list = paymentsByClient.get(p.client_id);
    if (list) list.push(p);
    else paymentsByClient.set(p.client_id, [p]);
  }

  let totalAgreed = 0;
  let totalPaid = 0;
  let totalOutstandingDebt = 0;
  let totalAdvanceCredit = 0;

  for (const id of clientIds) {
    const fin = calculateClientFinancials(contractsByClient.get(id) ?? [], paymentsByClient.get(id) ?? []);
    totalAgreed = roundMoney(totalAgreed + fin.totalAgreed);
    totalPaid = roundMoney(totalPaid + fin.totalPaid);
    totalOutstandingDebt = roundMoney(totalOutstandingDebt + fin.remainingBalance);
    totalAdvanceCredit = roundMoney(totalAdvanceCredit + fin.advanceCredit);
  }

  return { totalAgreed, totalPaid, totalOutstandingDebt, totalAdvanceCredit };
}

export function calculateMemberMonthlyPayroll(
  monthlySalary: number,
  expenses: Array<{ category: number; amount: number; expense_date: string }>,
  year: number,
  month: number
): { monthlySalary: number; monthAdvances: number; netRemaining: number; overdrawn: number } {
  const safeSalary = roundMoney(Math.max(0, Number(monthlySalary) || 0));
  const monthAdvances = roundMoney(
    expenses
      .filter((e) => {
        if (e.category !== 1 || !(Number(e.amount) > 0)) return false;
        const rawDate = String(e.expense_date ?? '').trim();
        const isoPrefix = /^(\d{4})-(\d{2})-\d{2}/.exec(rawDate);
        if (isoPrefix) {
          return Number(isoPrefix[1]) === year && Number(isoPrefix[2]) === month;
        }
        const dt = new Date(rawDate);
        return !Number.isNaN(dt.getTime()) && dt.getFullYear() === year && dt.getMonth() + 1 === month;
      })
      .reduce((acc, e) => acc + (Number(e.amount) || 0), 0)
  );
  return {
    monthlySalary: safeSalary,
    monthAdvances,
    netRemaining: roundMoney(Math.max(0, safeSalary - monthAdvances)),
    overdrawn: roundMoney(Math.max(0, monthAdvances - safeSalary)),
  };
}

export function calculateContractProgress(
  status: number,
  tasks: Array<{ status: number }>
): number {
  if (status === 3) return 100;
  if (tasks.length > 0) {
    const done = tasks.filter((t) => t.status === 4).length;
    return Math.round((done / tasks.length) * 100);
  }
  return status === 2 ? 35 : 15;
}

export function canCreateTeamGroup(role: UserRole): boolean {
  return role === 'admin';
}

export function countUnreadMessages(
  messages: Array<{ id: string; sender_id: string; created_at: string }>,
  currentUserId: string,
  lastReadAt?: string | null
): number {
  const threshold = lastReadAt ? new Date(lastReadAt).getTime() : 0;
  return messages.filter(
    (m) => m.sender_id !== currentUserId && new Date(m.created_at).getTime() > threshold
  ).length;
}

export function generateStrongPortalPassword(length = 12): string {
  const upper = 'ABCDEFGHJKLMNPQRSTUVWXYZ';
  const lower = 'abcdefghijkmnopqrstuvwxyz';
  const digits = '23456789';
  const symbols = '!@#$%&*';
  const all = upper + lower + digits + symbols;

  const pick = (pool: string): string => {
    const buf = new Uint32Array(1);
    globalThis.crypto.getRandomValues(buf);
    return pool[buf[0] % pool.length];
  };

  const chars: string[] = [pick(upper), pick(lower), pick(digits), pick(symbols)];
  while (chars.length < length) {
    chars.push(pick(all));
  }

  // CSPRNG Fisher-Yates shuffle
  for (let i = chars.length - 1; i > 0; i--) {
    const buf = new Uint32Array(1);
    globalThis.crypto.getRandomValues(buf);
    const j = buf[0] % (i + 1);
    [chars[i], chars[j]] = [chars[j], chars[i]];
  }
  return chars.join('');
}

export function generateSecureTrackingToken(): string {
  const bytes = new Uint8Array(16);
  globalThis.crypto.getRandomValues(bytes);
  return Array.from(bytes, (b) => b.toString(16).padStart(2, '0')).join('');
}

export function suggestPortalEmail(fullName: string, role: 'client' | 'team_member' | 'admin'): string {
  const ascii = fullName
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, '.')
    .replace(/^\.+|\.+$/g, '');
  const randBuf = new Uint32Array(1);
  globalThis.crypto.getRandomValues(randBuf);
  const slug = ascii.length >= 2 ? ascii : `user.${1000 + (randBuf[0] % 9000)}`;
  const domain = role === 'client' ? 'client.agencyos.local' : role === 'team_member' ? 'team.agencyos.local' : 'admin.agencyos.local';
  return `${slug}@${domain}`;
}

export function normalizeCustomPortalEmail(rawInput: string, role: 'client' | 'team_member' | 'admin'): string {
  const cleaned = String(rawInput ?? '').trim().toLowerCase();
  if (!cleaned || /\s/.test(cleaned)) return '';

  const fallbackDomain =
    role === 'admin'
      ? 'admin.agencyos.local'
      : role === 'client'
        ? 'client.agencyos.local'
        : 'team.agencyos.local';

  if (!cleaned.includes('@')) {
    return `${cleaned}@${fallbackDomain}`;
  }

  const parts = cleaned.split('@');
  if (parts.length !== 2 || !parts[0] || !parts[1]) return '';

  const [local, domain] = parts;
  const normalizedDomain = domain.includes('.') ? domain : `${domain}.local`;
  return `${local}@${normalizedDomain}`;
}

export function buildWhatsAppPortalInviteUrl(
  phone: string,
  portalUrl: string,
  email: string,
  _password?: string
): string {
  let digits = phone.replace(/\D/g, '');
  if (digits.startsWith('05')) digits = '970' + digits.slice(1);
  else if (digits.startsWith('5')) digits = '970' + digits;

  // ✅ SECURITY FIX (H-10): عدم تضمين كلمة المرور كنص صريح داخل معاملات رابط URL
  const msg = `مرحباً بكم في بوابة Vivid Pulse السحابية\n\nيمكنكم الدخول الآن لمتابعة العمل والتواصل المباشر معنا عبر الرابط:\n${portalUrl}\n\nبيانات الدخول الخاصة بكم:\n- البريد الإلكتروني: ${email}\n- سيتم تزويدكم بكلمة المرور المؤقتة بشكل آمن ومنفصل (ويُطلب تغييرها عند أول دخول).\n\nنتطلع دائماً لخدمتكم بأفضل جودة.`;
  return `https://api.whatsapp.com/send?phone=${digits}&text=${encodeURIComponent(msg)}`;
}

export function contractStatusLabel(status: number): string {
  switch (status) {
    case 1: return 'مسودة';
    case 2: return 'نشط (قيد التنفيذ)';
    case 3: return 'مكتمل ومسلّم';
    case 4: return 'ملغي';
    default: return 'غير محدد';
  }
}

export function taskStatusLabel(status: number): string {
  switch (status) {
    case 1: return 'قيد الانتظار';
    case 2: return 'جاري العمل';
    case 3: return 'قيد المراجعة';
    case 4: return 'مكتملة';
    case 5: return 'معلّقة';
    default: return 'غير محدد';
  }
}

export function checkStatusLabel(status: number): string {
  switch (status) {
    case 1: return 'في الخزنة';
    case 2: return 'مودع بالبنك';
    case 3: return 'تم الصرف';
    case 4: return 'مرتجع';
    default: return 'غير محدد';
  }
}

export function paymentMethodLabel(method: number): string {
  switch (method) {
    case 1: return 'كاش (نقد)';
    case 2: return 'تحويل بنكي';
    case 3: return 'تطبيق Bit';
    case 4: return 'شيك مصرفي';
    case 5: return 'بطاقة ائتمان';
    default: return 'أخرى';
  }
}

export function expenseCategoryLabel(category: number): string {
  switch (category) {
    case 1: return 'مستحقات وسلف الفريق';
    case 2: return 'اشتراكات برامج وأدوات';
    case 3: return 'معدات ومصاريف مكتبية';
    case 4: return 'حملات تسويقية وإعلانات';
    default: return 'مصروفات عامة';
  }
}

export function billingCycleLabel(cycle: number): string {
  return cycle === 2 ? 'سنوي' : 'شهري';
}

export function calculateExpenseSummary(
  expenses: Array<{ category: number; amount: number }>,
  subscriptions: Array<{ cost: number; cycle: number; is_active: boolean }>
): { totalExpenses: number; totalAdvances: number; monthlySubscriptions: number } {
  const totalExpenses = roundMoney(
    expenses.reduce((sum, e) => sum + Math.max(0, Number(e.amount) || 0), 0)
  );
  const totalAdvances = roundMoney(
    expenses
      .filter((e) => e.category === 1)
      .reduce((sum, e) => sum + Math.max(0, Number(e.amount) || 0), 0)
  );
  const monthlySubscriptions = roundMoney(
    subscriptions
      .filter((s) => s.is_active)
      .reduce((sum, s) => {
        const safeCost = Math.max(0, Number(s.cost) || 0);
        return sum + (s.cycle === 2 ? safeCost / 12 : safeCost);
      }, 0)
  );

  return {
    totalExpenses,
    totalAdvances,
    monthlySubscriptions,
  };
}

export function parsePositiveMoney(raw: string | number): number | null {
  if (typeof raw === 'number') {
    if (!Number.isFinite(raw) || raw <= 0) return null;
    return roundMoney(raw);
  }
  const normalized = String(raw ?? '')
    .trim()
    .replace(/[\u0660-\u0669]/g, (d) => String(d.charCodeAt(0) - 0x0660))
    .replace(/[\u06F0-\u06F9]/g, (d) => String(d.charCodeAt(0) - 0x06f0))
    .replace(/٫/g, '.')
    .replace(/[,٬₪$€\s\u00A0]/g, '')
    .replace(/(?:شيكل|شاقل|شواكل|دولار|ils|nis|usd)$/i, '');
  if (!normalized) return null;
  const n = Number(normalized);
  if (!Number.isFinite(n) || n <= 0) return null;
  return roundMoney(n);
}

const SAFE_PORTAL_PATH_REGEX = /^(chat|deliverables)\/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\/[a-zA-Z0-9._-]+$/i;

export function isSafePortalStoragePath(path: string, expectedPrefix?: 'chat' | 'deliverables'): boolean {
  const trimmed = String(path ?? '').trim();
  if (!trimmed || trimmed.includes('..') || !SAFE_PORTAL_PATH_REGEX.test(trimmed)) {
    return false;
  }
  return expectedPrefix ? trimmed.startsWith(`${expectedPrefix}/`) : true;
}

export function roleTypeLabel(roleType: number): string {
  switch (roleType) {
    case 1: return 'مدير النظام';
    case 2: return 'مبرمج';
    case 3: return 'مصمم';
    case 4: return 'مونتير';
    case 5: return 'مدير مشاريع';
    default: return 'عضو فريق';
  }
}

export function validateLoginInputs(emailRaw: string, passwordRaw: string): string | null {
  const email = String(emailRaw ?? '').trim();
  const password = String(passwordRaw ?? '');
  if (!email) return 'يرجى إدخال البريد الإلكتروني أو اسم الحساب.';
  if (/\s/.test(email) || !email.includes('@')) return 'يرجى إدخال صيغة بريد صحيحة (مثال: name@vivid.com).';
  if (!password) return 'يرجى إدخال كلمة المرور.';
  if (password.length < 6) return 'كلمة المرور يجب أن تكون 6 أحرف على الأقل.';
  return null;
}

const BLOCKED_UPLOAD_EXT_REGEX = /\.(svg|svgz|html?|xhtml|mhtml|js|mjs|cjs|jsx|ts|tsx|php|phtml|asp|aspx|jsp|exe|msi|bat|cmd|ps1|vbs|vbe|scr|com|pif|hta|jar|dll|sh)$/i;

export function validatePortalUploadFile(
  fileName: string,
  fileSize: number,
  maxBytes = 15 * 1024 * 1024
): string | null {
  const cleanName = String(fileName ?? '').trim();
  if (!cleanName) return 'اسم الملف غير صالح.';
  if (BLOCKED_UPLOAD_EXT_REGEX.test(cleanName)) {
    return 'نوع الملف غير مسموح به لأسباب أمنية (يُمنع رفع ملفات SVG/HTML أو الملفات التنفيذية).';
  }
  if (!Number.isFinite(fileSize) || fileSize <= 0) return 'الملف فارغ أو غير صالح.';
  if (fileSize > maxBytes) {
    const mb = Math.round(maxBytes / (1024 * 1024));
    return `الحد الأقصى لحجم الملف هو ${mb} ميجابايت.`;
  }
  return null;
}

export function isImageFileName(pathOrName: string): boolean {
  const clean = String(pathOrName ?? '').split('?')[0].trim().toLowerCase();
  return /\.(png|jpe?g|webp|gif|bmp)$/i.test(clean);
}

export function buildClientDirectoryItems<
  C extends { id: string; full_name: string; company_name: string; phone: string; email: string },
  Ctr extends { id: string; client_id: string; total_amount: number; status?: number },
  Pay extends { client_id: string; amount: number; is_confirmed: boolean },
  Prof extends { id: string; email: string; role: string; linked_entity_id: string | null; is_active: boolean }
>(clients: C[], contracts: Ctr[], payments: Pay[], profiles: Prof[]) {
  const ctrByClient = new Map<string, Ctr[]>();
  const payByClient = new Map<string, Pay[]>();
  const profByClient = new Map<string, Prof>();

  for (const c of contracts) {
    const arr = ctrByClient.get(c.client_id);
    if (arr) arr.push(c);
    else ctrByClient.set(c.client_id, [c]);
  }
  for (const p of payments) {
    const arr = payByClient.get(p.client_id);
    if (arr) arr.push(p);
    else payByClient.set(p.client_id, [p]);
  }
  for (const pr of profiles) {
    if (pr.role === 'client' && pr.linked_entity_id && !profByClient.has(pr.linked_entity_id)) {
      profByClient.set(pr.linked_entity_id, pr);
    }
  }

  return clients.map((client) => {
    const clientContracts = ctrByClient.get(client.id) ?? [];
    const clientPayments = payByClient.get(client.id) ?? [];
    const financials = calculateClientFinancials(clientContracts, clientPayments);
    const portalAccount = profByClient.get(client.id) ?? null;

    return {
      ...client,
      contractsCount: clientContracts.filter((c) => c.status !== 4).length,
      totalDeals: financials.totalAgreed,
      totalPaid: financials.totalPaid,
      remainingBalance: financials.remainingBalance,
      advanceCredit: financials.advanceCredit,
      portalAccount,
    };
  });
}

export function buildTeamDirectoryItems<
  M extends {
    id: string;
    full_name: string;
    role_type: number;
    custom_role_key?: string;
    custom_role_title?: string;
    monthly_rate_or_salary: number;
    is_active: boolean;
  },
  T extends { assigned_to_user_id: string; status: number },
  Prof extends { id: string; email: string; role: string; linked_entity_id: string | null; is_active: boolean }
>(
  members: M[],
  tasks: T[],
  profiles: Prof[],
  customRoles: CustomRoleMeta[] = [],
  memberRoleMap: Record<string, { key: string; title: string }> = {}
) {
  const tasksByMember = new Map<string, { open: number; completed: number }>();
  const profByMember = new Map<string, Prof>();

  for (const t of tasks) {
    const cur = tasksByMember.get(t.assigned_to_user_id) ?? { open: 0, completed: 0 };
    if (t.status === 4) cur.completed++;
    else cur.open++;
    tasksByMember.set(t.assigned_to_user_id, cur);
  }
  for (const pr of profiles) {
    if ((pr.role === 'team_member' || pr.role === 'admin') && pr.linked_entity_id && !profByMember.has(pr.linked_entity_id)) {
      profByMember.set(pr.linked_entity_id, pr);
    }
  }

  return members.map((member) => {
    const stats = tasksByMember.get(member.id) ?? { open: 0, completed: 0 };
    const portalAccount = profByMember.get(member.id) ?? null;
    const roleBadge = resolveMemberRoleBadge(member, customRoles, memberRoleMap);

    return {
      ...member,
      roleLabel: roleBadge.title,
      roleColorHex: roleBadge.colorHex,
      roleIcon: roleBadge.icon,
      isCustomRole: roleBadge.isCustom,
      openTasksCount: stats.open,
      completedTasksCount: stats.completed,
      portalAccount,
    };
  });
}

export function createCoalescedRefresher(
  fn: () => Promise<void> | void,
  delayMs = 650
): { trigger: () => void; dispose: () => void } {
  let timer: ReturnType<typeof setTimeout> | null = null;
  let inFlight = false;
  let pendingAfterFlight = false;
  let disposed = false;

  const execute = async () => {
    if (disposed) return;
    if (inFlight) {
      pendingAfterFlight = true;
      return;
    }
    inFlight = true;
    try {
      await fn();
    } catch {
      // Swallow transient network/refresh failures so queued triggers recover cleanly
    } finally {
      inFlight = false;
      if (pendingAfterFlight && !disposed) {
        pendingAfterFlight = false;
        trigger();
      }
    }
  };

  const trigger = () => {
    if (disposed) return;
    if (inFlight) {
      pendingAfterFlight = true;
      return;
    }
    if (timer !== null) {
      clearTimeout(timer);
    }
    timer = setTimeout(() => {
      timer = null;
      void execute();
    }, delayMs);
  };

  const dispose = () => {
    disposed = true;
    if (timer !== null) {
      clearTimeout(timer);
      timer = null;
    }
  };

  return { trigger, dispose };
}

export function calculateContractProfitability(
  totalAmount: number,
  tasksWithRates: Array<{
    actual_hours_spent: number;
    hourly_rate?: number;
    is_timer_running?: boolean;
    timer_started_at?: string | null;
  }>,
  status?: number,
  nowIso?: string
) {
  const safeTotal = status === 4 ? 0 : roundMoney(Math.max(0, Number(totalAmount || 0)));
  const effectiveNow = nowIso ?? new Date().toISOString();
  let totalHours = 0;
  const laborCost = roundMoney(
    tasksWithRates.reduce((sum, t) => {
      const rate = Number(t.hourly_rate);
      const safeRate = Number.isFinite(rate) && rate > 0 ? rate : 50;
      const baseHours = Math.max(0, Number(t.actual_hours_spent || 0));
      const liveHours =
        t.is_timer_running && t.timer_started_at
          ? computeElapsedHoursDelta(t.timer_started_at, effectiveNow)
          : 0;
      const taskHours = baseHours + liveHours;
      totalHours += taskHours;
      return sum + taskHours * safeRate;
    }, 0)
  );
  const loggedHours = Math.round(totalHours * 100) / 100;
  const netProfit = roundMoney(safeTotal - laborCost);
  const marginPct =
    status === 4
      ? 0
      : safeTotal > 0
        ? Math.round((netProfit / safeTotal) * 1000) / 10
        : laborCost > 0
          ? -100
          : 0;
  return { laborCost, netProfit, marginPct, loggedHours };
}

export function computeTeamWorkload<
  M extends { id: string; full_name: string },
  T extends { assigned_to_user_id: string; status: number; estimated_hours: number }
>(members: M[], tasks: T[]) {
  return members.map((m) => {
    const mine = tasks.filter((t) => t.assigned_to_user_id === m.id && t.status !== 4);
    const estimatedHours = Math.round(mine.reduce((s, t) => s + Number(t.estimated_hours || 0), 0) * 10) / 10;
    const loadPct = Math.min(100, Math.round((estimatedHours / 40) * 100));
    return {
      memberId: m.id,
      fullName: m.full_name,
      openTasks: mine.length,
      estimatedHours,
      loadPct,
    };
  });
}

export function computeElapsedHoursDelta(startedIso: string, endedIso: string): number {
  const startMs = Date.parse(startedIso);
  const endMs = Date.parse(endedIso);
  if (Number.isNaN(startMs) || Number.isNaN(endMs) || endMs <= startMs) return 0;
  const hrs = Math.round(((endMs - startMs) / 3600000) * 100) / 100;
  return hrs < 0.01 && endMs - startMs >= 10000 ? 0.01 : hrs;
}

export function canTogglePortalAccount(
  target: { id: string; role: string; is_active: boolean },
  callerId: string | undefined | null,
  allProfiles: Array<{ id: string; role: string; is_active: boolean }>
): boolean {
  if (!target || !target.id) return false;
  if (callerId && target.id === callerId) return false;
  if (target.role === 'admin' && target.is_active) {
    const activeAdminsCount = allProfiles.filter((p) => p.role === 'admin' && p.is_active).length;
    if (activeAdminsCount <= 1) return false;
  }
  return true;
}

export function isAudioFileName(pathOrName: string): boolean {
  const clean = String(pathOrName ?? '').split('?')[0].trim().toLowerCase();
  return /\.(webm|m4a|mp3|ogg|wav)$/i.test(clean);
}

export function getMessageReadStatus(
  msgCreatedAt: string,
  senderId: string,
  memberships: Array<{ user_id: string; last_read_at: string }>
): 'شوهد' | 'تم الإرسال' {
  const msgMs = Date.parse(msgCreatedAt);
  if (Number.isNaN(msgMs)) return 'تم الإرسال';
  const seenByOther = memberships.some(
    (m) => m.user_id !== senderId && Date.parse(m.last_read_at || '') >= msgMs
  );
  return seenByOther ? 'شوهد' : 'تم الإرسال';
}

function escapeHtml(raw: string): string {
  return String(raw ?? '')
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;')
    .replaceAll("'", '&#39;');
}

export function buildPrintableMonthlyReportHtml(input: {
  clientName: string;
  monthLabel: string;
  totalDeals: number;
  totalPaid: number;
  remainingBalance: number;
  tasks: Array<{ title: string; statusLabel: string; progress_percentage: number }>;
  payments: Array<{ payment_date: string; amount: number; methodLabel: string }>;
  logoUrl?: string;
}): string {
  const safeLogoUrl = escapeHtml(
    input.logoUrl && /^https?:\/\/|^\/brand\//i.test(input.logoUrl.trim())
      ? input.logoUrl.trim()
      : '/brand/vivid-pulse-full.png'
  );
  const tasksHtml =
    input.tasks.length === 0
      ? '<tr><td colspan="3">لا توجد مهام مسجلة لهذه الفترة</td></tr>'
      : input.tasks
        .map(
          (t) =>
            `<tr><td>${escapeHtml(t.title)}</td><td>${escapeHtml(t.statusLabel)}</td><td>${Number(t.progress_percentage || 0)}%</td></tr>`
        )
        .join('');

  const paymentsHtml =
    input.payments.length === 0
      ? '<tr><td colspan="3">لا توجد دفعات مؤكدة لهذه الفترة</td></tr>'
      : input.payments
        .map(
          (p) =>
            `<tr><td>${escapeHtml(safeDateSlice(p.payment_date))}</td><td>${escapeHtml(formatIls(p.amount))}</td><td>${escapeHtml(p.methodLabel)}</td></tr>`
        )
        .join('');

  return `<!doctype html>
<html lang="ar" dir="rtl">
<head>
  <meta charset="utf-8" />
  <title>Vivid Pulse — ${escapeHtml(input.monthLabel)} — ${escapeHtml(input.clientName)}</title>
  <style>
    @page { size: A4; margin: 12mm; }
    * { box-sizing: border-box; }
    body {
      font-family: 'Cairo', system-ui, -apple-system, 'Segoe UI', sans-serif;
      color: #0f172a;
      padding: 20px;
      margin: 0;
      direction: rtl;
      background: #fff;
      -webkit-print-color-adjust: exact;
      print-color-adjust: exact;
    }
    .head {
      display: flex;
      justify-content: space-between;
      align-items: center;
      gap: 14px;
      border-bottom: 2px solid #1e40af;
      padding-bottom: 14px;
      margin-bottom: 18px;
      break-inside: avoid;
      page-break-inside: avoid;
    }
    .brand-lockup { display: flex; align-items: center; gap: 12px; }
    .brand-logo { max-height: 64px; max-width: 150px; width: auto; height: auto; object-fit: contain; display: block; }
    .brand { font-size: 20px; font-weight: 900; color: #1e40af; }
    .tag { font-size: 11.5px; color: #d97706; font-weight: 700; }
    .grid {
      display: grid;
      grid-template-columns: repeat(3, 1fr);
      gap: 12px;
      margin-bottom: 18px;
      break-inside: avoid;
      page-break-inside: avoid;
    }
    .box {
      border: 1px solid #e2e8f0;
      border-radius: 12px;
      padding: 12px;
      background: #f8fafc;
      break-inside: avoid;
      page-break-inside: avoid;
    }
    .lbl { font-size: 12px; color: #64748b; }
    .val { font-size: 18px; font-weight: 800; margin-top: 4px; direction: ltr; display: inline-block; }
    h3 {
      margin: 16px 0 8px 0;
      font-size: 14.5px;
      color: #1e3a8a;
      break-after: avoid;
      page-break-after: avoid;
    }
    table { width: 100%; border-collapse: collapse; margin-bottom: 14px; }
    thead { display: table-header-group; }
    tr { break-inside: avoid; page-break-inside: avoid; }
    th, td { border: 1px solid #e2e8f0; padding: 8px 10px; text-align: right; font-size: 12.5px; }
    th { background: #1e293b; color: #fff; }
    .report-footer {
      margin-top: 18px;
      padding-top: 10px;
      border-top: 1px solid #e2e8f0;
      font-size: 11px;
      color: #64748b;
      text-align: center;
      break-inside: avoid;
      page-break-inside: avoid;
    }
    @media print {
      body { padding: 0; }
      .no-print { display: none !important; }
    }
  </style>
</head>
<body>
  <div class="head">
    <div class="brand-lockup">
      <img class="brand-logo" src="${safeLogoUrl}" alt="Vivid Pulse" />
      <div>
        <div class="brand">Vivid Pulse</div>
        <div class="tag">Brand. Strategy. Digital.</div>
      </div>
    </div>
    <div style="text-align:left; font-size:13px;">
      <strong>التقرير الشهري وكشف الحساب</strong><br />
      <span>${escapeHtml(input.clientName)} • ${escapeHtml(input.monthLabel)}</span>
    </div>
  </div>
  <div class="grid">
    <div class="box"><div class="lbl">إجمالي العقود</div><div class="val">${escapeHtml(formatIls(input.totalDeals))}</div></div>
    <div class="box"><div class="lbl">إجمالي المدفوع</div><div class="val" style="color:#059669;">${escapeHtml(formatIls(input.totalPaid))}</div></div>
    <div class="box"><div class="lbl">الرصيد المتبقي</div><div class="val" style="color:#d97706;">${escapeHtml(formatIls(input.remainingBalance))}</div></div>
  </div>
  <h3>المخرجات والمراحل</h3>
  <table><thead><tr><th>المرحلة</th><th>الحالة</th><th>الإنجاز</th></tr></thead><tbody>${tasksHtml}</tbody></table>
  <h3>الدفعات المالية المؤكدة</h3>
  <table><thead><tr><th>التاريخ</th><th>المبلغ</th><th>طريقة الدفع</th></tr></thead><tbody>${paymentsHtml}</tbody></table>
  <div class="report-footer">صادر وموثق إلكترونياً عبر منظومة Vivid Pulse السحابية</div>
  <div class="no-print" style="margin-top:16px; text-align:center;">
    <button onclick="window.print()" style="padding:10px 22px; background:#1e40af; color:#fff; border:none; border-radius:8px; cursor:pointer; font-weight:700;">حفظ كـ PDF / طباعة A4</button>
  </div>
</body>
</html>`;
}

export type TaskFilterMode =
  | 'all'
  | 'open'
  | 'pending'
  | 'in_progress'
  | 'under_review'
  | 'blocked'
  | 'overdue'
  | 'completed';

export function filterTeamTasks<
  T extends {
    title?: string | null;
    description?: string | null;
    status: number;
    deadline?: string | null;
  },
>(tasks: T[], mode: TaskFilterMode, search = '', nowDate: Date = new Date()): T[] {
  const q = search.trim().toLowerCase();
  const todayYmd = `${nowDate.getFullYear()}-${String(nowDate.getMonth() + 1).padStart(2, '0')}-${String(
    nowDate.getDate()
  ).padStart(2, '0')}`;

  return tasks.filter((t) => {
    if (mode === 'open') {
      if (t.status !== 1 && t.status !== 2 && t.status !== 3) return false;
    } else if (mode === 'pending') {
      if (t.status !== 1) return false;
    } else if (mode === 'in_progress') {
      if (t.status !== 2) return false;
    } else if (mode === 'under_review') {
      if (t.status !== 3) return false;
    } else if (mode === 'blocked') {
      if (t.status !== 5) return false;
    } else if (mode === 'completed') {
      if (t.status !== 4) return false;
    } else if (mode === 'overdue') {
      const deadlineYmd = (t.deadline ?? '').slice(0, 10);
      if (t.status === 4 || deadlineYmd.length !== 10 || deadlineYmd >= todayYmd) return false;
    }

    if (!q) return true;
    const title = (t.title ?? '').toLowerCase();
    const desc = (t.description ?? '').toLowerCase();
    return title.includes(q) || desc.includes(q);
  });
}
