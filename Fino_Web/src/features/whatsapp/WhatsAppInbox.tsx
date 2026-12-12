import { useState } from 'react';
import { CircleAlert } from 'lucide-react';
import { type WaChat } from '@/api/whatsapp.api';
import { Spinner } from '@/components/ui/Spinner';
import { cn } from '@/lib/cn';
import { ChatList } from './ChatList';
import { ConnectPanel, useWaStatus } from './ConnectPanel';
import { Conversation } from './Conversation';
import { WhatsAppGlyph } from './shared';

const NOT_LINKED = new Set(['stopped', 'logged_out', 'qr', 'disabled', 'setup_problem']);

/**
 * The inbox itself, in two shapes:
 *  - full (the WhatsApp Inbox page): chat list and conversation side by side, like WhatsApp Web;
 *  - compact (the floating panel): one pane at a time, with a back arrow.
 *
 * Until a number is linked it shows the QR linking screen instead. Unlinking deletes the stored
 * chats on the server, so there is never an old account's inbox to show while unlinked.
 */
export function WhatsAppInbox({ compact = false, onOpenSettings }: { compact?: boolean; onOpenSettings?: () => void }) {
  const [selected, setSelected] = useState<WaChat | null>(null);
  const { data: status, isLoading: statusLoading } = useWaStatus();

  if (statusLoading) {
    return <div className="flex h-full min-h-64 items-center justify-center"><Spinner className="size-6 text-emerald-600" /></div>;
  }

  const connected = Boolean(status?.connected);
  const unlinked = !status || NOT_LINKED.has(status.state);

  if (unlinked) {
    return (
      <div className={cn('h-full overflow-y-auto', compact ? '' : 'p-6')}>
        <ConnectPanel compact={compact} />
      </div>
    );
  }

  // Linked but the connection dropped for a moment: chats stay, messages catch up by themselves.
  const banner = !connected && (
    <div className="flex items-center gap-2 border-b border-amber-200 bg-amber-50 px-3 py-2 text-xs text-amber-800">
      <CircleAlert className="size-4 shrink-0" />
      <span className="min-w-0 flex-1">WhatsApp is reconnecting — messages will catch up by themselves.</span>
      {onOpenSettings && (
        <button type="button" onClick={onOpenSettings} className="shrink-0 font-semibold underline">Details</button>
      )}
    </div>
  );

  if (compact) {
    return (
      <div className="flex h-full min-h-0 flex-col">
        {banner}
        <div className="min-h-0 flex-1">
          {selected
            ? <Conversation key={selected.id} chat={selected} canSend={connected} onBack={() => setSelected(null)} onOpenChat={setSelected} />
            : <ChatList selectedId={null} onSelect={setSelected} canSend={connected} />}
        </div>
      </div>
    );
  }

  return (
    <div className="flex h-full min-h-0 flex-col">
      {banner}
      <div className="flex min-h-0 flex-1">
        <div className={cn('min-h-0 w-full border-r border-slate-200 bg-white md:w-[280px] md:shrink-0 xl:w-[360px]', selected && 'hidden md:block')}>
          <ChatList selectedId={selected?.id ?? null} onSelect={setSelected} canSend={connected} />
        </div>
        <div className={cn('min-h-0 min-w-0 flex-1', !selected && 'hidden md:block')}>
          {selected ? (
            <Conversation key={selected.id} chat={selected} canSend={connected} onBack={() => setSelected(null)} onOpenChat={setSelected} />
          ) : (
            <div className="flex h-full flex-col items-center justify-center gap-3 bg-[#f7f8fa] p-8 text-center">
              <span className="flex size-20 items-center justify-center rounded-full bg-emerald-50 text-emerald-500">
                <WhatsAppGlyph className="size-11" />
              </span>
              <p className="text-lg font-semibold text-slate-800">WhatsApp Inbox</p>
              <p className="max-w-sm text-sm text-slate-500">
                Pick a chat on the left to read and reply. Messages are sent from the linked business
                number{status?.phone ? ` (+${status.phone})` : ''} and also appear on the phone.
              </p>
            </div>
          )}
        </div>
      </div>
    </div>
  );
}
