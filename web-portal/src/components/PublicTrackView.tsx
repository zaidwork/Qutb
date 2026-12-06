import { useEffect, useState } from 'react';
import { CheckCircle2, Clock, FolderKanban, LogIn, Printer, RefreshCw, Sparkles } from 'lucide-react';
import { supabase } from '../lib/supabase';
import { contractStatusLabel, formatIls, safeDateSlice, taskStatusLabel } from '../lib/portalLogic';
import type { PublicContractTrackingResult } from '../types/portal';

interface PublicTrackViewProps {
  token: string;
  onExitToLogin: () => void;
}

export function PublicTrackView({ token, onExitToLogin }: PublicTrackViewProps) {
  const [loading, setLoading] = useState(true);
  const [fetchError, setFetchError] = useState('');
  const [retryNonce, setRetryNonce] = useState(0);
  const [data, setData] = useState<PublicContractTrackingResult | null>(null);

  useEffect(() => {
    let cancelled = false;
    setLoading(true);
    setFetchError('');
    void (async () => {
      try {
        const { data: rpcRes, error } = await supabase.rpc('get_public_contract_tracking', { p_token: token });
        if (cancelled) return;
        if (error) {
          setFetchError('تعذر الاتصال بخادم المتابعة حالياً. تأكد من الإنترنت وحاول مجدداً.');
          setData(null);
        } else {
          setData((rpcRes as PublicContractTrackingResult) || { found: false });
        }
      } catch {
        if (!cancelled) {
          setFetchError('حدث انقطاع مؤقت أثناء جلب حالة المشروع.');
          setData(null);
        }
      } finally {
        if (!cancelled) setLoading(false);
      }
    })();
    return () => {
      cancelled = true;
    };
  }, [token, retryNonce]);

  return (
    <div className="safe-viewport-center">
      <div className="glass-panel card-pad" style={{ width: '100%', maxWidth: 680, display: 'flex', flexDirection: 'column', gap: 16 }}>
        <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: 10, paddingBottom: 12, borderBottom: '1px solid var(--border-subtle)' }}>
          <div style={{ display: 'flex', alignItems: 'center', gap: 12 }}>
            <img src="/brand/vivid-pulse-full.png" alt="Vivid Pulse" style={{ height: 48, width: 'auto', objectFit: 'contain', display: 'block' }} />
            <div>
              <div style={{ fontWeight: 900, fontSize: 16 }}>Vivid Pulse</div>
              <div style={{ fontSize: 11.5, color: 'var(--text-muted)' }}>متابعة حالة المشروع المباشرة</div>
            </div>
          </div>
          <div className="no-print" style={{ display: 'flex', gap: 8, alignItems: 'center' }}>
            {data?.found && (
              <button type="button" className="btn-secondary" onClick={() => window.print()}>
                <Printer size={14} />
                <span>طباعة التقرير</span>
              </button>
            )}
            <button type="button" className="btn-secondary" onClick={onExitToLogin}>
              <LogIn size={14} />
              <span>دخول البوابة الكاملة</span>
            </button>
          </div>
        </div>

        {fetchError ? (
          <div style={{ padding: 28, textAlign: 'center' }}>
            <div style={{ fontWeight: 800, fontSize: 15, marginBottom: 8, color: '#dc2626' }}>{fetchError}</div>
            <button type="button" className="btn-primary" onClick={() => setRetryNonce((n) => n + 1)}>
              <RefreshCw size={14} />
              <span>إعادة المحاولة</span>
            </button>
          </div>
        ) : null}

        {fetchError ? null : loading ? (
          <div style={{ padding: 28, textAlign: 'center', color: 'var(--text-muted)' }}>جاري تحميل بيانات المشروع...</div>
        ) : !data?.found ? (
          <div style={{ padding: 28, textAlign: 'center' }}>
            <div style={{ fontWeight: 800, fontSize: 16, marginBottom: 6 }}>رمز المتابعة غير موجود أو منتهي</div>
            <div style={{ fontSize: 13, color: 'var(--text-muted)' }}>تحقق من الرابط المرسل من إدارة Vivid Pulse.</div>
          </div>
        ) : (
          <>
            <div style={{ padding: 16, borderRadius: 16, background: 'rgba(255,255,255,0.72)', border: '1px solid var(--border-subtle)' }}>
              <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: 8 }}>
                <div>
                  <span className="badge badge-blue font-mono dir-ltr">{data.contract_number}</span>
                  <h2 style={{ margin: '6px 0 2px 0', fontSize: 19 }}>{data.title}</h2>
                  <div style={{ fontSize: 12.5, color: 'var(--text-muted)' }}>
                    العميل: <strong>{data.client_name}</strong> • {contractStatusLabel(data.status || 2)}
                    {data.is_retainer ? ' • باقة شهرية' : ''}
                  </div>
                </div>
                <div style={{ textAlign: 'center' }}>
                  <div style={{ fontSize: 28, fontWeight: 900, color: 'var(--primary-blue)' }}>{data.progress_percentage}%</div>
                  <div style={{ fontSize: 11, color: 'var(--text-muted)' }}>نسبة الإنجاز</div>
                </div>
              </div>
              <div style={{ height: 8, borderRadius: 999, background: 'rgba(15,23,42,0.08)', overflow: 'hidden', marginTop: 12 }}>
                <div style={{ height: '100%', width: `${data.progress_percentage}%`, background: 'linear-gradient(90deg, var(--primary-blue), #3b82f6)' }} />
              </div>
            </div>

            <div className="kpi-row">
              <div className="glass-panel kpi-tile">
                <span className="kpi-lbl">قيمة المشروع</span>
                <span className="kpi-val dir-ltr" style={{ fontSize: 17 }}>{formatIls(data.total_amount || 0)}</span>
              </div>
              <div className="glass-panel kpi-tile">
                <span className="kpi-lbl">المدفوع</span>
                <span className="kpi-val dir-ltr" style={{ fontSize: 17, color: 'var(--green)' }}>{formatIls(data.total_paid || 0)}</span>
              </div>
              <div className="glass-panel kpi-tile">
                <span className="kpi-lbl">المتبقي</span>
                <span className="kpi-val dir-ltr" style={{ fontSize: 17, color: 'var(--amber)' }}>{formatIls(data.remaining_balance || 0)}</span>
              </div>
            </div>

            <div>
              <h3 style={{ margin: '0 0 10px 0', fontSize: 15, display: 'flex', alignItems: 'center', gap: 6 }}>
                <FolderKanban size={15} />
                <span>مراحل التنفيذ ({data.tasks?.length || 0})</span>
              </h3>
              <div style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
                {(data.tasks || []).map((t, idx) => (
                  <div key={idx} className="print-keep" style={{ padding: 12, borderRadius: 14, background: 'rgba(255,255,255,0.68)', border: '1px solid var(--border-subtle)', display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 8, flexWrap: 'wrap' }}>
                    <div>
                      <strong style={{ fontSize: 13.5 }}>{t.title}</strong>
                      <div style={{ fontSize: 11.5, color: 'var(--text-muted)', display: 'flex', alignItems: 'center', gap: 5, marginTop: 2 }}>
                        <Clock size={12} />
                        <span className="font-mono dir-ltr">{safeDateSlice(t.deadline)}</span>
                      </div>
                    </div>
                    <div style={{ display: 'flex', alignItems: 'center', gap: 6 }}>
                      {t.client_approved && (
                        <span className="badge badge-green"><CheckCircle2 size={11} /> معتمد</span>
                      )}
                      <span className={`badge ${t.status === 4 ? 'badge-green' : 'badge-blue'}`}>
                        {taskStatusLabel(t.status)} ({t.progress_percentage}%)
                      </span>
                    </div>
                  </div>
                ))}
                {(data.tasks?.length || 0) === 0 && (
                  <div style={{ fontSize: 12.5, color: 'var(--text-muted)', padding: 12, textAlign: 'center' }}>
                    <Sparkles size={14} style={{ verticalAlign: 'middle' }} /> جاري تجهيز مراحل التنفيذ لهذا العقد.
                  </div>
                )}
              </div>
            </div>
          </>
        )}
      </div>
    </div>
  );
}
