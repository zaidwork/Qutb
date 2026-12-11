import { lazy, Suspense, useEffect, useRef, useState } from 'react';
import {
  AlertCircle,
  CheckCircle2,
  Download,
  KeyRound,
  LogIn,
  LogOut,
  RefreshCw,
  Share,
  ShieldCheck,
  WifiOff,
  X,
} from 'lucide-react';
import { supabase } from './lib/supabase';
import { validateLoginInputs } from './lib/portalLogic';
import type { Profile } from './types/portal';

const AdminWorkspace = lazy(() => import('./components/AdminWorkspace').then((m) => ({ default: m.AdminWorkspace })));
const ClientWorkspace = lazy(() => import('./components/ClientWorkspace').then((m) => ({ default: m.ClientWorkspace })));
const TeamWorkspace = lazy(() => import('./components/TeamWorkspace').then((m) => ({ default: m.TeamWorkspace })));
const PublicTrackView = lazy(() => import('./components/PublicTrackView').then((m) => ({ default: m.PublicTrackView })));

interface BeforeInstallPromptEvent extends Event {
  prompt: () => Promise<void>;
  userChoice: Promise<{ outcome: 'accepted' | 'dismissed' }>;
}

const INSTALL_DISMISS_KEY = 'vp_pwa_install_dismissed_at';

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
  const [installBannerDismissed, setInstallBannerDismissed] = useState(() => {
    try {
      const raw = localStorage.getItem(INSTALL_DISMISS_KEY);
      if (!raw) return false;
      return Date.now() - Number(raw) < 7 * 24 * 60 * 60 * 1000;
    } catch {
      return false;
    }
  });
  const [isOffline, setIsOffline] = useState(() =>
    typeof navigator !== 'undefined' ? !navigator.onLine : false
  );
  const [swUpdateReady, setSwUpdateReady] = useState(false);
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
    toastTimerRef.current = window.setTimeout(() => setToast(null), 4000);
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
    const onOnline = () => setIsOffline(false);
    const onOffline = () => setIsOffline(true);

    let swLastCheckAt = 0;
    const triggerSwUpdateCheck = () => {
      if (!('serviceWorker' in navigator)) return;
      const now = Date.now();
      if (now - swLastCheckAt < 60_000) return;
      swLastCheckAt = now;
      navigator.serviceWorker.getRegistration().then((reg) => {
        if (!reg) return;
        void reg.update().catch(() => undefined);
      }).catch(() => undefined);
    };

    const onVisibilityForSw = () => {
      if (document.visibilityState === 'visible') triggerSwUpdateCheck();
    };
    const onOnlineWithSw = () => {
      onOnline();
      triggerSwUpdateCheck();
    };

    window.addEventListener('beforeinstallprompt', onInstallPrompt);
    window.addEventListener('online', onOnlineWithSw);
    window.addEventListener('offline', onOffline);
    document.addEventListener('visibilitychange', onVisibilityForSw);

    const isIos = /iphone|ipad|ipod/i.test(navigator.userAgent);
    const isStandalone =
      window.matchMedia('(display-mode: standalone)').matches ||
      (navigator as unknown as { standalone?: boolean }).standalone === true;
    if (isIos && !isStandalone) {
      setShowIosInstallHint(true);
    }

    if ('serviceWorker' in navigator) {
      navigator.serviceWorker.getRegistration().then((reg) => {
        if (!reg) return;
        if (reg.waiting) setSwUpdateReady(true);
        void reg.update().catch(() => undefined);
        reg.addEventListener('updatefound', () => {
          const nw = reg.installing;
          if (!nw) return;
          nw.addEventListener('statechange', () => {
            if (nw.state === 'installed' && navigator.serviceWorker.controller) {
              setSwUpdateReady(true);
            }
          });
        });
      }).catch(() => undefined);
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
      window.removeEventListener('online', onOnlineWithSw);
      window.removeEventListener('offline', onOffline);
      document.removeEventListener('visibilitychange', onVisibilityForSw);
      sub.subscription.unsubscribe();
      if (toastTimerRef.current) window.clearTimeout(toastTimerRef.current);
    };
  }, []);

  const dismissInstallBanner = () => {
    setInstallBannerDismissed(true);
    try {
      localStorage.setItem(INSTALL_DISMISS_KEY, String(Date.now()));
    } catch { /* ignore */ }
  };

  const triggerPwaInstall = async () => {
    if (!deferredInstallPrompt) return;
    await deferredInstallPrompt.prompt();
    const res = await deferredInstallPrompt.userChoice;
    if (res.outcome === 'accepted') {
      notify('تم تثبيت تطبيق Vivid Pulse على جهازك بنجاح.');
      dismissInstallBanner();
    }
    setDeferredInstallPrompt(null);
  };

  const applyPwaUpdate = async () => {
    try {
      const reg = await navigator.serviceWorker.getRegistration();
      reg?.waiting?.postMessage({ type: 'SKIP_WAITING' });
    } catch { /* ignore */ }
    window.location.reload();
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
        if (k && k.startsWith('vp_') && k !== INSTALL_DISMISS_KEY) keysToRemove.push(k);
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
      {/* iPhone 14 Pro / 15 / 16 Dynamic Island Safe-Area Shield */}
      <div className="ios-status-shield" aria-hidden="true" />
      <div className="ambient-bg" />

      {trackToken ? (
        <Suspense
          fallback={
            <div className="safe-viewport-center">
              <div className="glass-panel card-pad" style={{ textAlign: 'center', maxWidth: 300, width: '100%', fontWeight: 700, fontSize: 13.5 }}>
                جاري تحميل صفحة المتابعة...
              </div>
            </div>
          }
        >
          <PublicTrackView
            token={trackToken}
            onExitToLogin={() => {
              window.history.replaceState({}, '', window.location.pathname);
              setTrackToken(null);
            }}
          />
        </Suspense>
      ) : loading ? (
        <div className="safe-viewport-center">
          <div className="glass-panel card-pad" style={{ textAlign: 'center', maxWidth: 320, width: '100%' }}>
            <img src="/brand/vivid-pulse-full.png" alt="Vivid Pulse" style={{ maxWidth: 180, height: 'auto', marginBottom: 12 }} />
            <div style={{ fontWeight: 700, fontSize: 14 }}>جاري تهيئة البوابة السحابية...</div>
          </div>
        </div>
      ) : !profile ? (
        <div className="safe-viewport-center">
          <form noValidate className="glass-panel card-pad" style={{ width: '100%', maxWidth: 420, display: 'flex', flexDirection: 'column', gap: 14 }} onSubmit={handleSignIn}>
            <div style={{ textAlign: 'center', paddingTop: 4 }}>
              <img src="/brand/vivid-pulse-full.png" alt="Vivid Pulse" style={{ maxWidth: 210, height: 'auto', margin: '0 auto 8px auto', display: 'block' }} />
              <p style={{ margin: 0, fontSize: 14, color: 'var(--text-primary)', fontWeight: 800 }}>
                بوابة الإدارة والعملاء وفريق العمل
              </p>
              <p style={{ margin: '4px 0 10px 0', fontSize: 12, color: 'var(--text-muted)', lineHeight: 1.55 }}>
                تجربة تطبيق متكاملة للهاتف والكمبيوتر لمتابعة المشاريع، الفواتير، والمراسلة الفورية.
              </p>
              <div style={{ display: 'flex', justifyContent: 'center', gap: 6, flexWrap: 'wrap' }}>
                <span className="badge badge-blue">متابعة المشاريع</span>
                <span className="badge badge-green">فواتير واضحة</span>
                <span className="badge badge-amber">تطبيق PWA</span>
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
                type="email"
                inputMode="email"
                autoComplete="username"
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
                autoComplete="current-password"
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

            {!installBannerDismissed && (deferredInstallPrompt || showIosInstallHint) && (
              <div className="pwa-banner-card" style={{ marginBottom: 0, padding: '10px 12px' }}>
                <div style={{ fontSize: 11.5, fontWeight: 700, color: 'var(--text-primary)', lineHeight: 1.5, flex: 1 }}>
                  {deferredInstallPrompt ? (
                    'ثبّت Vivid Pulse كتطبيق مستقل على شاشة الهاتف لفتح فوري.'
                  ) : (
                    <span style={{ display: 'inline-flex', alignItems: 'center', gap: 4, flexWrap: 'wrap' }}>
                      لتثبيت التطبيق على الآيفون: اضغط <Share size={13} color="#1d4ed8" /> ثم «إضافة إلى الشاشة الرئيسية».
                    </span>
                  )}
                </div>
                {deferredInstallPrompt && (
                  <button type="button" className="btn-primary" style={{ padding: '6px 10px', fontSize: 11.5, minHeight: 34 }} onClick={() => void triggerPwaInstall()}>
                    <Download size={13} />
                    <span>تثبيت</span>
                  </button>
                )}
              </div>
            )}

            <div style={{ textAlign: 'center', fontSize: 11.5, color: 'var(--text-muted)', display: 'flex', alignItems: 'center', justifyContent: 'center', gap: 5 }}>
              <ShieldCheck size={14} color="#059669" />
              <span>محمي بسياسات عزل الصلاحيات RLS • v{__APP_VERSION__}</span>
            </div>
          </form>
        </div>
      ) : profile.must_change_password ? (
        /* ✅ SECURITY FIX (H-10): منع تحميل مساحات العمل أو بياناتها تماماً قبل إتمام تغيير كلمة المرور الإجباري */
        <div className="safe-viewport-center">
          <form noValidate className="glass-panel card-pad" style={{ width: '100%', maxWidth: 430, display: 'flex', flexDirection: 'column', gap: 12 }} onSubmit={handleUpdateOwnPassword}>
            <div style={{ display: 'flex', alignItems: 'center', gap: 10 }}>
              <div className="brand-logo-box">
                <img src="/brand/vivid-pulse-mark.png" alt="VP" />
              </div>
              <div>
                <h3 style={{ margin: 0, fontSize: 16 }}>تعيين كلمة مرور جديدة</h3>
                <div style={{ fontSize: 12, color: 'var(--amber)', fontWeight: 700 }}>
                  يلزم تحديث كلمة المرور المؤقتة قبل دخول البوابة.
                </div>
              </div>
            </div>
            {pwdModalErr && (
              <div className="apple-inline-alert">
                <AlertCircle size={15} />
                <span>{pwdModalErr}</span>
              </div>
            )}
            <input type="password" autoComplete="new-password" className="apple-input dir-ltr font-mono" placeholder="كلمة المرور الجديدة" value={newPwd} onChange={(e) => setNewPwd(e.target.value)} />
            <input type="password" autoComplete="new-password" className="apple-input dir-ltr font-mono" placeholder="تأكيد كلمة المرور" value={confirmPwd} onChange={(e) => setConfirmPwd(e.target.value)} />
            <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end', marginTop: 4 }}>
              <button type="button" className="btn-secondary btn-danger" onClick={() => void handleSignOut()}>خروج</button>
              <button type="submit" className="btn-primary" disabled={updatingPwd}>{updatingPwd ? 'جاري الحفظ...' : 'حفظ ودخول البوابة'}</button>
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
              <div style={{ minWidth: 0 }}>
                <div style={{ display: 'flex', alignItems: 'center', gap: 6, flexWrap: 'wrap' }}>
                  <span style={{ fontWeight: 900, fontSize: 15.5, letterSpacing: '0.2px' }}>Vivid Pulse</span>
                  <span className="brand-slogan-desktop" style={{ fontSize: 10.5, color: 'var(--text-muted)', fontWeight: 700 }}>
                    Brand. Strategy. Digital.
                  </span>
                </div>
                <div style={{ fontSize: 11.5, color: 'var(--text-muted)', marginTop: 1, display: 'flex', alignItems: 'center', gap: 5, flexWrap: 'wrap' }}>
                  <span style={{ fontWeight: 700, color: 'var(--text-primary)', maxWidth: 140, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>
                    {profile.full_name}
                  </span>
                  <span className="badge badge-blue" style={{ fontSize: 10, padding: '2px 7px' }}>{roleTitle(profile.role)}</span>
                </div>
              </div>
            </div>

            <div className="topbar-actions">
              <button
                type="button"
                className="btn-secondary"
                aria-label="تغيير كلمة السر"
                title="تغيير كلمة السر"
                onClick={() => { setPwdModalErr(''); setShowChangePwdModal(true); }}
              >
                <KeyRound size={15} />
                <span className="topbar-btn-label">كلمة السر</span>
              </button>
              <button
                type="button"
                className="btn-secondary btn-danger"
                aria-label="تسجيل الخروج"
                title="تسجيل الخروج"
                onClick={() => void handleSignOut()}
              >
                <LogOut size={15} />
                <span className="topbar-btn-label">خروج</span>
              </button>
            </div>
          </header>

          {isOffline && (
            <div className="offline-pill" role="status">
              <WifiOff size={15} />
              <span>أنت في وضع عدم الاتصال حالياً — ستتم المزامنة تلقائياً فور عودة الإنترنت.</span>
            </div>
          )}

          {swUpdateReady && (
            <div className="pwa-banner-card">
              <div style={{ fontSize: 12.5, fontWeight: 700 }}>يتوفر تحديث جديد لتطبيق Vivid Pulse v{__APP_VERSION__}</div>
              <button type="button" className="btn-primary" style={{ padding: '6px 12px', fontSize: 12, minHeight: 34 }} onClick={() => void applyPwaUpdate()}>
                <RefreshCw size={13} />
                <span>تحديث فوري</span>
              </button>
            </div>
          )}

          {!installBannerDismissed && (deferredInstallPrompt || showIosInstallHint) && (
            <div className="pwa-banner-card">
              <div style={{ fontSize: 12.5, fontWeight: 700, color: 'var(--text-primary)', flex: 1, minWidth: 200 }}>
                {deferredInstallPrompt ? (
                  'ثبّت تطبيق Vivid Pulse على شاشة الهاتف لتصفح أسرع ووصول بلمسة واحدة.'
                ) : (
                  <span style={{ display: 'inline-flex', alignItems: 'center', gap: 5, flexWrap: 'wrap' }}>
                    لتثبيت التطبيق على الآيفون (متوافق مع Dynamic Island): اضغط <Share size={14} color="#1d4ed8" /> ثم «إضافة إلى الشاشة الرئيسية».
                  </span>
                )}
              </div>
              <div style={{ display: 'flex', gap: 6, alignItems: 'center' }}>
                {deferredInstallPrompt && (
                  <button type="button" className="btn-primary" style={{ padding: '6px 12px', fontSize: 12, minHeight: 36 }} onClick={() => void triggerPwaInstall()}>
                    <Download size={13} />
                    <span>تثبيت التطبيق</span>
                  </button>
                )}
                <button type="button" className="btn-secondary" style={{ padding: '6px 10px', fontSize: 12, minHeight: 36 }} onClick={dismissInstallBanner}>إخفاء</button>
              </div>
            </div>
          )}

          <Suspense
            fallback={
              <div className="glass-panel card-pad" style={{ textAlign: 'center', fontWeight: 700, fontSize: 13.5, color: 'var(--text-muted)' }}>
                جاري تحميل مساحة العمل...
              </div>
            }
          >
            {!profile.must_change_password && profile.role === 'admin' && <AdminWorkspace profile={profile} onNotify={notify} />}
            {!profile.must_change_password && profile.role === 'client' && <ClientWorkspace profile={profile} onNotify={notify} />}
            {!profile.must_change_password && profile.role === 'team_member' && <TeamWorkspace profile={profile} onNotify={notify} />}
          </Suspense>
        </div>
      )}

      {showChangePwdModal && !profile?.must_change_password && (
        <div className="modal-backdrop" onClick={() => { if (!profile?.must_change_password) setShowChangePwdModal(false); }}>
          <form noValidate className="modal-card" onSubmit={handleUpdateOwnPassword} onClick={(e) => e.stopPropagation()}>
            <h3 style={{ margin: '0 0 8px 0' }}>تحديث كلمة المرور</h3>
            <div style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
              {pwdModalErr && (
                <div className="apple-inline-alert">
                  <AlertCircle size={15} />
                  <span>{pwdModalErr}</span>
                </div>
              )}
              <input type="password" autoComplete="new-password" className="apple-input dir-ltr font-mono" placeholder="كلمة المرور الجديدة" value={newPwd} onChange={(e) => setNewPwd(e.target.value)} />
              <input type="password" autoComplete="new-password" className="apple-input dir-ltr font-mono" placeholder="تأكيد كلمة المرور" value={confirmPwd} onChange={(e) => setConfirmPwd(e.target.value)} />
              <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end', marginTop: 8 }}>
                <button type="button" className="btn-secondary" onClick={() => setShowChangePwdModal(false)}>إغلاق</button>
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
