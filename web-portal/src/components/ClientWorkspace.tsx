import { useEffect, useState } from 'react';
import { CheckCircle2, MessageCircle, FolderKanban, Edit3, Printer, Palette, Copy } from 'lucide-react';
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

export function ClientWorkspace({ profile, onNotify }: ClientWorkspaceProps) {
  const tabKey = `vp_client_tab_${profile.id}`;
  const [tab, setTab] = useState<'overview' | 'chat'>(() => {
    try {
      return (sessionStorage.getItem(tabKey) as 'overview' | 'chat') || 'overview';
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
  const [actionBusy, setActionBusy] = useState(false);

  const feedbackDraftKey = feedbackModalTask ? `vp_client_feedback_${profile.id}_${feedbackModalTask.id}` : '';

  useEffect(() => {
    try {
      sessionStorage.setItem(tabKey, tab);
    } catch { }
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

  const openPrintableMonthlyPdf = () => {
    const monthLabel = new Date().toLocaleDateString('ar-EG', { month: 'long', year: 'numeric' });
    const html = buildPrintableMonthlyReportHtml({
      clientName: profile.full_name,
      monthLabel,
      totalDeals: financials.totalAgreed,
      totalPaid: financials.totalPaid,
      remainingBalance: financials.remainingBalance,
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
      const { error } = await supabase
        .from('task_items')
        .update({ client_approved: true, client_feedback: 'معتمد من العميل' })
        .eq('id', task.id);

      if (error) onNotify(error.message, 'error');
      else {
        onNotify(`تم اعتماد مرحلة "${task.title}" بنجاح.`);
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

    setActionBusy(true);
    try {
      const { error } = await supabase
        .from('task_items')
        .update({
          client_approved: false,
          client_feedback: feedbackText.trim(),
          current_revisions_count: feedbackModalTask.current_revisions_count + 1,
        })
        .eq('id', feedbackModalTask.id);

      if (error) onNotify(error.message, 'error');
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

  return (
    <div>
      <div className="nav-pills-bar desktop-only-pills">
        <button type="button" className={`nav-pill-btn ${tab === 'overview' ? 'active' : ''}`} onClick={() => setTab('overview')}>
          <FolderKanban size={15} />
          <span>مشاريعي والحساب المالي</span>
        </button>
        <button type="button" className={`nav-pill-btn ${tab === 'chat' ? 'active' : ''}`} onClick={() => setTab('chat')}>
          <MessageCircle size={15} />
          <span>محادثة الإدارة المباشرة</span>
        </button>
      </div>

      {tab === 'chat' ? (
        <ChatCenter profile={profile} onNotify={onNotify} />
      ) : (
        <>
          <div className="kpi-row">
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

          <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: 8, marginBottom: 12 }}>
            <div style={{ fontSize: 13, fontWeight: 700, color: 'var(--text-muted)' }}>لوحة متابعة المشاريع والفواتير الخاصة بكم</div>
            <button type="button" className="btn-primary" style={{ padding: '7px 14px', fontSize: 12.5, minHeight: 38 }} onClick={openPrintableMonthlyPdf}>
              <Printer size={14} />
              <span>تحميل كشف الحساب / الملخص الشهري PDF</span>
            </button>
          </div>

          {brandKit && (brandKit.colors || brandKit.fonts || brandKit.links_notes) && (
            <div className="glass-panel card-pad" style={{ marginBottom: 14 }}>
              <div style={{ display: 'flex', alignItems: 'center', gap: 6, fontWeight: 800, marginBottom: 8 }}>
                <Palette size={15} color="var(--primary-blue)" />
                <span>حقيبة الهوية البصرية المعتمدة لعلامتكم (Brand Kit)</span>
              </div>
              <div style={{ display: 'flex', flexWrap: 'wrap', gap: 14, fontSize: 12.5 }}>
                {brandKit.colors && <div><strong>الألوان:</strong> <span className="font-mono dir-ltr">{brandKit.colors}</span></div>}
                {brandKit.fonts && <div><strong>الخطوط:</strong> {brandKit.fonts}</div>}
                {brandKit.links_notes && <div><strong>روابط الملفات:</strong> <span className="dir-ltr">{brandKit.links_notes}</span></div>}
              </div>
            </div>
          )}

          <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
            {contracts.map((c) => {
              const cTasks = tasks.filter((t) => t.contract_id === c.id);
              const pct = calculateContractProgress(c.status, cTasks);
              const cFin = contractAlloc.get(c.id);
              return (
                <div key={c.id} className="glass-panel card-pad">
                  <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: 10 }}>
                    <div>
                      <div style={{ display: 'flex', gap: 6, alignItems: 'center', flexWrap: 'wrap' }}>
                        <span className="badge badge-blue font-mono dir-ltr">{c.contract_number}</span>
                        {c.is_retainer && <span className="badge badge-green">باقة شهرية</span>}
                        {c.status === 4 && <span className="badge badge-red">ملغي</span>}
                        <button
                          type="button"
                          className="btn-secondary"
                          style={{ padding: '3px 8px', fontSize: 11, minHeight: 26 }}
                          onClick={async () => {
                            await navigator.clipboard.writeText(`${window.location.origin}/?track=${c.tracking_token}`);
                            onNotify('تم نسخ رابط المتابعة المباشر للمشروع.');
                          }}
                        >
                          <Copy size={11} /> رابط المتابعة
                        </button>
                      </div>
                      <h3 style={{ margin: '6px 0 2px 0' }}>{c.title}</h3>
                      <div style={{ fontSize: 12.5, color: 'var(--text-muted)' }}>
                        {contractStatusLabel(c.status)} • التسليم المتوقع: <span className="font-mono dir-ltr">{safeDateSlice(c.delivery_deadline)}</span>
                      </div>
                      {c.status !== 4 && cFin && (
                        <div style={{ fontSize: 12, marginTop: 4, display: 'flex', gap: 10, flexWrap: 'wrap' }}>
                          <span>القيمة: <strong className="font-mono dir-ltr">{formatIls(cFin.agreedAmount)}</strong></span>
                          <span style={{ color: 'var(--green)' }}>المدفوع: <strong className="font-mono dir-ltr">{formatIls(cFin.effectivePaid)}</strong></span>
                          <span style={{ color: cFin.remainingBalance > 0 ? 'var(--amber)' : 'var(--green)' }}>المتبقي: <strong className="font-mono dir-ltr">{formatIls(cFin.remainingBalance)}</strong></span>
                        </div>
                      )}
                    </div>
                    <div style={{ textAlign: 'left' }}>
                      <div style={{ fontSize: 22, fontWeight: 900, color: 'var(--primary-blue)' }}>{pct}%</div>
                      <div style={{ fontSize: 11.5, color: 'var(--text-muted)' }}>نسبة الإنجاز</div>
                    </div>
                  </div>

                  <div style={{ height: 10, borderRadius: 999, background: '#e2e8f0', overflow: 'hidden', marginTop: 12 }}>
                    <div style={{ height: '100%', width: `${pct}%`, background: 'linear-gradient(90deg, #1d4ed8, #10b981)' }} />
                  </div>

                  <h4 style={{ margin: '16px 0 8px 0', fontSize: 14 }}>مراحل التنفيذ والتسليم ({cTasks.length})</h4>
                  <div style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
                    {cTasks.map((t) => {
                      const remainingRevs = Math.max(0, t.max_free_revisions - t.current_revisions_count);
                      return (
                      <div key={t.id} style={{ padding: '12px 14px', borderRadius: 14, background: 'rgba(255,255,255,0.65)', border: '1px solid var(--border-subtle)', display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: 10 }}>
                        <div style={{ flex: 1, minWidth: 200 }}>
                          <div style={{ fontWeight: 700, fontSize: 13.5 }}>{t.title}</div>
                          <div style={{ fontSize: 12, color: 'var(--text-muted)', display: 'flex', gap: 8, flexWrap: 'wrap', marginTop: 2 }}>
                            <span>{taskStatusLabel(t.status)} • {t.progress_percentage}%</span>
                            <span className={`badge ${remainingRevs > 0 ? 'badge-blue' : 'badge-amber'}`}>
                              المراجعات المجانية المتبقية: {remainingRevs} من {t.max_free_revisions}
                            </span>
                          </div>
                          {t.deliverable_link_or_notes && (
                            <div style={{ fontSize: 12, marginTop: 4, color: 'var(--primary-blue)' }}>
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
                                <button type="button" className="btn-secondary btn-success" onClick={() => void approveStage(t)}>
                                  <CheckCircle2 size={13} />
                                  <span>اعتماد</span>
                                </button>
                                <button type="button" className="btn-secondary" onClick={() => { setFeedbackModalTask(t); setFeedbackText(''); }}>
                                  <Edit3 size={13} />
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
            })}

            <div className="grid-2">
              <div className="glass-panel card-pad">
                <h3 style={{ margin: '0 0 12px 0', fontSize: 16 }}>سجل الدفعات ({payments.length})</h3>
                <div className="table-wrap">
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
              </div>

              <div className="glass-panel card-pad">
                <h3 style={{ margin: '0 0 12px 0', fontSize: 16 }}>الشيكات المرتبطة ({checks.length})</h3>
                <div className="table-wrap">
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
              </div>
            </div>
          </div>
        </>
      )}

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
              <button type="submit" className="btn-primary">إرسال طلب التعديل</button>
            </div>
          </form>
        </div>
      )}

      <nav className="mobile-bottom-dock" aria-label="التنقل للعميل">
        <button type="button" className={`dock-item ${tab === 'overview' ? 'active' : ''}`} onClick={() => setTab('overview')}>
          <FolderKanban size={20} />
          <span>مشاريعي ومستحقاتي</span>
        </button>
        <button type="button" className={`dock-item ${tab === 'chat' ? 'active' : ''}`} onClick={() => setTab('chat')}>
          <MessageCircle size={20} />
          <span>محادثة الإدارة</span>
        </button>
      </nav>
    </div>
  );
}
