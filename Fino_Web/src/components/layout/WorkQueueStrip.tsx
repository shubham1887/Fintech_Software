import { useMemo, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import {
  ArrowLeftRight, BellRing, ChevronRight, ClipboardList, CreditCard, Fingerprint, HandCoins,
  Landmark, LifeBuoy, MessageSquareWarning, ReceiptText, Smartphone, Timer, Undo2, Wallet, X,
  type LucideIcon,
} from 'lucide-react';
import { useLiveSummary } from '@/features/live/useLiveSummary';
import type { LiveQueue, QueueTone } from '@/api/live.api';
import { findScreen } from '@/screens/registry';
import { haptic } from '@/lib/native';
import { useAuth } from '@/features/auth/AuthContext';
import { isRetailer } from '@/lib/roles';
import { cn } from '@/lib/cn';

/**
 * The work queues: what is waiting for you, on every screen.
 *
 * Desktop: a slim toolbar joined to the bottom of the header (WorkQueueBar): every queue as a
 * monochrome icon with its count beside it, the count turning into a coloured badge while work waits. It replaced a floating card above the page, which read as a separate widget
 * and pushed every screen down.
 *
 * Phone / Android: one icon in the app bar next to the bell (WorkQueueButton). Its badge is the total,
 * and a tap opens a sheet listing every queue. A row of icons inside the page fought the mobile layout.
 *
 * Numbers come from the shared live feed (see useLiveSummary), so this costs no request of its own.
 */

/** One icon per server-side queue key. An unknown key falls back rather than disappearing. */
const ICONS: Record<string, LucideIcon> = {
  'pending-recharge': Smartphone,
  'pending-dmt': ArrowLeftRight,
  'pending-bbps': ReceiptText,
  'pending-payout': Landmark,
  'pending-aeps': Fingerprint,
  'pending-matm': CreditCard,
  'pending-cashdeposit': HandCoins,
  'fund-request': Wallet,
  'my-fund-request': Wallet,
  'fund-reverse-request': Undo2,
  complaint: MessageSquareWarning,
  ticket: LifeBuoy,
  'unread-alert': BellRing,
};

/** Count badge per urgency. */
const BADGES: Record<QueueTone, string> = {
  danger: 'bg-danger-500',
  warning: 'bg-warning-500',
  info: 'bg-brand-600',
  success: 'bg-success-500',
};

/**
 * Fixed left-to-right sequence: money services in the order a counter sells them, then the desks
 * (fund, complaints, tickets) and alerts last.
 */
const SEQUENCE = [
  'pending-recharge',
  'pending-bbps',
  'pending-dmt',
  'pending-payout',
  'pending-aeps',
  'pending-matm',
  'pending-cashdeposit',
  'pending-other',
  'fund-request',
  'my-fund-request',
  'fund-reverse-request',
  'complaint',
  'ticket',
  'unread-alert',
];

const SHORT: Record<string, string> = {
  'pending-recharge': 'Recharge',
  'pending-dmt': 'DMT',
  'pending-bbps': 'Bill Payment',
  'pending-payout': 'Payout',
  'pending-aeps': 'AEPS',
  'pending-matm': 'Micro ATM',
  'pending-cashdeposit': 'Cash Deposit',
  'pending-other': 'Other',
  'fund-request': 'Fund Requests',
  'my-fund-request': 'My Fund Requests',
  'fund-reverse-request': 'Reverse Requests',
  complaint: 'Complaints',
  ticket: 'Tickets',
  'unread-alert': 'Alerts',
};

function shortLabel(q: LiveQueue): string {
  return SHORT[q.key] ?? (q.label.replace(/^(my )?pending /i, '') || q.key);
}

function iconFor(q: LiveQueue): LucideIcon {
  return ICONS[q.key] ?? (q.key.startsWith('pending-') ? Timer : BellRing);
}

/**
 * Queue → in-app route, the same mapping the sidebar uses. A service queue that lands on the
 * Pending Queues hub (Bill Payment, Payout, AEPS, Micro ATM, ...) opens that service's own queue
 * there rather than the list of every queue, so the icon leads to the work it counted.
 */
function hrefFor(q: LiveQueue): string {
  const url = q.url;
  if (!url) return '/dashboard';
  if (/^\/Transaction$/i.test(url)) return '/recharge';
  if (/^\/DMTTransaction$/i.test(url)) return '/dmt';
  if (!findScreen(url)) return '/coming-soon';
  if (/^\/PendingQueues$/i.test(url) && q.key.startsWith('pending-') && q.key !== 'pending-other') {
    return `/s${url}?kind=${encodeURIComponent(q.key.slice('pending-'.length).toUpperCase())}`;
  }
  return `/s${url}`;
}

/**
 * Every queue, always, in the fixed sequence — zero included, so the operator sees each service
 * and desk is being counted rather than wondering where one went.
 */
function useQueues() {
  const { summary } = useLiveSummary();
  const { user } = useAuth();
  // Retailers get no strip (WorkQueueService sends them none). Checked here too so an API that
  // has not been redeployed yet cannot bring the row back on a retailer's counter.
  const hidden = isRetailer(user?.UserTypeID ?? 0);
  return useMemo(() => {
    const queues = hidden ? [] : summary.queues;
    const rank = new Map(SEQUENCE.map((k, i) => [k, i]));
    const shown = [...queues].sort((a, b) => (rank.get(a.key) ?? 999) - (rank.get(b.key) ?? 999));
    const pending = queues.reduce((n, q) => n + q.count, 0);
    return { all: queues, shown, pending };
  }, [summary.queues, hidden]);
}

function Badge({ count, tone, className }: { count: number; tone: QueueTone; className?: string }) {
  return (
    <span
      className={cn(
        'grid min-w-[17px] place-items-center rounded-full px-1 text-[10px] font-bold leading-[17px] text-white tabular-nums',
        BADGES[tone] ?? BADGES.info,
        className,
      )}
    >
      {count > 99 ? '99+' : count}
    </span>
  );
}

/* ------------------------------------------------------------------ desktop toolbar */

export function WorkQueueBar() {
  const navigate = useNavigate();
  const { all, shown } = useQueues();

  // Nothing to draw before the first answer arrives — an empty band would just be a grey line.
  if (all.length === 0) return null;

  return (
    <nav
      aria-label="Work queues"
      className="flex h-11 shrink-0 items-center justify-end border-b border-slate-200 bg-slate-50/90 px-4 backdrop-blur sm:px-6"
    >
      {/* No overflow clip here: it would also clip the hover labels below the bar. */}
      <div className="flex min-w-0 items-center gap-0.5">
        {shown.map((item, i) => {
          const Icon = iconFor(item);
          const has = item.count > 0;
          // A hairline between the service queues and the desk queues (fund, complaints, ...).
          const divider = i > 0 && shown[i - 1].key.startsWith('pending-') && !item.key.startsWith('pending-');
          return (
            <div key={item.key} className="flex shrink-0 items-center">
              {divider && <span className="mx-2 h-5 w-px bg-slate-300" />}
              <button
                type="button"
                onClick={() => navigate(hrefFor(item))}
                title={`${shortLabel(item)} · ${item.count} pending`}
                aria-label={`${shortLabel(item)}, ${item.count} pending`}
                className={cn(
                  'group relative grid size-9 place-items-center rounded-lg transition-colors',
                  'focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-brand-500',
                  has ? 'text-slate-800 hover:bg-white' : 'text-slate-500 hover:bg-white hover:text-brand-600',
                )}
              >
                <Icon className="size-5" strokeWidth={1.9} />
                {/* The count sits small at the icon's bottom-right corner, like a subscript. */}
                <span
                  className={cn(
                    'absolute bottom-0.5 right-0 grid h-3.5 min-w-3.5 place-items-center rounded-full px-[3px] text-[9px] font-bold leading-none tabular-nums ring-[1.5px] ring-slate-50',
                    has ? cn(BADGES[item.tone] ?? BADGES.info, 'text-white') : 'bg-slate-200 text-slate-500',
                  )}
                >
                  {item.count > 99 ? '99+' : item.count}
                </span>
                <span
                  role="tooltip"
                  className="pointer-events-none absolute right-0 top-full z-30 mt-1 hidden whitespace-nowrap rounded-md bg-slate-900 px-2 py-1 text-[11px] font-medium text-white shadow-lg group-hover:block"
                >
                  {shortLabel(item)}
                  <span className="ml-1.5 text-white/60">{item.count}</span>
                </span>
              </button>
            </div>
          );
        })}
      </div>
    </nav>
  );
}

/* ------------------------------------------------------------------ phone / Android */

export function WorkQueueButton() {
  const navigate = useNavigate();
  const { all, shown, pending } = useQueues();
  const [open, setOpen] = useState(false);

  if (all.length === 0) return null;

  return (
    <>
      <button
        type="button"
        onClick={() => {
          haptic();
          setOpen(true);
        }}
        aria-label={`Work queues, ${pending} pending`}
        className="relative grid size-9 place-items-center rounded-lg text-[var(--ui-fore)]/85 transition-colors hover:bg-white/10"
      >
        <ClipboardList className="size-5" />
        {pending > 0 && (
          <Badge count={pending} tone="danger" className="absolute -right-0.5 -top-0.5 ring-2 ring-white/90" />
        )}
      </button>

      {open && (
        <div className="fixed inset-0 z-50 flex flex-col justify-end">
          <div className="absolute inset-0 bg-ink-950/50" onClick={() => setOpen(false)} />
          <div
            className="relative max-h-[80dvh] overflow-y-auto rounded-t-2xl bg-white animate-rise"
            style={{ paddingBottom: 'calc(env(safe-area-inset-bottom, 0px) + 0.75rem)' }}
          >
            <div className="sticky top-0 flex items-center gap-3 border-b border-slate-100 bg-white px-4 py-3">
              <span className="min-w-0 flex-1">
                <span className="block text-[15px] font-semibold text-slate-900">Work queues</span>
                <span className={cn('text-xs font-medium', pending > 0 ? 'text-danger-600' : 'text-slate-500')}>
                  {pending} pending
                </span>
              </span>
              <button
                type="button"
                onClick={() => setOpen(false)}
                aria-label="Close"
                className="-mr-2 grid size-10 place-items-center text-slate-500"
              >
                <X className="size-5" />
              </button>
            </div>

            <ul className="divide-y divide-slate-100">
              {shown.map((item) => {
                const Icon = iconFor(item);
                const has = item.count > 0;
                return (
                  <li key={item.key}>
                    <button
                      type="button"
                      onClick={() => {
                        haptic();
                        setOpen(false);
                        navigate(hrefFor(item));
                      }}
                      className="flex w-full items-center gap-3 px-4 py-3 text-left active:bg-slate-50"
                    >
                      <span
                        className={cn(
                          'grid size-9 shrink-0 place-items-center rounded-xl',
                          has ? 'bg-danger-50 text-danger-600' : 'bg-slate-100 text-slate-500',
                        )}
                      >
                        <Icon className="size-[1.1rem]" />
                      </span>
                      <span className="min-w-0 flex-1 truncate text-sm font-medium text-slate-800">{shortLabel(item)}</span>
                      {has ? (
                        <Badge count={item.count} tone={item.tone} className="h-5 min-w-5 text-[11px] leading-5" />
                      ) : (
                        <span className="text-xs tabular-nums text-slate-400">0</span>
                      )}
                      <ChevronRight className="size-4 shrink-0 text-slate-300" />
                    </button>
                  </li>
                );
              })}
            </ul>
          </div>
        </div>
      )}
    </>
  );
}
