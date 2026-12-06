import { useEffect, useState } from 'react';
import { Briefcase, MessageCircle, Wallet, Upload, Play, Square, LayoutGrid, List, Palette, Search } from 'lucide-react';
import { supabase } from '../lib/supabase';
import {
  calculateMemberMonthlyPayroll,
  computeElapsedHoursDelta,
  createCoalescedRefresher,
  filterTeamTasks,
  formatIls,
  parsePositiveMoney,
  roleTypeLabel,
  safeDateSlice,
  sanitizePortalFileName,
  subscribeOnlineVisibility,
  taskStatusLabel,
  type TaskFilterMode,
  validatePortalUploadFile,
} from '../lib/portalLogic';
import { ChatCenter } from './ChatCenter';
import type { AdvanceRequestRow, ClientBrandKitRow, CompanyExpenseRow, Profile, TaskItemRow, TeamMemberRow } from '../types/portal';

interface TeamWorkspaceProps {
  profile: Profile;
  onNotify: (msg: string, tone?: 'success' | 'error') => void;
}

export function TeamWorkspace({ profile, onNotify }: TeamWorkspaceProps) {
  const tabKey = `vp_team_tab_${profile.id}`;
  const [tab, setTab] = useState<'tasks' | 'advances' | 'chat'>(() => {
    try {
      return (sessionStorage.getItem(tabKey) as 'tasks' | 'advances' | 'chat') || 'tasks';
    } catch {
      return 'tasks';
    }
  });
  const [member, setMember] = useState<TeamMemberRow | null>(null);
  const [tasks, setTasks] = useState<TaskItemRow[]>([]);
  const [payouts, setPayouts] = useState<CompanyExpenseRow[]>([]);
  const [advances, setAdvances] = useState<AdvanceRequestRow[]>([]);
  const [brandKits, setBrandKits] = useState<ClientBrandKitRow[]>([]);
  const [viewMode, setViewMode] = useState<'list' | 'board'>('list');
  const [taskFilter, setTaskFilter] = useState<TaskFilterMode>('all');
  const [taskSearch, setTaskSearch] = useState('');

  const [reqAmount, setReqAmount] = useState('');
  const [reqReason, setReqReason] = useState('');
  const [submittingAdvance, setSubmittingAdvance] = useState(false);
  const [nowMs, setNowMs] = useState(() => Date.now());

  const activeRunningTask = tasks.find((t) => Boolean(t.is_timer_running && t.timer_started_at)) ?? null;

  useEffect(() => {
    if (!activeRunningTask) return;
    setNowMs(Date.now());
    const id = window.setInterval(() => setNowMs(Date.now()), 1000);
    return () => window.clearInterval(id);
  }, [activeRunningTask?.id, activeRunningTask?.timer_started_at]);

  const formatTaskLiveClock = (t: TaskItemRow): string => {
    let totalSec = Math.max(0, Number(t.actual_hours_spent || 0) * 3600);
    if (t.is_timer_running && t.timer_started_at) {
      const startMs = Date.parse(t.timer_started_at);
      if (Number.isFinite(startMs) && nowMs > startMs) {
        totalSec += (nowMs - startMs) / 1000;
      }
    }
    const sec = Math.floor(totalSec);
    const hrs = Math.floor(sec / 3600);
    const mins = Math.floor((sec % 3600) / 60);
    const rem = sec % 60;
    return `${String(hrs).padStart(2, '0')}:${String(mins).padStart(2, '0')}:${String(rem).padStart(2, '0')}`;
  };

  useEffect(() => {
    try {
      sessionStorage.setItem(tabKey, tab);
    } catch { }
  }, [tab, tabKey]);

  const loadData = async () => {
    const memberQuery = profile.linked_entity_id
      ? supabase.from('team_members').select('*').eq('id', profile.linked_entity_id).limit(1)
      : supabase.from('team_members').select('*').limit(1);
    const [{ data: mData }, { data: tData }, { data: pData }, { data: aData }, { data: bkData }] = await Promise.all([
      memberQuery,
      supabase.from('task_items').select('*').order('deadline', { ascending: true }),
      supabase.from('company_expenses').select('*').order('expense_date', { ascending: false }),
      supabase.from('advance_requests').select('*').order('created_at', { ascending: false }),
      supabase.from('client_brand_kits').select('*'),
    ]);

    if (mData && mData.length > 0) setMember(mData[0] as TeamMemberRow);
    if (tData) setTasks(tData as TaskItemRow[]);
    if (pData) setPayouts(pData as CompanyExpenseRow[]);
    if (aData) setAdvances(aData as AdvanceRequestRow[]);
    if (bkData) setBrandKits(bkData as ClientBrandKitRow[]);
  };

  useEffect(() => {
    void loadData();
    const refresher = createCoalescedRefresher(loadData, 600);
    const channel = supabase
      .channel(`team-updates-${profile.id}`)
      .on('postgres_changes', { event: '*', schema: 'public', table: 'advance_requests' }, () => refresher.trigger())
      .on('postgres_changes', { event: '*', schema: 'public', table: 'task_items' }, () => refresher.trigger())
      .on('postgres_changes', { event: '*', schema: 'public', table: 'company_expenses' }, () => refresher.trigger())
      .subscribe();

    const unsubSync = subscribeOnlineVisibility(() => refresher.trigger());
    return () => {
      unsubSync();
      refresher.dispose();
      void supabase.removeChannel(channel);
    };
  }, [profile.id]);

  const updateTask = async (task: TaskItemRow, patch: Partial<TaskItemRow>) => {
    const nextStatus = patch.status ?? task.status;
    const nextProgress = nextStatus === 4 ? 100 : (patch.progress_percentage ?? task.progress_percentage);
    const nowIso = new Date().toISOString();

    let nextActualHours = patch.actual_hours_spent ?? task.actual_hours_spent;
    let nextTimerRunning = task.is_timer_running ?? false;
    let nextTimerStart = task.timer_started_at ?? null;
    if (nextStatus === 4 && task.is_timer_running) {
      const added = task.timer_started_at ? Math.min(8, computeElapsedHoursDelta(task.timer_started_at, nowIso)) : 0;
      nextActualHours = Math.round((Number(nextActualHours || 0) + added) * 100) / 100;
      nextTimerRunning = false;
      nextTimerStart = null;
    }

    const { error } = await supabase
      .from('task_items')
      .update({
        status: nextStatus,
        progress_percentage: nextProgress,
        actual_hours_spent: nextActualHours,
        is_timer_running: nextTimerRunning,
        timer_started_at: nextTimerStart,
        deliverable_link_or_notes: patch.deliverable_link_or_notes ?? task.deliverable_link_or_notes,
        completed_at: nextStatus === 4 ? nowIso : null,
      })
      .eq('id', task.id);

    if (error) onNotify(error.message, 'error');
    else {
      onNotify(`تم تحديث مهمة "${task.title}" بنجاح.`);
      await loadData();
    }
  };

  const uploadDeliverable = async (task: TaskItemRow, file: File) => {
    const fileErr = validatePortalUploadFile(file.name, file.size, 25 * 1024 * 1024);
    if (fileErr) {
      onNotify(fileErr, 'error');
      return;
    }
    const scopeId = task.contract_id || task.id;
    const path = `deliverables/${scopeId}/${Date.now()}_${sanitizePortalFileName(file.name)}`;
    const { error } = await supabase.storage.from('portal-files').upload(path, file);
    if (error) {
      onNotify(`فشل رفع التسليم: ${error.message}`, 'error');
      return;
    }
    await updateTask(task, { deliverable_link_or_notes: `ملف مرفوع: ${file.name} (${path})`, status: 3 });
  };

  const toggleStopwatch = async (task: TaskItemRow) => {
    // ✅ SECURITY & CONCURRENCY FIX (M-02): استخدام RPC ذرّي يعتمد على ساعة الخادم مع سقف 12 ساعة
    const { data: rpcRes, error: rpcErr } = await supabase.rpc('toggle_task_stopwatch_atomic', {
      p_task_id: task.id,
    });
    if (!rpcErr && rpcRes) {
      const res = rpcRes as { ok?: boolean; running?: boolean; added_hours?: number; msg?: string };
      if (!res.ok) {
        onNotify(res.msg ?? 'تعذر تحديث عداد الوقت.', 'error');
        return;
      }
      onNotify(
        res.running
          ? `بدأ عداد الوقت للمهمة: ${task.title}`
          : `تم حفظ ${res.added_hours ?? 0} ساعة عمل على: ${task.title}`
      );
      await loadData();
      return;
    }

    const isMissingRpc = rpcErr && (rpcErr.code === 'PGRST202' || rpcErr.message?.includes('toggle_task_stopwatch_atomic'));
    if (rpcErr && !isMissingRpc) {
      onNotify(rpcErr.message, 'error');
      return;
    }

    const nowIso = new Date().toISOString();
    if (!task.is_timer_running) {
      const nextStatus = task.status === 1 ? 2 : task.status;
      const { error } = await supabase
        .from('task_items')
        .update({ is_timer_running: true, timer_started_at: nowIso, status: nextStatus })
        .eq('id', task.id)
        .eq('is_timer_running', false);
      if (error) onNotify(error.message, 'error');
      else {
        onNotify(`بدأ عداد الوقت للمهمة: ${task.title}`);
        await loadData();
      }
    } else {
      const rawAdded = task.timer_started_at ? computeElapsedHoursDelta(task.timer_started_at, nowIso) : 0;
      const added = Math.min(12, Math.max(0, rawAdded));
      const total = Math.round((Number(task.actual_hours_spent || 0) + added) * 100) / 100;
      const { error } = await supabase
        .from('task_items')
        .update({ is_timer_running: false, timer_started_at: null, actual_hours_spent: total })
        .eq('id', task.id)
        .eq('is_timer_running', true);
      if (error) onNotify(error.message, 'error');
      else {
        onNotify(`تم حفظ ${added} ساعة عمل على: ${task.title}`);
        await loadData();
      }
    }
  };

  const handleRequestAdvance = async (e: React.FormEvent) => {
    e.preventDefault();
    const amt = parsePositiveMoney(reqAmount);
    if (!member) {
      onNotify('حسابك غير مربوط بسجل عضو فريق حالياً.', 'error');
      return;
    }
    if (!amt || amt > 1_000_000) {
      onNotify('يرجى إدخال مبلغ سلفة صحيح أكبر من صفر.', 'error');
      return;
    }
    if (!reqReason.trim()) {
      onNotify('يرجى كتابة سبب أو توضيح طلب السلفة.', 'error');
      return;
    }

    setSubmittingAdvance(true);
    try {
      const { error } = await supabase.from('advance_requests').insert({
        team_member_id: member.id,
        requested_by_user_id: profile.id,
        amount: amt,
        reason: reqReason.trim(),
        status: 'pending',
      });

      if (error) onNotify(error.message, 'error');
      else {
        onNotify('تم إرسال طلب السلفة للإدارة بنجاح.');
        setReqAmount('');
        setReqReason('');
        await loadData();
      }
    } finally {
      setSubmittingAdvance(false);
    }
  };

  const nowLocal = new Date();
  const payroll = calculateMemberMonthlyPayroll(
    member?.monthly_rate_or_salary ?? 0,
    payouts,
    nowLocal.getFullYear(),
    nowLocal.getMonth() + 1
  );
  const totalPayouts = payroll.monthAdvances;
  const salary = payroll.monthlySalary;
  const netRemaining = payroll.netRemaining;
  const filteredTasks = filterTeamTasks(tasks, taskFilter, taskSearch);

  return (
    <div>
      {activeRunningTask && (
        <div
          className="glass-panel"
          style={{
            marginBottom: 12,
            padding: '10px 14px',
            display: 'flex',
            alignItems: 'center',
            justifyContent: 'space-between',
            gap: 10,
            flexWrap: 'wrap',
            borderColor: 'rgba(239,68,68,0.38)',
            background: 'linear-gradient(135deg, rgba(254,242,242,0.92), rgba(239,246,255,0.92))',
          }}
        >
          <div style={{ display: 'flex', alignItems: 'center', gap: 8, minWidth: 0 }}>
            <span style={{ width: 9, height: 9, borderRadius: '50%', background: '#EF4444', flexShrink: 0 }} />
            <span style={{ fontSize: 13, fontWeight: 700, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>
              العداد يعمل الآن: {activeRunningTask.title}
            </span>
          </div>
          <div style={{ display: 'flex', alignItems: 'center', gap: 10 }}>
            <strong className="font-mono dir-ltr" style={{ fontSize: 14, color: '#DC2626' }}>
              {formatTaskLiveClock(activeRunningTask)}
            </strong>
            <button
              type="button"
              className="btn-primary"
              style={{ minHeight: 32, padding: '4px 12px', fontSize: 12, background: '#DC2626', borderColor: '#B91C1C' }}
              onClick={() => void toggleStopwatch(activeRunningTask)}
            >
              <Square size={12} />
              <span>إيقاف وحفظ</span>
            </button>
          </div>
        </div>
      )}
      <div className="nav-pills-bar desktop-only-pills">
        <button type="button" className={`nav-pill-btn ${tab === 'tasks' ? 'active' : ''}`} onClick={() => setTab('tasks')}>
          <Briefcase size={15} />
          <span>مهامي والتسليمات ({tasks.length})</span>
        </button>
        <button type="button" className={`nav-pill-btn ${tab === 'advances' ? 'active' : ''}`} onClick={() => setTab('advances')}>
          <Wallet size={15} />
          <span>مستحقاتي وطلب سلفة</span>
        </button>
        <button type="button" className={`nav-pill-btn ${tab === 'chat' ? 'active' : ''}`} onClick={() => setTab('chat')}>
          <MessageCircle size={15} />
          <span>جروبات ومحادثات الفريق</span>
        </button>
      </div>

      {tab === 'chat' && <ChatCenter profile={profile} onNotify={onNotify} />}

      {tab === 'tasks' && (
        <div style={{ display: 'flex', flexDirection: 'column', gap: 14 }}>
          <div className="glass-panel" style={{ padding: '12px 14px', display: 'flex', flexDirection: 'column', gap: 10 }}>
            <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: 8 }}>
              <strong style={{ fontSize: 14 }}>
                مهامي الحالية ({filteredTasks.length} / {tasks.length})
              </strong>
              <div style={{ display: 'flex', gap: 8, alignItems: 'center', flexWrap: 'wrap' }}>
                <div style={{ position: 'relative', minWidth: 190 }}>
                  <Search size={13} style={{ position: 'absolute', right: 10, top: '50%', transform: 'translateY(-50%)', opacity: 0.6 }} />
                  <input
                    className="apple-input"
                    style={{ paddingInlineStart: 30, minHeight: 32, fontSize: 12.5 }}
                    placeholder="بحث في المهام..."
                    value={taskSearch}
                    onChange={(e) => setTaskSearch(e.target.value)}
                  />
                </div>
                <div className="segmented-apple">
                  <button type="button" className={viewMode === 'list' ? 'active' : ''} onClick={() => setViewMode('list')}>
                    <List size={13} style={{ verticalAlign: 'middle' }} /> قائمة
                  </button>
                  <button type="button" className={viewMode === 'board' ? 'active' : ''} onClick={() => setViewMode('board')}>
                    <LayoutGrid size={13} style={{ verticalAlign: 'middle' }} /> كانبان
                  </button>
                </div>
              </div>
            </div>
            <div className="chips-scroll">
              {([
                { id: 'all', label: 'كل المهام' },
                { id: 'open', label: 'الجاهزة / المفتوحة' },
                { id: 'pending', label: 'قيد الانتظار' },
                { id: 'in_progress', label: 'جاري العمل' },
                { id: 'under_review', label: 'قيد المراجعة' },
                { id: 'blocked', label: 'معلّقة' },
                { id: 'overdue', label: 'متأخرة' },
                { id: 'completed', label: 'المنتهية' },
              ] as const).map((pill) => (
                <button
                  key={pill.id}
                  type="button"
                  className={taskFilter === pill.id ? 'btn-primary' : 'btn-secondary'}
                  style={{ padding: '6px 12px', fontSize: 12, minHeight: 34, borderRadius: 999 }}
                  onClick={() => setTaskFilter(pill.id)}
                >
                  {pill.label}
                </button>
              ))}
            </div>
          </div>

          {brandKits.length > 0 && (
            <div className="glass-panel card-pad">
              <div style={{ display: 'flex', alignItems: 'center', gap: 6, fontWeight: 800, fontSize: 13.5, marginBottom: 8 }}>
                <Palette size={14} color="var(--primary-blue)" />
                <span>حقائب الهوية البصرية للعملاء (Brand Kits)</span>
              </div>
              <div style={{ display: 'flex', gap: 10, overflowX: 'auto', paddingBottom: 4 }}>
                {brandKits.map((bk) => (
                  <div key={bk.client_id} style={{ minWidth: 210, padding: '8px 12px', borderRadius: 12, background: 'rgba(255,255,255,0.72)', border: '1px solid var(--border-subtle)', fontSize: 12 }}>
                    {bk.colors && <div><strong>ألوان:</strong> <span className="font-mono dir-ltr">{bk.colors}</span></div>}
                    {bk.fonts && <div><strong>خطوط:</strong> {bk.fonts}</div>}
                    {bk.links_notes && <div className="dir-ltr" style={{ color: 'var(--primary-blue)', wordBreak: 'break-all' }}>{bk.links_notes}</div>}
                  </div>
                ))}
              </div>
            </div>
          )}

          {tasks.length === 0 ? (
            <div className="glass-panel card-pad" style={{ textAlign: 'center', color: 'var(--text-muted)' }}>
              لا توجد مهام مسندة إليك حالياً.
            </div>
          ) : filteredTasks.length === 0 ? (
            <div className="glass-panel card-pad" style={{ textAlign: 'center', color: 'var(--text-muted)' }}>
              <span>لا توجد مهام تطابق التصفية الحالية.</span>{' '}
              <button
                type="button"
                className="btn-secondary"
                style={{ marginInlineStart: 8, padding: '4px 10px', fontSize: 12, minHeight: 28 }}
                onClick={() => {
                  setTaskFilter('all');
                  setTaskSearch('');
                }}
              >
                إعادة ضبط
              </button>
            </div>
          ) : viewMode === 'board' ? (
            <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(220px, 1fr))', gap: 12 }}>
              {[
                { status: 1, title: 'قيد الانتظار' },
                { status: 2, title: 'جاري العمل' },
                { status: 3, title: 'قيد المراجعة' },
                { status: 5, title: 'معلّقة' },
                { status: 4, title: 'مكتملة' },
              ].map((col) => {
                const colTasks = filteredTasks.filter((t) => t.status === col.status);
                return (
                  <div key={col.status} className="glass-panel card-pad" style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
                    <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', fontWeight: 800, fontSize: 13.5 }}>
                      <span>{col.title}</span>
                      <span className="badge badge-blue">{colTasks.length}</span>
                    </div>
                    {colTasks.map((t) => (
                      <div key={t.id} style={{ padding: 10, borderRadius: 12, background: 'rgba(255,255,255,0.78)', border: '1px solid var(--border-subtle)' }}>
                        <strong style={{ fontSize: 13 }}>{t.title}</strong>
                        <div style={{ fontSize: 11, color: t.is_timer_running ? '#DC2626' : 'var(--text-muted)', fontWeight: t.is_timer_running ? 700 : 400, margin: '4px 0' }}>
                          {t.progress_percentage}% • <span className="font-mono dir-ltr">{formatTaskLiveClock(t)}</span>
                        </div>
                        <div style={{ display: 'flex', gap: 6, flexWrap: 'wrap' }}>
                          <button type="button" className={t.is_timer_running ? 'btn-primary' : 'btn-secondary'} style={{ padding: '4px 8px', fontSize: 11, minHeight: 28 }} onClick={() => void toggleStopwatch(t)}>
                            {t.is_timer_running ? <Square size={11} /> : <Play size={11} />}
                            <span>{t.is_timer_running ? 'إيقاف' : 'مؤقت'}</span>
                          </button>
                          {col.status < 4 && (
                            <button type="button" className="btn-secondary" style={{ padding: '4px 8px', fontSize: 11, minHeight: 28 }} onClick={() => void updateTask(t, { status: col.status + 1 })}>
                              نقل للمرحلة التالية
                            </button>
                          )}
                        </div>
                      </div>
                    ))}
                  </div>
                );
              })}
            </div>
          ) : (
            filteredTasks.map((task) => (
              <div key={task.id} className="glass-panel card-pad">
                <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: 10 }}>
                  <div>
                    <h3 style={{ margin: '0 0 4px 0', fontSize: 16 }}>{task.title}</h3>
                    <div style={{ fontSize: 12.5, color: 'var(--text-muted)' }}>
                      الموعد: <span className="font-mono dir-ltr">{safeDateSlice(task.deadline)}</span> • {taskStatusLabel(task.status)} ({task.progress_percentage}%) • الوقت المسجل: <strong className="font-mono dir-ltr" style={{ color: task.is_timer_running ? '#DC2626' : 'inherit' }}>{formatTaskLiveClock(task)}</strong>
                    </div>
                  </div>
                  <div style={{ display: 'flex', gap: 8, alignItems: 'center', flexWrap: 'wrap' }}>
                    <button
                      type="button"
                      className={task.is_timer_running ? 'btn-primary' : 'btn-secondary'}
                      style={{ minHeight: 38, padding: '6px 12px', fontSize: 12.5 }}
                      onClick={() => void toggleStopwatch(task)}
                    >
                      {task.is_timer_running ? <Square size={13} /> : <Play size={13} />}
                      <span>{task.is_timer_running ? `إيقاف (${formatTaskLiveClock(task)})` : 'بدء المؤقت'}</span>
                    </button>
                    <select
                      className="apple-select"
                      style={{ width: 155 }}
                      value={task.status}
                      onChange={(e) => void updateTask(task, { status: Number(e.target.value) })}
                    >
                      <option value={1}>قيد الانتظار</option>
                      <option value={2}>جاري العمل</option>
                      <option value={3}>قيد المراجعة</option>
                      <option value={4}>مكتملة</option>
                      <option value={5}>معلّقة</option>
                    </select>
                  </div>
                </div>

                {task.description && <p style={{ fontSize: 13, color: 'var(--text-muted)', marginTop: 8 }}>{task.description}</p>}

                <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(220px, 1fr))', gap: 10, marginTop: 12 }}>
                  <div>
                    <label style={{ fontSize: 12, fontWeight: 700 }}>نسبة الإنجاز ({task.progress_percentage}%)</label>
                    <input
                      type="range"
                      min={0}
                      max={100}
                      step={5}
                      style={{ width: '100%', accentColor: 'var(--primary-blue)' }}
                      value={task.progress_percentage}
                      onChange={(e) => void updateTask(task, { progress_percentage: Number(e.target.value) })}
                    />
                  </div>

                  <div>
                    <label style={{ fontSize: 12, fontWeight: 700 }}>رابط التسليم / الملاحظات</label>
                    <input
                      className="apple-input"
                      defaultValue={task.deliverable_link_or_notes}
                      placeholder="https://figma.com/... أو رابط GitHub"
                      onBlur={(e) => {
                        if (e.target.value !== task.deliverable_link_or_notes) {
                          void updateTask(task, { deliverable_link_or_notes: e.target.value });
                        }
                      }}
                    />
                  </div>
                </div>

                {task.contract_id && (
                  <div style={{ marginTop: 10 }}>
                    <label className="btn-secondary" style={{ display: 'inline-flex', cursor: 'pointer' }}>
                      <Upload size={13} />
                      <span>رفع ملف تسليم للسحابة</span>
                      <input
                        type="file"
                        hidden
                        onChange={(e) => {
                          const file = e.target.files?.[0];
                          if (file) void uploadDeliverable(task, file);
                        }}
                      />
                    </label>
                  </div>
                )}

                {task.client_feedback && (
                  <div className="badge badge-amber" style={{ marginTop: 8 }}>ملاحظة العميل: {task.client_feedback}</div>
                )}
              </div>
            ))
          )}
        </div>
      )}

      {tab === 'advances' && (
        <>
          <div className="kpi-row">
            <div className="glass-panel kpi-tile">
              <span className="kpi-lbl">التخصص الوظيفي</span>
              <span className="kpi-val" style={{ fontSize: 18 }}>{member ? roleTypeLabel(member.role_type) : '-'}</span>
            </div>
            <div className="glass-panel kpi-tile">
              <span className="kpi-lbl">الراتب / المستحق الشهري</span>
              <span className="kpi-val dir-ltr">{formatIls(salary)}</span>
            </div>
            <div className="glass-panel kpi-tile">
              <span className="kpi-lbl">السلف والدفعات المصروفة</span>
              <span className="kpi-val dir-ltr" style={{ color: 'var(--amber)' }}>{formatIls(totalPayouts)}</span>
            </div>
            <div className="glass-panel kpi-tile">
              <span className="kpi-lbl">المتبقي الصافي</span>
              <span className="kpi-val dir-ltr" style={{ color: 'var(--green)' }}>{formatIls(netRemaining)}</span>
            </div>
          </div>

          <div className="grid-2">
            <form noValidate className="glass-panel card-pad" onSubmit={handleRequestAdvance} style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
              <h3 style={{ margin: 0, fontSize: 16 }}>تقديم طلب سلفة مالية</h3>
              <div>
                <label style={{ fontSize: 12.5, fontWeight: 700 }}>المبلغ المطلوب (₪)</label>
                <input type="number" inputMode="decimal" className="apple-input dir-ltr font-mono" placeholder="1000" value={reqAmount} onChange={(e) => setReqAmount(e.target.value)} />
              </div>
              <div>
                <label style={{ fontSize: 12.5, fontWeight: 700 }}>سبب أو توضيح الطلب</label>
                <textarea className="apple-textarea" rows={3} placeholder="مثال: سلفة مصاريف شهرية..." value={reqReason} onChange={(e) => setReqReason(e.target.value)} />
              </div>
              <button type="submit" className="btn-primary" disabled={submittingAdvance}>
                {submittingAdvance ? 'جاري الإرسال...' : 'إرسال الطلب للإدارة'}
              </button>
            </form>

            <div className="glass-panel card-pad">
              <h3 style={{ margin: '0 0 12px 0', fontSize: 16 }}>سجل طلبات السلف ({advances.length})</h3>
              <div style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
                {advances.map((a) => (
                  <div key={a.id} style={{ padding: '10px 12px', borderRadius: 12, background: 'rgba(255,255,255,0.65)', border: '1px solid var(--border-subtle)', display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 8 }}>
                    <div>
                      <strong className="dir-ltr font-mono">{formatIls(a.amount)}</strong>
                      <div style={{ fontSize: 12, color: 'var(--text-muted)' }}>{a.reason}</div>
                      {a.admin_note && <div style={{ fontSize: 11.5, color: 'var(--primary-blue)' }}>رد الإدارة: {a.admin_note}</div>}
                    </div>
                    <span className={`badge ${a.status === 'approved' ? 'badge-green' : a.status === 'rejected' ? 'badge-red' : 'badge-amber'}`}>
                      {a.status === 'approved' ? 'معتمد ومصروف' : a.status === 'rejected' ? 'مرفوض' : 'قيد المراجعة'}
                    </span>
                  </div>
                ))}
              </div>
            </div>
          </div>
        </>
      )}

      <nav className="mobile-bottom-dock" aria-label="التنقل للفريق">
        <button type="button" className={`dock-item ${tab === 'tasks' ? 'active' : ''}`} onClick={() => setTab('tasks')}>
          <Briefcase size={20} />
          <span>مهامي</span>
          {tasks.filter((t) => t.status !== 4).length > 0 && (
            <span className="dock-badge">{tasks.filter((t) => t.status !== 4).length}</span>
          )}
        </button>
        <button type="button" className={`dock-item ${tab === 'advances' ? 'active' : ''}`} onClick={() => setTab('advances')}>
          <Wallet size={20} />
          <span>مستحقاتي</span>
        </button>
        <button type="button" className={`dock-item ${tab === 'chat' ? 'active' : ''}`} onClick={() => setTab('chat')}>
          <MessageCircle size={20} />
          <span>المراسلة</span>
        </button>
      </nav>
    </div>
  );
}
