import { Fragment, useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  Archive, ArchiveRestore, ArrowLeft, Ban, Bot, Download, FileText, History, ImageIcon, Info, MapPin, Paperclip, Pencil, Phone, Pin, PinOff,
  Play, Reply, SendHorizontal, Upload, UserRound, Users, Video, X,
} from 'lucide-react';
import {
  fetchOlderWa, getWaGroupMembers, getWaMediaUrl, getWaMessages, markWaRead, sendWaFile, sendWaText, updateWaChat,
  WA_MAX_FILE_BYTES, type WaChat, type WaGroupMember, type WaMessage,
} from '@/api/whatsapp.api';
import { Spinner } from '@/components/ui/Spinner';
import { useToast } from '@/components/ui/Toast';
import { cn } from '@/lib/cn';
import { WA_CHATS_KEY } from './ChatList';
import { ChatInfoPanel } from './ChatInfoPanel';
import { openInWhatsApp, phoneCall } from './calls';
import { Avatar, Ticks, WA_SUMMARY_KEY, clock, dayLabel, displayName, fileSize, formatPhone, senderTone } from './shared';

const POLL_MS = 4_000;

/** Blob URLs per message, so scrolling a chat back and forth does not download a photo twice. */
const mediaCache = new Map<number, Promise<{ url: string; mime: string; fileName: string }>>();
function loadMedia(id: number) {
  let p = mediaCache.get(id);
  if (!p) {
    p = getWaMediaUrl(id);
    p.catch(() => mediaCache.delete(id));
    mediaCache.set(id, p);
  }
  return p;
}

/** At most this many files go in one send, like WhatsApp's own picker. */
const MAX_FILES = 10;

/** A file waiting in the composer, with a preview for photos. */
interface Pending { id: number; file: File; preview: string }
let pendingSeq = 0;

function mergeMessages(current: WaMessage[], incoming: WaMessage[]): WaMessage[] {
  const byId = new Map(current.map((m) => [m.id, m]));
  for (const m of incoming) byId.set(m.id, m);
  return [...byId.values()].sort((a, b) => (a.at === b.at ? a.id - b.id : a.at < b.at ? -1 : 1));
}

export function Conversation({
  chat: initialChat,
  canSend,
  onBack,
  onOpenChat,
}: {
  chat: WaChat;
  canSend: boolean;
  onBack?: () => void;
  /** Open another chat in the inbox (a group member's, from the info panel). */
  onOpenChat?: (chat: WaChat) => void;
}) {
  const qc = useQueryClient();
  const toast = useToast();
  const [chat, setChat] = useState<WaChat>(initialChat);
  const [messages, setMessages] = useState<WaMessage[]>([]);
  const [hasMore, setHasMore] = useState(false);
  const [loading, setLoading] = useState(true);
  const [loadingOlder, setLoadingOlder] = useState(false);
  const [error, setError] = useState('');
  const [text, setText] = useState('');
  const [replyTo, setReplyTo] = useState<WaMessage | null>(null);
  const [pending, setPending] = useState<Pending[]>([]);
  const [sendingNo, setSendingNo] = useState(0);
  const [dragging, setDragging] = useState(false);
  const dragDepth = useRef(0);
  const [askingPhone, setAskingPhone] = useState(false);
  const [renaming, setRenaming] = useState(false);
  const [newName, setNewName] = useState('');
  const [showInfo, setShowInfo] = useState(false);

  const scroller = useRef<HTMLDivElement>(null);
  const stickToBottom = useRef(true);
  const lastIncomingId = useRef(0);
  const fileInput = useRef<HTMLInputElement>(null);
  const textArea = useRef<HTMLTextAreaElement>(null);
  const chatId = initialChat.id;

  const refreshLists = useCallback(() => {
    void qc.invalidateQueries({ queryKey: [WA_CHATS_KEY] });
    void qc.invalidateQueries({ queryKey: WA_SUMMARY_KEY });
  }, [qc]);

  // Clear unread (and send blue ticks) whenever a new incoming message is on screen.
  const markReadIfNeeded = useCallback((list: WaMessage[]) => {
    const newest = [...list].reverse().find((m) => !m.fromMe);
    if (!newest || newest.id <= lastIncomingId.current) return;
    lastIncomingId.current = newest.id;
    if (document.hidden) { lastIncomingId.current = 0; return; }
    void markWaRead(chatId).then(refreshLists);
  }, [chatId, refreshLists]);

  // First page + live refresh. The newest page is re-read on a timer and merged by id, which
  // brings in new messages AND moves the ticks on ones already shown.
  useEffect(() => {
    let live = true;
    setChat(initialChat);
    setMessages([]);
    setLoading(true);
    setError('');
    setReplyTo(null);
    clearPending();
    stickToBottom.current = true;
    lastIncomingId.current = 0;

    const load = async (first: boolean) => {
      try {
        const page = await getWaMessages(chatId, { pageSize: 50 });
        if (!live) return;
        setChat(page.chat.id ? page.chat : initialChat);
        setMessages((cur) => mergeMessages(first ? [] : cur, page.items));
        if (first) setHasMore(page.hasMore);
        setError('');
        markReadIfNeeded(page.items);
      } catch (e) {
        if (live && first) setError((e as Error).message);
      } finally {
        if (live && first) setLoading(false);
      }
    };
    void load(true);
    const t = setInterval(() => { if (!document.hidden) void load(false); }, POLL_MS);
    const onVisible = () => { if (!document.hidden) void load(false); };
    document.addEventListener('visibilitychange', onVisible);
    return () => {
      live = false;
      clearInterval(t);
      document.removeEventListener('visibilitychange', onVisible);
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [chatId]);

  // Keep the view pinned to the newest message unless the reader has scrolled up.
  useLayoutEffect(() => {
    const el = scroller.current;
    if (el && stickToBottom.current) el.scrollTop = el.scrollHeight;
  }, [messages, loading]);

  const onScroll = () => {
    const el = scroller.current;
    if (!el) return;
    stickToBottom.current = el.scrollHeight - el.scrollTop - el.clientHeight < 80;
  };

  const loadOlder = async () => {
    const first = messages[0];
    if (!first || loadingOlder) return;
    const el = scroller.current;
    const prevHeight = el?.scrollHeight ?? 0;
    setLoadingOlder(true);
    try {
      const page = await getWaMessages(chatId, { beforeId: first.id, pageSize: 50 });
      stickToBottom.current = false;
      setMessages((cur) => mergeMessages(cur, page.items));
      setHasMore(page.hasMore);
      requestAnimationFrame(() => {
        if (el) el.scrollTop = el.scrollHeight - prevHeight;
      });
    } catch (e) {
      toast.error((e as Error).message);
    } finally {
      setLoadingOlder(false);
    }
  };

  // Older messages straight from the phone, when the panel has none older stored.
  const askPhoneForOlder = async () => {
    if (askingPhone) return;
    setAskingPhone(true);
    try {
      toast.success(await fetchOlderWa(chatId) || 'Asked the phone for older messages.');
      // They arrive as a history sync over the next few seconds.
      for (const ms of [3_000, 5_000, 8_000]) {
        await new Promise((r) => setTimeout(r, ms));
        const first = messages[0];
        const page = await getWaMessages(chatId, first ? { beforeId: first.id, pageSize: 50 } : { pageSize: 50 });
        if (page.items.length) {
          stickToBottom.current = false;
          setMessages((cur) => mergeMessages(cur, page.items));
          setHasMore(page.hasMore);
          break;
        }
      }
    } catch (e) {
      toast.error((e as Error).message);
    } finally {
      setAskingPhone(false);
    }
  };

  // ---------------------------------------------------------------- attachments

  function clearPending() {
    setPending((cur) => {
      cur.forEach((p) => p.preview && URL.revokeObjectURL(p.preview));
      return [];
    });
  }

  const removePending = (id: number) => setPending((cur) => {
    const gone = cur.find((p) => p.id === id);
    if (gone?.preview) URL.revokeObjectURL(gone.preview);
    return cur.filter((p) => p.id !== id);
  });

  /** Files from the picker, a drop, or a paste. Too-large ones are refused with a word, not silently. */
  const addFiles = useCallback((list: FileList | File[] | null | undefined) => {
    const files = Array.from(list ?? []).filter((f) => f.size > 0 || f.type);
    if (!files.length) return;
    const tooBig = files.filter((f) => f.size > WA_MAX_FILE_BYTES);
    if (tooBig.length) toast.error(`${tooBig.map((f) => f.name).join(', ')}: files up to ${WA_MAX_FILE_BYTES / 1024 / 1024} MB can be sent from the panel.`);
    const ok = files.filter((f) => f.size <= WA_MAX_FILE_BYTES);
    if (!ok.length) return;
    setPending((cur) => {
      const room = MAX_FILES - cur.length;
      if (ok.length > room) toast.error(`Up to ${MAX_FILES} files at a time.`);
      const added = ok.slice(0, Math.max(0, room)).map((file) => ({
        id: ++pendingSeq,
        file,
        preview: file.type.startsWith('image/') && file.type !== 'image/svg+xml' ? URL.createObjectURL(file) : '',
      }));
      return [...cur, ...added];
    });
    setReplyTo(null);
    textArea.current?.focus();
  }, [toast]);

  // Previews are blob URLs: free them when the chat closes.
  const pendingRef = useRef(pending);
  pendingRef.current = pending;
  useEffect(() => () => pendingRef.current.forEach((p) => p.preview && URL.revokeObjectURL(p.preview)), []);

  const onDragEnter = (e: React.DragEvent) => {
    if (!canSend || !e.dataTransfer.types.includes('Files')) return;
    e.preventDefault();
    dragDepth.current += 1;
    setDragging(true);
  };
  const onDragOver = (e: React.DragEvent) => {
    if (!canSend || !e.dataTransfer.types.includes('Files')) return;
    e.preventDefault();
    e.dataTransfer.dropEffect = 'copy';
  };
  const onDragLeave = () => {
    dragDepth.current = Math.max(0, dragDepth.current - 1);
    if (dragDepth.current === 0) setDragging(false);
  };
  const onDrop = (e: React.DragEvent) => {
    if (!canSend) return;
    e.preventDefault();
    dragDepth.current = 0;
    setDragging(false);
    addFiles(e.dataTransfer.files);
  };
  // A screenshot pasted with Ctrl+V goes in as a photo, as on WhatsApp Web.
  const onPaste = (e: React.ClipboardEvent) => {
    const files = Array.from(e.clipboardData.files ?? []);
    if (!files.length) return;
    e.preventDefault();
    addFiles(files.map((f, i) => (f.name && f.name !== 'image.png' ? f
      : new File([f], `photo-${new Date().toISOString().slice(0, 19).replace(/[-:T]/g, '')}${i ? `-${i}` : ''}.${(f.type.split('/')[1] || 'png').replace('jpeg', 'jpg')}`, { type: f.type }))));
  };

  const send = useMutation({
    mutationFn: async (): Promise<WaMessage[]> => {
      const caption = text.trim();
      if (!pending.length) return [await sendWaText(chatId, caption, replyTo?.waId ?? '')];
      // One message per file, in order; the typed text is the first one's caption.
      const sent: WaMessage[] = [];
      for (let i = 0; i < pending.length; i++) {
        setSendingNo(i + 1);
        try {
          sent.push(await sendWaFile(chatId, pending[i].file, i === 0 ? caption : ''));
        } catch (e) {
          if (sent.length) setMessages((cur) => mergeMessages(cur, sent));
          // Keep the ones that did not go, so a retry sends only those.
          const left = pending.slice(i);
          setPending(left);
          if (i > 0) setText('');
          throw new Error(`${pending[i].file.name}: ${(e as Error).message}`);
        }
      }
      return sent;
    },
    onSuccess: (msgs) => {
      stickToBottom.current = true;
      setMessages((cur) => mergeMessages(cur, msgs));
      setText('');
      setReplyTo(null);
      clearPending();
      refreshLists();
      requestAnimationFrame(() => textArea.current?.focus());
    },
    onError: (e: Error) => toast.error(e.message),
    onSettled: () => setSendingNo(0),
  });

  const patchChat = useMutation({
    mutationFn: (patch: { archived?: boolean; pinned?: boolean; name?: string }) => updateWaChat(chatId, patch),
    onSuccess: (_, patch) => {
      setChat((c) => ({
        ...c,
        archived: patch.archived ?? c.archived,
        pinned: patch.pinned ?? c.pinned,
        name: patch.name ?? c.name,
      }));
      setRenaming(false);
      refreshLists();
    },
    onError: (e: Error) => toast.error(e.message),
  });

  const canSubmit = canSend && !send.isPending && (pending.length > 0 || text.trim().length > 0);

  const onKeyDown = (e: React.KeyboardEvent<HTMLTextAreaElement>) => {
    if (e.key === 'Enter' && !e.shiftKey && !e.nativeEvent.isComposing) {
      e.preventDefault();
      if (canSubmit) send.mutate();
    }
  };

  const onPickFile = (e: React.ChangeEvent<HTMLInputElement>) => {
    const files = Array.from(e.target.files ?? []);
    e.target.value = '';
    addFiles(files);
  };

  // Auto-grow the composer up to ~6 lines.
  useEffect(() => {
    const el = textArea.current;
    if (!el) return;
    el.style.height = 'auto';
    el.style.height = `${Math.min(el.scrollHeight, 144)}px`;
  }, [text]);

  const name = displayName(chat);

  // Group header line, as WhatsApp shows it: "Asha, Ravi, +91 98116 38888, You".
  const members = useQuery({
    queryKey: ['wa-group-members', chatId],
    queryFn: () => getWaGroupMembers(chatId),
    enabled: chat.isGroup && canSend,
    staleTime: 5 * 60_000,
    retry: false,
  });
  const memberLine = members.data?.members.length ? members.data.members.map(memberLabel).join(', ') : '';

  return (
    <div
      className="relative flex h-full min-h-0 flex-col bg-[#efeae2]"
      onDragEnter={onDragEnter}
      onDragOver={onDragOver}
      onDragLeave={onDragLeave}
      onDrop={onDrop}
    >
      {dragging && (
        <div className="pointer-events-none absolute inset-2 z-20 flex flex-col items-center justify-center gap-2 rounded-2xl border-2 border-dashed border-emerald-500 bg-white/90 text-emerald-700">
          <Upload className="size-10" />
          <p className="text-base font-semibold">Drop files to send to {displayName(chat)}</p>
          <p className="text-xs text-slate-500">Photos, videos, PDFs, documents — up to {MAX_FILES} files, {WA_MAX_FILE_BYTES / 1024 / 1024} MB each</p>
        </div>
      )}
      {showInfo && (
        <div className="absolute inset-0 z-30 flex justify-end bg-slate-900/20" onClick={() => setShowInfo(false)}>
          <div className="h-full w-full max-w-sm border-l border-slate-200 shadow-xl" onClick={(e) => e.stopPropagation()}>
            <ChatInfoPanel
              chat={chat}
              canSend={canSend}
              onClose={() => setShowInfo(false)}
              onOpenChat={onOpenChat ? (c) => { void qc.invalidateQueries({ queryKey: [WA_CHATS_KEY] }); onOpenChat(c); } : undefined}
            />
          </div>
        </div>
      )}
      {/* ---------------------------------------------------------------- header */}
      <div className="flex items-center gap-3 border-b border-slate-200 bg-white px-3 py-2.5">
        {onBack && (
          <button type="button" onClick={onBack} className="rounded-full p-1.5 text-slate-600 hover:bg-slate-100" aria-label="Back to chats">
            <ArrowLeft className="size-5" />
          </button>
        )}
        <button type="button" onClick={() => setShowInfo(true)} className="shrink-0 rounded-full" title={chat.isGroup ? 'Group info' : 'Contact info'}>
          <Avatar seed={chat.jid} label={name} size="sm" group={chat.isGroup} />
        </button>
        <div
          className={cn('min-w-0 flex-1', !renaming && 'cursor-pointer')}
          onClick={renaming ? undefined : () => setShowInfo(true)}
          title={renaming ? undefined : chat.isGroup ? 'Click for group info and members' : 'Click for contact info'}
        >
          {renaming ? (
            <form
              className="flex items-center gap-1.5"
              onSubmit={(e) => { e.preventDefault(); patchChat.mutate({ name: newName.trim() }); }}
            >
              <input
                autoFocus
                value={newName}
                onChange={(e) => setNewName(e.target.value)}
                maxLength={200}
                className="h-8 min-w-0 flex-1 rounded-md border border-slate-300 px-2 text-sm"
                placeholder="Name for this contact"
              />
              <button type="submit" className="rounded-md bg-emerald-600 px-2.5 py-1 text-xs font-medium text-white">Save</button>
              <button type="button" onClick={() => setRenaming(false)} className="rounded p-1 text-slate-500 hover:bg-slate-100"><X className="size-4" /></button>
            </form>
          ) : (
            <>
              <p className="truncate font-semibold text-slate-900">{name}</p>
              <p className="flex items-center gap-1.5 truncate text-xs text-slate-500" title={memberLine || undefined}>
                {chat.isGroup
                  ? <span className="truncate">{memberLine || (members.isLoading ? 'Loading members…' : 'Group')}</span>
                  : chat.phone && <span>{formatPhone(chat.phone)}</span>}
                {chat.linkedUserId && (
                  <span className="inline-flex items-center gap-1 rounded bg-indigo-50 px-1.5 py-0.5 font-medium text-indigo-700">
                    <UserRound className="size-3" />
                    {chat.linkedUserType || 'User'} · {chat.linkedFirmName || chat.linkedUserName} · ID {chat.linkedUserId}
                  </span>
                )}
              </p>
            </>
          )}
        </div>
        {!renaming && (
          <div className="flex shrink-0 items-center">
            {!chat.isGroup && chat.phone && (
              <>
                <IconBtn title="Video call (opens the chat in WhatsApp)" onClick={() => openInWhatsApp(chat.phone)}><Video className="size-4" /></IconBtn>
                <IconBtn title="Call this number from the phone" onClick={() => phoneCall(chat.phone)}><Phone className="size-4" /></IconBtn>
              </>
            )}
            {chat.isGroup && (
              <IconBtn title="Group members" onClick={() => setShowInfo(true)}><Users className="size-4" /></IconBtn>
            )}
            <IconBtn title={chat.isGroup ? 'Group info' : 'Contact info'} onClick={() => setShowInfo(true)}><Info className="size-4" /></IconBtn>
            {/* A group's name is its WhatsApp subject - renamed on the phone, not here. */}
            {!chat.isGroup && (
              <IconBtn title="Rename contact" onClick={() => { setNewName(chat.name); setRenaming(true); }}><Pencil className="size-4" /></IconBtn>
            )}
            <IconBtn title={chat.pinned ? 'Unpin chat' : 'Pin chat'} onClick={() => patchChat.mutate({ pinned: !chat.pinned })}>
              {chat.pinned ? <PinOff className="size-4" /> : <Pin className="size-4" />}
            </IconBtn>
            <IconBtn title={chat.archived ? 'Unarchive chat' : 'Archive chat'} onClick={() => patchChat.mutate({ archived: !chat.archived })}>
              {chat.archived ? <ArchiveRestore className="size-4" /> : <Archive className="size-4" />}
            </IconBtn>
          </div>
        )}
      </div>

      {/* ---------------------------------------------------------------- messages */}
      <div
        ref={scroller}
        onScroll={onScroll}
        className="min-h-0 flex-1 overflow-y-auto px-3 py-3 sm:px-6"
        style={{ backgroundImage: 'radial-gradient(rgba(0,0,0,0.035) 1px, transparent 1px)', backgroundSize: '18px 18px' }}
      >
        {loading && <div className="flex h-full items-center justify-center"><Spinner className="size-6 text-emerald-600" /></div>}
        {error && <p className="mx-auto mt-8 max-w-sm rounded-lg bg-white p-3 text-center text-sm text-rose-600 shadow-sm">{error}</p>}
        {!loading && hasMore && (
          <div className="mb-3 flex justify-center">
            <button type="button" onClick={loadOlder} disabled={loadingOlder}
              className="rounded-full bg-white px-3 py-1 text-xs font-medium text-slate-600 shadow-sm hover:bg-slate-50">
              {loadingOlder ? 'Loading…' : 'Load earlier messages'}
            </button>
          </div>
        )}
        {!loading && !hasMore && messages.length > 0 && canSend && (
          <div className="mb-3 flex justify-center">
            <button type="button" onClick={askPhoneForOlder} disabled={askingPhone}
              title="Ask the phone for messages older than these"
              className="inline-flex items-center gap-1.5 rounded-full bg-white/80 px-3 py-1 text-xs font-medium text-slate-600 shadow-sm hover:bg-white">
              {askingPhone ? <Spinner className="size-3.5" /> : <History className="size-3.5" />}
              {askingPhone ? 'Getting older messages from the phone…' : 'Load older messages from the phone'}
            </button>
          </div>
        )}
        {!loading && !error && messages.length === 0 && (
          <p className="mx-auto mt-10 w-fit rounded-lg bg-[#fff5c4] px-3 py-2 text-center text-xs text-slate-700 shadow-sm">
            No messages yet. Say hello — the message goes from the linked business number.
          </p>
        )}
        {messages.map((m, i) => {
          const prev = messages[i - 1];
          const newDay = !prev || dayLabel(prev.at) !== dayLabel(m.at);
          // In a group, a new person writing starts a new block (and shows their name).
          const grouped = !newDay && prev && prev.fromMe === m.fromMe
            && (m.fromMe || !chat.isGroup || senderKey(prev) === senderKey(m));
          return (
            <Fragment key={m.id}>
              {newDay && (
                <div className="my-3 flex justify-center">
                  <span className="rounded-lg bg-white/90 px-3 py-1 text-[11px] font-medium uppercase tracking-wide text-slate-500 shadow-sm">
                    {dayLabel(m.at)}
                  </span>
                </div>
              )}
              {m.type === 'call' ? (
                <div className="my-1.5 flex justify-center">
                  <span className={cn('inline-flex items-center gap-1.5 rounded-lg px-3 py-1.5 text-xs font-medium shadow-sm',
                    m.body.includes('Missed') ? 'bg-rose-50 text-rose-700' : 'bg-white/95 text-slate-700')}>
                    {m.body.includes('video') ? <Video className="size-3.5" /> : <Phone className="size-3.5" />}
                    {m.body.replace(/^\S+\s/, '')}
                    {chat.isGroup && m.senderName ? ` · ${m.senderName}` : ''}
                    <span className="font-normal text-slate-400">{clock(new Date(m.at))}</span>
                  </span>
                </div>
              ) : (
              <Bubble message={m} grouped={Boolean(grouped)} showSender={chat.isGroup && !m.fromMe && !grouped} onReply={canSend ? () => { setReplyTo(m); clearPending(); textArea.current?.focus(); } : undefined} />
              )}
            </Fragment>
          );
        })}
      </div>

      {/* ---------------------------------------------------------------- composer */}
      {canSend ? (
        <div className="border-t border-slate-200 bg-[#f0f2f5] px-3 py-2.5">
          {replyTo && (
            <div className="mb-2 flex items-start gap-2 rounded-lg border-l-4 border-emerald-500 bg-white px-3 py-2 text-sm">
              <div className="min-w-0 flex-1">
                <p className="text-xs font-semibold text-emerald-700">{replyTo.fromMe ? 'You' : chat.isGroup ? (replyTo.senderName || 'Member') : name}</p>
                <p className="truncate text-slate-600">{replyTo.body || labelFor(replyTo)}</p>
              </div>
              <button type="button" onClick={() => setReplyTo(null)} className="rounded p-0.5 text-slate-400 hover:text-slate-600" aria-label="Cancel reply"><X className="size-4" /></button>
            </div>
          )}
          {pending.length > 0 && (
            <div className="mb-2 rounded-lg bg-white p-2">
              <div className="flex gap-2 overflow-x-auto pb-1">
                {pending.map((p, i) => (
                  <div key={p.id} className={cn('relative shrink-0', send.isPending && i < sendingNo - 1 && 'opacity-40')}>
                    {p.preview ? (
                      <img src={p.preview} alt={p.file.name} className="size-20 rounded-md object-cover" />
                    ) : (
                      <div className="flex size-20 flex-col items-center justify-center gap-1 rounded-md bg-slate-100 px-1 text-center">
                        {p.file.type.startsWith('video/') ? <Play className="size-5 text-emerald-600" /> : <FileText className="size-5 text-emerald-600" />}
                        <span className="line-clamp-2 break-all text-[10px] leading-tight text-slate-600">{p.file.name}</span>
                      </div>
                    )}
                    <span className="absolute bottom-0.5 left-0.5 rounded bg-black/55 px-1 text-[10px] text-white">{fileSize(p.file.size)}</span>
                    {!send.isPending && (
                      <button type="button" onClick={() => removePending(p.id)} aria-label={`Remove ${p.file.name}`}
                        className="absolute -right-1.5 -top-1.5 rounded-full bg-slate-700 p-0.5 text-white shadow hover:bg-rose-600">
                        <X className="size-3" />
                      </button>
                    )}
                  </div>
                ))}
                {pending.length < MAX_FILES && !send.isPending && (
                  <button type="button" onClick={() => fileInput.current?.click()} title="Add more files"
                    className="flex size-20 shrink-0 items-center justify-center rounded-md border-2 border-dashed border-slate-300 text-2xl text-slate-400 hover:border-emerald-500 hover:text-emerald-600">
                    +
                  </button>
                )}
              </div>
              <p className="mt-1 text-xs text-slate-500">
                {send.isPending
                  ? `Sending ${sendingNo} of ${pending.length}…`
                  : `${pending.length} file${pending.length > 1 ? 's' : ''} · the text below goes as the caption${pending.length > 1 ? ' of the first' : ''}`}
              </p>
            </div>
          )}
          <div className="flex items-end gap-2">
            <button type="button" title="Attach photos or documents (or drag them here, or paste)" onClick={() => fileInput.current?.click()}
              className="flex size-10 shrink-0 items-center justify-center rounded-full text-slate-500 hover:bg-slate-200">
              <Paperclip className="size-5" />
            </button>
            <input ref={fileInput} type="file" multiple className="hidden" onChange={onPickFile}
              accept="image/*,video/*,audio/*,application/pdf,.doc,.docx,.xls,.xlsx,.ppt,.pptx,.csv,.txt,.zip,.rar" />
            <textarea
              ref={textArea}
              rows={1}
              value={text}
              onChange={(e) => setText(e.target.value)}
              onKeyDown={onKeyDown}
              onPaste={onPaste}
              maxLength={4096}
              placeholder={pending.length ? 'Add a caption (optional)' : 'Type a message'}
              className="max-h-36 min-h-10 flex-1 resize-none rounded-xl border-0 bg-white px-3.5 py-2.5 text-[15px] leading-5 text-slate-800 shadow-sm placeholder:text-slate-400 focus:ring-2 focus:ring-emerald-500/40"
            />
            <button
              type="button"
              disabled={!canSubmit}
              onClick={() => send.mutate()}
              className="flex size-10 shrink-0 items-center justify-center rounded-full bg-emerald-600 text-white shadow-sm transition-colors hover:bg-emerald-700 disabled:bg-slate-300"
              aria-label="Send"
            >
              {send.isPending ? <Spinner className="size-4 text-white" /> : <SendHorizontal className="size-5" />}
            </button>
          </div>
          <p className="mt-1 hidden text-[11px] text-slate-400 sm:block">Enter to send · Shift + Enter for a new line · drag files here or paste a screenshot to send it</p>
        </div>
      ) : (
        <div className="border-t border-slate-200 bg-amber-50 px-4 py-3 text-center text-sm text-amber-800">
          WhatsApp is not connected right now, so replies cannot be sent. Saved messages are still readable.
        </div>
      )}
    </div>
  );
}

function IconBtn({ title, onClick, children }: { title: string; onClick: () => void; children: React.ReactNode }) {
  return (
    <button type="button" title={title} aria-label={title} onClick={onClick}
      className="rounded-full p-2 text-slate-500 hover:bg-slate-100 hover:text-slate-700">
      {children}
    </button>
  );
}

function labelFor(m: WaMessage): string {
  switch (m.type) {
    case 'image': return 'Photo';
    case 'video': return 'Video';
    case 'audio': return 'Voice message';
    case 'document': return m.fileName || 'Document';
    case 'sticker': return 'Sticker';
    case 'location': return 'Location';
    case 'contact': return 'Contact';
    default: return '';
  }
}

function senderKey(m: WaMessage): string {
  return m.senderPhone || m.senderName;
}

/** A member in the group header: their saved name, else their number; yourself as "You". */
function memberLabel(p: WaGroupMember): string {
  if (p.me) return 'You';
  if (p.saved && p.name) return p.name;
  return formatPhone(p.phone) || p.name || 'Member';
}

/**
 * Who wrote a group message, as WhatsApp shows it: a saved contact by their saved name alone;
 * anyone else as "~ the name they chose" next to their number.
 */
function SenderLine({ message: m }: { message: WaMessage }) {
  const phone = formatPhone(m.senderPhone);
  const own = m.senderName && m.senderName !== `+${m.senderPhone}` && m.senderName !== phone ? m.senderName : '';
  const tone = senderTone(senderKey(m));
  if (m.senderSaved && own) {
    return <p className={cn('mb-0.5 truncate text-[12.5px] font-semibold', tone)}>{own}</p>;
  }
  return (
    <p className="mb-0.5 flex min-w-0 items-baseline justify-between gap-3 text-[12.5px]">
      <span className={cn('truncate font-semibold', tone)}>{own ? `~ ${own}` : phone || 'Member'}</span>
      {own && phone && <span className="shrink-0 text-[11px] text-slate-500">{phone}</span>}
    </p>
  );
}

function Bubble({ message: m, grouped, showSender, onReply }: { message: WaMessage; grouped: boolean; showSender?: boolean; onReply?: () => void }) {
  const time = clock(new Date(m.at));
  return (
    <div className={cn('group flex', m.fromMe ? 'justify-end' : 'justify-start', grouped ? 'mt-0.5' : 'mt-2')}>
      {m.fromMe && onReply && <ReplyBtn onClick={onReply} />}
      <div
        className={cn(
          'relative max-w-[85%] rounded-lg px-2.5 pb-1.5 pt-1.5 text-[14.5px] leading-snug text-slate-900 shadow-sm sm:max-w-[70%]',
          m.fromMe ? 'bg-[#d9fdd3]' : 'bg-white',
          !grouped && (m.fromMe ? 'rounded-tr-none' : 'rounded-tl-none'),
        )}
      >
        {showSender && <SenderLine message={m} />}
        {m.quotedText && (
          <div className={cn('mb-1 rounded-md border-l-4 px-2 py-1 text-xs', m.fromMe ? 'border-emerald-600 bg-emerald-900/5' : 'border-sky-500 bg-slate-100')}>
            <p className="font-semibold text-emerald-700">{m.quotedFromMe ? 'You' : m.quotedSender || 'Them'}</p>
            <p className="line-clamp-2 text-slate-600">{m.quotedText}</p>
          </div>
        )}

        {m.revoked ? (
          <p className="flex items-center gap-1.5 italic text-slate-500"><Ban className="size-3.5" /> This message was deleted</p>
        ) : (
          <>
            <MediaBlock message={m} />
            {m.type === 'location' ? (
              <LocationBody body={m.body} />
            ) : (
              m.body && <p className="whitespace-pre-wrap break-words">{linkify(m.body)}</p>
            )}
          </>
        )}

        <div className="mt-0.5 flex items-center justify-end gap-1 text-[11px] text-slate-500">
          {m.source === 'system' && (
            <span className="mr-1 inline-flex items-center gap-0.5 rounded bg-emerald-900/10 px-1 text-emerald-800" title="Sent automatically by the system (OTP, receipt, alert)">
              <Bot className="size-3" /> System
            </span>
          )}
          {m.sentBy && <span className="mr-1 truncate">· {m.sentBy}</span>}
          {m.edited && <span>edited</span>}
          <span>{time}</span>
          {m.fromMe && !m.revoked && <Ticks status={m.status} />}
        </div>
      </div>
      {!m.fromMe && onReply && <ReplyBtn onClick={onReply} />}
    </div>
  );
}

function ReplyBtn({ onClick }: { onClick: () => void }) {
  return (
    <button type="button" onClick={onClick} title="Reply" aria-label="Reply"
      className="mx-1 self-center rounded-full p-1.5 text-slate-500 opacity-0 transition-opacity hover:bg-white/70 group-hover:opacity-100">
      <Reply className="size-4" />
    </button>
  );
}

function LocationBody({ body }: { body: string }) {
  const url = body.match(/https?:\/\/\S+/)?.[0];
  const label = body.replace(url ?? '', '').trim();
  return (
    <a href={url} target="_blank" rel="noreferrer" className="flex items-start gap-2 rounded-md bg-slate-100/80 p-2 hover:bg-slate-100">
      <MapPin className="mt-0.5 size-5 shrink-0 text-rose-500" />
      <span className="text-sm">
        <span className="block font-medium">{label || 'Shared location'}</span>
        <span className="text-xs text-sky-700">Open in Maps</span>
      </span>
    </a>
  );
}

/** Turn bare links into clickable ones; everything else stays text (never HTML). */
function linkify(text: string) {
  const parts = text.split(/(https?:\/\/[^\s]+)/g);
  return parts.map((p, i) =>
    /^https?:\/\//.test(p)
      ? <a key={i} href={p} target="_blank" rel="noreferrer noopener" className="break-all text-sky-700 underline">{p}</a>
      : <Fragment key={i}>{p}</Fragment>,
  );
}

function MediaBlock({ message: m }: { message: WaMessage }) {
  const [media, setMedia] = useState<{ url: string; mime: string; fileName: string } | null>(null);
  const [state, setState] = useState<'idle' | 'loading' | 'error'>('idle');
  const isVisual = m.type === 'image' || m.type === 'sticker';

  const load = useCallback(async () => {
    setState('loading');
    try {
      setMedia(await loadMedia(m.id));
      setState('idle');
    } catch {
      setState('error');
    }
  }, [m.id]);

  // Photos load by themselves, as on the phone; video/audio/documents wait for a click.
  useEffect(() => {
    if (m.hasMedia && isVisual) void load();
  }, [m.hasMedia, isVisual, load]);

  if (!['image', 'video', 'audio', 'document', 'sticker'].includes(m.type)) return null;

  if (!m.hasMedia) {
    return (
      <div className="mb-1 flex items-center gap-2 rounded-md bg-slate-100 px-2.5 py-2 text-xs text-slate-500">
        {m.type === 'document' ? <FileText className="size-4" /> : <ImageIcon className="size-4" />}
        <span>{labelFor(m)} (not available here — open it on the phone)</span>
      </div>
    );
  }

  if (isVisual) {
    if (state === 'error') return <p className="mb-1 text-xs text-rose-600">Could not load this photo.</p>;
    if (!media) return <div className="mb-1 flex h-48 w-64 max-w-full items-center justify-center rounded-md bg-slate-100"><Spinner className="size-5 text-slate-400" /></div>;
    return (
      <a href={media.url} target="_blank" rel="noreferrer" className="mb-1 block">
        <img src={media.url} alt={m.body || 'Photo'} className={cn('rounded-md object-cover', m.type === 'sticker' ? 'size-32 bg-transparent' : 'max-h-80 w-auto max-w-full')} />
      </a>
    );
  }

  if (m.type === 'audio' && media) {
    return <audio controls src={media.url} className="mb-1 h-10 w-64 max-w-full" />;
  }
  if (m.type === 'video' && media) {
    return <video controls src={media.url} className="mb-1 max-h-80 max-w-full rounded-md" />;
  }

  // Document, or audio/video not loaded yet.
  const isDoc = m.type === 'document';
  return (
    <div className="mb-1 flex min-w-56 items-center gap-2.5 rounded-md bg-slate-900/5 p-2">
      <span className="flex size-9 shrink-0 items-center justify-center rounded bg-white text-emerald-600">
        {isDoc ? <FileText className="size-5" /> : <Play className="size-5" />}
      </span>
      <div className="min-w-0 flex-1">
        <p className="truncate text-sm font-medium">{m.fileName || labelFor(m)}</p>
        <p className="text-[11px] text-slate-500">{[m.mime.split(';')[0], fileSize(m.size)].filter(Boolean).join(' · ')}</p>
      </div>
      {isDoc ? (
        <button
          type="button"
          title="Download"
          disabled={state === 'loading'}
          onClick={async () => {
            const got = media ?? (await loadMedia(m.id).catch(() => null));
            if (!got) { setState('error'); return; }
            setMedia(got);
            const a = document.createElement('a');
            a.href = got.url;
            a.download = got.fileName || m.fileName || 'file';
            a.click();
          }}
          className="rounded-full p-1.5 text-slate-600 hover:bg-white"
        >
          {state === 'loading' ? <Spinner className="size-4" /> : <Download className="size-4" />}
        </button>
      ) : (
        <button type="button" title="Play" onClick={load} className="rounded-full p-1.5 text-slate-600 hover:bg-white">
          {state === 'loading' ? <Spinner className="size-4" /> : <Play className="size-4" />}
        </button>
      )}
      {state === 'error' && <span className="text-[11px] text-rose-600">Unavailable</span>}
    </div>
  );
}
