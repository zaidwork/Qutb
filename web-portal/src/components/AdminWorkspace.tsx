import { lazy, Suspense, useEffect, useMemo, useState } from 'react';
import {
  BarChart3,
  FolderKanban,
  KeyRound,
  MessageCircle,
  ShieldCheck,
  Sparkles,
  UserPlus,
  Wallet,
  Check,
  X,
  RefreshCw,
  Lock,
  Unlock,
  Receipt,
  CreditCard,
  Plus,
  Copy,
  Users,
  Phone,
  Building2,
} from 'lucide-react';
import { invokeAdminManageUsers, supabase } from '../lib/supabase';
import {
  allocateClientPaymentsToContracts,
  billingCycleLabel,
  buildClientDirectoryItems,
  buildTeamDirectoryItems,
  buildWhatsAppPortalInviteUrl,
  calculateAgencyFinancialSummary,
  canTogglePortalAccount,
  calculateContractProfitability,
  calculateContractProgress,
  calculateExpenseSummary,
  checkStatusLabel,
  contractStatusLabel,
  createCoalescedRefresher,
  expenseCategoryLabel,
  formatIls,
  generateStrongPortalPassword,
  normalizeCustomPortalEmail,
  parseCustomFields,
  parseCustomRoles,
  parseMemberCustomRoleMap,
  parsePositiveMoney,
  safeDateSlice,
  subscribeOnlineVisibility,
  suggestPortalEmail,
} from '../lib/portalLogic';
import { ChatCenter } from './ChatCenter';
import {
  AdminOperationsSection,
  revertCheckStatusSupabase,
  settleCheckToPaymentSupabase,
  updateCheckDetailsSupabase,
} from './AdminOperationsSection';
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
} from '../types/portal';

const ZaidAiWorkspace = lazy(() =>
  import('./ZaidAiWorkspace').then((m) => ({ default: m.ZaidAiWorkspace }))
);

interface AdminWorkspaceProps {
  profile: Profile;
  onNotify: (msg: string, tone?: 'success' | 'error') => void;
}

type AdminTab = 'overview' | 'zaid' | 'directory' | 'projects' | 'expenses' | 'advances' | 'accounts' | 'chat';

export function AdminWorkspace({ profile, onNotify }: AdminWorkspaceProps) {
  const tabStorageKey = `vp_admin_tab_${profile.id}`;
  const [tab, setTab] = useState<AdminTab>(() => {
    try {
      const saved = sessionStorage.getItem(tabStorageKey) as AdminTab | null;
      return saved || 'overview';
    } catch {
      return 'overview';
    }
  });
  const [directoryGroup, setDirectoryGroup] = useState<'clients' | 'team'>('clients');
  const [directorySearch, setDirectorySearch] = useState('');
  const [debouncedDirectorySearch, setDebouncedDirectorySearch] = useState('');
  const [settlingCheckId, setSettlingCheckId] = useState<string | null>(null);
  const [checkFilter, setCheckFilter] = useState<'all' | 1 | 2 | 3 | 4>('all');
  const [editingCheck, setEditingCheck] = useState<BankCheckRow | null>(null);
  const [editChkNum, setEditChkNum] = useState('');
  const [editChkBank, setEditChkBank] = useState('');
  const [editChkBranch, setEditChkBranch] = useState('');
  const [editChkDrawer, setEditChkDrawer] = useState('');
  const [editChkAmount, setEditChkAmount] = useState('');
  const [editChkDueDate, setEditChkDueDate] = useState('');
  const [editChkStatus, setEditChkStatus] = useState<1 | 2 | 3 | 4>(1);
  const [editChkContractId, setEditChkContractId] = useState('');
  const [editChkNotes, setEditChkNotes] = useState('');
  const [editChkBusy, setEditChkBusy] = useState(false);
  const [reviewingAdvanceId, setReviewingAdvanceId] = useState<string | null>(null);
  const [accountActionBusy, setAccountActionBusy] = useState(false);

  const [clients, setClients] = useState<ClientRow[]>([]);
  const [members, setMembers] = useState<TeamMemberRow[]>([]);
  const [contracts, setContracts] = useState<ContractRow[]>([]);
  const [tasks, setTasks] = useState<TaskItemRow[]>([]);
  const [payments, setPayments] = useState<PaymentRecordRow[]>([]);
  const [checks, setChecks] = useState<BankCheckRow[]>([]);
  const [expenses, setExpenses] = useState<CompanyExpenseRow[]>([]);
  const [subscriptions, setSubscriptions] = useState<SubscriptionItemRow[]>([]);
  const [advances, setAdvances] = useState<AdvanceRequestRow[]>([]);
  const [leads, setLeads] = useState<LeadProposalRow[]>([]);
  const [profiles, setProfiles] = useState<Profile[]>([]);
  const [extensions, setExtensions] = useState<AgencyCustomExtensionRow[]>([]);
  const [customValues, setCustomValues] = useState<EntityCustomValueRow[]>([]);

  // Expense & Subscription creation state
  const [expTitle, setExpTitle] = useState('');
  const [expAmount, setExpAmount] = useState('');
  const [expCategory, setExpCategory] = useState<number>(5);
  const [expMemberId, setExpMemberId] = useState('');
  const [expDate, setExpDate] = useState(() => new Date().toISOString().slice(0, 10));
  const [expNotes, setExpNotes] = useState('');
  const [expBusy, setExpBusy] = useState(false);

  const [subName, setSubName] = useState('');
  const [subCost, setSubCost] = useState('');
  const [subCycle, setSubCycle] = useState<number>(1);
  const [subRenewalDate, setSubRenewalDate] = useState(() => new Date().toISOString().slice(0, 10));
  const [subCard, setSubCard] = useState('بطاقة الشركة');
  const [subNotes, setSubNotes] = useState('');
  const [subBusy, setSubBusy] = useState(false);

  // Provisioning form
  const [provRole, setProvRole] = useState<'client' | 'team_member' | 'admin'>('client');
  const [provEntityId, setProvEntityId] = useState('');
  const [provFullName, setProvFullName] = useState('');
  const [provEmail, setProvEmail] = useState('');
  const [provPassword, setProvPassword] = useState(() => generateStrongPortalPassword(12));
  const [provBusy, setProvBusy] = useState(false);
  const [lastProvisionedInvite, setLastProvisionedInvite] = useState<{ phone: string; email: string; password: string } | null>(null);

  // Reset Password modal
  const [resetTarget, setResetTarget] = useState<Profile | null>(null);
  const [resetPasswordVal, setResetPasswordVal] = useState(() => generateStrongPortalPassword(12));

  useEffect(() => {
    try {
      sessionStorage.setItem(tabStorageKey, tab);
    } catch { }
  }, [tab, tabStorageKey]);

  const loadAll = async () => {
    const [
      { data: cData },
      { data: mData },
      { data: ctrData },
      { data: tData },
      { data: pData },
      { data: chData },
      { data: eData },
      { data: sData },
      { data: advData },
      { data: leadData },
      profRes,
    ] = await Promise.all([
      supabase.from('clients').select('*').order('full_name'),
      supabase.from('team_members').select('*').order('full_name'),
      supabase.from('contracts').select('*').order('created_at', { ascending: false }),
      supabase.from('task_items').select('*').order('deadline'),
      supabase.from('payment_records').select('*').order('payment_date', { ascending: false }),
      supabase.from('bank_checks').select('*').order('due_date'),
      supabase.from('company_expenses').select('*').order('expense_date', { ascending: false }),
      supabase.from('subscription_items').select('*').order('next_renewal_date', { ascending: true }),
      supabase.from('advance_requests').select('*').order('created_at', { ascending: false }),
      supabase.from('lead_proposals').select('*').order('created_at', { ascending: false }),
      invokeAdminManageUsers<{ profiles: Profile[] }>({ action: 'list_profiles' }),
    ]);

    if (cData) setClients(cData as ClientRow[]);
    if (mData) setMembers(mData as TeamMemberRow[]);
    if (ctrData) setContracts(ctrData as ContractRow[]);
    if (tData) setTasks(tData as TaskItemRow[]);
    if (pData) setPayments(pData as PaymentRecordRow[]);
    if (chData) setChecks(chData as BankCheckRow[]);
    if (eData) setExpenses(eData as CompanyExpenseRow[]);
    if (sData) setSubscriptions(sData as SubscriptionItemRow[]);
    if (advData) setAdvances(advData as AdvanceRequestRow[]);
    if (leadData) setLeads(leadData as LeadProposalRow[]);
    if (profRes.ok && profRes.profiles) setProfiles(profRes.profiles);

    // Optional live Zaid extensions & custom values sync (gracefully ignored if migration not yet applied)
    try {
      const [{ data: extData }, { data: cvData }] = await Promise.all([
        supabase.from('agency_custom_extensions').select('*').eq('is_enabled', true),
        supabase.from('entity_custom_values').select('*'),
      ]);
      if (extData) setExtensions(extData as AgencyCustomExtensionRow[]);
      if (cvData) setCustomValues(cvData as EntityCustomValueRow[]);
    } catch { /* optional tables not provisioned yet */ }
  };

  useEffect(() => {
    void loadAll();
    const refresher = createCoalescedRefresher(loadAll, 700);
    const channel = supabase
      .channel(`admin-live-${profile.id}`)
      .on('postgres_changes', { event: '*', schema: 'public', table: 'clients' }, () => refresher.trigger())
      .on('postgres_changes', { event: '*', schema: 'public', table: 'team_members' }, () => refresher.trigger())
      .on('postgres_changes', { event: '*', schema: 'public', table: 'profiles' }, () => refresher.trigger())
      .on('postgres_changes', { event: '*', schema: 'public', table: 'contracts' }, () => refresher.trigger())
      .on('postgres_changes', { event: '*', schema: 'public', table: 'payment_records' }, () => refresher.trigger())
      .on('postgres_changes', { event: '*', schema: 'public', table: 'bank_checks' }, () => refresher.trigger())
      .on('postgres_changes', { event: '*', schema: 'public', table: 'advance_requests' }, () => refresher.trigger())
      .on('postgres_changes', { event: '*', schema: 'public', table: 'task_items' }, () => refresher.trigger())
      .on('postgres_changes', { event: '*', schema: 'public', table: 'company_expenses' }, () => refresher.trigger())
      .on('postgres_changes', { event: '*', schema: 'public', table: 'subscription_items' }, () => refresher.trigger())
      .on('postgres_changes', { event: '*', schema: 'public', table: 'lead_proposals' }, () => refresher.trigger())
      .on('postgres_changes', { event: '*', schema: 'public', table: 'agency_custom_extensions' }, () => refresher.trigger())
      .on('postgres_changes', { event: '*', schema: 'public', table: 'entity_custom_values' }, () => refresher.trigger())
      .subscribe();

    const unsubSync = subscribeOnlineVisibility(() => refresher.trigger());
    return () => {
      unsubSync();
      refresher.dispose();
      void supabase.removeChannel(channel);
    };
  }, [profile.id]);

  useEffect(() => {
    const t = window.setTimeout(() => setDebouncedDirectorySearch(directorySearch), 220);
    return () => window.clearTimeout(t);
  }, [directorySearch]);

  const agencySummary = useMemo(
    () => calculateAgencyFinancialSummary(clients, contracts, payments),
    [clients, contracts, payments]
  );
  const contractAlloc = useMemo(
    () => allocateClientPaymentsToContracts(contracts, payments),
    [contracts, payments]
  );
  const totalDeals = agencySummary.totalAgreed;
  const totalPaid = agencySummary.totalPaid;
  const totalRemaining = agencySummary.totalOutstandingDebt;
  const expenseSummary = useMemo(() => calculateExpenseSummary(expenses, subscriptions), [expenses, subscriptions]);
  const pendingAdvancesCount = advances.filter((a) => a.status === 'pending').length;

  const clientDirectory = useMemo(() => {
    const all = buildClientDirectoryItems(clients, contracts, payments, profiles);
    const q = debouncedDirectorySearch.trim().toLowerCase();
    if (!q) return all;
    return all.filter(
      (c) =>
        c.full_name.toLowerCase().includes(q) ||
        c.company_name.toLowerCase().includes(q) ||
        c.phone.toLowerCase().includes(q) ||
        c.email.toLowerCase().includes(q)
    );
  }, [clients, contracts, payments, profiles, debouncedDirectorySearch]);

  const customRoles = useMemo(() => parseCustomRoles(extensions), [extensions]);
  const memberRoleMap = useMemo(() => parseMemberCustomRoleMap(extensions), [extensions]);
  const clientCustomFields = useMemo(() => parseCustomFields(extensions, 'client').filter((f) => f.showInCard), [extensions]);
  const clientCustomValuesById = useMemo(() => {
    const map = new Map<string, Record<string, string>>();
    for (const v of customValues) {
      if (v.entity_type !== 'client' || !v.field_value) continue;
      const cur = map.get(v.entity_id) ?? {};
      cur[v.field_key] = v.field_value;
      map.set(v.entity_id, cur);
    }
    return map;
  }, [customValues]);

  const teamDirectory = useMemo(() => {
    const all = buildTeamDirectoryItems(members, tasks, profiles, customRoles, memberRoleMap);
    const q = debouncedDirectorySearch.trim().toLowerCase();
    if (!q) return all;
    return all.filter((m) => m.full_name.toLowerCase().includes(q) || m.roleLabel.toLowerCase().includes(q) || m.email.toLowerCase().includes(q));
  }, [members, tasks, profiles, customRoles, memberRoleMap, debouncedDirectorySearch]);

  const jumpToProvisionForEntity = (role: 'client' | 'team_member', entityId: string) => {
    setProvRole(role);
    setProvEntityId(entityId);
    if (role === 'client') {
      const c = clients.find((x) => x.id === entityId);
      if (c) {
        setProvFullName(c.full_name);
        setProvEmail(c.email ? normalizeCustomPortalEmail(c.email, 'client') : suggestPortalEmail(c.full_name, 'client'));
      }
    } else {
      const m = members.find((x) => x.id === entityId);
      if (m) {
        setProvFullName(m.full_name);
        setProvEmail(m.email ? normalizeCustomPortalEmail(m.email, 'team_member') : suggestPortalEmail(m.username || m.full_name, 'team_member'));
      }
    }
    setProvPassword(generateStrongPortalPassword(12));
    setTab('accounts');
  };

  const handleCreateExpense = async (e: React.FormEvent) => {
    e.preventDefault();
    const validAmount = parsePositiveMoney(expAmount);
    if (!expTitle.trim()) {
      onNotify('يرجى كتابة عنوان أو بيان المصروف.', 'error');
      return;
    }
    if (!validAmount) {
      onNotify('يرجى إدخال مبلغ مصروف أكبر من صفر.', 'error');
      return;
    }

    const parsedExpDate = new Date(`${expDate}T12:00:00Z`);
    if (!expDate || Number.isNaN(parsedExpDate.getTime())) {
      onNotify('يرجى تحديد تاريخ صالح للمصروف.', 'error');
      return;
    }

    setExpBusy(true);
    try {
      const { error } = await supabase.from('company_expenses').insert({
        title: expTitle.trim(),
        category: expCategory,
        amount: validAmount,
        expense_date: parsedExpDate.toISOString(),
        team_member_id: expMemberId || null,
        notes: expNotes.trim(),
      });
      if (error) {
        onNotify(error.message, 'error');
        return;
      }
      setExpTitle('');
      setExpAmount('');
      setExpMemberId('');
      setExpNotes('');
      onNotify('تم تسجيل المصروف وسيتزامن مع الديسكتوب دون تكرار.');
      await loadAll();
    } finally {
      setExpBusy(false);
    }
  };

  const handleCreateSubscription = async (e: React.FormEvent) => {
    e.preventDefault();
    const validCost = parsePositiveMoney(subCost);
    if (!subName.trim()) {
      onNotify('يرجى إدخال اسم الخدمة أو الاشتراك.', 'error');
      return;
    }
    if (validCost === null) {
      onNotify('يرجى إدخال تكلفة صالحة للاشتراك.', 'error');
      return;
    }

    const parsedRenewDate = new Date(`${subRenewalDate}T12:00:00Z`);
    if (!subRenewalDate || Number.isNaN(parsedRenewDate.getTime())) {
      onNotify('يرجى تحديد تاريخ تجديد صالح.', 'error');
      return;
    }

    setSubBusy(true);
    try {
      const { error } = await supabase.from('subscription_items').insert({
        service_name: subName.trim(),
        cost: validCost,
        cycle: subCycle,
        next_renewal_date: parsedRenewDate.toISOString(),
        payment_card_or_method: subCard.trim() || 'بطاقة الشركة',
        alert_days_before: 3,
        is_active: true,
        notes: subNotes.trim(),
      });
      if (error) {
        onNotify(error.message, 'error');
        return;
      }
      setSubName('');
      setSubCost('');
      setSubNotes('');
      onNotify('تمت إضافة الاشتراك السحابي بنجاح.');
      await loadAll();
    } finally {
      setSubBusy(false);
    }
  };

  const handleToggleSubscription = async (sub: SubscriptionItemRow) => {
    const { error } = await supabase
      .from('subscription_items')
      .update({ is_active: !sub.is_active })
      .eq('id', sub.id);
    if (error) onNotify(error.message, 'error');
    else {
      onNotify(!sub.is_active ? 'تم تفعيل الاشتراك.' : 'تم إيقاف تجديد الاشتراك.');
      await loadAll();
    }
  };

  const handleSelectEntity = (entityId: string) => {
    setProvEntityId(entityId);
    if (provRole === 'client') {
      const c = clients.find((x) => x.id === entityId);
      if (c) {
        setProvFullName(c.full_name);
        setProvEmail(suggestPortalEmail(c.full_name, 'client'));
      }
    } else if (provRole === 'team_member') {
      const m = members.find((x) => x.id === entityId);
      if (m) {
        setProvFullName(m.full_name);
        setProvEmail(suggestPortalEmail(m.username || m.full_name, 'team_member'));
      }
    }
  };

  const normalizedProvEmail = useMemo(() => normalizeCustomPortalEmail(provEmail, provRole), [provEmail, provRole]);

  const handleProvisionAccount = async (e: React.FormEvent) => {
    e.preventDefault();
    if (provRole !== 'admin' && !provEntityId) {
      onNotify(provRole === 'client' ? 'يرجى اختيار سجل العميل لربط الحساب به.' : 'يرجى اختيار سجل عضو الفريق لربط الحساب به.', 'error');
      return;
    }
    if (!provFullName.trim()) {
      onNotify('يرجى إدخال الاسم الظاهر للحساب.', 'error');
      return;
    }
    if (!normalizedProvEmail) {
      onNotify('يرجى إدخال البريد الإلكتروني أو اسم مستخدم بدون مسافات.', 'error');
      return;
    }
    if (provPassword.length < 6) {
      onNotify('كلمة المرور يجب أن تكون 6 أحرف على الأقل.', 'error');
      return;
    }

    setProvBusy(true);
    try {
      const res = await invokeAdminManageUsers<{ profile?: Profile }>({
        action: 'provision_user',
        email: normalizedProvEmail,
        password: provPassword,
        full_name: provFullName.trim(),
        role: provRole,
        linked_entity_id: provRole === 'admin' ? null : (provEntityId || null),
        must_change_password: false,
      });

      if (!res.ok) {
        onNotify(res.message ?? 'تعذر إنشاء الحساب', 'error');
        return;
      }

      const targetPhone =
        provRole === 'client'
          ? (clients.find((c) => c.id === provEntityId)?.phone ?? '')
          : provRole === 'team_member'
            ? (members.find((m) => m.id === provEntityId)?.phone ?? '')
            : '';

      setLastProvisionedInvite({ phone: targetPhone, email: normalizedProvEmail, password: provPassword });
      setProvPassword(generateStrongPortalPassword(12));
      setProvEntityId('');
      setProvFullName('');
      setProvEmail('');
      onNotify('تم إنشاء وتفعيل حساب البوابة فوراً بدون تأكيد بريد.');
      await loadAll();
    } finally {
      setProvBusy(false);
    }
  };

  const handleResetPassword = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!resetTarget || accountActionBusy) return;
    if (resetPasswordVal.length < 6 || resetPasswordVal.length > 128) {
      onNotify('كلمة المرور الجديدة يجب أن تكون بين 6 و 128 حرفاً.', 'error');
      return;
    }
    setAccountActionBusy(true);
    try {
      const res = await invokeAdminManageUsers({
        action: 'reset_password',
        target_user_id: resetTarget.id,
        new_password: resetPasswordVal,
      });

      if (res.ok) {
        onNotify(`تم تغيير كلمة مرور ${resetTarget.full_name} بنجاح.`);
        setResetTarget(null);
        await loadAll();
      } else {
        onNotify(res.message ?? 'فشل تغيير كلمة المرور', 'error');
      }
    } finally {
      setAccountActionBusy(false);
    }
  };

  const handleToggleActive = async (target: Profile) => {
    if (accountActionBusy) return;
    if (!canTogglePortalAccount(target, profile.id, profiles)) {
      onNotify('لا يمكن تعطيل حسابك الحالي أو آخر مدير نشط في المنظومة.', 'error');
      return;
    }
    setAccountActionBusy(true);
    try {
      const res = await invokeAdminManageUsers({
        action: 'toggle_active',
        target_user_id: target.id,
        is_active: !target.is_active,
      });
      if (res.ok) {
        onNotify(res.message ?? 'تم تحديث حالة الحساب');
        await loadAll();
      } else {
        onNotify(res.message ?? 'فشل تحديث حالة الحساب', 'error');
      }
    } finally {
      setAccountActionBusy(false);
    }
  };

  const handleReviewAdvance = async (req: AdvanceRequestRow, approve: boolean) => {
    if (reviewingAdvanceId) return;
    setReviewingAdvanceId(req.id);
    try {
      const { data, error } = await supabase.rpc('review_advance_request', {
        p_request_id: req.id,
        p_approve: approve,
        p_admin_note: approve ? 'تمت الموافقة والصرف' : 'تم الاعتذار عن الطلب حالياً',
      });

      if (error) {
        onNotify(error.message, 'error');
      } else {
        const ok = (data as { ok?: boolean })?.ok ?? true;
        onNotify(ok ? (approve ? 'تم اعتماد السلفة وقيدها كمصروف.' : 'تم رفض طلب السلفة.') : 'الطلب مراجَع مسبقاً');
        await loadAll();
      }
    } finally {
      setReviewingAdvanceId(null);
    }
  };

  return (
    <div>
      {/* شريط التبويبات الكامل لسطح المكتب فقط (يُستبدل على الهاتف بشريط سفلي وتقسيمات سريعة) */}
      <div className="nav-pills-bar desktop-only-pills">
        <button type="button" className={`nav-pill-btn ${tab === 'overview' ? 'active' : ''}`} onClick={() => setTab('overview')}>
          <BarChart3 size={15} />
          <span>نظرة عامة</span>
        </button>
        {profile.role === 'admin' && profile.is_active && (
          <button
            type="button"
            className={`nav-pill-btn nav-pill-ai ${tab === 'zaid' ? 'active' : ''}`}
            onClick={() => setTab('zaid')}
          >
            <Sparkles size={15} />
            <span>زيد AI</span>
          </button>
        )}
        <button type="button" className={`nav-pill-btn ${tab === 'directory' ? 'active' : ''}`} onClick={() => setTab('directory')}>
          <Users size={15} />
          <span>العملاء والفريق ({clients.length + members.length})</span>
        </button>
        <button type="button" className={`nav-pill-btn ${tab === 'projects' ? 'active' : ''}`} onClick={() => setTab('projects')}>
          <FolderKanban size={15} />
          <span>المشاريع والشيكات</span>
        </button>
        <button type="button" className={`nav-pill-btn ${tab === 'expenses' ? 'active' : ''}`} onClick={() => setTab('expenses')}>
          <Receipt size={15} />
          <span>المصاريف والاشتراكات</span>
        </button>
        <button type="button" className={`nav-pill-btn ${tab === 'advances' ? 'active' : ''}`} onClick={() => setTab('advances')}>
          <Wallet size={15} />
          <span>طلبات السلف {pendingAdvancesCount > 0 ? `(${pendingAdvancesCount})` : ''}</span>
        </button>
        <button type="button" className={`nav-pill-btn ${tab === 'accounts' ? 'active' : ''}`} onClick={() => setTab('accounts')}>
          <UserPlus size={15} />
          <span>الحسابات والصلاحيات</span>
        </button>
        <button type="button" className={`nav-pill-btn ${tab === 'chat' ? 'active' : ''}`} onClick={() => setTab('chat')}>
          <MessageCircle size={15} />
          <span>المراسلة والجروبات</span>
        </button>
      </div>

      {/* تقسيمات فرعية سلسة للهاتف داخل قسم المالية (مصاريف / سلف) وقسم الإدارة (العملاء والفريق / الحسابات / المراسلة) */}
      {(tab === 'expenses' || tab === 'advances') && (
        <div className="mobile-section-switcher">
          <div className="segmented-apple full-width">
            <button type="button" className={tab === 'expenses' ? 'active' : ''} onClick={() => setTab('expenses')}>
              <Receipt size={14} />
              <span>المصاريف والاشتراكات</span>
            </button>
            <button type="button" className={tab === 'advances' ? 'active' : ''} onClick={() => setTab('advances')}>
              <Wallet size={14} />
              <span>طلبات السلف {pendingAdvancesCount > 0 ? `(${pendingAdvancesCount})` : ''}</span>
            </button>
          </div>
        </div>
      )}

      {(tab === 'directory' || tab === 'accounts' || tab === 'chat') && (
        <div className="mobile-section-switcher">
          <div className="segmented-apple full-width">
            <button type="button" className={tab === 'directory' ? 'active' : ''} onClick={() => setTab('directory')}>
              <Users size={14} />
              <span>الفريق والعملاء</span>
            </button>
            <button type="button" className={tab === 'accounts' ? 'active' : ''} onClick={() => setTab('accounts')}>
              <UserPlus size={14} />
              <span>الحسابات</span>
            </button>
            <button type="button" className={tab === 'chat' ? 'active' : ''} onClick={() => setTab('chat')}>
              <MessageCircle size={14} />
              <span>المراسلة</span>
            </button>
          </div>
        </div>
      )}

      {tab === 'zaid' && profile.role === 'admin' && profile.is_active && (
        <Suspense
          fallback={
            <div className="glass-panel card-pad" style={{ textAlign: 'center', color: 'var(--text-muted)' }}>
              جاري تشغيل عقل زيد التنفيذي...
            </div>
          }
        >
          <ZaidAiWorkspace
            profile={profile}
            clients={clients}
            members={members}
            contracts={contracts}
            tasks={tasks}
            payments={payments}
            checks={checks}
            expenses={expenses}
            subscriptions={subscriptions}
            advances={advances}
            leads={leads}
            profiles={profiles}
            extensions={extensions}
            customValues={customValues}
            onReloadAll={loadAll}
            onNavigateTab={(target) => setTab((target as AdminTab) || 'overview')}
            onNotify={onNotify}
          />
        </Suspense>
      )}

      {tab === 'chat' && <ChatCenter profile={profile} onNotify={onNotify} />}

      {tab === 'directory' && (
        <div style={{ display: 'flex', flexDirection: 'column', gap: 14 }}>
          <div className="glass-panel card-pad" style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: 12 }}>
            <div className="segmented-apple">
              <button type="button" className={directoryGroup === 'clients' ? 'active' : ''} onClick={() => setDirectoryGroup('clients')}>
                العملاء ({clients.length})
              </button>
              <button type="button" className={directoryGroup === 'team' ? 'active' : ''} onClick={() => setDirectoryGroup('team')}>
                أعضاء الفريق ({members.length})
              </button>
            </div>
            <input
              type="text"
              className="apple-input"
              style={{ maxWidth: 280 }}
              placeholder={directoryGroup === 'clients' ? 'بحث بالعميل أو الشركة أو الهاتف...' : 'بحث بعضو الفريق أو التخصص...'}
              value={directorySearch}
              onChange={(e) => setDirectorySearch(e.target.value)}
            />
          </div>

          {directoryGroup === 'clients' ? (
            clientDirectory.length === 0 ? (
              <div className="glass-panel card-pad" style={{ textAlign: 'center', color: 'var(--text-muted)' }}>
                لا يوجد عملاء مطابقون — اضغط مزامنة من السستم أو تحقق من البحث.
              </div>
            ) : (
              <div className="grid-2">
                {clientDirectory.map((c) => (
                  <div key={c.id} className="glass-panel card-pad" style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
                    <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'flex-start', gap: 8 }}>
                      <div>
                        <strong style={{ fontSize: 16 }}>{c.full_name}</strong>
                        <div style={{ fontSize: 12.5, color: 'var(--text-muted)', display: 'flex', alignItems: 'center', gap: 5, marginTop: 2 }}>
                          <Building2 size={13} />
                          <span>{c.company_name || 'عميل مستقل'}</span>
                        </div>
                      </div>
                      <span className={`badge ${c.portalAccount ? 'badge-green' : 'badge-amber'}`}>
                        {c.portalAccount ? 'حساب بوابة مفعّل' : 'بدون حساب ويب'}
                      </span>
                    </div>

                    {clientCustomFields.length > 0 && clientCustomValuesById.has(c.id) && (
                      <div style={{ display: 'flex', flexWrap: 'wrap', gap: 6 }}>
                        {clientCustomFields.map((cf) => {
                          const val = clientCustomValuesById.get(c.id)?.[cf.key];
                          return val ? (
                            <span key={cf.key} className="badge badge-blue" style={{ fontSize: 11 }}>
                              ✦ {cf.label}: {val}
                            </span>
                          ) : null;
                        })}
                      </div>
                    )}

                    <div style={{ display: 'grid', gridTemplateColumns: 'repeat(3, 1fr)', gap: 8, padding: 10, borderRadius: 14, background: 'rgba(15,23,42,0.03)' }}>
                      <div>
                        <div style={{ fontSize: 11, color: 'var(--text-muted)' }}>العقود ({c.contractsCount})</div>
                        <div className="font-mono dir-ltr" style={{ fontWeight: 800, fontSize: 13 }}>{formatIls(c.totalDeals)}</div>
                      </div>
                      <div>
                        <div style={{ fontSize: 11, color: 'var(--text-muted)' }}>المدفوع</div>
                        <div className="font-mono dir-ltr" style={{ fontWeight: 800, fontSize: 13, color: 'var(--green)' }}>{formatIls(c.totalPaid)}</div>
                      </div>
                      <div>
                        <div style={{ fontSize: 11, color: 'var(--text-muted)' }}>
                          {c.advanceCredit > 0 ? 'رصيد دائن' : 'المتبقي'}
                        </div>
                        <div className="font-mono dir-ltr" style={{ fontWeight: 800, fontSize: 13, color: c.remainingBalance > 0 ? 'var(--amber)' : c.advanceCredit > 0 ? 'var(--primary-blue)' : 'var(--green)' }}>
                          {formatIls(c.advanceCredit > 0 ? c.advanceCredit : c.remainingBalance)}
                        </div>
                      </div>
                    </div>

                    <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: 8, fontSize: 12 }}>
                      <div className="font-mono dir-ltr" style={{ color: 'var(--text-muted)', display: 'flex', alignItems: 'center', gap: 5 }}>
                        <Phone size={12} />
                        <span>{c.phone || '-'}</span>
                      </div>
                      {c.portalAccount ? (
                        <div style={{ display: 'flex', gap: 6, flexWrap: 'wrap' }}>
                          <button
                            type="button"
                            className="btn-secondary"
                            onClick={() => {
                              setResetTarget(c.portalAccount as Profile);
                              setResetPasswordVal(generateStrongPortalPassword(12));
                            }}
                          >
                            <KeyRound size={13} />
                            <span>ضبط الباسورد</span>
                          </button>
                        </div>
                      ) : (
                        <button type="button" className="btn-primary" style={{ padding: '7px 13px', fontSize: 12.5 }} onClick={() => jumpToProvisionForEntity('client', c.id)}>
                          <UserPlus size={14} />
                          <span>إنشاء حساب بوابة</span>
                        </button>
                      )}
                    </div>
                  </div>
                ))}
              </div>
            )
          ) : teamDirectory.length === 0 ? (
            <div className="glass-panel card-pad" style={{ textAlign: 'center', color: 'var(--text-muted)' }}>
              لا يوجد أعضاء فريق مطابقون — تأكد من مزامنة الفريق من السستم.
            </div>
          ) : (
            <div className="grid-2">
              {teamDirectory.map((m) => (
                <div key={m.id} className="glass-panel card-pad" style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
                  <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'flex-start', gap: 8 }}>
                    <div>
                      <strong style={{ fontSize: 16 }}>{m.full_name}</strong>
                      <div style={{ marginTop: 4 }}>
                        <span
                          style={{
                            display: 'inline-flex',
                            alignItems: 'center',
                            gap: 4,
                            padding: '2px 9px',
                            borderRadius: 999,
                            fontSize: 11.5,
                            fontWeight: 700,
                            background: `${m.roleColorHex}1A`,
                            color: m.roleColorHex,
                            border: `1px solid ${m.roleColorHex}44`,
                          }}
                        >
                          <span>{m.roleIcon}</span>
                          <span>{m.roleLabel}</span>
                        </span>
                      </div>
                    </div>
                    <span className={`badge ${m.portalAccount ? 'badge-green' : 'badge-amber'}`}>
                      {m.portalAccount ? 'حساب بوابة مفعّل' : 'بدون حساب ويب'}
                    </span>
                  </div>

                  <div style={{ display: 'grid', gridTemplateColumns: 'repeat(3, 1fr)', gap: 8, padding: 10, borderRadius: 14, background: 'rgba(15,23,42,0.03)' }}>
                    <div>
                      <div style={{ fontSize: 11, color: 'var(--text-muted)' }}>الراتب</div>
                      <div className="font-mono dir-ltr" style={{ fontWeight: 800, fontSize: 13 }}>{formatIls(m.monthly_rate_or_salary)}</div>
                    </div>
                    <div>
                      <div style={{ fontSize: 11, color: 'var(--text-muted)' }}>مهام جارية</div>
                      <div className="font-mono" style={{ fontWeight: 800, fontSize: 13, color: 'var(--primary-blue)' }}>{m.openTasksCount}</div>
                    </div>
                    <div>
                      <div style={{ fontSize: 11, color: 'var(--text-muted)' }}>منجزة</div>
                      <div className="font-mono" style={{ fontWeight: 800, fontSize: 13, color: 'var(--green)' }}>{m.completedTasksCount}</div>
                    </div>
                  </div>

                  <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: 8, fontSize: 12 }}>
                    <span className="font-mono dir-ltr" style={{ color: 'var(--text-muted)' }}>{m.portalAccount?.email || m.email || m.phone || '-'}</span>
                    {m.portalAccount ? (
                      <button
                        type="button"
                        className="btn-secondary"
                        onClick={() => {
                          setResetTarget(m.portalAccount as Profile);
                          setResetPasswordVal(generateStrongPortalPassword(12));
                        }}
                      >
                        <KeyRound size={13} />
                        <span>ضبط الباسورد</span>
                      </button>
                    ) : (
                      <button type="button" className="btn-primary" style={{ padding: '7px 13px', fontSize: 12.5 }} onClick={() => jumpToProvisionForEntity('team_member', m.id)}>
                        <UserPlus size={14} />
                        <span>إنشاء حساب بوابة</span>
                      </button>
                    )}
                  </div>
                </div>
              ))}
            </div>
          )}
        </div>
      )}

      {tab === 'expenses' && (
        <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
          <div className="glass-panel card-pad" style={{ background: 'rgba(29,78,216,0.06)', borderColor: 'rgba(29,78,216,0.2)' }}>
            <strong style={{ color: 'var(--primary-blue)' }}>المزامنة الذكية بدون إدخال مزدوج (Single Entry)</strong>
            <div style={{ fontSize: 12.5, color: 'var(--text-muted)', marginTop: 4 }}>
              أي مصروف أو اشتراك أو سلفة معتمدة تُسجل هنا تتزامن تلقائياً مع الديسكتوب دون تكرار.
            </div>
          </div>

          <div className="kpi-row">
            <div className="glass-panel kpi-tile">
              <span className="kpi-lbl">إجمالي المصروفات المسجلة</span>
              <span className="kpi-val dir-ltr" style={{ color: 'var(--amber)' }}>{formatIls(expenseSummary.totalExpenses)}</span>
            </div>
            <div className="glass-panel kpi-tile">
              <span className="kpi-lbl">رواتب وسلف الفريق</span>
              <span className="kpi-val dir-ltr">{formatIls(expenseSummary.totalAdvances)}</span>
            </div>
            <div className="glass-panel kpi-tile">
              <span className="kpi-lbl">الاشتراكات الشهرية</span>
              <span className="kpi-val dir-ltr" style={{ color: 'var(--primary-blue)' }}>{formatIls(expenseSummary.monthlySubscriptions)}</span>
            </div>
          </div>

          <div className="grid-2">
            <form noValidate className="glass-panel card-pad" onSubmit={handleCreateExpense} style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
              <div style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
                <Receipt size={17} color="#1d4ed8" />
                <h3 style={{ margin: 0, fontSize: 16 }}>إضافة مصروف جديد من الويب</h3>
              </div>
              <div>
                <label style={{ fontSize: 12, fontWeight: 700 }}>بيان / عنوان المصروف</label>
                <input className="apple-input" placeholder="مثال: شحن كهرباء المكتب، فاتورة..." value={expTitle} onChange={(e) => setExpTitle(e.target.value)} />
              </div>
              <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 8 }}>
                <div>
                  <label style={{ fontSize: 12, fontWeight: 700 }}>المبلغ (₪)</label>
                  <input type="number" inputMode="decimal" className="apple-input dir-ltr font-mono" placeholder="0.00" value={expAmount} onChange={(e) => setExpAmount(e.target.value)} />
                </div>
                <div>
                  <label style={{ fontSize: 12, fontWeight: 700 }}>التصنيف</label>
                  <select className="apple-select" value={expCategory} onChange={(e) => setExpCategory(Number(e.target.value))}>
                    <option value={1}>مستحقات وسلف الفريق</option>
                    <option value={2}>اشتراكات برامج وأدوات</option>
                    <option value={3}>معدات ومصاريف مكتبية</option>
                    <option value={4}>حملات تسويقية وإعلانات</option>
                    <option value={5}>مصروفات عامة</option>
                  </select>
                </div>
              </div>
              <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 8 }}>
                <div>
                  <label style={{ fontSize: 12, fontWeight: 700 }}>ربط بعضو فريق (اختياري)</label>
                  <select className="apple-select" value={expMemberId} onChange={(e) => setExpMemberId(e.target.value)}>
                    <option value="">مصروف عام للشركة</option>
                    {members.map((m) => (
                      <option key={m.id} value={m.id}>{m.full_name}</option>
                    ))}
                  </select>
                </div>
                <div>
                  <label style={{ fontSize: 12, fontWeight: 700 }}>التاريخ</label>
                  <input type="date" className="apple-input dir-ltr font-mono" value={expDate} onChange={(e) => setExpDate(e.target.value)} />
                </div>
              </div>
              <div>
                <label style={{ fontSize: 12, fontWeight: 700 }}>ملاحظة / رقم وصل</label>
                <input className="apple-input" placeholder="ملاحظات إضافية..." value={expNotes} onChange={(e) => setExpNotes(e.target.value)} />
              </div>
              <button type="submit" className="btn-primary" disabled={expBusy}>
                <Plus size={15} />
                <span>{expBusy ? 'جاري الحفظ...' : 'حفظ المصروف في السحابة'}</span>
              </button>
            </form>

            <form noValidate className="glass-panel card-pad" onSubmit={handleCreateSubscription} style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
              <div style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
                <CreditCard size={17} color="#1d4ed8" />
                <h3 style={{ margin: 0, fontSize: 16 }}>إضافة اشتراك أداة / سيرفر</h3>
              </div>
              <div>
                <label style={{ fontSize: 12, fontWeight: 700 }}>اسم الخدمة / الأداة</label>
                <input className="apple-input" placeholder="مثال: Figma, Adobe CC, VPS" value={subName} onChange={(e) => setSubName(e.target.value)} />
              </div>
              <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 8 }}>
                <div>
                  <label style={{ fontSize: 12, fontWeight: 700 }}>التكلفة (₪)</label>
                  <input type="number" inputMode="decimal" className="apple-input dir-ltr font-mono" placeholder="0.00" value={subCost} onChange={(e) => setSubCost(e.target.value)} />
                </div>
                <div>
                  <label style={{ fontSize: 12, fontWeight: 700 }}>الدورة</label>
                  <select className="apple-select" value={subCycle} onChange={(e) => setSubCycle(Number(e.target.value))}>
                    <option value={1}>شهري</option>
                    <option value={2}>سنوي</option>
                  </select>
                </div>
              </div>
              <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 8 }}>
                <div>
                  <label style={{ fontSize: 12, fontWeight: 700 }}>تاريخ التجديد القادم</label>
                  <input type="date" className="apple-input dir-ltr font-mono" value={subRenewalDate} onChange={(e) => setSubRenewalDate(e.target.value)} />
                </div>
                <div>
                  <label style={{ fontSize: 12, fontWeight: 700 }}>طريقة الدفع</label>
                  <input className="apple-input" value={subCard} onChange={(e) => setSubCard(e.target.value)} />
                </div>
              </div>
              <div>
                <label style={{ fontSize: 12, fontWeight: 700 }}>ملاحظات</label>
                <input className="apple-input" value={subNotes} onChange={(e) => setSubNotes(e.target.value)} />
              </div>
              <button type="submit" className="btn-primary" disabled={subBusy}>
                <Plus size={15} />
                <span>{subBusy ? 'جاري الإضافة...' : 'إضافة الاشتراك'}</span>
              </button>
            </form>
          </div>

          <div className="glass-panel card-pad">
            <h3 style={{ margin: '0 0 12px 0', fontSize: 16 }}>سجل المصروفات الموحد ({expenses.length})</h3>
            <div className="table-wrap">
              <table className="glass-table">
                <thead>
                  <tr>
                    <th>البيان</th>
                    <th>التصنيف</th>
                    <th>المرتبط</th>
                    <th>المبلغ</th>
                    <th>التاريخ</th>
                    <th>المصدر</th>
                  </tr>
                </thead>
                <tbody>
                  {expenses.map((ex) => (
                    <tr key={ex.id}>
                      <td><strong>{ex.title}</strong></td>
                      <td><span className="badge badge-gray">{expenseCategoryLabel(ex.category)}</span></td>
                      <td>{ex.team_member_id ? (members.find((m) => m.id === ex.team_member_id)?.full_name ?? 'عضو فريق') : 'عام'}</td>
                      <td className="font-mono dir-ltr" style={{ fontWeight: 700 }}>{formatIls(ex.amount)}</td>
                      <td className="font-mono dir-ltr">{safeDateSlice(ex.expense_date)}</td>
                      <td>
                        <span className={`badge ${ex.advance_request_id ? 'badge-green' : 'badge-blue'}`}>
                          {ex.advance_request_id ? 'سلفة معتمدة' : 'قيد مباشر'}
                        </span>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </div>

          <div className="glass-panel card-pad">
            <h3 style={{ margin: '0 0 12px 0', fontSize: 16 }}>اشتراكات الوكالة ({subscriptions.length})</h3>
            <div className="table-wrap">
              <table className="glass-table">
                <thead>
                  <tr>
                    <th>الخدمة</th>
                    <th>التكلفة</th>
                    <th>الدورة</th>
                    <th>التجديد</th>
                    <th>الحالة</th>
                  </tr>
                </thead>
                <tbody>
                  {subscriptions.map((sub) => (
                    <tr key={sub.id}>
                      <td><strong>{sub.service_name}</strong></td>
                      <td className="font-mono dir-ltr" style={{ fontWeight: 700 }}>{formatIls(sub.cost)}</td>
                      <td>{billingCycleLabel(sub.cycle)}</td>
                      <td className="font-mono dir-ltr">{safeDateSlice(sub.next_renewal_date)}</td>
                      <td>
                        <button type="button" className="btn-secondary" style={{ minHeight: 34, padding: '4px 10px' }} onClick={() => void handleToggleSubscription(sub)}>
                          <span className={`badge ${sub.is_active ? 'badge-green' : 'badge-red'}`}>
                            {sub.is_active ? 'نشط' : 'متوقف'}
                          </span>
                        </button>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </div>
        </div>
      )}

      {tab === 'overview' && (
        <>
          <div className="kpi-row">
            <div className="glass-panel kpi-tile" style={{ cursor: 'pointer' }} onClick={() => setTab('projects')}>
              <span className="kpi-lbl">إجمالي العقود السحابية</span>
              <span className="kpi-val dir-ltr" style={{ color: 'var(--primary-blue)' }}>{formatIls(totalDeals)}</span>
            </div>
            <div className="glass-panel kpi-tile">
              <span className="kpi-lbl">التحصيل الفعلي المؤكد</span>
              <span className="kpi-val dir-ltr" style={{ color: 'var(--green)' }}>{formatIls(totalPaid)}</span>
            </div>
            <div className="glass-panel kpi-tile">
              <span className="kpi-lbl">الذمم المتبقية للتحصيل</span>
              <span className="kpi-val dir-ltr" style={{ color: 'var(--amber)' }}>{formatIls(totalRemaining)}</span>
            </div>
            <div className="glass-panel kpi-tile" style={{ cursor: 'pointer' }} onClick={() => setTab('directory')}>
              <span className="kpi-lbl">العملاء والفريق</span>
              <span className="kpi-val" style={{ color: 'var(--primary-blue)' }}>{clients.length} عميل • {members.length} عضو</span>
            </div>
          </div>

          <div className="grid-2">
            <div className="glass-panel card-pad">
              <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: 12 }}>
                <h3 style={{ margin: 0, fontSize: 16 }}>آخر المشاريع الجارية ({contracts.length})</h3>
                <button type="button" className="btn-secondary" style={{ padding: '6px 10px', minHeight: 34 }} onClick={() => setTab('projects')}>الكل</button>
              </div>
              <div style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
                {contracts.slice(0, 6).map((c) => {
                  const pct = calculateContractProgress(c.status, tasks.filter((t) => t.contract_id === c.id));
                  const clientName = clients.find((cl) => cl.id === c.client_id)?.full_name ?? '-';
                  return (
                    <div key={c.id} style={{ padding: 12, borderRadius: 14, background: 'rgba(255,255,255,0.68)', border: '1px solid var(--border-subtle)' }}>
                      <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 8 }}>
                        <strong>{c.title}</strong>
                        <span className="badge badge-blue">{pct}%</span>
                      </div>
                      <div style={{ fontSize: 12, color: 'var(--text-muted)', marginTop: 4 }}>
                        {clientName} • <span className="font-mono dir-ltr">{formatIls(c.total_amount)}</span> • {contractStatusLabel(c.status)}
                      </div>
                    </div>
                  );
                })}
              </div>
            </div>

            <div className="glass-panel card-pad">
              <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: 12 }}>
                <h3 style={{ margin: 0, fontSize: 16 }}>العملاء والفريق في Vivid Pulse</h3>
                <button type="button" className="btn-secondary" style={{ padding: '6px 10px', minHeight: 34 }} onClick={() => setTab('directory')}>فتح الدليل</button>
              </div>
              <div style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
                {clients.slice(0, 3).map((cl) => (
                  <div key={cl.id} style={{ padding: '10px 12px', borderRadius: 13, background: 'rgba(255,255,255,0.68)', border: '1px solid var(--border-subtle)', display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                    <div>
                      <strong style={{ fontSize: 13.5 }}>{cl.full_name}</strong>
                      <div style={{ fontSize: 11.5, color: 'var(--text-muted)' }}>{cl.company_name || 'عميل'}</div>
                    </div>
                    <span className="badge badge-green">عميل</span>
                  </div>
                ))}
                {members.slice(0, 3).map((mem) => (
                  <div key={mem.id} style={{ padding: '10px 12px', borderRadius: 13, background: 'rgba(255,255,255,0.68)', border: '1px solid var(--border-subtle)', display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                    <div>
                      <strong style={{ fontSize: 13.5 }}>{mem.full_name}</strong>
                      <div style={{ fontSize: 11.5, color: 'var(--text-muted)' }}>{mem.phone || 'فريق العمل'}</div>
                    </div>
                    <span className="badge badge-blue">فريق</span>
                  </div>
                ))}
              </div>
            </div>
          </div>
        </>
      )}

      {tab === 'projects' && (
        <div style={{ display: 'flex', flexDirection: 'column', gap: 14 }}>
          <AdminOperationsSection
            clients={clients}
            members={members}
            contracts={contracts}
            tasks={tasks}
            leads={leads}
            onRefresh={loadAll}
            onNotify={onNotify}
          />
          <div className="glass-panel card-pad">
            <h3 style={{ margin: '0 0 14px 0', fontSize: 17 }}>جميع العقود والمشاريع والربحية ({contracts.length})</h3>
            <div style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
              {contracts.map((c) => {
                const cTasks = tasks.filter((t) => t.contract_id === c.id);
                const pct = calculateContractProgress(c.status, cTasks);
                const prof = calculateContractProfitability(
                  c.total_amount,
                  cTasks.map((t) => {
                    const m = members.find((x) => x.id === t.assigned_to_user_id);
                    const rate = m && m.monthly_rate_or_salary > 0 ? Math.round((m.monthly_rate_or_salary / 160) * 100) / 100 : 50;
                    return {
                      actual_hours_spent: t.actual_hours_spent,
                      hourly_rate: rate,
                      is_timer_running: t.is_timer_running,
                      timer_started_at: t.timer_started_at,
                    };
                  }),
                  c.status
                );
                const cFin = contractAlloc.get(c.id);
                return (
                  <div key={c.id} style={{ padding: 14, borderRadius: 16, background: 'rgba(255,255,255,0.78)', border: '1px solid var(--border-subtle)', display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: 10 }}>
                    <div>
                      <div style={{ display: 'flex', gap: 6, alignItems: 'center', flexWrap: 'wrap' }}>
                        <span className="badge badge-blue font-mono dir-ltr">{c.contract_number}</span>
                        <strong>{c.title}</strong>
                        {c.is_retainer && <span className="badge badge-green">باقة شهرية</span>}
                        {c.status === 4 && <span className="badge badge-red">ملغي</span>}
                      </div>
                      <div style={{ fontSize: 12, color: 'var(--text-muted)', marginTop: 4 }}>
                        {clients.find((cl) => cl.id === c.client_id)?.full_name ?? '-'} • التسليم <span className="font-mono dir-ltr">{safeDateSlice(c.delivery_deadline)}</span>
                      </div>
                      <div style={{ fontSize: 12, marginTop: 4, display: 'flex', gap: 10, flexWrap: 'wrap' }}>
                        <span style={{ color: 'var(--green)', fontWeight: 700 }}>
                          المدفوع: <span className="font-mono dir-ltr">{formatIls(cFin?.effectivePaid ?? 0)}</span>
                        </span>
                        <span style={{ color: (cFin?.remainingBalance ?? 0) > 0 ? 'var(--amber)' : 'var(--green)', fontWeight: 700 }}>
                          المتبقي: <span className="font-mono dir-ltr">{formatIls(cFin?.remainingBalance ?? 0)}</span>
                        </span>
                        <span style={{ color: 'var(--primary-blue)', fontWeight: 700 }}>
                          صافي الربح: <span className="font-mono dir-ltr">{formatIls(prof.netProfit)}</span> ({prof.marginPct}%)
                        </span>
                      </div>
                    </div>
                    <div style={{ display: 'flex', alignItems: 'center', gap: 8, flexWrap: 'wrap' }}>
                      <span className="font-mono dir-ltr" style={{ fontWeight: 800 }}>{formatIls(c.total_amount)}</span>
                      <span className="badge badge-green">{pct}%</span>
                      <button
                        type="button"
                        className="btn-secondary"
                        style={{ padding: '5px 10px', fontSize: 11.5, minHeight: 32 }}
                        onClick={async () => {
                          const link = `${window.location.origin}/?track=${c.tracking_token}`;
                          await navigator.clipboard.writeText(link);
                          onNotify('تم نسخ رابط التتبع العام للعقد.');
                        }}
                      >
                        <Copy size={12} /> رابط المتابعة
                      </button>
                    </div>
                  </div>
                );
              })}
            </div>
            {checks.length > 0 && (() => {
              const filteredChecks = checkFilter === 'all' ? checks : checks.filter((ch) => ch.status === checkFilter);
              return (
                <>
                  <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: 10, margin: '18px 0 10px 0' }}>
                    <h4 style={{ margin: 0 }}>الشيكات المستحقة ({filteredChecks.length} / {checks.length})</h4>
                    <div style={{ display: 'flex', gap: 6, flexWrap: 'wrap' }}>
                      {([
                        { id: 'all', label: `الكل (${checks.length})` },
                        { id: 1, label: `في الخزنة (${checks.filter((c) => c.status === 1).length})` },
                        { id: 2, label: `مودع (${checks.filter((c) => c.status === 2).length})` },
                        { id: 3, label: `محصّل (${checks.filter((c) => c.status === 3).length})` },
                        { id: 4, label: `مرتجع (${checks.filter((c) => c.status === 4).length})` },
                      ] as const).map((f) => (
                        <button
                          key={String(f.id)}
                          type="button"
                          className={checkFilter === f.id ? 'btn-primary' : 'btn-secondary'}
                          style={{ padding: '4px 10px', fontSize: 11.5, minHeight: 28 }}
                          onClick={() => setCheckFilter(f.id)}
                        >
                          {f.label}
                        </button>
                      ))}
                    </div>
                  </div>
                  <div className="table-wrap">
                    <table className="glass-table">
                      <thead><tr><th>الرقم</th><th>القيمة</th><th>التاريخ</th><th>الحالة</th><th>إجراء</th></tr></thead>
                      <tbody>
                        {filteredChecks.length === 0 ? (
                          <tr><td colSpan={5} style={{ textAlign: 'center', color: 'var(--text-muted)' }}>لا توجد شيكات ضمن هذه التصفية.</td></tr>
                        ) : (
                          filteredChecks.map((ch) => (
                            <tr key={ch.id}>
                              <td className="font-mono dir-ltr">#{ch.check_number}</td>
                              <td className="font-mono dir-ltr" style={{ fontWeight: 700 }}>{formatIls(ch.amount)}</td>
                              <td className="font-mono dir-ltr">{safeDateSlice(ch.due_date)}</td>
                              <td><span className={`badge ${ch.status === 3 ? 'badge-green' : ch.status === 4 ? 'badge-red' : 'badge-amber'}`}>{checkStatusLabel(ch.status)}</span></td>
                              <td>
                                <div style={{ display: 'flex', gap: 6, flexWrap: 'wrap', alignItems: 'center' }}>
                                  {ch.status !== 3 ? (
                                    <button
                                      type="button"
                                      className="btn-primary"
                                      disabled={settlingCheckId === ch.id}
                                      style={{ padding: '4px 10px', fontSize: 11.5, minHeight: 30 }}
                                      onClick={async () => {
                                        if (settlingCheckId) return;
                                        setSettlingCheckId(ch.id);
                                        try {
                                          const res = await settleCheckToPaymentSupabase(ch, payments, contracts);
                                          onNotify(res.msg, res.ok ? 'success' : 'error');
                                          await loadAll();
                                        } finally {
                                          setSettlingCheckId(null);
                                        }
                                      }}
                                    >
                                      {settlingCheckId === ch.id ? 'جاري القيد...' : 'تحصيل وإيداع دفعة'}
                                    </button>
                                  ) : (
                                    <span className="badge badge-green">مقيد كدفعة</span>
                                  )}

                                  {ch.status !== 1 && (
                                    <button
                                      type="button"
                                      className="btn-secondary"
                                      disabled={settlingCheckId === ch.id}
                                      style={{ padding: '4px 10px', fontSize: 11.5, minHeight: 30 }}
                                      onClick={async () => {
                                        if (settlingCheckId) return;
                                        setSettlingCheckId(ch.id);
                                        try {
                                          const res = await revertCheckStatusSupabase(ch, 1, payments, 'إرجاع للخزنة (غير مستلم بعد)');
                                          onNotify(res.msg, res.ok ? 'success' : 'error');
                                          await loadAll();
                                        } finally {
                                          setSettlingCheckId(null);
                                        }
                                      }}
                                    >
                                      إرجاع للخزنة
                                    </button>
                                  )}

                                  <button
                                    type="button"
                                    className="btn-secondary"
                                    disabled={settlingCheckId === ch.id}
                                    style={{ padding: '4px 10px', fontSize: 11.5, minHeight: 30 }}
                                    onClick={() => {
                                      setEditingCheck(ch);
                                      setEditChkNum(ch.check_number || '');
                                      setEditChkBank(ch.bank_name || '');
                                      setEditChkBranch(ch.branch_name || '');
                                      setEditChkDrawer(ch.drawer_name || '');
                                      setEditChkAmount(String(ch.amount || ''));
                                      setEditChkDueDate(safeDateSlice(ch.due_date) || new Date().toISOString().slice(0, 10));
                                      setEditChkStatus(([1, 2, 3, 4].includes(ch.status) ? ch.status : 1) as 1 | 2 | 3 | 4);
                                      setEditChkContractId(ch.contract_id || '');
                                      setEditChkNotes(ch.notes || '');
                                    }}
                                  >
                                    تعديل
                                  </button>
                                </div>
                              </td>
                            </tr>
                          ))
                        )}
                      </tbody>
                    </table>
                  </div>
                </>
              );
            })()}
          </div>
        </div>
      )}

      {tab === 'advances' && (
        <div className="glass-panel card-pad">
          <h3 style={{ margin: '0 0 14px 0', fontSize: 17 }}>إدارة طلبات السلف لأعضاء الفريق ({advances.length})</h3>
          {advances.length === 0 ? (
            <div style={{ textAlign: 'center', color: 'var(--text-muted)', padding: 24 }}>لا توجد طلبات سلف مسجلة.</div>
          ) : (
            <div style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
              {advances.map((req) => {
                const memName = members.find((m) => m.id === req.team_member_id)?.full_name ?? 'عضو فريق';
                return (
                  <div key={req.id} style={{ padding: 14, borderRadius: 16, background: 'rgba(255,255,255,0.75)', border: '1px solid var(--border-subtle)', display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: 10 }}>
                    <div>
                      <div style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
                        <strong>{memName}</strong>
                        <span className="badge badge-blue font-mono dir-ltr">{formatIls(req.amount)}</span>
                      </div>
                      <div style={{ fontSize: 12.5, color: 'var(--text-muted)', marginTop: 4 }}>{req.reason}</div>
                    </div>
                    <div style={{ display: 'flex', gap: 8, alignItems: 'center' }}>
                      {req.status === 'pending' ? (
                        <>
                          <button type="button" className="btn-secondary btn-success" onClick={() => void handleReviewAdvance(req, true)}>
                            <Check size={14} />
                            <span>موافقة وصرف</span>
                          </button>
                          <button type="button" className="btn-secondary btn-danger" onClick={() => void handleReviewAdvance(req, false)}>
                            <X size={14} />
                            <span>رفض</span>
                          </button>
                        </>
                      ) : (
                        <span className={`badge ${req.status === 'approved' ? 'badge-green' : 'badge-red'}`}>
                          {req.status === 'approved' ? 'معتمد ومصروف' : 'مرفوض'}
                        </span>
                      )}
                    </div>
                  </div>
                );
              })}
            </div>
          )}
        </div>
      )}

      {tab === 'accounts' && (
        <div className="grid-2">
          <form noValidate className="glass-panel card-pad" onSubmit={handleProvisionAccount} style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
            <div style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
              <ShieldCheck size={18} color="#1d4ed8" />
              <h3 style={{ margin: 0, fontSize: 16 }}>إنشاء وتفعيل حساب دخول (إيميل + باسورد)</h3>
            </div>

            <div>
              <label style={{ fontSize: 12.5, fontWeight: 700, display: 'block', marginBottom: 6 }}>نوع الحساب</label>
              <div className="segmented-apple" style={{ width: '100%' }}>
                <button
                  type="button"
                  style={{ flex: 1 }}
                  className={provRole === 'client' ? 'active' : ''}
                  onClick={() => {
                    setProvRole('client');
                    setProvEntityId('');
                    setProvFullName('');
                    setProvEmail('');
                  }}
                >
                  عميل
                </button>
                <button
                  type="button"
                  style={{ flex: 1 }}
                  className={provRole === 'team_member' ? 'active' : ''}
                  onClick={() => {
                    setProvRole('team_member');
                    setProvEntityId('');
                    setProvFullName('');
                    setProvEmail('');
                  }}
                >
                  عضو فريق
                </button>
                <button
                  type="button"
                  style={{ flex: 1 }}
                  className={provRole === 'admin' ? 'active' : ''}
                  onClick={() => {
                    setProvRole('admin');
                    setProvEntityId('');
                    setProvFullName('');
                    setProvEmail('');
                  }}
                >
                  مدير نظام
                </button>
              </div>
            </div>

            {provRole !== 'admin' && (
              <div>
                <label style={{ fontSize: 12.5, fontWeight: 700 }}>
                  {provRole === 'client' ? 'ربط بسجل العميل' : 'ربط بسجل عضو الفريق'}
                </label>
                <select className="apple-select" value={provEntityId} onChange={(e) => handleSelectEntity(e.target.value)}>
                  <option value="">اختر السجل من قاعدة البيانات...</option>
                  {provRole === 'client'
                    ? clients.map((c) => <option key={c.id} value={c.id}>{c.full_name} ({c.company_name})</option>)
                    : members.filter((m) => m.role_type !== 1).map((m) => (
                      <option key={m.id} value={m.id}>{m.full_name}</option>
                    ))}
                </select>
              </div>
            )}

            <div>
              <label style={{ fontSize: 12.5, fontWeight: 700 }}>الاسم الظاهر</label>
              <input className="apple-input" placeholder="مثال: م. خالد عبد الرحمن" value={provFullName} onChange={(e) => setProvFullName(e.target.value)} />
            </div>

            <div>
              <label style={{ fontSize: 12.5, fontWeight: 700 }}>البريد الإلكتروني (اخترع أي إيميل دون تأكيد)</label>
              <input
                type="text"
                inputMode="email"
                autoCapitalize="none"
                autoCorrect="off"
                className="apple-input dir-ltr font-mono"
                placeholder="name@vivid.com"
                value={provEmail}
                onChange={(e) => setProvEmail(e.target.value)}
              />
              <div style={{ display: 'flex', gap: 6, flexWrap: 'wrap', marginTop: 6 }}>
                <button
                  type="button"
                  className="btn-secondary"
                  style={{ fontSize: 11.5, padding: '4px 10px', minHeight: 32 }}
                  onClick={() => setProvEmail(suggestPortalEmail(provFullName || 'user', provRole))}
                >
                  اقتراح تلقائي
                </button>
                <button
                  type="button"
                  className="btn-secondary"
                  style={{ fontSize: 11.5, padding: '4px 10px', minHeight: 32 }}
                  onClick={() => setProvEmail(`${(provEmail.split('@')[0] || 'user').trim().toLowerCase()}@vividpulse.local`)}
                >
                  @vividpulse.local
                </button>
              </div>
              {provEmail.trim() && normalizedProvEmail && (
                <div style={{ fontSize: 11.5, color: 'var(--text-muted)', marginTop: 4 }}>
                  بريد الدخول الفوري: <span className="font-mono dir-ltr" style={{ color: 'var(--primary-blue)', fontWeight: 700 }}>{normalizedProvEmail}</span>
                </div>
              )}
            </div>

            <div>
              <label style={{ fontSize: 12.5, fontWeight: 700 }}>كلمة المرور المبدئية</label>
              <div style={{ display: 'flex', gap: 6 }}>
                <input className="apple-input dir-ltr font-mono" value={provPassword} onChange={(e) => setProvPassword(e.target.value)} />
                <button type="button" className="btn-secondary" title="توليد كلمة سر قوية" onClick={() => setProvPassword(generateStrongPortalPassword(12))}>
                  <RefreshCw size={14} />
                </button>
              </div>
            </div>

            <button type="submit" className="btn-primary" disabled={provBusy}>
              <UserPlus size={15} />
              <span>{provBusy ? 'جاري الإنشاء...' : 'إنشاء وتفعيل الحساب فوراً'}</span>
            </button>

            {lastProvisionedInvite && (
              <div style={{ padding: 12, borderRadius: 14, background: 'rgba(5,150,105,0.1)', border: '1px solid rgba(5,150,105,0.3)', fontSize: 12.5 }}>
                <strong>تم الإنشاء! بيانات الدخول الجاهزة:</strong>
                <div className="dir-ltr font-mono" style={{ marginTop: 4 }}>
                  {lastProvisionedInvite.email} | {lastProvisionedInvite.password}
                </div>
                <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap', marginTop: 8 }}>
                  <button
                    type="button"
                    className="btn-secondary"
                    onClick={() => {
                      void navigator.clipboard.writeText(`بوابة Vivid Pulse\nالرابط: ${window.location.origin}\nالبريد: ${lastProvisionedInvite.email}\nكلمة المرور: ${lastProvisionedInvite.password}`);
                      onNotify('تم نسخ بيانات الدخول والرابط بنجاح.');
                    }}
                  >
                    <Copy size={13} />
                    <span>نسخ البيانات</span>
                  </button>
                  {lastProvisionedInvite.phone && (
                    <button
                      type="button"
                      className="btn-secondary btn-success"
                      onClick={() =>
                        window.open(
                          buildWhatsAppPortalInviteUrl(
                            lastProvisionedInvite.phone,
                            window.location.origin,
                            lastProvisionedInvite.email,
                            lastProvisionedInvite.password
                          ),
                          '_blank',
                          'noopener,noreferrer'
                        )
                      }
                    >
                      مشاركة واتساب
                    </button>
                  )}
                </div>
              </div>
            )}
          </form>

          <div className="glass-panel card-pad">
            <h3 style={{ margin: '0 0 12px 0', fontSize: 16 }}>الحسابات المفعلة ({profiles.length})</h3>
            <div style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
              {profiles.map((p) => (
                <div key={p.id} style={{ padding: '10px 12px', borderRadius: 14, background: 'rgba(255,255,255,0.68)', border: '1px solid var(--border-subtle)', display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: 8 }}>
                  <div>
                    <div style={{ display: 'flex', alignItems: 'center', gap: 6 }}>
                      <strong>{p.full_name}</strong>
                      <span className={`badge ${p.role === 'admin' ? 'badge-blue' : p.role === 'client' ? 'badge-green' : 'badge-amber'}`}>
                        {p.role === 'admin' ? 'أدمن' : p.role === 'client' ? 'عميل' : 'فريق'}
                      </span>
                      {!p.is_active && <span className="badge badge-red">معطل</span>}
                    </div>
                    <div className="font-mono dir-ltr" style={{ fontSize: 11.5, color: 'var(--text-muted)' }}>{p.email}</div>
                  </div>
                  <div style={{ display: 'flex', gap: 6 }}>
                    <button
                      type="button"
                      className="btn-secondary"
                      onClick={() => {
                        setResetTarget(p);
                        setResetPasswordVal(generateStrongPortalPassword(12));
                      }}
                    >
                      <KeyRound size={13} />
                      <span>كلمة السر</span>
                    </button>
                    {canTogglePortalAccount(p, profile.id, profiles) ? (
                      <button type="button" className="btn-secondary" onClick={() => void handleToggleActive(p)}>
                        {p.is_active ? <Lock size={13} /> : <Unlock size={13} />}
                        <span>{p.is_active ? 'تعطيل' : 'تفعيل'}</span>
                      </button>
                    ) : (
                      p.role === 'admin' && <span className="badge badge-blue">محمي</span>
                    )}
                  </div>
                </div>
              ))}
            </div>
          </div>
        </div>
      )}

      {resetTarget && (
        <div className="modal-backdrop" onClick={() => setResetTarget(null)}>
          <form noValidate className="modal-card" onSubmit={handleResetPassword} onClick={(e) => e.stopPropagation()}>
            <h3 style={{ margin: '0 0 10px 0' }}>إعادة ضبط كلمة سر: {resetTarget.full_name}</h3>
            <p className="font-mono dir-ltr" style={{ fontSize: 12, color: 'var(--text-muted)' }}>{resetTarget.email}</p>
            <div style={{ display: 'flex', gap: 6, marginTop: 10 }}>
              <input className="apple-input font-mono dir-ltr" value={resetPasswordVal} onChange={(e) => setResetPasswordVal(e.target.value)} />
              <button type="button" className="btn-secondary" onClick={() => setResetPasswordVal(generateStrongPortalPassword(12))}>
                <RefreshCw size={14} />
              </button>
            </div>
            <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end', marginTop: 14 }}>
              <button type="button" className="btn-secondary" onClick={() => setResetTarget(null)}>إلغاء</button>
              <button type="submit" className="btn-primary">حفظ كلمة المرور الجديدة</button>
            </div>
          </form>
        </div>
      )}

      {editingCheck && (
        <div style={{ position: 'fixed', inset: 0, background: 'rgba(15,23,42,0.55)', backdropFilter: 'blur(6px)', display: 'grid', placeItems: 'center', zIndex: 90, padding: 16 }}>
          <form
            className="glass-panel card-pad"
            style={{ width: '100%', maxWidth: 480, display: 'flex', flexDirection: 'column', gap: 10, maxHeight: '90vh', overflowY: 'auto' }}
            onSubmit={async (e) => {
              e.preventDefault();
              if (editChkBusy) return;
              const amt = parsePositiveMoney(editChkAmount);
              if (!amt) {
                onNotify('يرجى إدخال قيمة شيك صالحة أكبر من صفر.', 'error');
                return;
              }
              setEditChkBusy(true);
              try {
                const res = await updateCheckDetailsSupabase(
                  editingCheck,
                  {
                    check_number: editChkNum,
                    bank_name: editChkBank,
                    branch_name: editChkBranch,
                    drawer_name: editChkDrawer,
                    amount: amt,
                    due_date: editChkDueDate,
                    status: editChkStatus,
                    contract_id: editChkContractId || null,
                    notes: editChkNotes,
                  },
                  payments,
                  contracts
                );
                onNotify(res.msg, res.ok ? 'success' : 'error');
                if (res.ok) {
                  setEditingCheck(null);
                  await loadAll();
                }
              } finally {
                setEditChkBusy(false);
              }
            }}
          >
            <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
              <h3 style={{ margin: 0 }}>تعديل الشيك #{editingCheck.check_number}</h3>
              <button type="button" className="btn-secondary" style={{ minHeight: 30, padding: '4px 10px' }} onClick={() => setEditingCheck(null)}>إغلاق</button>
            </div>

            {editingCheck.status === 3 && editChkStatus !== 3 && (
              <div style={{ padding: '8px 10px', borderRadius: 10, background: 'rgba(245,158,11,0.14)', border: '1px solid rgba(245,158,11,0.35)', fontSize: 12.5, fontWeight: 700, color: '#92400e' }}>
                تنبيه: إرجاع الشيك من "محصّل" سيعكس تلقائياً الدفعة المالية المؤكدة المرتبطة به لإبقاء كشف حساب العميل دقيقاً.
              </div>
            )}

            <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 8 }}>
              <label style={{ fontSize: 12 }}>
                رقم الشيك *
                <input className="apple-input font-mono dir-ltr" value={editChkNum} onChange={(e) => setEditChkNum(e.target.value)} required />
              </label>
              <label style={{ fontSize: 12 }}>
                المبلغ (₪) *
                <input className="apple-input font-mono dir-ltr" value={editChkAmount} onChange={(e) => setEditChkAmount(e.target.value)} required />
              </label>
            </div>

            <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 8 }}>
              <label style={{ fontSize: 12 }}>
                اسم البنك *
                <input className="apple-input" value={editChkBank} onChange={(e) => setEditChkBank(e.target.value)} required />
              </label>
              <label style={{ fontSize: 12 }}>
                الفرع
                <input className="apple-input" value={editChkBranch} onChange={(e) => setEditChkBranch(e.target.value)} />
              </label>
            </div>

            <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 8 }}>
              <label style={{ fontSize: 12 }}>
                اسم الساحب
                <input className="apple-input" value={editChkDrawer} onChange={(e) => setEditChkDrawer(e.target.value)} />
              </label>
              <label style={{ fontSize: 12 }}>
                تاريخ الاستحقاق
                <input type="date" className="apple-input font-mono dir-ltr" value={editChkDueDate} onChange={(e) => setEditChkDueDate(e.target.value)} />
              </label>
            </div>

            <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 8 }}>
              <label style={{ fontSize: 12 }}>
                حالة الشيك
                <select className="apple-input" value={editChkStatus} onChange={(e) => setEditChkStatus(Number(e.target.value) as 1 | 2 | 3 | 4)}>
                  <option value={1}>في الخزنة / غير مستلم بعد</option>
                  <option value={2}>مودع في البنك</option>
                  <option value={3}>تم التحصيل (محصّل)</option>
                  <option value={4}>مرتجع (Bounced)</option>
                </select>
              </label>
              <label style={{ fontSize: 12 }}>
                العقد المرتبط (اختياري)
                <select className="apple-input" value={editChkContractId} onChange={(e) => setEditChkContractId(e.target.value)}>
                  <option value="">رصيد عام للعميل (توزيع تلقائي)</option>
                  {contracts
                    .filter((c) => c.client_id === editingCheck.client_id)
                    .map((c) => (
                      <option key={c.id} value={c.id}>{c.contract_number} - {c.title}</option>
                    ))}
                </select>
              </label>
            </div>

            <label style={{ fontSize: 12 }}>
              ملاحظات
              <textarea className="apple-input" rows={2} value={editChkNotes} onChange={(e) => setEditChkNotes(e.target.value)} />
            </label>

            <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end', marginTop: 6 }}>
              <button type="button" className="btn-secondary" onClick={() => setEditingCheck(null)}>إلغاء</button>
              <button type="submit" className="btn-primary" disabled={editChkBusy}>
                {editChkBusy ? 'جاري الحفظ...' : 'حفظ تعديلات الشيك'}
              </button>
            </div>
          </form>
        </div>
      )}

      {/* شريط التنقل السفلي العائم بأسلوب iOS + زر Apple Intelligence زيد AI المتوهج بالمنتصف */}
      <nav className="mobile-bottom-dock" aria-label="التنقل السريع للأدمن">
        <button type="button" className={`dock-item ${tab === 'overview' ? 'active' : ''}`} onClick={() => setTab('overview')}>
          <BarChart3 size={20} />
          <span>الرئيسية</span>
        </button>
        <button type="button" className={`dock-item ${tab === 'projects' ? 'active' : ''}`} onClick={() => setTab('projects')}>
          <FolderKanban size={20} />
          <span>المشاريع</span>
        </button>
        {profile.role === 'admin' && profile.is_active && (
          <button
            type="button"
            className={`dock-item dock-item-ai ${tab === 'zaid' ? 'active' : ''}`}
            onClick={() => setTab('zaid')}
          >
            <span className="dock-ai-orb">
              <Sparkles size={19} color="#fff" />
            </span>
            <span>زيد AI</span>
          </button>
        )}
        <button
          type="button"
          className={`dock-item ${tab === 'expenses' || tab === 'advances' ? 'active' : ''}`}
          onClick={() => setTab(tab === 'expenses' ? 'advances' : pendingAdvancesCount > 0 && tab !== 'advances' ? 'advances' : 'expenses')}
        >
          <Wallet size={20} />
          <span>المالية</span>
          {pendingAdvancesCount > 0 && <span className="dock-badge">{pendingAdvancesCount}</span>}
        </button>
        <button
          type="button"
          className={`dock-item ${tab === 'directory' || tab === 'accounts' || tab === 'chat' ? 'active' : ''}`}
          onClick={() => setTab(tab === 'directory' ? 'accounts' : tab === 'accounts' ? 'chat' : 'directory')}
        >
          <Users size={20} />
          <span>الإدارة</span>
        </button>
      </nav>
    </div>
  );
}
