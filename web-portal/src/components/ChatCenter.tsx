import { useEffect, useMemo, useRef, useState } from 'react';
import { MessageSquarePlus, Paperclip, Reply, Send, Users, X, Download, ChevronRight, Image as ImageIcon, Mic, Square, Pin } from 'lucide-react';
import { supabase } from '../lib/supabase';
import {
  canCreateTeamGroup,
  clearLocalDraft,
  countUnreadMessages,
  createCoalescedRefresher,
  getMessageReadStatus,
  isAudioFileName,
  isImageFileName,
  isSafePortalStoragePath,
  loadLocalDraft,
  sanitizePortalFileName,
  saveLocalDraft,
  subscribeOnlineVisibility,
  validatePortalUploadFile,
} from '../lib/portalLogic';
import type { ChatMessageRow, ChatRoomMemberRow, ChatRoomRow, ContractRow, Profile } from '../types/portal';

interface ChatCenterProps {
  profile: Profile;
  onNotify: (msg: string, tone?: 'success' | 'error') => void;
}

export function ChatCenter({ profile, onNotify }: ChatCenterProps) {
  const storageKey = `vp_chat_room_${profile.id}`;
  const [rooms, setRooms] = useState<ChatRoomRow[]>([]);
  const [memberships, setMemberships] = useState<ChatRoomMemberRow[]>([]);
  const [messages, setMessages] = useState<ChatMessageRow[]>([]);
  const [selectedRoomId, setSelectedRoomId] = useState<string | null>(() => {
    try {
      return sessionStorage.getItem(storageKey);
    } catch {
      return null;
    }
  });
  const [mobileShowConvo, setMobileShowConvo] = useState<boolean>(() => {
    try {
      return Boolean(sessionStorage.getItem(storageKey));
    } catch {
      return false;
    }
  });
  const [searchTerm, setSearchTerm] = useState('');
  const [draft, setDraft] = useState('');
  const [replyTarget, setReplyTarget] = useState<ChatMessageRow | null>(null);
  const [sending, setSending] = useState(false);

  // Signed media URL cache (images + voice notes) + Voice Recorder state
  const [imageUrls, setImageUrls] = useState<Record<string, string>>({});
  const fetchedImagePathsRef = useRef<Set<string>>(new Set());
  const [lightboxImageUrl, setLightboxImageUrl] = useState<string | null>(null);
  const [recordingVoice, setRecordingVoice] = useState(false);
  const mediaRecorderRef = useRef<MediaRecorder | null>(null);
  const voiceChunksRef = useRef<Blob[]>([]);

  // Admin Group Creation / Editing
  const [showGroupModal, setShowGroupModal] = useState(false);
  const [groupTitle, setGroupTitle] = useState('');
  const [groupContractId, setGroupContractId] = useState('');
  const [teamProfiles, setTeamProfiles] = useState<Profile[]>([]);
  const [contracts, setContracts] = useState<ContractRow[]>([]);
  const [selectedMemberIds, setSelectedMemberIds] = useState<string[]>([]);
  const [editingRoom, setEditingRoom] = useState<ChatRoomRow | null>(null);

  const fileInputRef = useRef<HTMLInputElement | null>(null);
  const imageInputRef = useRef<HTMLInputElement | null>(null);
  const bottomRef = useRef<HTMLDivElement | null>(null);

  const isAdmin = canCreateTeamGroup(profile.role);

  const draftStorageKey = selectedRoomId ? `vp_chat_draft_${profile.id}_${selectedRoomId}` : '';

  useEffect(() => {
    try {
      if (selectedRoomId) {
        sessionStorage.setItem(storageKey, selectedRoomId);
        setDraft(loadLocalDraft(`vp_chat_draft_${profile.id}_${selectedRoomId}`));
      }
    } catch { }
  }, [selectedRoomId, storageKey, profile.id]);

  const loadChatData = async () => {
    const [{ data: roomsData }, { data: memData }, { data: msgData }] = await Promise.all([
      supabase.from('chat_rooms').select('*').order('created_at', { ascending: false }),
      supabase.from('chat_room_members').select('*'),
      supabase.from('chat_messages').select('*').order('created_at', { ascending: false }).limit(400),
    ]);

    if (roomsData) {
      const typedRooms = roomsData as ChatRoomRow[];
      setRooms(typedRooms);
      if (typedRooms.length > 0 && (!selectedRoomId || !typedRooms.some((r) => r.id === selectedRoomId))) {
        setSelectedRoomId(typedRooms[0].id);
      }
    }
    if (memData) setMemberships(memData as ChatRoomMemberRow[]);
    if (msgData) setMessages((msgData as ChatMessageRow[]).slice().reverse());

    if (isAdmin) {
      const [{ data: tProfs }, { data: ctrData }] = await Promise.all([
        supabase.from('profiles').select('*').eq('role', 'team_member').eq('is_active', true),
        supabase.from('contracts').select('id, contract_number, title, client_id, total_amount, start_date, delivery_deadline, status, project_scope, terms_and_conditions, tracking_token'),
      ]);
      if (tProfs) setTeamProfiles(tProfs as Profile[]);
      if (ctrData) setContracts(ctrData as ContractRow[]);
    }
  };

  useEffect(() => {
    void loadChatData();
    const roomRefresher = createCoalescedRefresher(loadChatData, 500);

    const channel = supabase
      .channel(`vivid-chat-${profile.id}`)
      .on(
        'postgres_changes',
        { event: '*', schema: 'public', table: 'chat_messages' },
        (payload) => {
          if (payload.eventType === 'INSERT') {
            const incoming = payload.new as ChatMessageRow;
            setMessages((prev) => (prev.some((m) => m.id === incoming.id) ? prev : [...prev, incoming]));
          } else if (payload.eventType === 'UPDATE') {
            const updated = payload.new as ChatMessageRow;
            setMessages((prev) => prev.map((m) => (m.id === updated.id ? updated : m)));
          } else if (payload.eventType === 'DELETE') {
            const removed = payload.old as { id: string };
            setMessages((prev) => prev.filter((m) => m.id !== removed.id));
          }
        }
      )
      .on(
        'postgres_changes',
        { event: '*', schema: 'public', table: 'chat_rooms' },
        () => roomRefresher.trigger()
      )
      .subscribe();

    const unsubSync = subscribeOnlineVisibility(() => roomRefresher.trigger());
    return () => {
      unsubSync();
      roomRefresher.dispose();
      void supabase.removeChannel(channel);
      if (mediaRecorderRef.current && mediaRecorderRef.current.state === 'recording') {
        try { mediaRecorderRef.current.stop(); } catch { /* ignore */ }
      }
    };
  }, [profile.id]);

  const activeMessages = useMemo(
    () => messages.filter((m) => m.room_id === selectedRoomId),
    [messages, selectedRoomId]
  );

  // Fetch signed URLs for any image or voice note attachments inside active room cleanly
  useEffect(() => {
    const missingMedia = activeMessages.filter(
      (m) =>
        m.attachment_url &&
        !fetchedImagePathsRef.current.has(m.attachment_url) &&
        isSafePortalStoragePath(m.attachment_url, 'chat') &&
        (isImageFileName(m.attachment_name || m.attachment_url) || isAudioFileName(m.attachment_name || m.attachment_url))
    );
    if (missingMedia.length === 0) return;

    let cancelled = false;
    for (const m of missingMedia) {
      fetchedImagePathsRef.current.add(m.attachment_url!);
    }

    void (async () => {
      const paths = missingMedia.map((m) => m.attachment_url!).filter(Boolean);
      const { data: signedList } = await supabase.storage.from('portal-files').createSignedUrls(paths, 600);
      const next: Record<string, string> = {};
      if (Array.isArray(signedList)) {
        for (const item of signedList) {
          if (item.path && item.signedUrl) {
            next[item.path] = item.signedUrl;
          }
        }
      }
      if (!cancelled && Object.keys(next).length > 0) {
        setImageUrls((prev) => ({ ...prev, ...next }));
      }
    })();

    return () => {
      cancelled = true;
    };
  }, [activeMessages]);

  useEffect(() => {
    bottomRef.current?.scrollIntoView({ behavior: 'smooth' });
  }, [selectedRoomId, activeMessages.length]);

  useEffect(() => {
    if (!selectedRoomId) return;
    const mem = memberships.find((m) => m.room_id === selectedRoomId && m.user_id === profile.id);
    const unreadCount = countUnreadMessages(activeMessages, profile.id, mem?.last_read_at);
    if (unreadCount === 0) return;

    const markRead = async () => {
      const nowIso = new Date().toISOString();
      await supabase
        .from('chat_room_members')
        .update({ last_read_at: nowIso })
        .eq('room_id', selectedRoomId)
        .eq('user_id', profile.id);
      setMemberships((prev) =>
        prev.map((m) => (m.room_id === selectedRoomId && m.user_id === profile.id ? { ...m, last_read_at: nowIso } : m))
      );
    };
    void markRead();
  }, [selectedRoomId, activeMessages.length]);

  const filteredRooms = useMemo(() => {
    const q = searchTerm.trim().toLowerCase();
    return rooms.filter((r) => !q || r.title.toLowerCase().includes(q));
  }, [rooms, searchTerm]);

  const activeRoom = rooms.find((r) => r.id === selectedRoomId) ?? null;

  const getRoomUnread = (roomId: string): number => {
    const mem = memberships.find((m) => m.room_id === roomId && m.user_id === profile.id);
    const roomMsgs = messages.filter((m) => m.room_id === roomId);
    return countUnreadMessages(roomMsgs, profile.id, mem?.last_read_at);
  };

  const handleSend = async (e?: React.FormEvent) => {
    e?.preventDefault();
    if (!activeRoom || !draft.trim() || sending) return;
    setSending(true);
    try {
      const { error } = await supabase.from('chat_messages').insert({
        room_id: activeRoom.id,
        sender_id: profile.id,
        sender_name: profile.full_name,
        sender_role: profile.role,
        reply_to_id: replyTarget?.id ?? null,
        body: draft.trim(),
      });
      if (error) {
        onNotify(`تعذر إرسال الرسالة: ${error.message}`, 'error');
      } else {
        setDraft('');
        if (draftStorageKey) clearLocalDraft(draftStorageKey);
        setReplyTarget(null);
      }
    } finally {
      setSending(false);
    }
  };

  const uploadAttachmentFile = async (file: File | undefined, inputEl: HTMLInputElement | null) => {
    if (!file || !activeRoom) return;
    const uploadErr = validatePortalUploadFile(file.name, file.size, 15 * 1024 * 1024);
    if (uploadErr) {
      onNotify(uploadErr, 'error');
      if (inputEl) inputEl.value = '';
      return;
    }

    setSending(true);
    try {
      const cleanName = `${Date.now()}_${sanitizePortalFileName(file.name)}`;
      const path = `chat/${activeRoom.id}/${cleanName}`;
      const { error: upErr } = await supabase.storage.from('portal-files').upload(path, file);
      if (upErr) {
        onNotify(`فشل رفع الملف: ${upErr.message}`, 'error');
        return;
      }

      const defaultBody = isImageFileName(file.name)
        ? `صورة مرفقة: ${file.name}`
        : isAudioFileName(file.name)
          ? 'رسالة صوتية'
          : `مرفق: ${file.name}`;
      const { error: msgErr } = await supabase.from('chat_messages').insert({
        room_id: activeRoom.id,
        sender_id: profile.id,
        sender_name: profile.full_name,
        sender_role: profile.role,
        reply_to_id: replyTarget?.id ?? null,
        body: draft.trim() || defaultBody,
        attachment_url: path,
        attachment_name: file.name,
      });

      if (msgErr) {
        await supabase.storage.from('portal-files').remove([path]);
        onNotify(msgErr.message, 'error');
      } else {
        setDraft('');
        setReplyTarget(null);
        onNotify('تم إرسال المرفق بنجاح.');
      }
    } finally {
      setSending(false);
      if (inputEl) inputEl.value = '';
    }
  };

  const toggleVoiceRecording = async () => {
    if (recordingVoice) {
      mediaRecorderRef.current?.stop();
      setRecordingVoice(false);
      return;
    }
    if (!activeRoom || typeof navigator.mediaDevices?.getUserMedia !== 'function') {
      onNotify('المتصفح أو الجهاز الحالي لا يدعم تسجيل الصوت.', 'error');
      return;
    }
    try {
      const stream = await navigator.mediaDevices.getUserMedia({ audio: true });
      const recorder = new MediaRecorder(stream);
      voiceChunksRef.current = [];
      recorder.ondataavailable = (ev) => {
        if (ev.data.size > 0) voiceChunksRef.current.push(ev.data);
      };
      recorder.onstop = () => {
        stream.getTracks().forEach((tr) => tr.stop());
        const blob = new Blob(voiceChunksRef.current, { type: recorder.mimeType || 'audio/webm' });
        if (blob.size > 0) {
          const voiceFile = new File([blob], `voice_${Date.now()}.webm`, { type: blob.type });
          void uploadAttachmentFile(voiceFile, null);
        }
      };
      mediaRecorderRef.current = recorder;
      recorder.start();
      setRecordingVoice(true);
    } catch {
      onNotify('تعذر الوصول إلى الميكروفون؛ تحقق من أذونات المتصفح.', 'error');
    }
  };

  const togglePinMessage = async (msg: ChatMessageRow) => {
    const nextPinned = !msg.is_pinned;
    const { error } = await supabase
      .from('chat_messages')
      .update({ is_pinned: nextPinned, pinned_by: nextPinned ? profile.full_name : '' })
      .eq('id', msg.id);
    if (error) onNotify(error.message, 'error');
    else {
      setMessages((prev) => prev.map((m) => (m.id === msg.id ? { ...m, is_pinned: nextPinned } : m)));
      onNotify(nextPinned ? 'تم تثبيت الرسالة أعلى المحادثة.' : 'تم إلغاء تثبيت الرسالة.');
    }
  };

  const handleDownloadAttachment = async (storagePath: string) => {
    if (!isSafePortalStoragePath(storagePath, 'chat')) {
      onNotify('مسار المرفق غير موثوق.', 'error');
      return;
    }
    const isRaster = isImageFileName(storagePath);
    const fileName = storagePath.split('/').pop() || 'attachment';
    const { data, error } = await supabase.storage
      .from('portal-files')
      .createSignedUrl(storagePath, 120, isRaster ? undefined : { download: fileName });
    if (error || !data?.signedUrl) {
      onNotify('تعذر إنشاء رابط تنزيل آمن للمرفق.', 'error');
      return;
    }
    if (isRaster) {
      setLightboxImageUrl(data.signedUrl);
    } else {
      const a = document.createElement('a');
      a.href = data.signedUrl;
      a.download = fileName;
      a.target = '_blank';
      a.rel = 'noopener noreferrer';
      a.click();
    }
  };

  const openCreateGroupModal = () => {
    setEditingRoom(null);
    setGroupTitle('');
    setGroupContractId('');
    setSelectedMemberIds([]);
    setShowGroupModal(true);
  };

  const openEditGroupMembersModal = (room: ChatRoomRow) => {
    setEditingRoom(room);
    setGroupTitle(room.title);
    setGroupContractId(room.contract_id ?? '');
    const current = memberships
      .filter((m) => m.room_id === room.id && m.user_id !== profile.id)
      .map((m) => m.user_id);
    setSelectedMemberIds(current);
    setShowGroupModal(true);
  };

  const handleSaveGroup = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!isAdmin) return;
    if (!groupTitle.trim()) {
      onNotify('أدخل اسم المجموعة أولاً.', 'error');
      return;
    }

    if (editingRoom) {
      await supabase.from('chat_rooms').update({ title: groupTitle.trim() }).eq('id', editingRoom.id);
      const existingIds = memberships
        .filter((m) => m.room_id === editingRoom.id && m.user_id !== profile.id)
        .map((m) => m.user_id);

      const toAdd = selectedMemberIds.filter((id) => !existingIds.includes(id));
      const toRemove = existingIds.filter((id) => !selectedMemberIds.includes(id));

      if (toAdd.length > 0) {
        await supabase.from('chat_room_members').insert(
          toAdd.map((uid) => ({ room_id: editingRoom.id, user_id: uid }))
        );
      }
      for (const uid of toRemove) {
        await supabase.from('chat_room_members').delete().eq('room_id', editingRoom.id).eq('user_id', uid);
      }

      onNotify('تم تحديث أعضاء المجموعة بنجاح.');
    } else {
      const { data: createdRoom, error } = await supabase
        .from('chat_rooms')
        .insert({
          room_type: 'team_group',
          title: groupTitle.trim(),
          contract_id: groupContractId || null,
          created_by: profile.id,
        })
        .select('*')
        .single();

      if (error || !createdRoom) {
        onNotify(`تعذر إنشاء الجروب: ${error?.message ?? ''}`, 'error');
        return;
      }

      const uniqueUsers = Array.from(new Set([profile.id, ...selectedMemberIds]));
      await supabase.from('chat_room_members').insert(
        uniqueUsers.map((uid) => ({ room_id: createdRoom.id, user_id: uid }))
      );
      setSelectedRoomId(createdRoom.id);
      setMobileShowConvo(true);
      onNotify('تم إنشاء جروب الفريق وتفعيله بنجاح.');
    }

    setShowGroupModal(false);
    await loadChatData();
  };

  const roomBadgeLabel = (t: ChatRoomRow['room_type']) =>
    t === 'team_group' ? 'جروب فريق' : t === 'client_admin' ? 'عميل' : 'مباشر';

  return (
    <div className={`chat-layout ${mobileShowConvo && activeRoom ? 'mobile-in-convo' : 'mobile-in-list'}`}>
      <div className="glass-panel chat-rooms-pane">
        <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 8 }}>
          <strong style={{ fontSize: 15 }}>المحادثات ({rooms.length})</strong>
          {isAdmin && (
            <button type="button" className="btn-primary" style={{ padding: '7px 12px', fontSize: 12, minHeight: 36 }} onClick={openCreateGroupModal}>
              <MessageSquarePlus size={14} />
              <span>جروب جديد</span>
            </button>
          )}
        </div>

        <input
          type="text"
          className="apple-input"
          style={{ marginTop: 10 }}
          placeholder="بحث في المحادثات..."
          value={searchTerm}
          onChange={(e) => setSearchTerm(e.target.value)}
        />

        <div className="chat-rooms-scroll">
          {filteredRooms.length === 0 ? (
            <div style={{ textAlign: 'center', color: 'var(--text-muted)', fontSize: 12.5, padding: 24 }}>
              لا توجد محادثات متاحة حالياً
            </div>
          ) : (
            filteredRooms.map((room) => {
              const unread = getRoomUnread(room.id);
              const lastMsg = messages.filter((m) => m.room_id === room.id).slice(-1)[0];
              return (
                <button
                  key={room.id}
                  type="button"
                  className={`chat-room-item ${selectedRoomId === room.id ? 'active' : ''}`}
                  onClick={() => {
                    setSelectedRoomId(room.id);
                    setMobileShowConvo(true);
                  }}
                >
                  <div style={{ minWidth: 0, flex: 1 }}>
                    <div style={{ fontWeight: 700, fontSize: 13.5, whiteSpace: 'nowrap', overflow: 'hidden', textOverflow: 'ellipsis' }}>
                      {room.title}
                    </div>
                    <div style={{ fontSize: 11.5, color: 'var(--text-muted)', whiteSpace: 'nowrap', overflow: 'hidden', textOverflow: 'ellipsis' }}>
                      {lastMsg ? `${lastMsg.sender_name}: ${lastMsg.body}` : roomBadgeLabel(room.room_type)}
                    </div>
                  </div>
                  <div style={{ display: 'flex', flexDirection: 'column', alignItems: 'flex-end', gap: 4 }}>
                    <span className={`badge ${room.room_type === 'team_group' ? 'badge-blue' : room.room_type === 'client_admin' ? 'badge-green' : 'badge-gray'}`}>
                      {roomBadgeLabel(room.room_type)}
                    </span>
                    {unread > 0 && <span className="badge badge-red">{unread} جديد</span>}
                  </div>
                </button>
              );
            })
          )}
        </div>
      </div>

      <div className="glass-panel chat-convo-pane">
        {!activeRoom ? (
          <div style={{ margin: 'auto', textAlign: 'center', color: 'var(--text-muted)', padding: 30 }}>
            اختر محادثة لبدء المراسلة الفورية
          </div>
        ) : (
          <>
            <div className="chat-header">
              <div style={{ display: 'flex', alignItems: 'center', gap: 10, minWidth: 0 }}>
                <button
                  type="button"
                  className="btn-secondary"
                  style={{ padding: '6px 10px', minHeight: 36 }}
                  onClick={() => setMobileShowConvo(false)}
                  title="قائمة المحادثات"
                >
                  <ChevronRight size={16} />
                  <span>المحادثات</span>
                </button>
                <div style={{ minWidth: 0 }}>
                  <div style={{ fontWeight: 800, fontSize: 15, whiteSpace: 'nowrap', overflow: 'hidden', textOverflow: 'ellipsis' }}>{activeRoom.title}</div>
                  <div style={{ fontSize: 11, color: 'var(--text-muted)' }}>
                    تحديث لحظي • {roomBadgeLabel(activeRoom.room_type)}
                  </div>
                </div>
              </div>
              {isAdmin && activeRoom.room_type === 'team_group' && (
                <button type="button" className="btn-secondary" style={{ minHeight: 36 }} onClick={() => openEditGroupMembersModal(activeRoom)}>
                  <Users size={14} />
                  <span>الأعضاء</span>
                </button>
              )}
            </div>

            {activeMessages.some((m) => m.is_pinned) && (
              <div style={{ padding: '7px 12px', background: 'rgba(30,64,175,0.08)', borderBottom: '1px solid var(--border-subtle)', display: 'flex', gap: 8, alignItems: 'center', fontSize: 12, overflowX: 'auto' }}>
                <Pin size={13} color="var(--primary-blue)" />
                <strong>مثبت:</strong>
                {activeMessages.filter((m) => m.is_pinned).map((pm) => (
                  <span key={pm.id} className="badge badge-blue">{pm.body.slice(0, 50)}</span>
                ))}
              </div>
            )}

            <div className="chat-messages-scroll">
              {activeMessages.map((msg) => {
                const isMine = msg.sender_id === profile.id;
                const replied = msg.reply_to_id ? activeMessages.find((x) => x.id === msg.reply_to_id) : null;
                const mediaUrl = msg.attachment_url ? imageUrls[msg.attachment_url] : undefined;
                const isAudio = Boolean(msg.attachment_url && isAudioFileName(msg.attachment_name || msg.attachment_url));
                const isImg = Boolean(msg.attachment_url && isImageFileName(msg.attachment_name || msg.attachment_url));
                const roomMembers = memberships.filter((mm) => mm.room_id === msg.room_id);
                const readStatus = isMine ? getMessageReadStatus(msg.created_at, profile.id, roomMembers) : null;
                return (
                  <div key={msg.id} className={`msg-row ${isMine ? 'mine' : 'other'}`}>
                    <div style={{ fontSize: 11, color: 'var(--text-muted)', marginBottom: 3, display: 'flex', gap: 6, alignItems: 'center' }}>
                      <strong>{msg.sender_name}</strong>
                      <span>({msg.sender_role === 'admin' ? 'الإدارة' : msg.sender_role === 'client' ? 'العميل' : 'الفريق'})</span>
                      <button
                        type="button"
                        style={{ background: 'none', border: 'none', cursor: 'pointer', color: 'var(--text-muted)', padding: 0 }}
                        title="رد"
                        onClick={() => setReplyTarget(msg)}
                      >
                        <Reply size={12} />
                      </button>
                      <button
                        type="button"
                        style={{ background: 'none', border: 'none', cursor: 'pointer', color: msg.is_pinned ? 'var(--primary-blue)' : 'var(--text-muted)', padding: 0 }}
                        title={msg.is_pinned ? 'إلغاء التثبيت' : 'تثبيت أعلى الجروب'}
                        onClick={() => void togglePinMessage(msg)}
                      >
                        <Pin size={12} />
                      </button>
                    </div>
                    <div className="msg-bubble">
                      {replied && (
                        <div style={{ fontSize: 11, padding: '4px 8px', borderRadius: 8, marginBottom: 6, background: 'rgba(0,0,0,0.12)' }}>
                          رداً على {replied.sender_name}: {replied.body.slice(0, 60)}
                        </div>
                      )}
                      <div>{msg.body}</div>
                      {isImg && mediaUrl && (
                        <img
                          src={mediaUrl}
                          alt={msg.attachment_name ?? 'صورة مرفقة'}
                          className="chat-thumb-img"
                          onClick={() => setLightboxImageUrl(mediaUrl)}
                        />
                      )}
                      {isAudio && mediaUrl && (
                        <audio controls src={mediaUrl} style={{ width: '100%', maxWidth: 250, marginTop: 6, height: 36 }} />
                      )}
                      {msg.attachment_url && !mediaUrl && (
                        <button
                          type="button"
                          onClick={() => void handleDownloadAttachment(msg.attachment_url!)}
                          style={{
                            marginTop: 6,
                            display: 'inline-flex',
                            alignItems: 'center',
                            gap: 5,
                            padding: '6px 10px',
                            borderRadius: 10,
                            border: '1px solid rgba(255,255,255,0.4)',
                            background: isMine ? 'rgba(255,255,255,0.2)' : 'rgba(15,23,42,0.06)',
                            color: 'inherit',
                            cursor: 'pointer',
                            fontSize: 12,
                          }}
                        >
                          <Download size={12} />
                          <span>{msg.attachment_name ?? 'تنزيل المرفق'}</span>
                        </button>
                      )}
                    </div>
                    <div style={{ fontSize: 10.5, color: 'var(--text-muted)', marginTop: 3 }}>
                      {new Date(msg.created_at).toLocaleTimeString('en-US', { hour: '2-digit', minute: '2-digit' })}
                      {readStatus && <span> • {readStatus}</span>}
                    </div>
                  </div>
                );
              })}
              <div ref={bottomRef} />
            </div>

            <form noValidate className="chat-composer" onSubmit={handleSend}>
              {replyTarget && (
                <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', background: 'rgba(29,78,216,0.08)', padding: '6px 10px', borderRadius: 10, fontSize: 12 }}>
                  <span>رداً على <strong>{replyTarget.sender_name}</strong>: {replyTarget.body.slice(0, 70)}</span>
                  <button type="button" onClick={() => setReplyTarget(null)} style={{ background: 'none', border: 'none', cursor: 'pointer' }}><X size={14} /></button>
                </div>
              )}
              <div className="chat-composer-row">
                <input
                  ref={imageInputRef}
                  type="file"
                  accept="image/*"
                  hidden
                  onChange={(e) => void uploadAttachmentFile(e.target.files?.[0], imageInputRef.current)}
                />
                <input
                  ref={fileInputRef}
                  type="file"
                  hidden
                  onChange={(e) => void uploadAttachmentFile(e.target.files?.[0], fileInputRef.current)}
                />
                <button
                  type="button"
                  className="btn-secondary"
                  style={{ minHeight: 42, padding: '8px 10px' }}
                  title="إرسال صورة"
                  onClick={() => imageInputRef.current?.click()}
                  disabled={sending}
                >
                  <ImageIcon size={17} />
                </button>
                <button
                  type="button"
                  className="btn-secondary"
                  style={{ minHeight: 42, padding: '8px 10px' }}
                  title="إرفاق ملف"
                  onClick={() => fileInputRef.current?.click()}
                  disabled={sending}
                >
                  <Paperclip size={17} />
                </button>
                <button
                  type="button"
                  className={recordingVoice ? 'btn-primary' : 'btn-secondary'}
                  style={{ minHeight: 42, padding: '8px 10px' }}
                  title={recordingVoice ? 'إيقاف وإرسال الصوت' : 'تسجيل رسالة صوتية'}
                  onClick={() => void toggleVoiceRecording()}
                  disabled={sending}
                >
                  {recordingVoice ? <Square size={16} /> : <Mic size={17} />}
                </button>
                <input
                  type="text"
                  className="apple-input"
                  placeholder="اكتب رسالتك هنا..."
                  value={draft}
                  onChange={(e) => {
                    const val = e.target.value;
                    setDraft(val);
                    if (draftStorageKey) saveLocalDraft(draftStorageKey, val);
                  }}
                />
                <button type="submit" className="btn-primary" style={{ minHeight: 42 }} disabled={sending || !draft.trim()}>
                  <Send size={15} />
                  <span>إرسال</span>
                </button>
              </div>
            </form>
          </>
        )}
      </div>

      {lightboxImageUrl && (
        <div className="modal-backdrop" onClick={() => setLightboxImageUrl(null)}>
          <div className="modal-card" style={{ maxWidth: 680, padding: 14, textAlign: 'center' }} onClick={(e) => e.stopPropagation()}>
            <img src={lightboxImageUrl} alt="معاينة الصورة" style={{ maxWidth: '100%', maxHeight: '72dvh', borderRadius: 14, objectFit: 'contain' }} />
            <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end', marginTop: 12 }}>
              <a href={lightboxImageUrl} download className="btn-secondary" style={{ textDecoration: 'none' }}>تنزيل الصورة</a>
              <button type="button" className="btn-primary" onClick={() => setLightboxImageUrl(null)}>إغلاق</button>
            </div>
          </div>
        </div>
      )}

      {showGroupModal && isAdmin && (
        <div className="modal-backdrop" onClick={() => setShowGroupModal(false)}>
          <form noValidate className="modal-card" onSubmit={handleSaveGroup} onClick={(e) => e.stopPropagation()}>
            <h3 style={{ margin: '0 0 12px 0' }}>{editingRoom ? 'تعديل أعضاء المجموعة' : 'إنشاء جروب فريق جديد'}</h3>
            <div style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
              <div>
                <label style={{ fontSize: 12.5, fontWeight: 700 }}>اسم المجموعة</label>
                <input className="apple-input" placeholder="مثال: فريق تطوير Vivid Pulse" value={groupTitle} onChange={(e) => setGroupTitle(e.target.value)} />
              </div>

              {!editingRoom && (
                <div>
                  <label style={{ fontSize: 12.5, fontWeight: 700 }}>ربط بعقد (اختياري)</label>
                  <select className="apple-select" value={groupContractId} onChange={(e) => setGroupContractId(e.target.value)}>
                    <option value="">بدون ربط بعقد</option>
                    {contracts.map((c) => (
                      <option key={c.id} value={c.id}>{c.contract_number} — {c.title}</option>
                    ))}
                  </select>
                </div>
              )}

              <div>
                <label style={{ fontSize: 12.5, fontWeight: 700 }}>اختر أعضاء الفريق</label>
                <div style={{ display: 'flex', flexDirection: 'column', gap: 6, marginTop: 6, maxHeight: 190, overflowY: 'auto' }}>
                  {teamProfiles.length === 0 ? (
                    <span style={{ fontSize: 12, color: 'var(--text-muted)' }}>لا توجد حسابات بوابة مفعلة للفريق بعد.</span>
                  ) : (
                    teamProfiles.map((tp) => {
                      const checked = selectedMemberIds.includes(tp.id);
                      return (
                        <label key={tp.id} style={{ display: 'flex', alignItems: 'center', gap: 8, padding: '8px 10px', borderRadius: 10, background: 'rgba(15,23,42,0.03)', cursor: 'pointer' }}>
                          <input
                            type="checkbox"
                            checked={checked}
                            onChange={() =>
                              setSelectedMemberIds((prev) =>
                                checked ? prev.filter((x) => x !== tp.id) : [...prev, tp.id]
                              )
                            }
                          />
                          <span>{tp.full_name}</span>
                          <span className="font-mono dir-ltr" style={{ fontSize: 11, color: 'var(--text-muted)', marginRight: 'auto' }}>{tp.email}</span>
                        </label>
                      );
                    })
                  )}
                </div>
              </div>

              <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end', marginTop: 8 }}>
                <button type="button" className="btn-secondary" onClick={() => setShowGroupModal(false)}>إلغاء</button>
                <button type="submit" className="btn-primary">حفظ المجموعة</button>
              </div>
            </div>
          </form>
        </div>
      )}
    </div>
  );
}
