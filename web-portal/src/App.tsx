import { useEffect, useRef, useState } from 'react';
import { AlertCircle, CheckCircle2, Download, KeyRound, LogIn, LogOut, ShieldCheck, X } from 'lucide-react';
import { supabase } from './lib/supabase';
import { validateLoginInputs } from './lib/portalLogic';
import { AdminWorkspace } from './components/AdminWorkspace';
import { ClientWorkspace } from './components/ClientWorkspace';
import { TeamWorkspace } from './components/TeamWorkspace';
import { PublicTrackView } from './components/PublicTrackView';
import type { Profile } from './types/portal';

interface BeforeInstallPromptEvent extends Event {
  prompt: () => Promise<void>;
  userChoice: Promise<{ outcome: 'accepted' | 'dismissed' }>;
}

export function App() {
  const [trackToken, setTrackToken] = useState<string | null>(() => {
    try {
      return new URLSearchParams(window.location.search).get('track');
    } catch {
      return null;
    }
  });
  const [deferredInstallPrompt, setDeferredInstallPrompt] = useState<BeforeInstallPromptEvent | null>(null);
  const [showIosInstallHint, setShowIosInstallHint] = useState(false);
  const [installBannerDismissed, setInstallBannerDismissed] = useState(false);
  const [loading, setLoading] = useState(true);
  const [profile, setProfile] = useState<Profile | null>(null);
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [authError, setAuthError] = useState('');
  const [signingIn, setSigningIn] = useState(false);

  const [toast, setToast] = useState<{ id: number; msg: string; tone: 'success' | 'error' } | null>(null);
  const [showChangePwdModal, setShowChangePwdModal] = useState(false);
  const [newPwd, setNewPwd] = useState('');
  const [confirmPwd, setConfirmPwd] = useState('');
  const [pwdModalErr, setPwdModalErr] = useState('');
  const [updatingPwd, setUpdatingPwd] = useState(false);

  const loadedUserIdRef = useRef<string | null>(null);
  const toastTimerRef = useRef<number | null>(null);

  const notify = (msg: string, tone: 'success' | 'error' = 'success') => {
    if (toastTimerRef.current) {
      window.clearTimeout(toastTimerRef.current);
    }
    setToast({ id: Date.now(), msg, tone });
    toastTimerRef.current = window.setTimeout(() => setToast(null), 4200);
  };

  const loadSessionProfile = async (options?: { background?: boolean }) => {
    const isInitialBoot = !options?.background && loadedUserIdRef.current === null;
    if (isInitialBoot) {
      setLoading(true);
    }

    try {
      const { data: sessionRes } = await supabase.auth.getSession();
      const userId = sessionRes.session?.user?.id ?? null;
      if (!userId) {
        loadedUserIdRef.current = null;
        setProfile(null);
        return;
      }

      // Skip full remount when resuming mobile tab or returning from OS photo picker for same signed-in user
      if (options?.background && loadedUserIdRef.current === userId) {
        return;
      }

      const { data: prof, error } = await supabase
        .from('profiles')
        .select('*')
        .eq('id', userId)
        .single();

      if (error) {
        const msg = (error.message || '').toLowerCase();
        const isTransientOffline =
          msg.includes('network') ||
          msg.includes('fetch') ||
          msg.includes('timeout') ||
          msg.includes('abort') ||
          (typeof navigator !== 'undefined' && navigator.onLine === false);

        if (isTransientOffline) {
          notify('الاتصال متقطع مؤقتاً — سنحافظ على جلستك لحين عودة الإنترنت.', 'error');
          return;
        }
      }

      if (error || !prof || !(prof as Profile).is_active) {
        await supabase.auth.signOut();
        loadedUserIdRef.current = null;
        setProfile(null);
        setAuthError('حسابك غير مفعّل أو غير مرتبط ببوابة Vivid Pulse.');
        return;
      }

      const typed = prof as Profile;
      loadedUserIdRef.current = typed.id;
      setProfile(typed);
      if (typed.must_change_password) {
        setShowChangePwdModal(true);
      }
    } finally {
      if (isInitialBoot) {
        setLoading(false);
      }
    }
  };

  useEffect(() => {
    const onInstallPrompt = (e: Event) => {
      e.preventDefault();
      setDeferredInstallPrompt(e as BeforeInstallPromptEvent);
    };
    window.addEventListener('beforeinstallprompt', onInstallPrompt);

    const isIos = /iphone|ipad|ipod/i.test(navigator.userAgent);
    const isStandalone = window.matchMedia('(display-mode: standalone)').matches ||
      (navigator as unknown as { standalone?: boolean }).standalone === true;
    if (isIos && !isStandalone) {
      setShowIosInstallHint(true);
    }

    void loadSessionProfile({ background: false });
    const { data: sub } = supabase.auth.onAuthStateChange((event, session) => {
      if (event === 'SIGNED_OUT' || !session?.user) {
        loadedUserIdRef.current = null;
        setProfile(null);
        setLoading(false);
        return;
      }
      if (event === 'TOKEN_REFRESHED' || session.user.id === loadedUserIdRef.current) {
        return;
      }
      void loadSessionProfile({ background: loadedUserIdRef.current !== null });
    });
    return () => {
      window.removeEventListener('beforeinstallprompt', onInstallPrompt);
      sub.subscription.unsubscribe();
      if (toastTimerRef.current) window.clearTimeout(toastTimerRef.current);
    };
  }, []);

  const triggerPwaInstall = async () => {
    if (!deferredInstallPrompt) return;
    await deferredInstallPrompt.prompt();
    const res = await deferredInstallPrompt.userChoice;
    if (res.outcome === 'accepted') {
      notify('تم تثبيت تطبيق Vivid Pulse على جهازك بنجاح.');
    }
    setDeferredInstallPrompt(null);
  };

  const handleSignIn = async (e: React.FormEvent) => {
    e.preventDefault();
    setAuthError('');
    const validationErr = validateLoginInputs(email, password);
    if (validationErr) {
      setAuthError(validationErr);
      return;
    }

    setSigningIn(true);
    try {
      const { error } = await supabase.auth.signInWithPassword({
        email: email.trim().toLowerCase(),
        password,
      });

      if (error) {
        setAuthError('البريد الإلكتروني أو كلمة المرور غير صحيحة.');
        return;
      }
      setPassword('');
      loadedUserIdRef.current = null;
      await loadSessionProfile({ background: false });
      notify('أهلاً بك في بوابة Vivid Pulse.');
    } finally {
      setSigningIn(false);
    }
  };

  const handleUpdateOwnPassword = async (e: React.FormEvent) => {
    e.preventDefault();
    if (updatingPwd) return;
    setPwdModalErr('');
    const minLen = profile?.role === 'admin' ? 8 : 6;
    if (newPwd.length < minLen || newPwd.length > 128) {
      setPwdModalErr(`كلمة المرور الجديدة يجب أن تكون بين ${minLen} و 128 حرفاً.`);
      return;
    }
    if (newPwd !== confirmPwd) {
      setPwdModalErr('كلمتا المرور غير متطابقتين.');
      return;
    }

    setUpdatingPwd(true);
    try {
      const { error } = await supabase.auth.updateUser({ password: newPwd });
      if (error) {
        setPwdModalErr(error.message);
        return;
      }

      const { error: clearErr } = await supabase.rpc('clear_own_must_change_password');
      if (clearErr) {
        setPwdModalErr('تم تحديث كلمة المرور لكن تعذر إزالة علامة التغيير الإجباري؛ أعد المحاولة.');
        return;
      }
      setProfile((prev) => (prev ? { ...prev, must_change_password: false } : prev));
      setNewPwd('');
      setConfirmPwd('');
      setShowChangePwdModal(false);
      notify('تم تحديث كلمة مرور حسابك بنجاح.');
    } finally {
      setUpdatingPwd(false);
    }
  };

  const handleSignOut = async () => {
    try {
      sessionStorage.clear();
      const keysToRemove: string[] = [];
      for (let i = 0; i < localStorage.length; i++) {
        const k = localStorage.key(i);
        if (k && k.startsWith('vp_')) keysToRemove.push(k);
      }
      keysToRemove.forEach((k) => localStorage.removeItem(k));
    } catch { /* ignore storage errors */ }
    loadedUserIdRef.current = null;
    await supabase.auth.signOut();
    setProfile(null);
    setShowChangePwdModal(false);
    notify('تم تسجيل الخروج بنجاح.');
  };

  const roleTitle = (r: Profile['role']) =>
    r === 'admin' ? 'المدير العام' : r === 'client' ? 'بوابة العميل' : 'بوابة فريق العمل';

  return (
    <>
      <div className="ambient-bg" />

      {trackToken ? (
        <PublicTrackView
          token={trackToken}
          onExitToLogin={() => {
            window.history.replaceState({}, '', window.location.pathname);
            setTrackToken(null);
          }}
        />
      ) : loading ? (
        <div style={{ minHeight: '100dvh', display: 'grid', placeItems: 'center', padding: 16 }}>
          <div className="glass-panel card-pad" style={{ textAlign: 'center', maxWidth: 320, width: '100%' }}>
            <img src="/brand/vivid-pulse-full.png" alt="Vivid Pulse" style={{ maxWidth: 180, height: 'auto', marginBottom: 12 }} />
            <div style={{ fontWeight: 700, fontSize: 14 }}>جاري تهيئة البوابة السحابية...</div>
          </div>
        </div>
      ) : !profile ? (
        <div style={{ minHeight: '100dvh', display: 'grid', placeItems: 'center', padding: 16 }}>
          <form noValidate className="glass-panel card-pad" style={{ width: '100%', maxWidth: 420, display: 'flex', flexDirection: 'column', gap: 14 }} onSubmit={handleSignIn}>
            <div style={{ textAlign: 'center', paddingTop: 4 }}>
              <img src="/brand/vivid-pulse-full.png" alt="Vivid Pulse" style={{ maxWidth: 220, height: 'auto', margin: '0 auto 8px auto', display: 'block' }} />
              <p style={{ margin: 0, fontSize: 13.5, color: 'var(--text-primary)', fontWeight: 800 }}>
                بوابة الإدارة والعملاء وفريق العمل
              </p>
              <p style={{ margin: '4px 0 10px 0', fontSize: 12, color: 'var(--text-muted)', lineHeight: 1.5 }}>
                منصة موحّدة لمتابعة المشاريع والتسليمات، الفواتير والشيكات، والتواصل الفوري بسلاسة.
              </p>
              <div style={{ display: 'flex', justifyContent: 'center', gap: 6, flexWrap: 'wrap' }}>
                <span className="badge badge-blue">متابعة المشاريع</span>
                <span className="badge badge-green">فواتير واضحة</span>
                <span className="badge badge-amber">تواصل مباشر</span>
              </div>
            </div>

            {authError && (
              <div className="apple-inline-alert">
                <AlertCircle size={16} />
                <span>{authError}</span>
              </div>
            )}

            <div>
              <label style={{ fontSize: 12.5, fontWeight: 700, display: 'block', marginBottom: 5 }}>البريد الإلكتروني</label>
              <input
                type="text"
                inputMode="email"
                autoCapitalize="none"
                autoCorrect="off"
                className="apple-input dir-ltr font-mono"
                placeholder="name@vivid.com"
                value={email}
                onChange={(e) => {
                  setEmail(e.target.value);
                  if (authError) setAuthError('');
                }}
              />
            </div>

            <div>
              <label style={{ fontSize: 12.5, fontWeight: 700, display: 'block', marginBottom: 5 }}>كلمة المرور</label>
              <input
                type="password"
                className="apple-input dir-ltr font-mono"
                placeholder="••••••••"
                value={password}
                onChange={(e) => {
                  setPassword(e.target.value);
                  if (authError) setAuthError('');
                }}
              />
            </div>

            <button type="submit" className="btn-primary" disabled={signingIn}>
              <LogIn size={16} />
              <span>{signingIn ? 'جاري تسجيل الدخول...' : 'دخول آمن لبوابة Vivid Pulse'}</span>
            </button>

            <div style={{ textAlign: 'center', fontSize: 11.5, color: 'var(--text-muted)', display: 'flex', alignItems: 'center', justifyContent: 'center', gap: 5 }}>
              <ShieldCheck size={14} color="#059669" />
              <span>محمي بسياسات عزل الصلاحيات RLS</span>
            </div>
          </form>
        </div>
      ) : (
        <div className="portal-shell">
          <header className="glass-panel portal-topbar">
            <div className="brand-chip">
              <div className="brand-logo-box">
                <img src="/brand/vivid-pulse-mark.png" alt="VP" />
              </div>
              <div>
                <div style={{ display: 'flex', alignItems: 'center', gap: 6, flexWrap: 'wrap' }}>
                  <span style={{ fontWeight: 900, fontSize: 16, letterSpacing: '0.2px' }}>Vivid Pulse</span>
                  <span style={{ fontSize: 10.5, color: 'var(--text-muted)', fontWeight: 700 }}>Brand. Strategy. Digital.</span>
                </div>
                <div style={{ fontSize: 12, color: 'var(--text-muted)', marginTop: 2 }}>
                  {profile.full_name} • <span className="badge badge-blue">{roleTitle(profile.role)}</span>
                </div>
              </div>
            </div>

            <div style={{ display: 'flex', gap: 8, alignItems: 'center' }}>
              <button type="button" className="btn-secondary" onClick={() => { setPwdModalErr(''); setShowChangePwdModal(true); }}>
                <KeyRound size={14} />
                <span>كلمة السر</span>
              </button>
              <button type="button" className="btn-secondary btn-danger" onClick={() => void handleSignOut()}>
                <LogOut size={14} />
                <span>خروج</span>
              </button>
            </div>
          </header>

          {!installBannerDismissed && (deferredInstallPrompt || showIosInstallHint) && (
            <div className="glass-panel" style={{ padding: '10px 14px', display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 10, flexWrap: 'wrap' }}>
              <div style={{ fontSize: 12.5, fontWeight: 700, color: 'var(--text-primary)' }}>
                {deferredInstallPrompt
                  ? 'ثبّت تطبيق Vivid Pulse على شاشة الهاتف لتصفح أسرع ووصول بلمسة واحدة.'
                  : 'لتثبيت Vivid Pulse على الآيفون: اضغط زر المشاركة (Share) ثم اختر "إضافة إلى الشاشة الرئيسية".'}
              </div>
              <div style={{ display: 'flex', gap: 6, alignItems: 'center' }}>
                {deferredInstallPrompt && (
                  <button type="button" className="btn-primary" style={{ padding: '6px 12px', fontSize: 12, minHeight: 34 }} onClick={() => void triggerPwaInstall()}>
                    <Download size={13} />
                    <span>تثبيت التطبيق</span>
                  </button>
                )}
                <button type="button" className="btn-secondary" style={{ padding: '6px 10px', fontSize: 12, minHeight: 34 }} onClick={() => setInstallBannerDismissed(true)}>إخفاء</button>
              </div>
            </div>
          )}

          {profile.role === 'admin' && <AdminWorkspace profile={profile} onNotify={notify} />}
          {profile.role === 'client' && <ClientWorkspace profile={profile} onNotify={notify} />}
          {profile.role === 'team_member' && <TeamWorkspace profile={profile} onNotify={notify} />}
        </div>
      )}

      {showChangePwdModal && (
        <div className="modal-backdrop" onClick={() => { if (!profile?.must_change_password) setShowChangePwdModal(false); }}>
          <form noValidate className="modal-card" onSubmit={handleUpdateOwnPassword} onClick={(e) => e.stopPropagation()}>
            <h3 style={{ margin: '0 0 8px 0' }}>تحديث كلمة المرور</h3>
            {profile?.must_change_password && (
              <p style={{ margin: '0 0 12px 0', fontSize: 12.5, color: 'var(--amber)', fontWeight: 700 }}>
                يلزم تعيين كلمة مرور شخصية جديدة قبل متابعة استخدام البوابة.
              </p>
            )}
            <div style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
              {pwdModalErr && (
                <div className="apple-inline-alert">
                  <AlertCircle size={15} />
                  <span>{pwdModalErr}</span>
                </div>
              )}
              <input type="password" className="apple-input dir-ltr font-mono" placeholder="كلمة المرور الجديدة" value={newPwd} onChange={(e) => setNewPwd(e.target.value)} />
              <input type="password" className="apple-input dir-ltr font-mono" placeholder="تأكيد كلمة المرور" value={confirmPwd} onChange={(e) => setConfirmPwd(e.target.value)} />
              <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end', marginTop: 8 }}>
                {!profile?.must_change_password ? (
                  <button type="button" className="btn-secondary" onClick={() => setShowChangePwdModal(false)}>إغلاق</button>
                ) : (
                  <button type="button" className="btn-secondary btn-danger" onClick={() => void handleSignOut()}>خروج</button>
                )}
                <button type="submit" className="btn-primary" disabled={updatingPwd}>{updatingPwd ? 'جاري الحفظ...' : 'حفظ التحديث'}</button>
              </div>
            </div>
          </form>
        </div>
      )}

      {toast && (
        <div className="apple-toast-wrap" role="status" aria-live="polite">
          <div className="apple-toast-card">
            <div className={`apple-toast-icon ${toast.tone}`}>
              {toast.tone === 'error' ? <AlertCircle size={18} /> : <CheckCircle2 size={18} />}
            </div>
            <div style={{ flex: 1, minWidth: 0 }}>
              <div style={{ fontSize: 11, fontWeight: 800, color: 'var(--text-muted)' }}>Vivid Pulse</div>
              <div style={{ fontSize: 13.5, fontWeight: 700, color: 'var(--text-primary)', lineHeight: 1.4 }}>{toast.msg}</div>
            </div>
            <button
              type="button"
              onClick={() => setToast(null)}
              style={{ background: 'rgba(15,23,42,0.06)', border: 'none', borderRadius: 999, width: 28, height: 28, display: 'grid', placeItems: 'center', cursor: 'pointer', color: 'var(--text-muted)' }}
              aria-label="إغلاق"
            >
              <X size={14} />
            </button>
          </div>
        </div>
      )}
    </>
  );
}
export default App;
