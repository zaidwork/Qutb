import { useEffect, useState } from 'react';
import {
  CheckCircle2,
  MessageCircle,
  FolderKanban,
  Edit3,
  Printer,
  Palette,
  Copy,
  Home,
  Wallet,
  PenTool,
  ShieldCheck,
} from 'lucide-react';
import { supabase } from '../lib/supabase';
import {
  allocateClientPaymentsToContracts,
  buildPrintableMonthlyReportHtml,
  calculateClientFinancials,
  calculateContractProgress,
  checkStatusLabel,
  clearLocalDraft,
  contractStatusLabel,
  createCoalescedRefresher,
  formatIls,
  loadLocalDraft,
  paymentMethodLabel,
  safeDateSlice,
  saveLocalDraft,
  subscribeOnlineVisibility,
  taskStatusLabel,
} from '../lib/portalLogic';
import { ChatCenter } from './ChatCenter';
import type { BankCheckRow, ClientBrandKitRow, ContractRow, PaymentRecordRow, Profile, TaskItemRow } from '../types/portal';

interface ClientWorkspaceProps {
  profile: Profile;
  onNotify: (msg: string, tone?: 'success' | 'error') => void;
}

type ClientTab = 'overview' | 'projects' | 'finance' | 'chat';

export function ClientWorkspace({ profile, onNotify }: ClientWorkspaceProps) {
  const tabKey = `vp_client_tab_${profile.id}`;
  const [tab, setTab] = useState<ClientTab>(() => {
    try {
      const saved = sessionStorage.getItem(tabKey) as ClientTab | null;
      return saved && ['overview', 'projects', 'finance', 'chat'].includes(saved) ? saved : 'overview';
    } catch {
      return 'overview';
    }
  });
  const [contracts, setContracts] = useState<ContractRow[]>([]);
  const [tasks, setTasks] = useState<TaskItemRow[]>([]);
  const [payments, setPayments] = useState<PaymentRecordRow[]>([]);
  const [checks, setChecks] = useState<BankCheckRow[]>([]);
  const [brandKit, setBrandKit] = useState<ClientBrandKitRow | null>(null);
  const [feedbackModalTask, setFeedbackModalTask] = useState<TaskItemRow | null>(null);
  const [feedbackText, setFeedbackText] = useState('');
  const [signModalContract, setSignModalContract] = useState<ContractRow | null>(null);
  const [signerFullName, setSignerFullName] = useState(profile.full_name || '');
  const [signAgreementChecked, setSignAgreementChecked] = useState(false);
  const [actionBusy, setActionBusy] = useState(false);

  const feedbackDraftKey = feedbackModalTask ? `vp_client_feedback_${profile.id}_${feedbackModalTask.id}` : '';

  useEffect(() => {
    try {
      sessionStorage.setItem(tabKey, tab);
    } catch { /* ignore */ }
  }, [tab, tabKey]);

  const loadData = async () => {
    const bkQuery = profile.linked_entity_id
      ? supabase.from('client_brand_kits').select('*').eq('client_id', profile.linked_entity_id).limit(1)
      : supabase.from('client_brand_kits').select('*').limit(1);
    const [{ data: cData }, { data: tData }, { data: pData }, { data: chData }, { data: bkData }] = await Promise.all([
      supabase.from('contracts').select('*').order('created_at', { ascending: false }),
      supabase.from('task_items').select('*').order('deadline', { ascending: true }),
      supabase.from('payment_records').select('*').order('payment_date', { ascending: false }),
      supabase.from('bank_checks').select('*').order('due_date', { ascending: true }),
      bkQuery,
    ]);

    if (cData) setContracts(cData as ContractRow[]);
    if (tData) setTasks(tData as TaskItemRow[]);
    if (pData) setPayments(pData as PaymentRecordRow[]);
    if (chData) setChecks(chData as BankCheckRow[]);
    if (bkData && bkData.length > 0) setBrandKit(bkData[0] as ClientBrandKitRow);
  };

  useEffect(() => {
    void loadData();
    const refresher = createCoalescedRefresher(loadData, 600);
    const channel = supabase
      .channel(`client-live-${profile.id}`)
      .on('postgres_changes', { event: '*', schema: 'public', table: 'contracts' }, () => refresher.trigger())
      .on('postgres_changes', { event: '*', schema: 'public', table: 'task_items' }, () => refresher.trigger())
      .on('postgres_changes', { event: '*', schema: 'public', table: 'payment_records' }, () => refresher.trigger())
      .on('postgres_changes', { event: '*', schema: 'public', table: 'bank_checks' }, () => refresher.trigger())
      .subscribe();

    const unsubSync = subscribeOnlineVisibility(() => refresher.trigger());
    return () => {
      unsubSync();
      refresher.dispose();
      void supabase.removeChannel(channel);
    };
  }, [profile.id]);

  const financials = calculateClientFinancials(contracts, payments);
  const contractAlloc = allocateClientPaymentsToContracts(contracts, payments);
  const activeContractsCount = contracts.filter((c) => c.status !== 4).length;
  const pendingApprovalCount = tasks.filter((t) => !t.client_approved && (t.status === 3 || t.status === 4)).length;

  const openPrintableMonthlyPdf = () => {
    const monthLabel = new Date().toLocaleDateString('ar-EG', { month: 'long', year: 'numeric' });
    const html = buildPrintableMonthlyReportHtml({
      clientName: profile.full_name,
      monthLabel,
      totalDeals: financials.totalAgreed,
      totalPaid: financials.totalPaid,
      remainingBalance: financials.remainingBalance,
      logoUrl: `${window.location.origin}/brand/vivid-pulse-full.png`,
      tasks: tasks.map((t) => ({
        title: t.title,
        statusLabel: taskStatusLabel(t.status),
        progress_percentage: t.progress_percentage,
      })),
      payments: payments
        .filter((p) => p.is_confirmed && Number(p.amount) > 0)
        .map((p) => ({
          payment_date: p.payment_date,
          amount: p.amount,
          methodLabel: paymentMethodLabel(p.method),
        })),
    });
    const blobUrl = URL.createObjectURL(new Blob([html], { type: 'text/html;charset=utf-8' }));
    window.open(blobUrl, '_blank', 'noopener,noreferrer');
    window.setTimeout(() => URL.revokeObjectURL(blobUrl), 60_000);
    onNotify('تم تجهيز التقرير القابل للطباعة أو الحفظ كـ PDF.');
  };

  const approveStage = async (task: TaskItemRow) => {
    if (actionBusy) return;
    setActionBusy(true);
    try {
      const { data: res, error } = await supabase.rpc('review_client_deliverable_atomic', {
        p_task_id: task.id,
        p_approve: true,
        p_feedback: 'معتمد من العميل',
      });

      const payload = res as { ok?: boolean; error?: string } | null;
      if (error) onNotify(error.message, 'error');
      else if (payload && payload.ok === false) onNotify(payload.error || 'تعذر اعتماد المرحلة.', 'error');
      else {
        onNotify(`تم اعتماد مرحلة "${task.title}" وإغلاقها بنجاح.`);
        await loadData();
      }
    } finally {
      setActionBusy(false);
    }
  };

  const submitContractSignature = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!signModalContract || actionBusy) return;
    const cleanName = signerFullName.trim();
    if (cleanName.length < 2) {
      onNotify('يرجى إدخال الاسم الكامل للموقّع قبل الاعتماد.', 'error');
      return;
    }
    if (!signAgreementChecked) {
      onNotify('يرجى تأكيد الموافقة على بنود العقد والشروط.', 'error');
      return;
    }

    setActionBusy(true);
    try {
      const { data: res, error } = await supabase.rpc('sign_client_contract_atomic', {
        p_contract_id: signModalContract.id,
        p_signer_name: cleanName,
      });
      const payload = res as { ok?: boolean; error?: string; signature_code?: string } | null;
      if (error) {
        onNotify(error.message, 'error');
      } else if (payload && payload.ok === false) {
        onNotify(payload.error || 'تعذر توقيع العقد إلكترونياً.', 'error');
      } else {
        onNotify(`تم توقيع واعتماد العقد إلكترونياً بنجاح (${payload?.signature_code || 'معتمد'}).`);
        setSignModalContract(null);
        setSignAgreementChecked(false);
        await loadData();
      }
    } finally {
      setActionBusy(false);
    }
  };

  useEffect(() => {
    if (feedbackModalTask) {
      setFeedbackText(loadLocalDraft(`vp_client_feedback_${profile.id}_${feedbackModalTask.id}`));
    }
  }, [feedbackModalTask, profile.id]);

  const submitRevisionFeedback = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!feedbackModalTask || actionBusy) return;
    if (!feedbackText.trim()) {
      onNotify('يرجى كتابة ملاحظات التعديل المطلوبة أولاً.', 'error');
      return;
    }
    if (feedbackModalTask.current_revisions_count >= feedbackModalTask.max_free_revisions) {
      onNotify('تم استنفاد رصيد التعديلات المجانية لهذه المرحلة — تواصل مع الإدارة عبر المراسلة.', 'error');
      return;
    }

    setActionBusy(true);
    try {
      const { data: res, error } = await supabase.rpc('review_client_deliverable_atomic', {
        p_task_id: feedbackModalTask.id,
        p_approve: false,
        p_feedback: feedbackText.trim(),
      });

      const payload = res as { ok?: boolean; error?: string } | null;
      if (error) onNotify(error.message, 'error');
      else if (payload && payload.ok === false) onNotify(payload.error || 'تعذر تسجيل طلب التعديل.', 'error');
      else {
        clearLocalDraft(feedbackDraftKey);
        onNotify('تم إرسال ملاحظة التعديل لفريق Vivid Pulse بنجاح.');
        setFeedbackModalTask(null);
        setFeedbackText('');
        await loadData();
      }
    } finally {
      setActionBusy(false);
    }
  };

  const renderContractsSection = () => (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 14 }}>
      {contracts.length === 0 ? (
        <div className="glass-panel card-pad" style={{ textAlign: 'center', color: 'var(--text-muted)' }}>
          لا توجد مشاريع أو عقود مسجلة حالياً.
        </div>
      ) : (
        contracts.map((c) => {
          const cTasks = tasks.filter((t) => t.contract_id === c.id);
          const pct = calculateContractProgress(c.status, cTasks);
          const cFin = contractAlloc.get(c.id);
          return (
            <div key={c.id} className="glass-panel card-pad">
              <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'flex-start', flexWrap: 'wrap', gap: 10 }}>
                <div style={{ flex: 1, minWidth: 200 }}>
                  <div style={{ display: 'flex', gap: 6, alignItems: 'center', flexWrap: 'wrap' }}>
                    <span className="badge badge-blue font-mono dir-ltr">{c.contract_number}</span>
                    {c.is_retainer && <span className="badge badge-green">باقة شهرية</span>}
                    {c.status === 4 && <span className="badge badge-red">ملغي</span>}
                    {c.client_signed_at && c.client_signed_name ? (
                      <span className="badge badge-green" title={`رمز التحقق: ${c.client_signature_code || ''}`}>
                        <ShieldCheck size={12} />
                        <span>موقّع إلكترونياً</span>
                      </span>
                    ) : (
                      (c.status === 1 || c.status === 2) && (
                        <button
                          type="button"
                          className="btn-primary no-print"
                          style={{ padding: '4px 10px', fontSize: 11, minHeight: 28 }}
                          onClick={() => {
                            setSignModalContract(c);
                            setSignerFullName(profile.full_name || '');
                            setSignAgreementChecked(false);
                          }}
                        >
                          <PenTool size={11} />
                          <span>توقيع واعتماد العقد</span>
                        </button>
                      )
                    )}
                    <button
                      type="button"
                      className="btn-secondary no-print"
                      style={{ padding: '4px 9px', fontSize: 11, minHeight: 28 }}
                      onClick={async () => {
                        await navigator.clipboard.writeText(`${window.location.origin}/?track=${c.tracking_token}`);
                        onNotify('تم نسخ رابط المتابعة المباشر للمشروع.');
                      }}
                    >
                      <Copy size={11} /> رابط المتابعة
                    </button>
                  </div>
                  <h3 style={{ margin: '7px 0 3px 0', fontSize: 16 }}>{c.title}</h3>
                  <div style={{ fontSize: 12, color: 'var(--text-muted)' }}>
                    {contractStatusLabel(c.status)} • التسليم: <span className="font-mono dir-ltr">{safeDateSlice(c.delivery_deadline)}</span>
                  </div>
                  {c.client_signed_at && c.client_signed_name && (
                    <div style={{ marginTop: 6, padding: '6px 10px', borderRadius: 10, background: 'rgba(16, 185, 129, 0.1)', border: '1px solid rgba(16, 185, 129, 0.35)', fontSize: 11.5, color: '#065f46', display: 'flex', justifyContent: 'space-between', flexWrap: 'wrap', gap: 6 }}>
                      <span>✓ موقّع ومعتمد إلكترونياً باسم: <strong>{c.client_signed_name}</strong></span>
                      <span className="font-mono dir-ltr">{safeDateSlice(c.client_signed_at)} • {c.client_signature_code}</span>
                    </div>
                  )}
                  {c.status !== 4 && cFin && (
                    <div style={{ fontSize: 12, marginTop: 6, display: 'flex', gap: 10, flexWrap: 'wrap' }}>
                      <span>القيمة: <strong className="font-mono dir-ltr">{formatIls(cFin.agreedAmount)}</strong></span>
                      <span style={{ color: 'var(--green)' }}>المدفوع: <strong className="font-mono dir-ltr">{formatIls(cFin.effectivePaid)}</strong></span>
                      <span style={{ color: cFin.remainingBalance > 0 ? 'var(--amber)' : 'var(--green)' }}>المتبقي: <strong className="font-mono dir-ltr">{formatIls(cFin.remainingBalance)}</strong></span>
                    </div>
                  )}
                </div>
                <div style={{ textAlign: 'left' }}>
                  <div style={{ fontSize: 22, fontWeight: 900, color: 'var(--primary-blue)' }}>{pct}%</div>
                  <div style={{ fontSize: 11, color: 'var(--text-muted)' }}>نسبة الإنجاز</div>
                </div>
              </div>

              <div style={{ height: 9, borderRadius: 999, background: '#e2e8f0', overflow: 'hidden', marginTop: 12 }}>
                <div style={{ height: '100%', width: `${pct}%`, background: 'linear-gradient(90deg, #1d4ed8, #10b981)', transition: 'width 0.35s ease' }} />
              </div>

              <h4 style={{ margin: '14px 0 8px 0', fontSize: 13.5 }}>مراحل التنفيذ والتسليم ({cTasks.length})</h4>
              <div style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
                {cTasks.map((t) => {
                  const remainingRevs = Math.max(0, t.max_free_revisions - t.current_revisions_count);
                  return (
                    <div key={t.id} style={{ padding: '12px 13px', borderRadius: 15, background: 'rgba(255,255,255,0.72)', border: '1px solid var(--border-subtle)', display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: 10 }}>
                      <div style={{ flex: 1, minWidth: 190 }}>
                        <div style={{ fontWeight: 700, fontSize: 13.5 }}>{t.title}</div>
                        <div style={{ fontSize: 12, color: 'var(--text-muted)', display: 'flex', gap: 8, flexWrap: 'wrap', marginTop: 3 }}>
                          <span>{taskStatusLabel(t.status)} • {t.progress_percentage}%</span>
                          <span className={`badge ${remainingRevs > 0 ? 'badge-blue' : 'badge-amber'}`}>
                            التعديلات المتبقية: {remainingRevs} / {t.max_free_revisions}
                          </span>
                        </div>
                        {t.deliverable_link_or_notes && (
                          <div style={{ fontSize: 12, marginTop: 4, color: 'var(--primary-blue)', wordBreak: 'break-word' }}>
                            المخرجات: {t.deliverable_link_or_notes}
                          </div>
                        )}
                        {t.client_feedback && (
                          <div style={{ fontSize: 12, marginTop: 2, color: 'var(--amber)' }}>ملاحظتك: {t.client_feedback}</div>
                        )}
                      </div>
                      <div style={{ display: 'flex', gap: 6, alignItems: 'center', flexWrap: 'wrap' }}>
                        {t.client_approved ? (
                          <span className="badge badge-green">معتمد منكم ✓</span>
                        ) : (
                          (t.status === 3 || t.status === 4) && (
                            <>
                              <button type="button" className="btn-secondary btn-success" disabled={actionBusy} onClick={() => void approveStage(t)}>
                                <CheckCircle2 size={14} />
                                <span>اعتماد</span>
                              </button>
                              <button
                                type="button"
                                className="btn-secondary"
                                disabled={actionBusy || remainingRevs <= 0}
                                onClick={() => { setFeedbackModalTask(t); setFeedbackText(''); }}
                              >
                                <Edit3 size={14} />
                                <span>طلب تعديل</span>
                              </button>
                            </>
                          )
                        )}
                      </div>
                    </div>
                  );
                })}
              </div>
            </div>
          );
        })
      )}
    </div>
  );

  const renderFinanceSection = () => (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 14 }}>
      <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: 8 }}>
        <div style={{ fontSize: 13, fontWeight: 800, color: 'var(--text-primary)' }}>كشف الحساب والمدفوعات والشيكات</div>
        <button type="button" className="btn-primary" style={{ padding: '7px 14px', fontSize: 12.5, minHeight: 38 }} onClick={openPrintableMonthlyPdf}>
          <Printer size={14} />
          <span>تحميل كشف الحساب PDF</span>
        </button>
      </div>

      <div className="grid-2">
        <div className="glass-panel card-pad">
          <h3 style={{ margin: '0 0 12px 0', fontSize: 15.5 }}>سجل الدفعات ({payments.length})</h3>
          {payments.length === 0 ? (
            <div style={{ fontSize: 13, color: 'var(--text-muted)' }}>لا توجد دفعات مسجلة بعد.</div>
          ) : (
            <>
              <div className="table-wrap desktop-table-only">
                <table className="glass-table">
                  <thead><tr><th>التاريخ</th><th>المبلغ</th><th>الطريقة</th><th>الحالة</th><th>المرجع</th></tr></thead>
                  <tbody>
                    {payments.map((p) => (
                      <tr key={p.id} style={p.is_confirmed ? undefined : { opacity: 0.6 }}>
                        <td className="font-mono dir-ltr">{safeDateSlice(p.payment_date)}</td>
                        <td className="font-mono dir-ltr" style={{ color: p.is_confirmed ? 'var(--green)' : 'var(--text-muted)', fontWeight: 700, textDecoration: p.is_confirmed ? 'none' : 'line-through' }}>{formatIls(p.amount)}</td>
                        <td>{paymentMethodLabel(p.method)}</td>
                        <td>
                          <span className={`badge ${p.is_confirmed ? 'badge-green' : 'badge-red'}`}>
                            {p.is_confirmed ? 'مؤكدة' : 'ملغاة / مرتجع'}
                          </span>
                        </td>
                        <td className="font-mono dir-ltr">{p.reference_number || '-'}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
              <div className="mobile-card-list">
                {payments.map((p) => (
                  <div key={p.id} className="mobile-record-card" style={p.is_confirmed ? undefined : { opacity: 0.65 }}>
                    <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                      <strong className="font-mono dir-ltr" style={{ fontSize: 16, color: p.is_confirmed ? 'var(--green)' : 'var(--text-muted)' }}>{formatIls(p.amount)}</strong>
                      <span className={`badge ${p.is_confirmed ? 'badge-green' : 'badge-red'}`}>{p.is_confirmed ? 'مؤكدة' : 'ملغاة'}</span>
                    </div>
                    <div style={{ fontSize: 12, color: 'var(--text-muted)', display: 'flex', justifyContent: 'space-between' }}>
                      <span>{paymentMethodLabel(p.method)}</span>
                      <span className="font-mono dir-ltr">{safeDateSlice(p.payment_date)}</span>
                    </div>
                    {p.reference_number && <div style={{ fontSize: 11.5, color: 'var(--text-muted)' }}>المرجع: <span className="font-mono dir-ltr">{p.reference_number}</span></div>}
                  </div>
                ))}
              </div>
            </>
          )}
        </div>

        <div className="glass-panel card-pad">
          <h3 style={{ margin: '0 0 12px 0', fontSize: 15.5 }}>الشيكات المرتبطة ({checks.length})</h3>
          {checks.length === 0 ? (
            <div style={{ fontSize: 13, color: 'var(--text-muted)' }}>لا توجد شيكات مسجلة.</div>
          ) : (
            <>
              <div className="table-wrap desktop-table-only">
                <table className="glass-table">
                  <thead><tr><th>رقم الشيك</th><th>البنك</th><th>المبلغ</th><th>الاستحقاق</th><th>الحالة</th></tr></thead>
                  <tbody>
                    {checks.map((ch) => (
                      <tr key={ch.id}>
                        <td className="font-mono dir-ltr">#{ch.check_number}</td>
                        <td>{ch.bank_name}</td>
                        <td className="font-mono dir-ltr" style={{ fontWeight: 700 }}>{formatIls(ch.amount)}</td>
                        <td className="font-mono dir-ltr">{safeDateSlice(ch.due_date)}</td>
                        <td><span className="badge badge-gray">{checkStatusLabel(ch.status)}</span></td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
              <div className="mobile-card-list">
                {checks.map((ch) => (
                  <div key={ch.id} className="mobile-record-card">
                    <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                      <strong className="font-mono dir-ltr" style={{ fontSize: 15.5 }}>{formatIls(ch.amount)}</strong>
                      <span className="badge badge-gray">{checkStatusLabel(ch.status)}</span>
                    </div>
                    <div style={{ fontSize: 12, color: 'var(--text-muted)', display: 'flex', justifyContent: 'space-between' }}>
                      <span>{ch.bank_name} • <span className="font-mono dir-ltr">#{ch.check_number}</span></span>
                      <span className="font-mono dir-ltr">{safeDateSlice(ch.due_date)}</span>
                    </div>
                  </div>
                ))}
              </div>
            </>
          )}
        </div>
      </div>
    </div>
  );

  return (
    <div>
      <div className="nav-pills-bar desktop-only-pills">
        <button type="button" className={`nav-pill-btn ${tab === 'overview' ? 'active' : ''}`} onClick={() => setTab('overview')}>
          <Home size={15} />
          <span>الملخص الرئيسي</span>
        </button>
        <button type="button" className={`nav-pill-btn ${tab === 'projects' ? 'active' : ''}`} onClick={() => setTab('projects')}>
          <FolderKanban size={15} />
          <span>مشاريعي والتسليمات ({contracts.length})</span>
        </button>
        <button type="button" className={`nav-pill-btn ${tab === 'finance' ? 'active' : ''}`} onClick={() => setTab('finance')}>
          <Wallet size={15} />
          <span>المدفوعات والشيكات</span>
        </button>
        <button type="button" className={`nav-pill-btn ${tab === 'chat' ? 'active' : ''}`} onClick={() => setTab('chat')}>
          <MessageCircle size={15} />
          <span>محادثة الإدارة المباشرة</span>
        </button>
      </div>

      {tab === 'chat' && <ChatCenter profile={profile} onNotify={onNotify} />}

      {tab === 'overview' && (
        <div style={{ display: 'flex', flexDirection: 'column', gap: 14 }}>
          <div className="kpi-row" style={{ marginBottom: 0 }}>
            <div className="glass-panel kpi-tile">
              <span className="kpi-lbl">إجمالي قيمة العقود</span>
              <span className="kpi-val dir-ltr">{formatIls(financials.totalAgreed)}</span>
            </div>
            <div className="glass-panel kpi-tile">
              <span className="kpi-lbl">إجمالي ما تم دفعه</span>
              <span className="kpi-val dir-ltr" style={{ color: 'var(--green)' }}>{formatIls(financials.totalPaid)}</span>
            </div>
            <div className="glass-panel kpi-tile">
              <span className="kpi-lbl">{financials.advanceCredit > 0 ? 'رصيد دائن لصالحكم' : 'الرصيد المتبقي'}</span>
              <span
                className="kpi-val dir-ltr"
                style={{ color: financials.remainingBalance > 0 ? 'var(--amber)' : financials.advanceCredit > 0 ? 'var(--primary-blue)' : 'var(--green)' }}
              >
                {formatIls(financials.advanceCredit > 0 ? financials.advanceCredit : financials.remainingBalance)}
              </span>
            </div>
            <div className="glass-panel kpi-tile">
              <span className="kpi-lbl">المشاريع السارية</span>
              <span className="kpi-val" style={{ color: 'var(--primary-blue)' }}>{activeContractsCount}</span>
            </div>
          </div>

          <div className="glass-panel card-pad" style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: 10 }}>
            <div>
              <div style={{ fontWeight: 800, fontSize: 14.5 }}>كشف الحساب والملخص الشهري</div>
              <div style={{ fontSize: 12, color: 'var(--text-muted)' }}>يمكنك تحميل أو طباعة ملخص مشاريعك ومدفوعاتك بضغطة زر.</div>
            </div>
            <button type="button" className="btn-primary" style={{ padding: '8px 14px', fontSize: 12.5 }} onClick={openPrintableMonthlyPdf}>
              <Printer size={14} />
              <span>تحميل التقرير PDF</span>
            </button>
          </div>

          {brandKit && (brandKit.colors || brandKit.fonts || brandKit.links_notes) && (
            <div className="glass-panel card-pad">
              <div style={{ display: 'flex', alignItems: 'center', gap: 6, fontWeight: 800, marginBottom: 8 }}>
                <Palette size={15} color="var(--primary-blue)" />
                <span>حقيبة الهوية البصرية المعتمدة لعلامتكم (Brand Kit)</span>
              </div>
              <div style={{ display: 'flex', flexWrap: 'wrap', gap: 12, fontSize: 12.5 }}>
                {brandKit.colors && <div><strong>الألوان:</strong> <span className="font-mono dir-ltr">{brandKit.colors}</span></div>}
                {brandKit.fonts && <div><strong>الخطوط:</strong> {brandKit.fonts}</div>}
                {brandKit.links_notes && <div><strong>روابط الملفات:</strong> <span className="dir-ltr">{brandKit.links_notes}</span></div>}
              </div>
            </div>
          )}

          {renderContractsSection()}
        </div>
      )}

      {tab === 'projects' && renderContractsSection()}
      {tab === 'finance' && renderFinanceSection()}

      {feedbackModalTask && (
        <div className="modal-backdrop" onClick={() => setFeedbackModalTask(null)}>
          <form noValidate className="modal-card" onSubmit={submitRevisionFeedback} onClick={(e) => e.stopPropagation()}>
            <h3 style={{ margin: '0 0 8px 0' }}>طلب تعديل: {feedbackModalTask.title}</h3>
            <textarea
              className="apple-textarea"
              rows={4}
              placeholder="اكتب ملاحظات التعديل المطلوبة بوضوح للفريق..."
              value={feedbackText}
              onChange={(e) => {
                setFeedbackText(e.target.value);
                if (feedbackDraftKey) saveLocalDraft(feedbackDraftKey, e.target.value);
              }}
            />
            <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end', marginTop: 12 }}>
              <button type="button" className="btn-secondary" onClick={() => setFeedbackModalTask(null)}>إلغاء</button>
              <button type="submit" className="btn-primary" disabled={actionBusy}>إرسال طلب التعديل</button>
            </div>
          </form>
        </div>
      )}

      {signModalContract && (
        <div className="modal-backdrop" onClick={() => setSignModalContract(null)}>
          <form noValidate className="modal-card" onSubmit={submitContractSignature} onClick={(e) => e.stopPropagation()}>
            <div style={{ display: 'flex', alignItems: 'center', gap: 8, marginBottom: 8 }}>
              <ShieldCheck size={20} color="#059669" />
              <h3 style={{ margin: 0 }}>توقيع واعتماد العقد إلكترونياً</h3>
            </div>
            <div style={{ fontSize: 12.5, color: 'var(--text-muted)', marginBottom: 12 }}>
              العقد رقم <strong className="font-mono dir-ltr">{signModalContract.contract_number}</strong> — {signModalContract.title}
              <br />
              القيمة الإجمالية: <strong className="font-mono dir-ltr">{formatIls(signModalContract.total_amount)}</strong>
            </div>
            {signModalContract.terms_and_conditions && (
              <div style={{ padding: 10, borderRadius: 12, background: '#f8fafc', border: '1px solid #e2e8f0', fontSize: 12, maxHeight: 120, overflowY: 'auto', whiteSpace: 'pre-line', marginBottom: 12 }}>
                {signModalContract.terms_and_conditions}
              </div>
            )}
            <label style={{ display: 'block', fontSize: 12.5, fontWeight: 700, marginBottom: 5 }}>الاسم الكامل للموقّع (العميل المفوض)</label>
            <input
              type="text"
              className="apple-input"
              placeholder="اكتب اسمك الكامل لتوثيق التوقيع..."
              value={signerFullName}
              onChange={(e) => setSignerFullName(e.target.value)}
              style={{ marginBottom: 10 }}
            />
            <label style={{ display: 'flex', alignItems: 'center', gap: 8, fontSize: 12.5, cursor: 'pointer', marginBottom: 12 }}>
              <input
                type="checkbox"
                checked={signAgreementChecked}
                onChange={(e) => setSignAgreementChecked(e.target.checked)}
              />
              <span>أقر بموافقتي واعتمادي الإلكتروني الرسمي على نطاق العمل والشروط أعلاه.</span>
            </label>
            <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end' }}>
              <button type="button" className="btn-secondary" onClick={() => setSignModalContract(null)}>إلغاء</button>
              <button type="submit" className="btn-primary" disabled={actionBusy || !signAgreementChecked || signerFullName.trim().length < 2}>
                <PenTool size={14} />
                <span>تأكيد التوقيع الإلكتروني</span>
              </button>
            </div>
          </form>
        </div>
      )}

      <nav className="mobile-bottom-dock" aria-label="التنقل للعميل">
        <button type="button" className={`dock-item ${tab === 'overview' ? 'active' : ''}`} onClick={() => setTab('overview')}>
          <Home size={20} />
          <span>الرئيسية</span>
        </button>
        <button type="button" className={`dock-item ${tab === 'projects' ? 'active' : ''}`} onClick={() => setTab('projects')}>
          <FolderKanban size={20} />
          <span>مشاريعي</span>
          {pendingApprovalCount > 0 && <span className="dock-badge">{pendingApprovalCount}</span>}
        </button>
        <button type="button" className={`dock-item ${tab === 'finance' ? 'active' : ''}`} onClick={() => setTab('finance')}>
          <Wallet size={20} />
          <span>المالية</span>
        </button>
        <button type="button" className={`dock-item ${tab === 'chat' ? 'active' : ''}`} onClick={() => setTab('chat')}>
          <MessageCircle size={20} />
          <span>المراسلة</span>
        </button>
      </nav>
    </div>
  );
}
