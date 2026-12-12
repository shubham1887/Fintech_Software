import { useMemo, useState } from 'react';
import { useMutation, useQuery } from '@tanstack/react-query';
import { MessageCircle, Phone, Search, ShieldCheck, UserRound, Video, X } from 'lucide-react';
import { getWaGroupMembers, startWaChat, type WaChat, type WaGroupMember } from '@/api/whatsapp.api';
import { Spinner } from '@/components/ui/Spinner';
import { useToast } from '@/components/ui/Toast';
import { cn } from '@/lib/cn';
import { openInWhatsApp, phoneCall } from './calls';
import { Avatar, WhatsAppGlyph, displayName, formatPhone } from './shared';

/**
 * Contact / group info, opened by clicking the chat header - as on WhatsApp.
 *
 * A group shows its description and every member; each member can be messaged here (their chat
 * opens in the panel), rung on the phone, or opened in WhatsApp for a voice or video call.
 */
export function ChatInfoPanel({
  chat,
  canSend,
  onClose,
  onOpenChat,
}: {
  chat: WaChat;
  canSend: boolean;
  onClose: () => void;
  onOpenChat?: (chat: WaChat) => void;
}) {
  const name = displayName(chat);
  return (
    <div className="flex h-full min-h-0 flex-col bg-white">
      <div className="flex items-center gap-2 border-b border-slate-200 px-3 py-3">
        <button type="button" onClick={onClose} className="rounded-full p-1.5 text-slate-500 hover:bg-slate-100" aria-label="Close info">
          <X className="size-5" />
        </button>
        <p className="font-semibold text-slate-800">{chat.isGroup ? 'Group info' : 'Contact info'}</p>
      </div>

      <div className="min-h-0 flex-1 overflow-y-auto">
        <div className="flex flex-col items-center gap-1.5 border-b border-slate-100 px-4 py-5 text-center">
          <Avatar seed={chat.jid} label={name} size="lg" group={chat.isGroup} />
          <p className="mt-1 text-lg font-semibold text-slate-900">{name}</p>
          {!chat.isGroup && chat.phone && chat.name && <p className="text-sm text-slate-500">{formatPhone(chat.phone)}</p>}
          {!chat.isGroup && chat.linkedUserId && (
            <p className="inline-flex items-center gap-1 rounded bg-indigo-50 px-1.5 py-0.5 text-xs font-medium text-indigo-700">
              <UserRound className="size-3" />
              {chat.linkedUserType || 'User'} · {chat.linkedFirmName || chat.linkedUserName} · ID {chat.linkedUserId}
            </p>
          )}
          {!chat.isGroup && chat.phone && <CallButtons phone={chat.phone} />}
        </div>

        {chat.isGroup
          ? <GroupDetails chat={chat} canSend={canSend} onOpenChat={onOpenChat} />
          : (
            <p className="px-4 py-3 text-xs text-slate-500">
              Voice and video calls ring through WhatsApp on the phone or WhatsApp Desktop — the panel opens
              this chat there, one tap from the call buttons. “Call” dials the number as a normal call.
            </p>
          )}
      </div>
    </div>
  );
}

function CallButtons({ phone }: { phone: string }) {
  return (
    <div className="mt-3 grid w-full max-w-xs grid-cols-3 gap-2">
      <ActionTile icon={<Phone className="size-5" />} label="Call" title="Call this number from the phone" onClick={() => phoneCall(phone)} />
      <ActionTile icon={<WhatsAppGlyph className="size-5" />} label="Voice" title="Open in WhatsApp to make a voice call" onClick={() => openInWhatsApp(phone)} />
      <ActionTile icon={<Video className="size-5" />} label="Video" title="Open in WhatsApp to make a video call" onClick={() => openInWhatsApp(phone)} />
    </div>
  );
}

function ActionTile({ icon, label, title, onClick }: { icon: React.ReactNode; label: string; title: string; onClick: () => void }) {
  return (
    <button type="button" onClick={onClick} title={title}
      className="flex flex-col items-center gap-1 rounded-xl border border-slate-200 py-2.5 text-emerald-700 transition-colors hover:border-emerald-300 hover:bg-emerald-50">
      {icon}
      <span className="text-xs font-medium text-slate-700">{label}</span>
    </button>
  );
}

function GroupDetails({ chat, canSend, onOpenChat }: { chat: WaChat; canSend: boolean; onOpenChat?: (chat: WaChat) => void }) {
  const toast = useToast();
  const [q, setQ] = useState('');
  const info = useQuery({
    queryKey: ['wa-group-members', chat.id],
    queryFn: () => getWaGroupMembers(chat.id),
    enabled: canSend,
    staleTime: 60_000,
    retry: false,
  });

  const open = useMutation({
    mutationFn: (m: WaGroupMember) => startWaChat(m.phone),
    onSuccess: (c) => onOpenChat?.(c),
    onError: (e: Error) => toast.error(e.message),
  });

  const members = info.data?.members ?? [];
  const shown = useMemo(() => {
    const t = q.trim().toLowerCase();
    const digits = t.replace(/\D/g, '');
    if (!t) return members;
    return members.filter((m) => m.name.toLowerCase().includes(t)
      || m.linkedFirmName.toLowerCase().includes(t)
      || (digits.length >= 3 && m.phone.includes(digits)));
  }, [members, q]);

  if (!canSend) {
    return <p className="px-4 py-6 text-center text-sm text-slate-500">WhatsApp is not connected, so the member list cannot be read right now.</p>;
  }
  if (info.isLoading) return <div className="flex justify-center py-8"><Spinner className="size-5 text-emerald-600" /></div>;
  if (info.error) return <p className="px-4 py-6 text-center text-sm text-rose-600">{(info.error as Error).message}</p>;

  const admins = members.filter((m) => m.admin).length;
  return (
    <>
      {(info.data?.description || info.data?.createdAt || info.data?.adminsOnly) && (
        <div className="space-y-1.5 border-b border-slate-100 px-4 py-3 text-sm">
          {info.data?.description && <p className="whitespace-pre-wrap break-words text-slate-700">{info.data.description}</p>}
          <p className="text-xs text-slate-500">
            {[
              info.data?.createdAt && `Created ${new Date(info.data.createdAt).toLocaleDateString('en-IN', { day: 'numeric', month: 'short', year: 'numeric' })}`,
              info.data?.adminsOnly && 'Only admins can send messages',
            ].filter(Boolean).join(' · ')}
          </p>
        </div>
      )}

      <div className="sticky top-0 z-10 space-y-2 border-b border-slate-100 bg-white px-4 py-3">
        <p className="text-sm font-semibold text-slate-800">
          {members.length} members{admins ? <span className="font-normal text-slate-500"> · {admins} admin{admins > 1 ? 's' : ''}</span> : null}
        </p>
        {members.length > 8 && (
          <div className="relative">
            <Search className="pointer-events-none absolute left-2.5 top-1/2 size-4 -translate-y-1/2 text-slate-400" />
            <input value={q} onChange={(e) => setQ(e.target.value)} placeholder="Search members"
              className="h-8 w-full rounded-lg border-0 bg-slate-100 pl-8 pr-2 text-sm focus:bg-white focus:ring-2 focus:ring-emerald-500/40" />
          </div>
        )}
      </div>

      <ul>
        {shown.map((m) => (
          <MemberRow
            key={m.jid}
            m={m}
            busy={open.isPending && open.variables?.jid === m.jid}
            onMessage={onOpenChat && m.phone && !m.me ? () => open.mutate(m) : undefined}
          />
        ))}
        {shown.length === 0 && <li className="px-4 py-6 text-center text-sm text-slate-500">No member matches that search.</li>}
      </ul>
      <p className="px-4 py-3 text-[11px] text-slate-400">
        Message opens the member's own chat here. Call dials them from the phone; WhatsApp opens their chat in
        WhatsApp for a voice or video call.
      </p>
    </>
  );
}

function MemberRow({ m, busy, onMessage }: { m: WaGroupMember; busy: boolean; onMessage?: () => void }) {
  const phone = formatPhone(m.phone);
  const title = m.me ? 'You' : (m.saved && m.name) ? m.name : phone || m.name || 'Member';
  const sub = [
    !m.me && m.saved && m.name ? phone : '',
    !m.me && !m.saved && m.name && phone ? `~ ${m.name}` : '',
    m.linkedUserId ? `${m.linkedUserType || 'User'} · ${m.linkedFirmName || m.linkedUserName}` : '',
  ].filter(Boolean).join(' · ');
  return (
    <li className="group flex items-center gap-3 px-4 py-2 hover:bg-slate-50">
      <Avatar seed={m.jid} label={title} size="sm" />
      <div className="min-w-0 flex-1">
        <p className="flex items-center gap-1.5 truncate text-sm font-medium text-slate-800">
          <span className="truncate">{title}</span>
          {m.admin && (
            <span className="inline-flex shrink-0 items-center gap-0.5 rounded bg-emerald-50 px-1 text-[10px] font-semibold text-emerald-700">
              <ShieldCheck className="size-3" /> Admin
            </span>
          )}
        </p>
        {sub && <p className="truncate text-[11px] text-slate-500">{sub}</p>}
      </div>
      {!m.me && m.phone && (
        <div className="flex shrink-0 items-center gap-0.5">
          {onMessage && (
            <RowBtn title={m.chatId ? 'Open chat' : 'Message'} onClick={onMessage}>
              {busy ? <Spinner className="size-4" /> : <MessageCircle className="size-4" />}
            </RowBtn>
          )}
          <RowBtn title="Call from the phone" onClick={() => phoneCall(m.phone)}><Phone className="size-4" /></RowBtn>
          <RowBtn title="Open in WhatsApp (voice / video call)" onClick={() => openInWhatsApp(m.phone)}><WhatsAppGlyph className="size-4" /></RowBtn>
        </div>
      )}
    </li>
  );
}

function RowBtn({ title, onClick, children }: { title: string; onClick: () => void; children: React.ReactNode }) {
  return (
    <button type="button" title={title} aria-label={title} onClick={onClick}
      className={cn('rounded-full p-2 text-slate-500 transition-colors hover:bg-emerald-50 hover:text-emerald-700')}>
      {children}
    </button>
  );
}
