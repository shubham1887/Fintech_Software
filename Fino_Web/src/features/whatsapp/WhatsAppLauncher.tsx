import { useEffect, useRef, useState } from 'react';
import { Link, useLocation, useNavigate } from 'react-router-dom';
import { Bell, BellOff, Maximize2, Settings2, X } from 'lucide-react';
import { describeState } from '@/api/whatsapp.api';
import { cn } from '@/lib/cn';
import { haptic } from '@/lib/native';
import { ConnectPanel } from './ConnectPanel';
import { WhatsAppInbox } from './WhatsAppInbox';
import {
  WA_DARK, WA_GREEN, WhatsAppGlyph, countLabel, isWaMuted, setWaMuted, useCanUseWhatsApp,
  useWaArrivalSignals, useWaLongPoll, useWaSummary,
} from './shared';

const INBOX_PATH = '/s/WhatsApp';

/**
 * The WhatsApp button in the bottom-right corner of every admin screen (admin only).
 *
 *  - a red count when messages are waiting; nothing at all when there are none;
 *  - a small amber/grey dot when the number is not connected, so a dropped link is noticed
 *    without opening anything;
 *  - click: a WhatsApp-Web-style panel over the current screen, so replying does not mean
 *    leaving the transaction you were in the middle of.
 */
export function WhatsAppLauncher() {
  const allowed = useCanUseWhatsApp();
  if (!allowed) return null;
  return <Launcher />;
}

function Launcher() {
  const { data: summary } = useWaSummary();
  const [open, setOpen] = useState(false);
  const [view, setView] = useState<'inbox' | 'settings'>('inbox');
  const [muted, setMuted] = useState(isWaMuted());
  const navigate = useNavigate();
  const { pathname } = useLocation();
  const panelRef = useRef<HTMLDivElement>(null);
  useWaLongPoll();
  useWaArrivalSignals(summary);

  const onInboxPage = pathname.toLowerCase() === INBOX_PATH.toLowerCase();
  useEffect(() => { if (onInboxPage) setOpen(false); }, [onInboxPage]);

  useEffect(() => {
    if (!open) return;
    const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') setOpen(false); };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [open]);

  const unread = summary?.unreadMessages ?? 0;
  const state = summary?.state;
  const { label, tone } = describeState(state ?? 'engine_starting');
  const connected = Boolean(summary?.connected);

  if (onInboxPage) return null;

  return (
    <>
      {open && (
        <div
          ref={panelRef}
          role="dialog"
          aria-label="WhatsApp"
          className="fixed bottom-24 right-4 z-40 flex h-[min(640px,calc(100vh-8rem))] w-[min(420px,calc(100vw-2rem))] animate-rise flex-col overflow-hidden rounded-2xl border border-slate-200 bg-white shadow-2xl sm:right-6"
        >
          <div className="flex items-center gap-3 px-4 py-3 text-white" style={{ backgroundColor: WA_DARK }}>
            <WhatsAppGlyph className="size-6 shrink-0" />
            <div className="min-w-0 flex-1">
              <p className="font-semibold leading-tight">WhatsApp</p>
              <p className="truncate text-xs text-white/75">
                {connected ? `Connected · +${summary?.phone}` : label}
              </p>
            </div>
            <HeaderBtn
              title={muted ? 'Turn the new-message sound on' : 'Mute the new-message sound'}
              onClick={() => { setWaMuted(!muted); setMuted(!muted); }}
            >
              {muted ? <BellOff className="size-4" /> : <Bell className="size-4" />}
            </HeaderBtn>
            <HeaderBtn title="Connection settings" active={view === 'settings'} onClick={() => setView(view === 'settings' ? 'inbox' : 'settings')}>
              <Settings2 className="size-4" />
            </HeaderBtn>
            <HeaderBtn title="Open the full inbox" onClick={() => { setOpen(false); navigate(INBOX_PATH); }}>
              <Maximize2 className="size-4" />
            </HeaderBtn>
            <HeaderBtn title="Close" onClick={() => setOpen(false)}>
              <X className="size-4" />
            </HeaderBtn>
          </div>
          <div className="min-h-0 flex-1">
            {view === 'settings'
              ? <div className="h-full overflow-y-auto"><ConnectPanel compact /></div>
              : <WhatsAppInbox compact onOpenSettings={() => setView('settings')} />}
          </div>
        </div>
      )}

      <button
        type="button"
        onClick={() => { setOpen((v) => !v); setView('inbox'); }}
        aria-label={unread > 0 ? `WhatsApp, ${unread} unread messages` : 'WhatsApp'}
        title={unread > 0 ? `${unread} unread WhatsApp message${unread === 1 ? '' : 's'}` : `WhatsApp · ${label}`}
        className="fixed bottom-5 right-4 z-40 flex size-14 items-center justify-center rounded-full text-white shadow-lg shadow-emerald-900/25 transition-transform hover:scale-105 active:scale-95 sm:right-6"
        style={{ backgroundColor: WA_GREEN }}
      >
        {open ? <X className="size-6" /> : <WhatsAppGlyph className="size-8" />}

        {unread > 0 && !open && (
          <span className="absolute -right-1 -top-1 flex h-6 min-w-6 items-center justify-center rounded-full border-2 border-white bg-rose-500 px-1 text-xs font-bold text-white">
            {countLabel(unread)}
          </span>
        )}
        {summary && !connected && (
          <span
            className={cn(
              'absolute bottom-0.5 right-0.5 size-3.5 rounded-full border-2 border-white',
              tone === 'warn' ? 'bg-amber-400' : tone === 'bad' ? 'bg-rose-500' : 'bg-slate-400',
            )}
            aria-hidden="true"
          />
        )}
      </button>
    </>
  );
}

function HeaderBtn({ title, onClick, active, children }: { title: string; onClick: () => void; active?: boolean; children: React.ReactNode }) {
  return (
    <button
      type="button"
      title={title}
      aria-label={title}
      onClick={onClick}
      className={cn('rounded-full p-1.5 text-white/85 hover:bg-white/15 hover:text-white', active && 'bg-white/20 text-white')}
    >
      {children}
    </button>
  );
}

/**
 * The phone layout's version of the launcher (Android app and phone-width browsers): a WhatsApp
 * icon in the app bar, beside the work queue and the bell, that opens the inbox page. A floating
 * button there would sit on top of the bottom tabs and the composer, so the phone gets this
 * instead - same red count, same "not connected" dot, same chime.
 */
export function WhatsAppHeaderButton() {
  const allowed = useCanUseWhatsApp();
  if (!allowed) return null;
  return <HeaderButton />;
}

function HeaderButton() {
  const { data: summary } = useWaSummary();
  const { pathname } = useLocation();
  useWaLongPoll();
  useWaArrivalSignals(summary);

  const unread = summary?.unreadMessages ?? 0;
  const { label, tone } = describeState(summary?.state ?? 'engine_starting');
  const connected = Boolean(summary?.connected);
  const here = pathname.toLowerCase() === INBOX_PATH.toLowerCase();

  return (
    <Link
      to={INBOX_PATH}
      onClick={() => haptic()}
      aria-label={unread > 0 ? `WhatsApp, ${unread} unread messages` : `WhatsApp · ${label}`}
      className={cn(
        'relative grid size-9 shrink-0 place-items-center rounded-lg text-[var(--ui-fore)]/85 transition-colors hover:bg-white/10',
        here && 'bg-white/15',
      )}
    >
      <WhatsAppGlyph className="size-[22px]" />
      {unread > 0 && (
        <span className="absolute -right-1 -top-1 flex h-[18px] min-w-[18px] items-center justify-center rounded-full bg-rose-500 px-1 text-[10px] font-bold leading-none text-white ring-2 ring-white/90">
          {countLabel(unread)}
        </span>
      )}
      {summary && !connected && (
        <span
          className={cn(
            'absolute bottom-0.5 right-0.5 size-2.5 rounded-full ring-2 ring-white/90',
            tone === 'warn' ? 'bg-amber-400' : tone === 'bad' ? 'bg-rose-500' : 'bg-slate-400',
          )}
          aria-hidden="true"
        />
      )}
    </Link>
  );
}

/** The count beside "WhatsApp Inbox" in the menu. Nothing when there is nothing unread. */
export function WhatsAppMenuBadge({ className }: { className?: string }) {
  const allowed = useCanUseWhatsApp();
  const { data } = useWaSummary();
  if (!allowed || !data || data.unreadMessages <= 0) return null;
  return (
    <span className={cn('ml-auto flex h-5 min-w-5 shrink-0 items-center justify-center rounded-full bg-emerald-500 px-1.5 text-[11px] font-semibold text-white', className)}>
      {countLabel(data.unreadMessages)}
    </span>
  );
}
