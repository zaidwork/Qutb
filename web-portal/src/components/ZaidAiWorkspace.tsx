import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  ArrowUp,
  Brain,
  Check,
  Copy,
  History,
  ImagePlus,
  Layers,
  Pin,
  Plus,
  ShieldAlert,
  Sparkles,
  Square,
  Trash2,
  X,
} from 'lucide-react';
import { invokeZaidAiProxy, supabase } from '../lib/supabase';
import {
  buildStoredImagePreviewsJson,
  buildThreadSummaries,
  isSafeZaidRasterDataUrl,
  MAX_ZAID_IMAGES_PER_REQUEST,
  MAX_ZAID_PROMPT_CHARS,
  parseStoredImagePreviews,
  validateZaidImageAttachment,
} from '../lib/zaidEngine';
import {
  executeZaidToolCall,
  refreshToolContextFromSupabase,
  runZaidConversationTurn,
  upsertZaidMemoryRow,
  type ZaidToolContext,
} from '../lib/zaidTools';
import { ZaidMarkdownView } from './ZaidMarkdownView';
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

interface ZaidAiWorkspaceProps {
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
  onReloadAll: () => Promise<void>;
  onNavigateTab: (tab: string) => void;
  onNotify: (msg: string, tone?: 'success' | 'error') => void;
}

const QUICK_PROMPTS: Array<{ icon: string; title: string; subtitle: string; prompt: string }> = [
  {
    icon: '📊',
    title: 'ملخص اليوم والذمم',
    subtitle: 'السيولة والعقود والتحصيل',
    prompt: 'أعطيني الملخص المالي والتنفيذي وحالة السيولة والشيكات اليوم',
  },
  {
    icon: '🏦',
    title: 'الشيكات وأولويات التحصيل',
    subtitle: 'العملاء المتأخرين والرصيد',
    prompt: 'مين العملاء أصحاب الذمم المفتوحة وما الشيكات المستحقة وأولويات التحصيل؟',
  },
  {
    icon: '⚡',
    title: 'ضغط الفريق والمهام',
    subtitle: 'المهام المتأخرة والتوزيع',
    prompt: 'اعرض لي ضغط العمل للفريق والمهام المتأخرة حالياً',
  },
  {
    icon: '🧠',
    title: 'تحليل الربحية والسيولة',
    subtitle: 'المصاريف والتوقعات 90 يوم',
    prompt: 'حلّل ربحية العقود والمصاريف وتوقعات السيولة لـ 90 يوم',
  },
];

function safeParseList<T>(json: string): T[] {
  if (!json) return [];
  try {
    const parsed = JSON.parse(json);
    return Array.isArray(parsed) ? (parsed as T[]) : [];
  } catch {
    return [];
  }
}

function translateMemCat(cat: string): string {
  switch (cat) {
    case 'client_note':
      return 'ملاحظة عميل';
    case 'workflow':
      return 'أسلوب عمل';
    case 'fact':
      return 'حقيقة ثابتة';
    case 'correction':
      return 'تصحيح';
    default:
      return 'تفضيل';
  }
}

async function compressPhoneImageIfNeeded(
  file: File
): Promise<{ dataUrl: string; previewDataUrl?: string; contentType: string; sizeBytes: number }> {
  const readAsDataUrl = (blob: Blob) =>
    new Promise<string>((resolve, reject) => {
      const reader = new FileReader();
      reader.onload = () => resolve(String(reader.result ?? ''));
      reader.onerror = () => reject(new Error('تعذر قراءة الصورة'));
      reader.readAsDataURL(blob);
    });

  const buildThumbnail = async (srcBlob: Blob, maxDim = 760, quality = 0.8): Promise<string | undefined> => {
    if (file.type === 'image/gif') return undefined;
    const url = URL.createObjectURL(srcBlob);
    try {
      const img = await new Promise<HTMLImageElement>((resolve, reject) => {
        const el = new Image();
        el.onload = () => resolve(el);
        el.onerror = () => reject(new Error('تعذر قراءة الصورة'));
        el.src = url;
      });
      const scale = Math.min(1, maxDim / Math.max(img.width || maxDim, img.height || maxDim));
      const canvas = document.createElement('canvas');
      canvas.width = Math.max(1, Math.round(img.width * scale));
      canvas.height = Math.max(1, Math.round(img.height * scale));
      const ctx = canvas.getContext('2d');
      if (!ctx) return undefined;
      ctx.fillStyle = '#FFFFFF';
      ctx.fillRect(0, 0, canvas.width, canvas.height);
      ctx.drawImage(img, 0, 0, canvas.width, canvas.height);
      const out = canvas.toDataURL('image/jpeg', quality);
      return out.length <= 400_000 ? out : canvas.toDataURL('image/jpeg', 0.62);
    } catch {
      return undefined;
    } finally {
      URL.revokeObjectURL(url);
    }
  };

  if (file.size <= 1_600_000 || file.type === 'image/gif') {
    const dataUrl = await readAsDataUrl(file);
    const previewDataUrl = dataUrl.length <= 360_000 ? dataUrl : await buildThumbnail(file);
    return { dataUrl, previewDataUrl, contentType: file.type || 'image/png', sizeBytes: file.size };
  }

  const bitmapUrl = URL.createObjectURL(file);
  try {
    const img = await new Promise<HTMLImageElement>((resolve, reject) => {
      const el = new Image();
      el.onload = () => resolve(el);
      el.onerror = () => reject(new Error('تعذر فك ضغط الصورة'));
      el.src = bitmapUrl;
    });
    const maxDim = 1600;
    const scale = Math.min(1, maxDim / Math.max(img.width, img.height));
    const canvas = document.createElement('canvas');
    canvas.width = Math.max(1, Math.round(img.width * scale));
    canvas.height = Math.max(1, Math.round(img.height * scale));
    const ctx = canvas.getContext('2d');
    if (!ctx) {
      const raw = await readAsDataUrl(file);
      return { dataUrl: raw, contentType: file.type || 'image/jpeg', sizeBytes: file.size };
    }
    ctx.drawImage(img, 0, 0, canvas.width, canvas.height);
    const compressedUrl = canvas.toDataURL('image/jpeg', 0.84);
    const previewDataUrl = compressedUrl.length <= 360_000 ? compressedUrl : await buildThumbnail(file);
    const approxBytes = Math.round((compressedUrl.length * 3) / 4);
    return { dataUrl: compressedUrl, previewDataUrl, contentType: 'image/jpeg', sizeBytes: approxBytes };
  } finally {
    URL.revokeObjectURL(bitmapUrl);
  }
}

export function ZaidAiWorkspace(props: ZaidAiWorkspaceProps) {
  // Strict client-side Fail-Closed guard (backed by Supabase RLS + Edge Function admin check)
  if (!props.profile || props.profile.role !== 'admin' || !props.profile.is_active) {
    return null;
  }
  return <ZaidAiWorkspaceInner {...props} />;
}

function ZaidAiWorkspaceInner({
  profile,
  clients,
  members,
  contracts,
  tasks,
  payments,
  checks,
  expenses,
  subscriptions,
  advances,
  leads,
  profiles,
  extensions,
  customValues,
  onReloadAll,
  onNavigateTab,
  onNotify,
}: ZaidAiWorkspaceProps) {

  const [allMessages, setAllMessages] = useState<ZaidChatMessageRow[]>([]);
  const [memories, setMemories] = useState<ZaidMemoryRow[]>([]);
  const [activeThreadId, setActiveThreadId] = useState<string>(() => crypto.randomUUID());
  const [drawerOpen, setDrawerOpen] = useState(false);
  const [drawerTab, setDrawerTab] = useState<'chats' | 'memory' | 'evolutions'>('chats');
  const [threadSearch, setThreadSearch] = useState('');

  const [verbosity, setVerbosity] = useState<ZaidVerbosity>(() => {
    try {
      const saved = localStorage.getItem('vp_zaid_verbosity') as ZaidVerbosity | null;
      return saved === 'concise' || saved === 'detailed' ? saved : 'balanced';
    } catch {
      return 'balanced';
    }
  });

  const [healthLabel, setHealthLabel] = useState('جاري الفحص...');
  const [healthOnline, setHealthOnline] = useState<boolean | null>(null);

  const [promptInput, setPromptInput] = useState('');
  const [pendingImages, setPendingImages] = useState<ZaidImageAttachment[]>([]);
  const [isThinking, setIsThinking] = useState(false);
  const [thinkingAck, setThinkingAck] = useState('من عيوني...');
  const [liveSteps, setLiveSteps] = useState<string[]>([]);
  const [confirmBusyId, setConfirmBusyId] = useState<string | null>(null);
  const [copiedId, setCopiedId] = useState<string | null>(null);
  const [lightboxImg, setLightboxImg] = useState<{ url: string; name: string } | null>(null);

  // Manual Memory Form
  const [memKey, setMemKey] = useState('');
  const [memContent, setMemContent] = useState('');
  const [memCat, setMemCat] = useState<ZaidMemoryCategory>('preference');
  const [memSaving, setMemSaving] = useState(false);

  const abortRef = useRef<AbortController | null>(null);
  const scrollEndRef = useRef<HTMLDivElement | null>(null);
  const fileInputRef = useRef<HTMLInputElement | null>(null);
  const initializedThreadRef = useRef(false);

  const loadZaidState = useCallback(async () => {
    const [{ data: msgData }, { data: memData }] = await Promise.all([
      supabase.from('zaid_chat_messages').select('*').order('created_at', { ascending: true }).limit(250),
      supabase
        .from('zaid_memories')
        .select('*')
        .order('importance', { ascending: false })
        .order('last_used_at', { ascending: false }),
    ]);

    if (msgData) {
      const rows = msgData as ZaidChatMessageRow[];
      setAllMessages(rows);
      if (!initializedThreadRef.current) {
        initializedThreadRef.current = true;
        if (rows.length > 0) {
          const summaries = buildThreadSummaries(rows);
          if (summaries.length > 0) {
            setActiveThreadId(summaries[0].threadId);
          }
        }
      }
    }
    if (memData) {
      setMemories(memData as ZaidMemoryRow[]);
    }
  }, []);

  const checkHealth = useCallback(async () => {
    try {
      const res = await invokeZaidAiProxy<{ total_slots?: number; needs_secret_config?: boolean }>({ action: 'health' });
      if (res.ok && !res.needs_secret_config) {
        setHealthOnline(true);
        setHealthLabel(`متصل • ${res.total_slots ?? 1} قنوات`);
      } else if (res.needs_secret_config) {
        setHealthOnline(false);
        setHealthLabel('بانتظار مفاتيح AI');
      } else {
        setHealthOnline(false);
        setHealthLabel('غير متصل');
      }
    } catch {
      setHealthOnline(false);
      setHealthLabel('تعذر الفحص');
    }
  }, []);

  useEffect(() => {
    void loadZaidState();
    void checkHealth();
    const channel = supabase
      .channel(`zaid-admin-sync-${profile.id}`)
      .on('postgres_changes', { event: '*', schema: 'public', table: 'zaid_memories' }, () => void loadZaidState())
      .on('postgres_changes', { event: '*', schema: 'public', table: 'zaid_chat_messages' }, () => void loadZaidState())
      .subscribe();
    return () => {
      void supabase.removeChannel(channel);
      abortRef.current?.abort();
    };
  }, [profile.id, loadZaidState, checkHealth]);

  const threadSummaries = useMemo(
    () => buildThreadSummaries(allMessages, threadSearch),
    [allMessages, threadSearch]
  );

  const activeMessages = useMemo(
    () =>
      allMessages
        .filter((m) => m.thread_id === activeThreadId)
        .sort((a, b) => a.created_at.localeCompare(b.created_at)),
    [allMessages, activeThreadId]
  );

  useEffect(() => {
    scrollEndRef.current?.scrollIntoView({ behavior: 'smooth', block: 'end' });
  }, [activeMessages.length, isThinking, liveSteps.length]);

  const buildCtx = useCallback(
    (): ZaidToolContext => ({
      profile,
      clients,
      members,
      contracts,
      tasks,
      payments,
      checks,
      expenses,
      subscriptions,
      advances,
      leads,
      profiles,
      extensions,
      customValues,
      memories,
      onReloadAll,
      onReloadZaidState: loadZaidState,
      onNavigateTab,
    }),
    [
      profile,
      clients,
      members,
      contracts,
      tasks,
      payments,
      checks,
      expenses,
      subscriptions,
      advances,
      leads,
      profiles,
      extensions,
      customValues,
      memories,
      onReloadAll,
      loadZaidState,
      onNavigateTab,
    ]
  );

  const handleVerbosityChange = (mode: ZaidVerbosity) => {
    setVerbosity(mode);
    try {
      localStorage.setItem('vp_zaid_verbosity', mode);
    } catch { /* ignore */ }
  };

  const handleSelectImages = async (e: React.ChangeEvent<HTMLInputElement>) => {
    const files = Array.from(e.target.files ?? []);
    e.target.value = '';
    if (files.length === 0) return;

    const next = [...pendingImages];
    for (const file of files) {
      if (next.length >= MAX_ZAID_IMAGES_PER_REQUEST) {
        onNotify(`الحد الأقصى ${MAX_ZAID_IMAGES_PER_REQUEST} صور في الرسالة الواحدة.`, 'error');
        break;
      }
      const initialErr = validateZaidImageAttachment(file.name, file.type || 'image/png', file.size);
      if (initialErr && file.size <= 15_000_000) {
        // Large camera images (>5MB) can still be compressed cleanly
        if (!file.type.startsWith('image/')) {
          onNotify(initialErr, 'error');
          continue;
        }
      } else if (initialErr) {
        onNotify(initialErr, 'error');
        continue;
      }
      try {
        const compressed = await compressPhoneImageIfNeeded(file);
        const postErr = validateZaidImageAttachment(file.name, compressed.contentType, compressed.sizeBytes);
        if (postErr) {
          onNotify(postErr, 'error');
          continue;
        }
        next.push({
          fileName: file.name,
          contentType: compressed.contentType,
          dataUrl: compressed.dataUrl,
          previewDataUrl: compressed.previewDataUrl,
          sizeBytes: compressed.sizeBytes,
        });
      } catch (err) {
        onNotify(err instanceof Error ? err.message : 'تعذر إرفاق الصورة', 'error');
      }
    }
    setPendingImages(next);
  };

  const handleSend = async (overrideText?: string) => {
    if (isThinking) return;
    const text = (overrideText ?? promptInput).trim();
    if (!text && pendingImages.length === 0) return;
    if (text.length > MAX_ZAID_PROMPT_CHARS) {
      onNotify(`النص يتجاوز الحد الأقصى (${MAX_ZAID_PROMPT_CHARS} حرفاً).`, 'error');
      return;
    }

    const attachmentsToSend = [...pendingImages];
    const lastAssistant = [...activeMessages].reverse().find((m) => m.role === 'assistant');
    if (!overrideText) setPromptInput('');
    setPendingImages([]);
    setIsThinking(true);
    setLiveSteps([]);

    // عرض رسالة المستخدم والصور فوراً (Optimistic UI) قبل انتظار رد الذكاء الاصطناعي
    const optimisticId = `opt-${crypto.randomUUID()}`;
    const optimisticRow: ZaidChatMessageRow = {
      id: optimisticId,
      thread_id: activeThreadId,
      thread_title: text.slice(0, 40) || 'تحليل صور',
      is_pinned: activeMessages.some((m) => m.is_pinned),
      role: 'user',
      ack_phrase: '',
      content: text || '[مرفق صور للتحليل]',
      provider_used: '',
      model_used: '',
      image_previews_json: buildStoredImagePreviewsJson(attachmentsToSend),
      action_logs_json: '[]',
      pending_confirmations_json: '[]',
      created_at: new Date().toISOString(),
    };
    setAllMessages((prev) => [...prev, optimisticRow]);

    const controller = new AbortController();
    abortRef.current = controller;

    try {
      const result = await runZaidConversationTurn({
        prompt: text,
        threadId: activeThreadId,
        history: activeMessages,
        attachments: attachmentsToSend,
        verbosity,
        ctx: buildCtx(),
        previousAck: lastAssistant?.ack_phrase,
        signal: controller.signal,
        onAck: (ack) => setThinkingAck(ack),
        onToolActivity: (log) => setLiveSteps((prev) => [...prev, log]),
      });

      await loadZaidState();
      if (!result.ok && result.error) {
        onNotify(result.error, 'error');
      }
    } finally {
      abortRef.current = null;
      setIsThinking(false);
    }
  };

  const handleStop = () => {
    abortRef.current?.abort();
  };

  const handleConfirmCard = async (msg: ZaidChatMessageRow, card: ZaidPendingAction, approve: boolean) => {
    if (confirmBusyId || card.status !== 'pending') return;
    setConfirmBusyId(card.actionId);
    try {
      const cards = safeParseList<ZaidPendingAction>(msg.pending_confirmations_json);
      let outcomeMsg = 'تم إلغاء الإجراء.';

      if (approve) {
        let parsedArgs: Record<string, unknown> = {};
        try {
          parsedArgs = JSON.parse(card.argumentsJson || '{}') as Record<string, unknown>;
        } catch {
          parsedArgs = {};
        }
        const liveCtx = buildCtx();
        await refreshToolContextFromSupabase(liveCtx);
        const execRes = await executeZaidToolCall(card.toolName, parsedArgs, liveCtx, true);
        outcomeMsg = execRes.message;
        onNotify(execRes.message, execRes.executed ? 'success' : 'error');
        if (!execRes.executed) {
          return;
        }
      } else {
        onNotify('تم إلغاء الإجراء.', 'success');
      }

      const updatedCards = cards.map((c) =>
        c.actionId === card.actionId ? { ...c, status: approve ? 'executed' : 'cancelled' } : c
      );
      const updatedLogs = [
        ...safeParseList<string>(msg.action_logs_json),
        approve ? `✓ ${outcomeMsg}` : `✕ أُلغي: ${card.titleArabic}`,
      ];

      await supabase
        .from('zaid_chat_messages')
        .update({
          pending_confirmations_json: JSON.stringify(updatedCards),
          action_logs_json: JSON.stringify(updatedLogs),
        })
        .eq('id', msg.id);

      await loadZaidState();
    } finally {
      setConfirmBusyId(null);
    }
  };

  const handleNewThread = () => {
    setActiveThreadId(crypto.randomUUID());
    setDrawerOpen(false);
  };

  const handleTogglePinThread = async (threadId: string, currentlyPinned: boolean) => {
    await supabase.from('zaid_chat_messages').update({ is_pinned: !currentlyPinned }).eq('thread_id', threadId);
    await loadZaidState();
  };

  const handleDeleteThread = async (threadId: string) => {
    await supabase.from('zaid_chat_messages').delete().eq('thread_id', threadId);
    if (activeThreadId === threadId) {
      setActiveThreadId(crypto.randomUUID());
    }
    await loadZaidState();
    onNotify('تم حذف المحادثة.');
  };

  const handleAddMemory = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!memKey.trim() || !memContent.trim() || memSaving) return;
    setMemSaving(true);
    try {
      const res = await upsertZaidMemoryRow(memCat, memKey, memContent, 4, memories);
      if (!res.ok) {
        onNotify(res.error ?? 'تعذر الحفظ', 'error');
        return;
      }
      setMemKey('');
      setMemContent('');
      await loadZaidState();
      onNotify('تم حفظ القاعدة في الذاكرة الموحدة.');
    } finally {
      setMemSaving(false);
    }
  };

  const handleDeleteMemory = async (id: string) => {
    const { error } = await supabase.from('zaid_memories').delete().eq('id', id);
    if (error) onNotify(error.message, 'error');
    else {
      await loadZaidState();
      onNotify('تم حذف العنصر من الذاكرة.');
    }
  };

  const handleCopyText = async (id: string, text: string) => {
    try {
      await navigator.clipboard.writeText(text);
      setCopiedId(id);
      window.setTimeout(() => setCopiedId((prev) => (prev === id ? null : prev)), 1500);
    } catch {
      onNotify('تعذر النسخ إلى الحافظة.', 'error');
    }
  };

  const pinnedThreads = threadSummaries.filter((t) => t.isPinned);
  const recentThreads = threadSummaries.filter((t) => !t.isPinned);

  return (
    <div className="zaid-shell">
      {/* Slim Native iOS Apple Intelligence Top Bar (46px single-row) */}
      <div className="zaid-topbar-slim glass-panel">
        <button
          type="button"
          className="zaid-hdr-pill"
          onClick={() => setDrawerOpen(true)}
          title="السجل والذاكرة والتطويرات"
        >
          <History size={15} />
          <span className="zaid-hdr-pill-text">السجل</span>
          {memories.length > 0 && <span className="zaid-hdr-count">{memories.length}</span>}
        </button>

        <div className="zaid-hdr-center" title={healthLabel}>
          <div className="zaid-orb-mini" aria-hidden="true">
            <Sparkles size={13} color="#fff" />
          </div>
          <strong style={{ fontSize: 14 }}>زيد AI</strong>
          <span
            className={`zaid-status-dot ${healthOnline ? 'online' : healthOnline === false ? 'warn' : ''}`}
            aria-label={healthLabel}
          />
        </div>

        <button
          type="button"
          className="zaid-hdr-new"
          onClick={handleNewThread}
          title="محادثة جديدة"
          aria-label="محادثة جديدة"
        >
          <Plus size={17} />
        </button>
      </div>

      {/* Seamless Edge-to-Edge Chat Stream */}
      <div className="zaid-stream">
        {activeMessages.length === 0 && !isThinking ? (
          <div className="zaid-hero">
            <div className="zaid-aurora-orb" aria-hidden="true">
              <Sparkles size={22} color="#fff" />
            </div>
            <h2 className="zaid-hero-title">أهلاً يا {profile.full_name}</h2>
            <p className="zaid-hero-sub">نفس ذاكرة الديسكتوب وصلاحياته الكاملة</p>

            <div className="zaid-quick-grid">
              {QUICK_PROMPTS.map((qp) => (
                <button
                  key={qp.title}
                  type="button"
                  className="zaid-quick-card"
                  onClick={() => void handleSend(qp.prompt)}
                >
                  <div className="zaid-quick-title">
                    <span>{qp.icon}</span>
                    <span>{qp.title}</span>
                  </div>
                  <div className="zaid-quick-sub">{qp.subtitle}</div>
                </button>
              ))}
            </div>
          </div>
        ) : (
          <div className="zaid-messages-list">
            {activeMessages.map((m) => {
              const logs = safeParseList<string>(m.action_logs_json);
              const cards = safeParseList<ZaidPendingAction>(m.pending_confirmations_json);
              const imgPreviews = parseStoredImagePreviews(m.image_previews_json);

              if (m.role === 'user') {
                return (
                  <div key={m.id} className="zaid-msg-row user">
                    <div className="zaid-msg-user">
                      {imgPreviews.length > 0 && (
                        <div className="zaid-web-img-grid">
                          {imgPreviews.map((img, i) =>
                            img.dataUrl ? (
                              <button
                                key={i}
                                type="button"
                                className="zaid-web-img-card"
                                title={`اضغط لتكبير الصورة: ${img.name}`}
                                onClick={() => setLightboxImg({ url: img.dataUrl!, name: img.name })}
                              >
                                <img src={img.dataUrl} alt={img.name} loading="lazy" />
                                <span>{img.name}</span>
                              </button>
                            ) : (
                              <span key={i} className="badge" style={{ background: 'rgba(255,255,255,0.2)', color: '#fff', fontSize: 11 }}>
                                🖼 {img.name}
                              </span>
                            )
                          )}
                        </div>
                      )}
                      <div style={{ whiteSpace: 'pre-wrap', lineHeight: 1.6 }}>{m.content}</div>
                    </div>
                  </div>
                );
              }

              return (
                <div key={m.id} className="zaid-msg-row ai">
                  <div className="zaid-msg-ai">
                    <div className="zaid-msg-ai-head">
                      <span className="zaid-ack-pill">
                        <Sparkles size={12} />
                        <span>{m.ack_phrase || 'ع راسي يا معلم!'}</span>
                      </span>
                      <button
                        type="button"
                        className="zaid-copy-btn"
                        onClick={() => void handleCopyText(m.id, m.content)}
                        title="نسخ الرد"
                      >
                        {copiedId === m.id ? <Check size={13} /> : <Copy size={13} />}
                      </button>
                    </div>

                    {logs.length > 0 && (
                      <details className="zaid-logs-details">
                        <summary>تم تنفيذ {logs.length} إجراء تلقائياً على النظام</summary>
                        <ul>
                          {logs.map((lg, idx) => (
                            <li key={idx}>{lg}</li>
                          ))}
                        </ul>
                      </details>
                    )}

                    <ZaidMarkdownView text={m.content} />

                    {cards.length > 0 && (
                      <div className="zaid-confirm-stack">
                        {cards.map((card) => (
                          <div
                            key={card.actionId}
                            className={`zaid-confirm-card ${card.dangerLevel === 'danger' ? 'danger' : 'warning'} ${card.status !== 'pending' ? 'resolved' : ''}`}
                          >
                            <div style={{ display: 'flex', alignItems: 'center', gap: 8, marginBottom: 4 }}>
                              <ShieldAlert size={16} />
                              <strong style={{ fontSize: 13.5 }}>{card.titleArabic}</strong>
                            </div>
                            <p style={{ margin: '0 0 10px', fontSize: 12.5, color: 'var(--text-secondary)' }}>
                              {card.summaryArabic}
                            </p>
                            {card.status === 'pending' ? (
                              <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
                                <button
                                  type="button"
                                  className="btn-primary"
                                  disabled={confirmBusyId === card.actionId}
                                  onClick={() => void handleConfirmCard(m, card, true)}
                                >
                                  <Check size={14} />
                                  <span>{confirmBusyId === card.actionId ? 'جاري التنفيذ...' : 'تأكيد التنفيذ'}</span>
                                </button>
                                <button
                                  type="button"
                                  className="btn-secondary"
                                  disabled={confirmBusyId === card.actionId}
                                  onClick={() => void handleConfirmCard(m, card, false)}
                                >
                                  <X size={14} />
                                  <span>إلغاء</span>
                                </button>
                              </div>
                            ) : (
                              <span className={`badge ${card.status === 'executed' ? 'badge-green' : 'badge-amber'}`}>
                                {card.status === 'executed' ? '✓ تم التنفيذ ذرّياً' : '✕ أُلغي'}
                              </span>
                            )}
                          </div>
                        ))}
                      </div>
                    )}

                    {(m.provider_used || m.model_used) && (
                      <div className="zaid-model-meta dir-ltr">
                        {m.provider_used} {m.model_used ? `• ${m.model_used}` : ''}
                      </div>
                    )}
                  </div>
                </div>
              );
            })}

            {isThinking && (
              <div className="zaid-msg-row ai">
                <div className="zaid-msg-ai thinking">
                  <div style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
                    <div className="zaid-orb-mini pulsing" />
                    <strong>{thinkingAck}</strong>
                  </div>
                  {liveSteps.length > 0 && (
                    <div className="zaid-live-steps">
                      {liveSteps.map((s, i) => (
                        <div key={i}>• {s}</div>
                      ))}
                    </div>
                  )}
                </div>
              </div>
            )}
            <div ref={scrollEndRef} />
          </div>
        )}
      </div>

      {/* Unified Native Frosted Capsule Composer */}
      <div className="zaid-composer-wrap">
        {pendingImages.length > 0 && (
          <div className="zaid-pending-imgs">
            {pendingImages.map((img, idx) => (
              <div key={idx} className="zaid-pending-img-chip">
                <img
                  src={img.previewDataUrl || img.dataUrl}
                  alt={img.fileName}
                  style={{ cursor: 'zoom-in' }}
                  onClick={() => {
                    const src = img.previewDataUrl || img.dataUrl;
                    if (isSafeZaidRasterDataUrl(src, 7_200_000)) {
                      setLightboxImg({ url: src, name: img.fileName });
                    }
                  }}
                />
                <button
                  type="button"
                  aria-label="إزالة الصورة"
                  onClick={() => setPendingImages((prev) => prev.filter((_, i) => i !== idx))}
                >
                  <X size={12} />
                </button>
              </div>
            ))}
          </div>
        )}

        <div className="zaid-composer-capsule">
          <input
            ref={fileInputRef}
            type="file"
            accept="image/png,image/jpeg,image/webp,image/gif"
            multiple
            hidden
            onChange={(e) => void handleSelectImages(e)}
          />
          <button
            type="button"
            className="zaid-attach-btn"
            onClick={() => fileInputRef.current?.click()}
            disabled={isThinking}
            title="إرفاق صور أو شيكات للتحليل"
            aria-label="إرفاق صورة"
          >
            <ImagePlus size={19} />
          </button>

          <textarea
            className="zaid-composer-input"
            rows={1}
            placeholder="اسأل زيد أو اطلب أي معاملة..."
            value={promptInput}
            onChange={(e) => setPromptInput(e.target.value)}
            onKeyDown={(e) => {
              if (e.key === 'Enter' && !e.shiftKey) {
                e.preventDefault();
                void handleSend();
              }
            }}
          />

          {isThinking ? (
            <button type="button" className="zaid-send-btn stop" onClick={handleStop} title="إيقاف" aria-label="إيقاف">
              <Square size={14} fill="currentColor" />
            </button>
          ) : (
            <button
              type="button"
              className="zaid-send-btn"
              disabled={!promptInput.trim() && pendingImages.length === 0}
              onClick={() => void handleSend()}
              title="إرسال"
              aria-label="إرسال"
            >
              <ArrowUp size={18} strokeWidth={2.5} />
            </button>
          )}
        </div>
      </div>

      {/* Apple Bottom Sheet / Drawer for Threads, Unified Memory, Verbosity & Evolutions */}
      {drawerOpen && (
        <div className="modal-backdrop" onClick={() => setDrawerOpen(false)}>
          <div className="modal-card zaid-drawer-sheet" onClick={(e) => e.stopPropagation()}>
            <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: 10 }}>
              <div>
                <strong style={{ fontSize: 15.5 }}>سجل وذاكرة زيد الموحد</strong>
                <div style={{ fontSize: 11.5, color: 'var(--text-muted)' }}>{healthLabel}</div>
              </div>
              <button type="button" className="btn-secondary" style={{ minHeight: 34, padding: '6px 10px' }} onClick={() => setDrawerOpen(false)}>
                <X size={15} />
              </button>
            </div>

            <div className="segmented-apple full-width" style={{ marginBottom: 10 }} role="group" aria-label="أسلوب الرد">
              <button type="button" className={verbosity === 'concise' ? 'active' : ''} onClick={() => handleVerbosityChange('concise')}>
                رد مختصر
              </button>
              <button type="button" className={verbosity === 'balanced' ? 'active' : ''} onClick={() => handleVerbosityChange('balanced')}>
                رد متوازن
              </button>
              <button type="button" className={verbosity === 'detailed' ? 'active' : ''} onClick={() => handleVerbosityChange('detailed')}>
                رد تفصيلي
              </button>
            </div>

            <div className="segmented-apple full-width" style={{ marginBottom: 12 }}>
              <button type="button" className={drawerTab === 'chats' ? 'active' : ''} onClick={() => setDrawerTab('chats')}>
                <History size={14} />
                <span>المحادثات ({threadSummaries.length})</span>
              </button>
              <button type="button" className={drawerTab === 'memory' ? 'active' : ''} onClick={() => setDrawerTab('memory')}>
                <Brain size={14} />
                <span>الذاكرة ({memories.length})</span>
              </button>
              <button type="button" className={drawerTab === 'evolutions' ? 'active' : ''} onClick={() => setDrawerTab('evolutions')}>
                <Layers size={14} />
                <span>التطويرات ({extensions.length})</span>
              </button>
            </div>

            <div style={{ overflowY: 'auto', maxHeight: '60dvh', display: 'flex', flexDirection: 'column', gap: 10 }}>
              {drawerTab === 'chats' && (
                <>
                  <input
                    className="apple-input"
                    placeholder="ابحث في المحادثات..."
                    value={threadSearch}
                    onChange={(e) => setThreadSearch(e.target.value)}
                  />
                  {[...pinnedThreads, ...recentThreads].length === 0 ? (
                    <div style={{ textAlign: 'center', padding: 24, color: 'var(--text-muted)', fontSize: 13 }}>
                      لا توجد محادثات محفوظة بعد.
                    </div>
                  ) : (
                    [...pinnedThreads, ...recentThreads].map((th) => (
                      <div
                        key={th.threadId}
                        className={`zaid-thread-card ${th.threadId === activeThreadId ? 'active' : ''}`}
                        onClick={() => {
                          setActiveThreadId(th.threadId);
                          setDrawerOpen(false);
                        }}
                      >
                        <div style={{ flex: 1, minWidth: 0 }}>
                          <div style={{ fontWeight: 700, fontSize: 13.5, display: 'flex', alignItems: 'center', gap: 6 }}>
                            {th.isPinned && <Pin size={12} color="var(--primary-blue)" />}
                            <span style={{ overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>{th.title}</span>
                          </div>
                          <div style={{ fontSize: 11.5, color: 'var(--text-muted)', marginTop: 2 }}>{th.preview}</div>
                        </div>
                        <div style={{ display: 'flex', gap: 6 }} onClick={(e) => e.stopPropagation()}>
                          <button
                            type="button"
                            className="btn-secondary"
                            style={{ padding: '6px 8px', minHeight: 32 }}
                            onClick={() => void handleTogglePinThread(th.threadId, th.isPinned)}
                            title={th.isPinned ? 'إلغاء التثبيت' : 'تثبيت'}
                          >
                            <Pin size={13} />
                          </button>
                          <button
                            type="button"
                            className="btn-secondary"
                            style={{ padding: '6px 8px', minHeight: 32, color: 'var(--red)' }}
                            onClick={() => void handleDeleteThread(th.threadId)}
                            title="حذف"
                          >
                            <Trash2 size={13} />
                          </button>
                        </div>
                      </div>
                    ))
                  )}
                </>
              )}

              {drawerTab === 'memory' && (
                <>
                  <form onSubmit={(e) => void handleAddMemory(e)} style={{ display: 'flex', flexDirection: 'column', gap: 8, paddingBottom: 10, borderBottom: '1px solid rgba(15,23,42,0.08)' }}>
                    <input className="apple-input" placeholder="عنوان القاعدة أو التفضيل..." value={memKey} onChange={(e) => setMemKey(e.target.value)} required />
                    <textarea className="apple-textarea" rows={2} placeholder="التفاصيل الدائمة (تتزامن مع الديسكتوب)..." value={memContent} onChange={(e) => setMemContent(e.target.value)} required />
                    <div style={{ display: 'flex', gap: 8 }}>
                      <select className="apple-select" value={memCat} onChange={(e) => setMemCat(e.target.value as ZaidMemoryCategory)}>
                        <option value="preference">تفضيل عام</option>
                        <option value="workflow">أسلوب عمل</option>
                        <option value="client_note">ملاحظة عميل</option>
                        <option value="fact">حقيقة ثابتة</option>
                        <option value="correction">تصحيح</option>
                      </select>
                      <button type="submit" className="btn-primary" disabled={memSaving} style={{ whiteSpace: 'nowrap' }}>
                        {memSaving ? 'حفظ...' : '+ حفظ'}
                      </button>
                    </div>
                  </form>

                  {memories.length === 0 ? (
                    <div style={{ textAlign: 'center', padding: 20, color: 'var(--text-muted)', fontSize: 13 }}>
                      الذاكرة الموحدة فارغة حالياً.
                    </div>
                  ) : (
                    memories.map((mem) => (
                      <div key={mem.id} className="zaid-memory-item">
                        <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 8 }}>
                          <strong style={{ fontSize: 13 }}>{mem.key}</strong>
                          <button
                            type="button"
                            className="btn-secondary"
                            style={{ padding: '4px 8px', minHeight: 28, color: 'var(--red)' }}
                            onClick={() => void handleDeleteMemory(mem.id)}
                          >
                            <Trash2 size={12} />
                          </button>
                        </div>
                        <div style={{ fontSize: 12.5, color: 'var(--text-secondary)', marginTop: 4 }}>{mem.content}</div>
                        <div style={{ fontSize: 11, color: 'var(--text-muted)', marginTop: 4, display: 'flex', justifyContent: 'space-between' }}>
                          <span>{translateMemCat(mem.category)}</span>
                          <span>استخدام: {mem.usage_count}</span>
                        </div>
                      </div>
                    ))
                  )}
                </>
              )}

              {drawerTab === 'evolutions' && (
                <>
                  {extensions.length === 0 ? (
                    <div style={{ textAlign: 'center', padding: 20, color: 'var(--text-muted)', fontSize: 13 }}>
                      لا توجد تطويرات مخصصة مسجّلة حالياً.
                    </div>
                  ) : (
                    extensions.map((ext) => (
                      <div key={ext.id} className="zaid-memory-item">
                        <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 8 }}>
                          <strong style={{ fontSize: 13 }}>{ext.display_title || ext.key}</strong>
                          <span className={`badge ${ext.is_enabled ? 'badge-green' : 'badge-amber'}`}>
                            {ext.is_enabled ? 'حيّ' : 'متوقف'}
                          </span>
                        </div>
                        <div style={{ fontSize: 11.5, color: 'var(--text-muted)', marginTop: 4 }}>
                          {ext.extension_type} • <code className="dir-ltr">{ext.key}</code>
                        </div>
                      </div>
                    ))
                  )}
                </>
              )}
            </div>
          </div>
        </div>
      )}

      {lightboxImg && (
        <div className="zaid-web-lightbox-overlay" onClick={() => setLightboxImg(null)}>
          <div className="zaid-web-lightbox-card" onClick={(e) => e.stopPropagation()}>
            <div className="zaid-web-lightbox-head">
              <span>🖼️ {lightboxImg.name}</span>
              <button type="button" onClick={() => setLightboxImg(null)} aria-label="إغلاق">
                <X size={16} />
              </button>
            </div>
            <img className="zaid-web-lightbox-img" src={lightboxImg.url} alt={lightboxImg.name} />
          </div>
        </div>
      )}
    </div>
  );
}
