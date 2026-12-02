import { useMemo, useState } from 'react';
import { Briefcase, CheckCircle2, ClipboardCheck, FileText, Plus, Sparkles, UserPlus } from 'lucide-react';
import { supabase } from '../lib/supabase';
import {
  computeTeamWorkload,
  formatIls,
  generateSecureTrackingToken,
  parsePositiveMoney,
  suggestPortalEmail,
} from '../lib/portalLogic';
import type {
  BankCheckRow,
  ClientRow,
  ContractRow,
  LeadProposalRow,
  PaymentRecordRow,
  TaskItemRow,
  TeamMemberRow,
} from '../types/portal';

interface AdminOperationsSectionProps {
  clients: ClientRow[];
  members: TeamMemberRow[];
  contracts: ContractRow[];
  tasks: TaskItemRow[];
  leads: LeadProposalRow[];
  onRefresh: () => Promise<void>;
  onNotify: (msg: string, tone?: 'success' | 'error') => void;
}

type OpModal = 'client' | 'contract' | 'task' | 'payment' | 'check' | 'lead' | null;

export function AdminOperationsSection({
  clients,
  members,
  contracts,
  tasks,
  leads,
  onRefresh,
  onNotify,
}: AdminOperationsSectionProps) {
  const [modal, setModal] = useState<OpModal>(null);
  const [busy, setBusy] = useState(false);

  // Client + Brand Kit
  const [clName, setClName] = useState('');
  const [clCompany, setClCompany] = useState('');
  const [clPhone, setClPhone] = useState('');
  const [clColors, setClColors] = useState('');
  const [clFonts, setClFonts] = useState('');
  const [clLinks, setClLinks] = useState('');

  // Contract / Retainer
  const [ctrClientId, setCtrClientId] = useState('');
  const [ctrTitle, setCtrTitle] = useState('');
  const [ctrAmount, setCtrAmount] = useState('');
  const [ctrDeadline, setCtrDeadline] = useState(() => new Date(Date.now() + 30 * 86400000).toISOString().slice(0, 10));
  const [ctrRetainer, setCtrRetainer] = useState(false);
  const [ctrBillingDay, setCtrBillingDay] = useState('1');

  // Task
  const [tskTitle, setTskTitle] = useState('');
  const [tskContractId, setTskContractId] = useState('');
  const [tskMemberId, setTskMemberId] = useState('');
  const [tskHours, setTskHours] = useState('6');
  const [tskDeadline, setTskDeadline] = useState(() => new Date(Date.now() + 7 * 86400000).toISOString().slice(0, 10));

  // Payment
  const [payClientId, setPayClientId] = useState('');
  const [payContractId, setPayContractId] = useState('');
  const [payAmount, setPayAmount] = useState('');
  const [payMethod, setPayMethod] = useState('2');
  const [payNotes, setPayNotes] = useState('');

  // Check
  const [chkClientId, setChkClientId] = useState('');
  const [chkContractId, setChkContractId] = useState('');
  const [chkNum, setChkNum] = useState('');
  const [chkBank, setChkBank] = useState('بنك فلسطين');
  const [chkAmount, setChkAmount] = useState('');
  const [chkDue, setChkDue] = useState(() => new Date(Date.now() + 14 * 86400000).toISOString().slice(0, 10));

  // Lead
  const [ldName, setLdName] = useState('');
  const [ldCompany, setLdCompany] = useState('');
  const [ldPhone, setLdPhone] = useState('');
  const [ldTitle, setLdTitle] = useState('');
  const [ldAmount, setLdAmount] = useState('');

  const workload = useMemo(() => computeTeamWorkload(members, tasks), [members, tasks]);

  const submitClient = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!clName.trim()) return onNotify('أدخل اسم العميل أولاً.', 'error');
    setBusy(true);
    try {
      const id = crypto.randomUUID();
      const { error } = await supabase.from('clients').insert({
        id,
        full_name: clName.trim(),
        company_name: clCompany.trim(),
        phone: clPhone.trim(),
        email: suggestPortalEmail(clName.trim(), 'client'),
      });
      if (error) return onNotify(error.message, 'error');
      if (clColors.trim() || clFonts.trim() || clLinks.trim()) {
        await supabase.from('client_brand_kits').upsert({
          client_id: id,
          colors: clColors.trim(),
          fonts: clFonts.trim(),
          links_notes: clLinks.trim(),
        }, { onConflict: 'client_id' });
      }
      setClName(''); setClCompany(''); setClPhone(''); setClColors(''); setClFonts(''); setClLinks('');
      setModal(null);
      onNotify('تمت إضافة العميل وحقيبة الهوية بنجاح.');
      await onRefresh();
    } finally { setBusy(false); }
  };

  const submitContract = async (e: React.FormEvent) => {
    e.preventDefault();
    const amt = parsePositiveMoney(ctrAmount);
    const cid = ctrClientId || clients[0]?.id;
    const parsedDeadline = new Date(ctrDeadline);
    if (!cid || !ctrTitle.trim() || !amt) return onNotify('أدخل العميل وعنوان العقد ومبلغاً صحيحاً.', 'error');
    if (Number.isNaN(parsedDeadline.getTime())) return onNotify('يرجى إدخال موعد تسليم صالح.', 'error');
    setBusy(true);
    try {
      const bDay = Math.max(1, Math.min(28, Number(ctrBillingDay) || 1));
      const nextBill = ctrRetainer ? new Date(Date.now() + 30 * 86400000).toISOString() : null;
      const token = generateSecureTrackingToken();
      const dateTag = new Date().toISOString().slice(0, 10).replace(/-/g, '');
      const uniqueSuffix = token.slice(0, 5).toUpperCase();
      const { error } = await supabase.from('contracts').insert({
        id: crypto.randomUUID(),
        contract_number: `CNT-${dateTag}-${uniqueSuffix}`,
        title: ctrTitle.trim(),
        client_id: cid,
        total_amount: amt,
        delivery_deadline: parsedDeadline.toISOString(),
        status: 2,
        is_retainer: ctrRetainer,
        billing_day: bDay,
        next_billing_date: nextBill,
        tracking_token: token,
      });
      if (error) return onNotify(error.message, 'error');
      setCtrTitle(''); setCtrAmount(''); setCtrRetainer(false);
      setModal(null);
      onNotify('تم إنشاء العقد السحابي بنجاح.');
      await onRefresh();
    } finally { setBusy(false); }
  };

  const submitTask = async (e: React.FormEvent) => {
    e.preventDefault();
    const activeMembers = members.filter((m) => m.is_active);
    const mid = tskMemberId || activeMembers[0]?.id || members[0]?.id;
    const parsedDue = new Date(tskDeadline);
    if (!tskTitle.trim() || !mid) return onNotify('أدخل عنوان المهمة واختر عضو الفريق.', 'error');
    if (Number.isNaN(parsedDue.getTime())) return onNotify('يرجى إدخال موعد استحقاق صالح للمهمة.', 'error');
    const rawHours = Number(tskHours);
    const safeHours = Number.isFinite(rawHours) && rawHours > 0 ? Math.min(1000, Math.round(rawHours * 100) / 100) : 4;
    const validContractId = contracts.find((c) => c.id === tskContractId && c.status !== 4)?.id ?? null;
    setBusy(true);
    try {
      const { error } = await supabase.from('task_items').insert({
        id: crypto.randomUUID(),
        title: tskTitle.trim(),
        contract_id: validContractId,
        assigned_to_user_id: mid,
        estimated_hours: safeHours,
        deadline: parsedDue.toISOString(),
        status: 1,
        priority: 2,
      });
      if (error) return onNotify(error.message, 'error');
      setTskTitle('');
      setModal(null);
      onNotify('تم إسناد المهمة لعضو الفريق.');
      await onRefresh();
    } finally { setBusy(false); }
  };

  const submitPayment = async (e: React.FormEvent) => {
    e.preventDefault();
    const amt = parsePositiveMoney(payAmount);
    const cid = payClientId || clients[0]?.id;
    if (!cid || !amt) return onNotify('اختر العميل وأدخل مبلغ دفعة صحيح.', 'error');
    const validContractId = contracts.find((c) => c.id === payContractId && c.client_id === cid && c.status !== 4)?.id ?? null;
    setBusy(true);
    try {
      const { error } = await supabase.from('payment_records').insert({
        id: crypto.randomUUID(),
        client_id: cid,
        contract_id: validContractId,
        amount: amt,
        method: Number(payMethod) || 2,
        notes: payNotes.trim() || 'دفعة مسجلة من الجوال',
        is_confirmed: true,
        payment_date: new Date().toISOString(),
      });
      if (error) return onNotify(error.message, 'error');
      setPayAmount(''); setPayNotes(''); setPayContractId('');
      setModal(null);
      onNotify('تم تسجيل الدفعة المؤكدة.');
      await onRefresh();
    } finally { setBusy(false); }
  };

  const submitCheck = async (e: React.FormEvent) => {
    e.preventDefault();
    const amt = parsePositiveMoney(chkAmount);
    const cid = chkClientId || clients[0]?.id;
    const parsedDue = new Date(chkDue);
    if (!cid || !chkNum.trim() || !amt) return onNotify('أكمل بيانات الشيك بشكل صحيح.', 'error');
    if (Number.isNaN(parsedDue.getTime())) return onNotify('يرجى إدخال تاريخ استحقاق صالح للشيك.', 'error');
    const validContractId = contracts.find((c) => c.id === chkContractId && c.client_id === cid && c.status !== 4)?.id ?? null;
    setBusy(true);
    try {
      const { error } = await supabase.from('bank_checks').insert({
        id: crypto.randomUUID(),
        client_id: cid,
        contract_id: validContractId,
        check_number: chkNum.trim(),
        bank_name: chkBank.trim(),
        amount: amt,
        due_date: parsedDue.toISOString(),
        status: 1,
      });
      if (error) return onNotify(error.message, 'error');
      setChkNum(''); setChkAmount(''); setChkContractId('');
      setModal(null);
      onNotify('تم قيد الشيك بنجاح.');
      await onRefresh();
    } finally { setBusy(false); }
  };

  const submitLead = async (e: React.FormEvent) => {
    e.preventDefault();
    const amt = parsePositiveMoney(ldAmount);
    if (!ldName.trim() || !ldTitle.trim() || !amt) return onNotify('أدخل اسم العميل المحتمل والعنوان والقيمة.', 'error');
    setBusy(true);
    try {
      const { error } = await supabase.from('lead_proposals').insert({
        id: crypto.randomUUID(),
        full_name: ldName.trim(),
        company_name: ldCompany.trim(),
        phone: ldPhone.trim(),
        project_title: ldTitle.trim(),
        proposed_amount: amt,
        status: 'sent',
      });
      if (error) return onNotify(error.message, 'error');
      setLdName(''); setLdCompany(''); setLdPhone(''); setLdTitle(''); setLdAmount('');
      setModal(null);
      onNotify('تم حفظ عرض السعر بنجاح.');
      await onRefresh();
    } finally { setBusy(false); }
  };

  const convertLead = async (lead: LeadProposalRow) => {
    if (busy || lead.status === 'converted') return;
    setBusy(true);
    try {
      // حماية ذرية ضد التحويل المزدوج المتزامن للعرض نفسه
      const { data: claimed, error: claimErr } = await supabase
        .from('lead_proposals')
        .update({ status: 'converted', updated_at: new Date().toISOString() })
        .eq('id', lead.id)
        .neq('status', 'converted')
        .select('id');
      if (claimErr) return onNotify(claimErr.message, 'error');
      if (!claimed || claimed.length === 0) {
        onNotify('تم تحويل هذا العرض مسبقاً.', 'error');
        await onRefresh();
        return;
      }

      const clientId = crypto.randomUUID();
      const { error: clErr } = await supabase.from('clients').insert({
        id: clientId,
        full_name: lead.full_name,
        company_name: lead.company_name,
        phone: lead.phone,
        email: lead.email || suggestPortalEmail(lead.full_name, 'client'),
        notes: 'محول من عرض سعر',
      });
      if (clErr) {
        await supabase.from('lead_proposals').update({ status: lead.status }).eq('id', lead.id);
        return onNotify(clErr.message, 'error');
      }

      const token = generateSecureTrackingToken();
      const dateTag = new Date().toISOString().slice(0, 10).replace(/-/g, '');
      const { error: ctrErr } = await supabase.from('contracts').insert({
        id: crypto.randomUUID(),
        contract_number: `CNT-${dateTag}-${token.slice(0, 5).toUpperCase()}`,
        title: lead.project_title,
        client_id: clientId,
        total_amount: Math.max(0, Number(lead.proposed_amount) || 0),
        project_scope: lead.scope,
        status: 2,
        tracking_token: token,
      });
      if (ctrErr) {
        await supabase.from('clients').delete().eq('id', clientId);
        await supabase.from('lead_proposals').update({ status: lead.status }).eq('id', lead.id);
        return onNotify(ctrErr.message, 'error');
      }

      onNotify(`تم تحويل عرض "${lead.project_title}" إلى عميل وعقد بنجاح.`);
      await onRefresh();
    } finally { setBusy(false); }
  };

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
      <div className="glass-panel card-pad">
        <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: 8, marginBottom: 10 }}>
          <strong style={{ fontSize: 14.5 }}>إجراءات الإدارة السريعة من الجوال</strong>
          <span style={{ fontSize: 11.5, color: 'var(--text-muted)' }}>تتم المزامنة ثنائياً مع نظام الديسكتوب</span>
        </div>
        <div style={{ display: 'flex', flexWrap: 'wrap', gap: 8 }}>
          <button type="button" className="btn-primary" style={{ padding: '7px 12px', fontSize: 12.5, minHeight: 38 }} onClick={() => setModal('client')}><UserPlus size={14} /> + عميل وهوية</button>
          <button type="button" className="btn-primary" style={{ padding: '7px 12px', fontSize: 12.5, minHeight: 38 }} onClick={() => setModal('contract')}><FileText size={14} /> + عقد / باقة</button>
          <button type="button" className="btn-secondary" style={{ padding: '7px 12px', fontSize: 12.5, minHeight: 38 }} onClick={() => setModal('task')}><Briefcase size={14} /> + مهمة عمل</button>
          <button type="button" className="btn-secondary" style={{ padding: '7px 12px', fontSize: 12.5, minHeight: 38 }} onClick={() => setModal('payment')}><CheckCircle2 size={14} /> + دفعة مالية</button>
          <button type="button" className="btn-secondary" style={{ padding: '7px 12px', fontSize: 12.5, minHeight: 38 }} onClick={() => setModal('check')}><ClipboardCheck size={14} /> + شيك</button>
          <button type="button" className="btn-secondary" style={{ padding: '7px 12px', fontSize: 12.5, minHeight: 38 }} onClick={() => setModal('lead')}><Sparkles size={14} /> + عرض سعر</button>
        </div>

        {workload.length > 0 && (
          <div style={{ marginTop: 12, paddingTop: 10, borderTop: '1px solid var(--border-subtle)' }}>
            <div style={{ fontSize: 12, fontWeight: 700, marginBottom: 6, color: 'var(--text-muted)' }}>مؤشر ضغط العمل للفريق (الساعات المفتوحة)</div>
            <div style={{ display: 'flex', gap: 8, overflowX: 'auto', paddingBottom: 4 }}>
              {workload.map((w) => (
                <div key={w.memberId} style={{ minWidth: 145, padding: '8px 10px', borderRadius: 12, background: 'rgba(255,255,255,0.72)', border: '1px solid var(--border-subtle)' }}>
                  <div style={{ display: 'flex', justifyContent: 'space-between', fontSize: 12, fontWeight: 700 }}>
                    <span>{w.fullName}</span>
                    <span className="font-mono dir-ltr" style={{ color: w.loadPct >= 80 ? 'var(--red)' : 'var(--primary-blue)' }}>{w.estimatedHours}h</span>
                  </div>
                  <div style={{ fontSize: 11, color: 'var(--text-muted)', marginTop: 2 }}>{w.openTasks} مهام • %{w.loadPct}</div>
                </div>
              ))}
            </div>
          </div>
        )}
      </div>

      {leads.length > 0 && (
        <div className="glass-panel card-pad">
          <h4 style={{ margin: '0 0 10px 0', fontSize: 15 }}>الفرص وعروض الأسعار ({leads.length})</h4>
          <div style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
            {leads.map((ld) => (
              <div key={ld.id} style={{ padding: 10, borderRadius: 12, background: 'rgba(255,255,255,0.72)', border: '1px solid var(--border-subtle)', display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: 8 }}>
                <div>
                  <strong>{ld.project_title}</strong> • <span>{ld.full_name}</span>
                  <div style={{ fontSize: 12, color: 'var(--text-muted)' }} className="dir-ltr font-mono">{formatIls(ld.proposed_amount)} • {ld.status}</div>
                </div>
                {ld.status !== 'converted' ? (
                  <button type="button" className="btn-primary" style={{ padding: '6px 12px', fontSize: 12, minHeight: 34 }} disabled={busy} onClick={() => void convertLead(ld)}>
                    <Plus size={13} /> تحويل لعقد وعميل
                  </button>
                ) : (
                  <span className="badge badge-green">محول</span>
                )}
              </div>
            ))}
          </div>
        </div>
      )}

      {modal && (
        <div className="modal-backdrop" onClick={() => setModal(null)}>
          <div className="modal-card" onClick={(e) => e.stopPropagation()}>
            {modal === 'client' && (
              <form noValidate onSubmit={submitClient} style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
                <h3 style={{ margin: 0 }}>+ إضافة عميل وحقيبة الهوية</h3>
                <input className="apple-input" placeholder="الاسم الكامل للمسؤول" value={clName} onChange={(e) => setClName(e.target.value)} />
                <input className="apple-input" placeholder="اسم الشركة" value={clCompany} onChange={(e) => setClCompany(e.target.value)} />
                <input className="apple-input dir-ltr" placeholder="رقم الهاتف 059..." value={clPhone} onChange={(e) => setClPhone(e.target.value)} />
                <input className="apple-input dir-ltr font-mono" placeholder="ألوان الهوية (#1E40AF, #F59E0B)" value={clColors} onChange={(e) => setClColors(e.target.value)} />
                <input className="apple-input" placeholder="الخطوط المعتمدة (Cairo, Inter)" value={clFonts} onChange={(e) => setClFonts(e.target.value)} />
                <input className="apple-input dir-ltr" placeholder="روابط Figma / Drive للشعارات" value={clLinks} onChange={(e) => setClLinks(e.target.value)} />
                <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end' }}>
                  <button type="button" className="btn-secondary" onClick={() => setModal(null)}>إلغاء</button>
                  <button type="submit" className="btn-primary" disabled={busy}>حفظ العميل</button>
                </div>
              </form>
            )}

            {modal === 'contract' && (
              <form noValidate onSubmit={submitContract} style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
                <h3 style={{ margin: 0 }}>+ عقد أو باقة شهرية جديدة</h3>
                <select className="apple-select" value={ctrClientId} onChange={(e) => setCtrClientId(e.target.value)}>
                  <option value="">اختر العميل ({clients[0]?.full_name})</option>
                  {clients.map((c) => <option key={c.id} value={c.id}>{c.full_name}</option>)}
                </select>
                <input className="apple-input" placeholder="عنوان المشروع / العقد" value={ctrTitle} onChange={(e) => setCtrTitle(e.target.value)} />
                <input type="number" inputMode="decimal" className="apple-input dir-ltr font-mono" placeholder="القيمة بالشيكل ₪" value={ctrAmount} onChange={(e) => setCtrAmount(e.target.value)} />
                <input type="date" className="apple-input dir-ltr font-mono" value={ctrDeadline} onChange={(e) => setCtrDeadline(e.target.value)} />
                <label style={{ display: 'flex', alignItems: 'center', gap: 8, fontSize: 13 }}>
                  <input type="checkbox" checked={ctrRetainer} onChange={(e) => setCtrRetainer(e.target.checked)} />
                  <span>باقة شهرية متكررة (Retainer)</span>
                </label>
                {ctrRetainer && (
                  <input type="number" min={1} max={28} className="apple-input dir-ltr font-mono" placeholder="يوم الفوترة الشهري (1-28)" value={ctrBillingDay} onChange={(e) => setCtrBillingDay(e.target.value)} />
                )}
                <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end' }}>
                  <button type="button" className="btn-secondary" onClick={() => setModal(null)}>إلغاء</button>
                  <button type="submit" className="btn-primary" disabled={busy}>إنشاء العقد</button>
                </div>
              </form>
            )}

            {modal === 'task' && (
              <form noValidate onSubmit={submitTask} style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
                <h3 style={{ margin: 0 }}>+ إسناد مهمة عمل جديدة</h3>
                <input className="apple-input" placeholder="عنوان المهمة" value={tskTitle} onChange={(e) => setTskTitle(e.target.value)} />
                <select className="apple-select" value={tskContractId} onChange={(e) => setTskContractId(e.target.value)}>
                  <option value="">بدون ربط بعقد</option>
                  {contracts.map((c) => <option key={c.id} value={c.id}>{c.contract_number} — {c.title}</option>)}
                </select>
                <select className="apple-select" value={tskMemberId} onChange={(e) => setTskMemberId(e.target.value)}>
                  <option value="">عضو الفريق الافتراضي ({members[0]?.full_name})</option>
                  {members.map((m) => {
                    const wl = workload.find((w) => w.memberId === m.id);
                    return <option key={m.id} value={m.id}>{m.full_name} ({wl?.estimatedHours ?? 0} ساعة محجوزة)</option>;
                  })}
                </select>
                <input type="number" inputMode="decimal" className="apple-input dir-ltr font-mono" placeholder="الساعات المقدرة" value={tskHours} onChange={(e) => setTskHours(e.target.value)} />
                <input type="date" className="apple-input dir-ltr font-mono" value={tskDeadline} onChange={(e) => setTskDeadline(e.target.value)} />
                <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end' }}>
                  <button type="button" className="btn-secondary" onClick={() => setModal(null)}>إلغاء</button>
                  <button type="submit" className="btn-primary" disabled={busy}>حفظ المهمة</button>
                </div>
              </form>
            )}

            {modal === 'payment' && (
              <form noValidate onSubmit={submitPayment} style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
                <h3 style={{ margin: 0 }}>+ تسجيل سند قبض / دفعة</h3>
                <select
                  className="apple-select"
                  value={payClientId}
                  onChange={(e) => {
                    setPayClientId(e.target.value);
                    setPayContractId('');
                  }}
                >
                  <option value="">اختر العميل ({clients[0]?.full_name})</option>
                  {clients.map((c) => <option key={c.id} value={c.id}>{c.full_name}</option>)}
                </select>
                <select className="apple-select" value={payContractId} onChange={(e) => setPayContractId(e.target.value)}>
                  <option value="">دفعة عامة على الحساب (تُوزع تلقائياً)</option>
                  {contracts
                    .filter((c) => c.client_id === (payClientId || clients[0]?.id) && c.status !== 4)
                    .map((c) => <option key={c.id} value={c.id}>{c.title}</option>)}
                </select>
                <input type="number" inputMode="decimal" className="apple-input dir-ltr font-mono" placeholder="المبلغ بالشيكل ₪" value={payAmount} onChange={(e) => setPayAmount(e.target.value)} />
                <select className="apple-select" value={payMethod} onChange={(e) => setPayMethod(e.target.value)}>
                  <option value="1">كاش</option>
                  <option value="2">تحويل بنكي</option>
                  <option value="3">Bit</option>
                  <option value="4">شيك</option>
                  <option value="5">بطاقة ائتمان</option>
                </select>
                <input className="apple-input" placeholder="ملاحظة / رقم مرجع" value={payNotes} onChange={(e) => setPayNotes(e.target.value)} />
                <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end' }}>
                  <button type="button" className="btn-secondary" onClick={() => setModal(null)}>إلغاء</button>
                  <button type="submit" className="btn-primary" disabled={busy}>تأكيد الدفعة</button>
                </div>
              </form>
            )}

            {modal === 'check' && (
              <form noValidate onSubmit={submitCheck} style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
                <h3 style={{ margin: 0 }}>+ قيد شيك مصرفي</h3>
                <select
                  className="apple-select"
                  value={chkClientId}
                  onChange={(e) => {
                    setChkClientId(e.target.value);
                    setChkContractId('');
                  }}
                >
                  <option value="">اختر العميل ({clients[0]?.full_name})</option>
                  {clients.map((c) => <option key={c.id} value={c.id}>{c.full_name}</option>)}
                </select>
                <select className="apple-select" value={chkContractId} onChange={(e) => setChkContractId(e.target.value)}>
                  <option value="">قيد عام على حساب العميل</option>
                  {contracts
                    .filter((c) => c.client_id === (chkClientId || clients[0]?.id) && c.status !== 4)
                    .map((c) => <option key={c.id} value={c.id}>{c.title}</option>)}
                </select>
                <input className="apple-input dir-ltr font-mono" placeholder="رقم الشيك" value={chkNum} onChange={(e) => setChkNum(e.target.value)} />
                <input className="apple-input" placeholder="اسم البنك" value={chkBank} onChange={(e) => setChkBank(e.target.value)} />
                <input type="number" inputMode="decimal" className="apple-input dir-ltr font-mono" placeholder="القيمة بالشيكل ₪" value={chkAmount} onChange={(e) => setChkAmount(e.target.value)} />
                <input type="date" className="apple-input dir-ltr font-mono" value={chkDue} onChange={(e) => setChkDue(e.target.value)} />
                <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end' }}>
                  <button type="button" className="btn-secondary" onClick={() => setModal(null)}>إلغاء</button>
                  <button type="submit" className="btn-primary" disabled={busy}>حفظ الشيك</button>
                </div>
              </form>
            )}

            {modal === 'lead' && (
              <form noValidate onSubmit={submitLead} style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
                <h3 style={{ margin: 0 }}>+ عرض سعر / فرصة جديدة</h3>
                <input className="apple-input" placeholder="اسم العميل المحتمل" value={ldName} onChange={(e) => setLdName(e.target.value)} />
                <input className="apple-input" placeholder="اسم الشركة" value={ldCompany} onChange={(e) => setLdCompany(e.target.value)} />
                <input className="apple-input dir-ltr" placeholder="رقم الهاتف" value={ldPhone} onChange={(e) => setLdPhone(e.target.value)} />
                <input className="apple-input" placeholder="عنوان العرض والمشروع" value={ldTitle} onChange={(e) => setLdTitle(e.target.value)} />
                <input type="number" inputMode="decimal" className="apple-input dir-ltr font-mono" placeholder="القيمة المقترحة (₪)" value={ldAmount} onChange={(e) => setLdAmount(e.target.value)} />
                <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end' }}>
                  <button type="button" className="btn-secondary" onClick={() => setModal(null)}>إلغاء</button>
                  <button type="submit" className="btn-primary" disabled={busy}>حفظ العرض</button>
                </div>
              </form>
            )}
          </div>
        </div>
      )}
    </div>
  );
}

export async function settleCheckToPaymentSupabase(
  check: BankCheckRow,
  existingPayments: PaymentRecordRow[],
  allContracts?: ContractRow[]
): Promise<{ ok: boolean; msg: string }> {
  if (!(Number(check.amount) > 0)) {
    return { ok: false, msg: 'لا يمكن تحصيل شيك بقيمة صفر أو سالبة.' };
  }

  // ✅ SECURITY & CONCURRENCY FIX (H-04): استخدام RPC ذرّي لمنع سباق التحصيل المزدوج (Double Credit)
  const { data: rpcData, error: rpcErr } = await supabase.rpc('settle_bank_check_atomic', {
    p_check_id: check.id,
  });
  if (!rpcErr && rpcData) {
    const res = rpcData as { ok?: boolean; msg?: string };
    return { ok: Boolean(res.ok), msg: res.msg ?? 'تم تحصيل الشيك بنجاح.' };
  }
  // Fallback آمن فقط في حال لم تُطبَّق هجرة SQL بعد على قاعدة البيانات الحية
  const isMissingRpc = rpcErr && (rpcErr.code === 'PGRST202' || rpcErr.message?.includes('settle_bank_check_atomic'));
  if (rpcErr && !isMissingRpc) {
    return { ok: false, msg: rpcErr.message };
  }

  const validContractId = check.contract_id
    ? (allContracts
        ? (allContracts.find((c) => c.id === check.contract_id && c.client_id === check.client_id && c.status !== 4)?.id ?? null)
        : check.contract_id)
    : null;

  const { data: freshPays } = await supabase
    .from('payment_records')
    .select('id, is_confirmed')
    .eq('bank_check_id', check.id)
    .limit(1);
  const existing = (freshPays && freshPays[0]) || existingPayments.find((p) => p.bank_check_id === check.id);
  const nowIso = new Date().toISOString();

  if (existing?.is_confirmed) {
    if (check.status !== 3) {
      const { error: syncErr } = await supabase
        .from('bank_checks')
        .update({ status: 3, contract_id: validContractId, updated_at: nowIso })
        .eq('id', check.id);
      if (syncErr) return { ok: false, msg: syncErr.message };
    }
    return { ok: true, msg: 'الشيك محصل ومقيد مسبقاً.' };
  }

  let createdPaymentId: string | null = null;
  if (existing) {
    const { error: updErr } = await supabase
      .from('payment_records')
      .update({
        client_id: check.client_id,
        contract_id: validContractId,
        amount: check.amount,
        payment_date: nowIso,
        is_confirmed: true,
        notes: 'تم إعادة تحصيل الشيك وقيد الدفعة تلقائياً',
        updated_at: nowIso,
      })
      .eq('id', existing.id);
    if (updErr) return { ok: false, msg: updErr.message };
  } else {
    createdPaymentId = crypto.randomUUID();
    const { error: insErr } = await supabase.from('payment_records').insert({
      id: createdPaymentId,
      client_id: check.client_id,
      contract_id: validContractId,
      bank_check_id: check.id,
      amount: check.amount,
      payment_date: nowIso,
      method: 4,
      reference_number: `شيك ${check.check_number} - ${check.bank_name}`,
      notes: 'تم تحصيل الشيك وقيد الدفعة تلقائياً',
      is_confirmed: true,
    });
    if (insErr) return { ok: false, msg: insErr.message };
  }

  const { error: chkErr } = await supabase
    .from('bank_checks')
    .update({ status: 3, contract_id: validContractId, updated_at: nowIso })
    .eq('id', check.id);
  if (chkErr) {
    if (createdPaymentId) {
      await supabase.from('payment_records').delete().eq('id', createdPaymentId);
    } else if (existing) {
      await supabase.from('payment_records').update({ is_confirmed: false, updated_at: nowIso }).eq('id', existing.id);
    }
    return { ok: false, msg: `تعذر تحديث حالة الشيك وتم التراجع عن القيد: ${chkErr.message}` };
  }

  return {
    ok: true,
    msg: existing
      ? `تم إعادة تحصيل الشيك #${check.check_number} وتأكيد الدفعة بنجاح.`
      : `تم تحصيل الشيك #${check.check_number} وقيد الدفعة بنجاح.`,
  };
}

export async function revertCheckStatusSupabase(
  check: BankCheckRow,
  targetStatus: 1 | 2 | 4,
  existingPayments: PaymentRecordRow[],
  reason?: string
): Promise<{ ok: boolean; msg: string; reversedCount: number }> {
  const { data: rpcData, error: rpcErr } = await supabase.rpc('revert_bank_check_atomic', {
    p_check_id: check.id,
    p_target_status: targetStatus,
    p_reason: reason?.trim() || null,
  });
  if (!rpcErr && rpcData) {
    const res = rpcData as { ok?: boolean; msg?: string; reversedCount?: number };
    return { ok: Boolean(res.ok), msg: res.msg ?? 'تم تعديل حالة الشيك.', reversedCount: Number(res.reversedCount ?? 0) };
  }
  const isMissingRpc = rpcErr && (rpcErr.code === 'PGRST202' || rpcErr.message?.includes('revert_bank_check_atomic'));
  if (rpcErr && !isMissingRpc) {
    return { ok: false, msg: rpcErr.message, reversedCount: 0 };
  }

  const nowIso = new Date().toISOString();
  const statusLabelAr = targetStatus === 1 ? 'غير مستلم / في الخزنة' : targetStatus === 2 ? 'مودع في البنك' : 'مرتجع';
  const updatedNotes = reason?.trim()
    ? `${check.notes ? `${check.notes}\n` : ''}[تغيير حالة الشيك إلى ${statusLabelAr}]: ${reason.trim()}`
    : check.notes;

  const { error: chkErr } = await supabase
    .from('bank_checks')
    .update({ status: targetStatus, notes: updatedNotes, updated_at: nowIso })
    .eq('id', check.id);
  if (chkErr) {
    return { ok: false, msg: chkErr.message, reversedCount: 0 };
  }

  const confirmedLinked = existingPayments.filter((p) => p.bank_check_id === check.id && p.is_confirmed);
  let reversedCount = 0;
  for (const pay of confirmedLinked) {
    const revNote = `${pay.notes ? `${pay.notes} | ` : ''}عكس قيد تلقائي بعد إرجاع الشيك إلى (${statusLabelAr})`;
    const { error: payErr } = await supabase
      .from('payment_records')
      .update({ is_confirmed: false, notes: revNote, updated_at: nowIso })
      .eq('id', pay.id);
    if (payErr) {
      return { ok: false, msg: `تم تحديث الشيك لكن تعذر عكس إحدى الدفعات: ${payErr.message}`, reversedCount };
    }
    reversedCount += 1;
  }

  const revHint = reversedCount > 0 ? ` وعكس ${reversedCount} دفعة مؤكدة مرتبطة به` : '';
  return {
    ok: true,
    msg: `تم إرجاع الشيك #${check.check_number} إلى حالة (${statusLabelAr})${revHint}.`,
    reversedCount,
  };
}

export async function updateCheckDetailsSupabase(
  check: BankCheckRow,
  updated: {
    check_number: string;
    bank_name: string;
    branch_name: string;
    drawer_name: string;
    amount: number;
    due_date: string;
    status: 1 | 2 | 3 | 4;
    contract_id: string | null;
    notes: string;
  },
  existingPayments: PaymentRecordRow[],
  allContracts?: ContractRow[]
): Promise<{ ok: boolean; msg: string }> {
  const num = updated.check_number.trim();
  const bank = updated.bank_name.trim();
  if (!num) return { ok: false, msg: 'يرجى إدخال رقم الشيك.' };
  if (!bank) return { ok: false, msg: 'يرجى إدخال اسم البنك.' };
  if (!Number.isFinite(updated.amount) || updated.amount <= 0) {
    return { ok: false, msg: 'يرجى إدخال قيمة صحيحة أكبر من صفر.' };
  }

  const nowIso = new Date().toISOString();
  // ✅ FIX (H-04): استبعاد العقود الملغاة (status === 4) عند ربط الشيك بعقد
  const validContractId =
    updated.contract_id && (!allContracts || allContracts.some((c) => c.id === updated.contract_id && c.client_id === check.client_id && c.status !== 4))
      ? updated.contract_id
      : null;

  if (updated.status === 3) {
    const { error: metaErr } = await supabase
      .from('bank_checks')
      .update({
        check_number: num,
        bank_name: bank,
        branch_name: updated.branch_name.trim(),
        drawer_name: updated.drawer_name.trim(),
        amount: updated.amount,
        due_date: updated.due_date || check.due_date,
        contract_id: validContractId,
        notes: updated.notes.trim(),
        updated_at: nowIso,
      })
      .eq('id', check.id);
    if (metaErr) return { ok: false, msg: metaErr.message };

    const refreshedCheck: BankCheckRow = {
      ...check,
      check_number: num,
      bank_name: bank,
      branch_name: updated.branch_name.trim(),
      drawer_name: updated.drawer_name.trim(),
      amount: updated.amount,
      due_date: updated.due_date || check.due_date,
      contract_id: validContractId,
      notes: updated.notes.trim(),
    };

    const existingConfirmed = existingPayments.find((p) => p.bank_check_id === check.id && p.is_confirmed);
    if (check.status === 3 && existingConfirmed) {
      const { error: syncPayErr } = await supabase
        .from('payment_records')
        .update({
          amount: updated.amount,
          contract_id: validContractId,
          reference_number: `شيك ${num} - ${bank}`,
          updated_at: nowIso,
        })
        .eq('id', existingConfirmed.id);
      if (syncPayErr) {
        return { ok: false, msg: `تم حفظ بيانات الشيك لكن تعذر مزامنة الدفعة: ${syncPayErr.message}` };
      }
      return { ok: true, msg: `تم تحديث بيانات الشيك #${num} ومزامنة الدفعة بنجاح.` };
    }

    return settleCheckToPaymentSupabase(refreshedCheck, existingPayments, allContracts);
  }

  const { error: updErr } = await supabase
    .from('bank_checks')
    .update({
      check_number: num,
      bank_name: bank,
      branch_name: updated.branch_name.trim(),
      drawer_name: updated.drawer_name.trim(),
      amount: updated.amount,
      due_date: updated.due_date || check.due_date,
      status: updated.status,
      contract_id: validContractId,
      notes: updated.notes.trim(),
      updated_at: nowIso,
    })
    .eq('id', check.id);
  if (updErr) return { ok: false, msg: updErr.message };

  const confirmedLinked = existingPayments.filter((p) => p.bank_check_id === check.id && p.is_confirmed);
  let reversedCount = 0;
  for (const pay of confirmedLinked) {
    const { error: revErr } = await supabase
      .from('payment_records')
      .update({
        is_confirmed: false,
        notes: `${pay.notes ? `${pay.notes} | ` : ''}عكس قيد تلقائي بعد تعديل حالة الشيك`,
        updated_at: nowIso,
      })
      .eq('id', pay.id);
    if (revErr) {
      return { ok: false, msg: `تم تحديث الشيك لكن فشل عكس الدفعة المرتبطة: ${revErr.message}` };
    }
    reversedCount += 1;
  }

  return {
    ok: true,
    msg: reversedCount > 0
      ? `تم تحديث الشيك #${num} وعكس ${reversedCount} دفعة مؤكدة.`
      : `تم تحديث بيانات الشيك #${num} بنجاح.`,
  };
}
