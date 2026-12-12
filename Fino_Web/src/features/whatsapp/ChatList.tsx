import { useEffect, useRef, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Archive, MessageSquarePlus, Phone, Pin, RefreshCw, Search, UserRound, X } from 'lucide-react';
import { getWaChats, getWaContacts, startWaChat, syncWa, type WaChat } from '@/api/whatsapp.api';
import { Skeleton } from '@/components/ui/Skeleton';
import { Spinner } from '@/components/ui/Spinner';
import { useToast } from '@/components/ui/Toast';
import { cn } from '@/lib/cn';
import { Avatar, Ticks, countLabel, displayName, formatPhone, listTime } from './shared';

type Filter = 'all' | 'unread' | 'archived';

export const WA_CHATS_KEY = 'wa-chats';

const PAGE = 60;

function useDebounced<T>(value: T, ms: number): T {
  const [v, setV] = useState(value);
  useEffect(() => {
    const t = setTimeout(() => setV(value), ms);
    return () => clearTimeout(t);
  }, [value, ms]);
  return v;
}

export function ChatList({
  selectedId,
  onSelect,
  canSend,
}: {
  selectedId: number | null;
  onSelect: (chat: WaChat) => void;
  canSend: boolean;
}) {
  const qc = useQueryClient();
  const toast = useToast();
  const [filter, setFilter] = useState<Filter>('all');
  const [search, setSearch] = useState('');
  const [composing, setComposing] = useState(false);
  // The list grows as the admin scrolls: every chat and group of the phone is in it.
  const [limit, setLimit] = useState(PAGE);
  const q = useDebounced(search.trim(), 300);

  useEffect(() => { setLimit(PAGE); }, [filter, q]);

  const { data, isLoading, isFetching, error } = useQuery({
    queryKey: [WA_CHATS_KEY, filter, q, limit],
    queryFn: () => getWaChats({ filter, search: q, pageSize: limit }),
    refetchInterval: 6_000,
    placeholderData: (prev) => prev,
  });

  const sync = useMutation({
    mutationFn: syncWa,
    onSuccess: (msg) => {
      toast.success(msg || 'Sync started.');
      // Names and new groups land over the next few seconds.
      [1_500, 5_000, 12_000].forEach((ms) => setTimeout(() => void qc.invalidateQueries({ queryKey: [WA_CHATS_KEY] }), ms));
    },
    onError: (e: Error) => toast.error(e.message),
  });

  const open = (chat: WaChat) => {
    setComposing(false);
    setFilter('all');
    void qc.invalidateQueries({ queryKey: [WA_CHATS_KEY] });
    onSelect(chat);
  };

  const onScroll = (e: React.UIEvent<HTMLDivElement>) => {
    const el = e.currentTarget;
    const more = data && data.items.length < data.total;
    if (more && !isFetching && el.scrollHeight - el.scrollTop - el.clientHeight < 240) setLimit((l) => l + PAGE);
  };

  const tabs: { key: Filter; label: string; count?: number }[] = [
    { key: 'all', label: 'All' },
    { key: 'unread', label: 'Unread', count: data?.unreadChats },
    { key: 'archived', label: 'Archived', count: data?.archivedCount },
  ];

  return (
    <div className="flex h-full min-h-0 flex-col">
      <div className="space-y-2.5 border-b border-slate-200 p-3">
        <div className="flex items-center gap-1.5">
          <div className="relative flex-1">
            <Search className="pointer-events-none absolute left-3 top-1/2 size-4 -translate-y-1/2 text-slate-400" />
            <input
              value={search}
              onChange={(e) => setSearch(e.target.value)}
              placeholder="Search name, number or group"
              className="h-9 w-full rounded-lg border-0 bg-slate-100 pl-9 pr-8 text-sm text-slate-800 placeholder:text-slate-400 focus:bg-white focus:ring-2 focus:ring-emerald-500/40"
            />
            {search && (
              <button type="button" onClick={() => setSearch('')} className="absolute right-2 top-1/2 -translate-y-1/2 rounded p-0.5 text-slate-400 hover:text-slate-600" aria-label="Clear search">
                <X className="size-4" />
              </button>
            )}
          </div>
          <button
            type="button"
            title="Sync with the phone: every group, and contact names"
            aria-label="Sync with the phone"
            disabled={!canSend || sync.isPending}
            onClick={() => sync.mutate()}
            className="flex size-9 items-center justify-center rounded-lg text-slate-600 hover:bg-slate-100 disabled:opacity-40"
          >
            <RefreshCw className={cn('size-[18px]', sync.isPending && 'animate-spin')} />
          </button>
          <button
            type="button"
            title="New chat"
            aria-label="New chat"
            disabled={!canSend}
            onClick={() => setComposing((v) => !v)}
            className={cn('flex size-9 items-center justify-center rounded-lg text-slate-600 hover:bg-slate-100 disabled:opacity-40',
              composing && 'bg-emerald-50 text-emerald-700')}
          >
            <MessageSquarePlus className="size-5" />
          </button>
        </div>

        {composing && <NewChatPicker onOpen={open} onClose={() => setComposing(false)} />}

        <div className="flex gap-1.5">
          {tabs.map((t) => (
            <button
              key={t.key}
              type="button"
              onClick={() => setFilter(t.key)}
              className={cn(
                'rounded-full px-3 py-1 text-xs font-medium transition-colors',
                filter === t.key ? 'bg-emerald-100 text-emerald-800' : 'bg-slate-100 text-slate-600 hover:bg-slate-200',
              )}
            >
              {t.label}{t.count ? ` · ${t.count}` : ''}
            </button>
          ))}
        </div>
      </div>

      <div className="min-h-0 flex-1 overflow-y-auto" onScroll={onScroll}>
        {isLoading && (
          <div className="space-y-1 p-3">
            {Array.from({ length: 6 }).map((_, i) => <Skeleton key={i} className="h-14 w-full" />)}
          </div>
        )}
        {error && <p className="p-4 text-sm text-rose-600">{(error as Error).message}</p>}
        {data && data.items.length === 0 && (
          <div className="px-6 py-12 text-center text-sm text-slate-500">
            {q ? 'No chat matches that search.'
              : filter === 'unread' ? 'Nothing unread. All caught up.'
              : filter === 'archived' ? 'No archived chats.'
              : 'No chats yet. Press the sync button to bring in every group, or wait for a new message.'}
          </div>
        )}
        {data?.items.map((c) => (
          <ChatRow key={c.id} chat={c} active={c.id === selectedId} onClick={() => onSelect(c)} />
        ))}
        {data && data.items.length < data.total && (
          <div className="flex justify-center p-3">
            <button type="button" onClick={() => setLimit((l) => l + PAGE)} disabled={isFetching}
              className="rounded-full bg-slate-100 px-3 py-1 text-xs font-medium text-slate-600 hover:bg-slate-200">
              {isFetching ? 'Loading…' : `Show more (${data.total - data.items.length} more)`}
            </button>
          </div>
        )}
      </div>
    </div>
  );
}

/**
 * Start a chat by name or number: the phone's saved contacts and the system's own users
 * (retailers, distributors...) are searched together, like WhatsApp's "New chat" screen.
 */
function NewChatPicker({ onOpen, onClose }: { onOpen: (chat: WaChat) => void; onClose: () => void }) {
  const toast = useToast();
  const [term, setTerm] = useState('');
  const t = useDebounced(term.trim(), 250);
  const input = useRef<HTMLInputElement>(null);
  useEffect(() => { input.current?.focus(); }, []);

  const contacts = useQuery({
    queryKey: ['wa-contacts', t],
    queryFn: () => getWaContacts(t),
    staleTime: 30_000,
    placeholderData: (prev) => prev,
  });

  const start = useMutation({
    mutationFn: (phone: string) => startWaChat(phone),
    onSuccess: onOpen,
    onError: (e: Error) => toast.error(e.message),
  });

  const digits = term.replace(/\D/g, '');
  const typedNumber = digits.length >= 10 && !/[a-z]/i.test(term);

  return (
    <div className="rounded-lg border border-slate-200 bg-white shadow-sm">
      <form
        className="flex items-center gap-2 border-b border-slate-100 p-2"
        onSubmit={(e) => { e.preventDefault(); if (typedNumber) start.mutate(digits); }}
      >
        <input
          ref={input}
          value={term}
          onChange={(e) => setTerm(e.target.value)}
          placeholder="Name, firm or mobile number"
          className="h-8 min-w-0 flex-1 rounded-md border border-slate-300 px-2.5 text-sm focus:border-emerald-500 focus:ring-2 focus:ring-emerald-500/30"
        />
        <button type="button" onClick={onClose} className="rounded p-1 text-slate-400 hover:text-slate-600" aria-label="Close"><X className="size-4" /></button>
      </form>
      <div className="max-h-64 overflow-y-auto py-1">
        {typedNumber && (
          <PickRow
            icon={<Phone className="size-4" />}
            title={`Message ${formatPhone(digits.length === 10 ? `91${digits}` : digits)}`}
            sub="Start a chat with this number"
            busy={start.isPending && start.variables === digits}
            onClick={() => start.mutate(digits)}
          />
        )}
        {contacts.isLoading && <div className="flex justify-center p-3"><Spinner className="size-4 text-slate-400" /></div>}
        {contacts.data?.map((c) => (
          <PickRow
            key={`${c.source}-${c.jid}-${c.userId ?? ''}`}
            icon={c.source === 'user' ? <UserRound className="size-4" /> : undefined}
            seed={c.jid}
            title={c.name || formatPhone(c.phone)}
            sub={[
              formatPhone(c.phone),
              c.source === 'user' ? [c.userType, c.firmName].filter(Boolean).join(' · ') || 'System user' : c.saved ? '' : '~ not saved',
              c.chatId ? 'open chat' : '',
            ].filter(Boolean).join(' · ')}
            busy={start.isPending && start.variables === c.phone}
            onClick={() => start.mutate(c.phone)}
          />
        ))}
        {contacts.data && contacts.data.length === 0 && !typedNumber && (
          <p className="px-3 py-3 text-center text-xs text-slate-500">
            {t ? 'Nobody by that name. Type the full mobile number to message it.' : 'No contacts yet — press the sync button to read them from the phone.'}
          </p>
        )}
      </div>
    </div>
  );
}

function PickRow({ icon, seed, title, sub, busy, onClick }: {
  icon?: React.ReactNode; seed?: string; title: string; sub: string; busy: boolean; onClick: () => void;
}) {
  return (
    <button type="button" onClick={onClick} disabled={busy}
      className="flex w-full items-center gap-2.5 px-2.5 py-1.5 text-left hover:bg-slate-50 disabled:opacity-60">
      {icon
        ? <span className="flex size-8 shrink-0 items-center justify-center rounded-full bg-emerald-50 text-emerald-700">{icon}</span>
        : <Avatar seed={seed ?? title} label={title} size="sm" />}
      <span className="min-w-0 flex-1">
        <span className="block truncate text-sm font-medium text-slate-800">{title}</span>
        {sub && <span className="block truncate text-[11px] text-slate-500">{sub}</span>}
      </span>
      {busy && <Spinner className="size-4 text-emerald-600" />}
    </button>
  );
}

function ChatRow({ chat, active, onClick }: { chat: WaChat; active: boolean; onClick: () => void }) {
  const name = displayName(chat);
  const unread = chat.unread > 0;
  // A person's number under their name, as WhatsApp shows unsaved numbers.
  const fallback = chat.isGroup ? 'Group' : chat.phone && chat.name ? formatPhone(chat.phone) : '';
  return (
    <button
      type="button"
      onClick={onClick}
      className={cn(
        'flex w-full items-center gap-3 border-b border-slate-100 px-3 py-2.5 text-left transition-colors',
        active ? 'bg-emerald-50' : 'hover:bg-slate-50',
      )}
    >
      <Avatar seed={chat.jid} label={name} group={chat.isGroup} />
      <div className="min-w-0 flex-1">
        <div className="flex items-baseline gap-2">
          <p className={cn('min-w-0 flex-1 truncate text-[15px] text-slate-900', unread && 'font-semibold')}>{name}</p>
          <span className={cn('shrink-0 text-xs', unread ? 'font-medium text-emerald-600' : 'text-slate-400')}>
            {listTime(chat.lastAt)}
          </span>
        </div>
        <div className="mt-0.5 flex items-center gap-1.5">
          {chat.lastFromMe && chat.lastText && <Ticks status={chat.lastStatus} className="shrink-0" />}
          <p className={cn('min-w-0 flex-1 truncate text-sm', unread ? 'text-slate-800' : 'text-slate-500')}>
            {chat.lastText || fallback}
          </p>
          {chat.pinned && <Pin className="size-3.5 shrink-0 text-slate-400" />}
          {chat.archived && <Archive className="size-3.5 shrink-0 text-slate-400" />}
          {unread && (
            <span className="flex h-5 min-w-5 shrink-0 items-center justify-center rounded-full bg-emerald-500 px-1.5 text-[11px] font-semibold text-white">
              {countLabel(chat.unread)}
            </span>
          )}
        </div>
        {chat.linkedUserId && (
          <p className="mt-1 truncate text-[11px] text-slate-500">
            <span className="rounded bg-indigo-50 px-1.5 py-0.5 font-medium text-indigo-700">{chat.linkedUserType || 'User'}</span>{' '}
            {chat.linkedFirmName || chat.linkedUserName}
          </p>
        )}
      </div>
    </button>
  );
}
