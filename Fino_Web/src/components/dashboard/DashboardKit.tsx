import type { ReactNode } from 'react';
import { Link } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { AlertTriangle, ChevronRight, RefreshCw, type LucideIcon } from 'lucide-react';
import { selectReport, type TransactionRow } from '@/api/transactionReport.api';
import type { ServiceSplitItem } from '@/types/dashboard';
import { apiDate, dateTime, inr, num } from '@/lib/format';
import { cn } from '@/lib/cn';
import { StatusBadge } from '@/components/ui/Badge';
import { Skeleton } from '@/components/ui/Skeleton';

/**
 * The building blocks every role's dashboard is made of, so the retailer, distributor and
 * super-distributor homes read as one product: the same header, the same compact figure strip as
 * the report screens, the same section card, the same service mix and recent-activity panels.
 */

// ── Header ─────────────────────────────────────────────────────────────────────────────────

export function DashHeader({
  title, subtitle, dateStr, onDate, onRefresh, refreshing, actions,
}: {
  title: string;
  subtitle: string;
  dateStr?: string;
  onDate?: (v: string) => void;
  onRefresh: () => void;
  refreshing: boolean;
  actions?: ReactNode;
}) {
  return (
    <div className="flex flex-wrap items-end justify-between gap-3">
      <div className="min-w-0">
        <h1 className="font-display text-2xl font-bold tracking-tight text-slate-900">{title}</h1>
        <p className="mt-0.5 text-sm text-slate-500">{subtitle}</p>
      </div>
      <div className="flex flex-wrap items-center gap-2">
        {actions}
        {onDate && (
          <input
            type="date"
            value={dateStr}
            max={apiDate(new Date())}
            onChange={(e) => onDate(e.target.value)}
            aria-label="Dashboard date"
            className="h-9 rounded-lg border border-slate-200 bg-white px-3 text-sm text-slate-700 outline-none focus:border-brand-400 focus:ring-2 focus:ring-brand-500/15"
          />
        )}
        <button
          type="button"
          onClick={onRefresh}
          aria-label="Refresh"
          title="Refresh"
          className="grid size-9 place-items-center rounded-lg border border-slate-200 bg-white text-slate-500 transition-colors hover:border-brand-300 hover:text-brand-600"
        >
          <RefreshCw className={cn('size-4', refreshing && 'animate-spin')} />
        </button>
      </div>
    </div>
  );
}

/** A header action button: primary (filled) or secondary (outlined). Always readable. */
export function DashAction({ to, icon: Icon, children, primary }: { to: string; icon: LucideIcon; children: ReactNode; primary?: boolean }) {
  return (
    <Link
      to={to}
      className={cn(
        'inline-flex h-9 items-center gap-2 rounded-lg px-3.5 text-sm font-medium transition-colors',
        primary
          ? 'bg-brand-600 text-white shadow-sm hover:bg-brand-700'
          : 'border border-slate-200 bg-white text-slate-700 hover:border-brand-300 hover:text-brand-700',
      )}
    >
      <Icon className="size-4" />
      {children}
    </Link>
  );
}

// ── Figures ────────────────────────────────────────────────────────────────────────────────

export interface Figure {
  label: string;
  value: string;
  sub?: string;
  icon: LucideIcon;
  /** Tailwind text colour for the icon and (when `strong`) the value. */
  tone?: string;
  strong?: boolean;
  to?: string;
}

/** One compact strip of figures — the same look as the summary row on the report screens. */
export function FigureStrip({ items, loading, error, onRetry }: { items: Figure[]; loading?: boolean; error?: string; onRetry?: () => void }) {
  if (error) {
    return (
      <button type="button" onClick={onRetry}
        className="flex w-full items-center gap-2 rounded-card border border-warning-200 bg-warning-50 px-4 py-3 text-left text-sm text-warning-700">
        <AlertTriangle className="size-4 shrink-0" /> {error} <span className="ml-auto text-xs underline">Retry</span>
      </button>
    );
  }
  // Tiles wrap onto a second row rather than shrinking until their labels are cut off; the 1px
  // gap over a slate background draws the dividers whichever row a tile lands on.
  return (
    <div className="grid gap-px overflow-hidden rounded-card border border-slate-200/70 bg-slate-100 shadow-card [grid-template-columns:repeat(auto-fit,minmax(180px,1fr))]">
      {items.map((f) => {
        const body = (
          <div className={cn('flex h-full min-w-0 items-start gap-3 bg-white px-4 py-3', f.to && 'transition-colors hover:bg-slate-50')}>
            <span className={cn('mt-0.5 grid size-8 shrink-0 place-items-center rounded-lg bg-slate-50', f.tone ?? 'text-slate-500')}>
              <f.icon className="size-4" />
            </span>
            <div className="min-w-0">
              <p className="truncate text-[11px] font-semibold uppercase tracking-wider text-slate-400">{f.label}</p>
              {loading ? <Skeleton className="mt-1.5 h-5 w-20" /> : (
                <p className={cn('mt-0.5 truncate font-display text-lg font-bold tabular-nums', f.strong && f.tone ? f.tone : 'text-slate-900')}>{f.value}</p>
              )}
              {f.sub && !loading && <p className="truncate text-xs text-slate-400">{f.sub}</p>}
            </div>
          </div>
        );
        return f.to ? <Link key={f.label} to={f.to} className="block">{body}</Link> : <div key={f.label}>{body}</div>;
      })}
    </div>
  );
}

// ── Section ────────────────────────────────────────────────────────────────────────────────

export function Section({ title, hint, link, children, className, bodyClass }: {
  title: string; hint?: string; link?: { to: string; label: string }; children: ReactNode; className?: string; bodyClass?: string;
}) {
  return (
    <section className={cn('overflow-hidden rounded-card border border-slate-200/70 bg-white shadow-card', className)}>
      <header className="flex items-center justify-between gap-3 border-b border-slate-100 px-5 py-3">
        <div className="min-w-0">
          <h2 className="font-display text-sm font-bold text-slate-900">{title}</h2>
          {hint && <p className="truncate text-xs text-slate-400">{hint}</p>}
        </div>
        {link && (
          <Link to={link.to} className="flex shrink-0 items-center gap-1 text-xs font-medium text-brand-600 hover:text-brand-700">
            {link.label} <ChevronRight className="size-3.5" />
          </Link>
        )}
      </header>
      <div className={bodyClass}>{children}</div>
    </section>
  );
}

// ── Service mix ────────────────────────────────────────────────────────────────────────────

/** Each service's share of the day, success against failed, as bars — readable at a glance. */
export function ServiceMix({ items, loading }: { items: ServiceSplitItem[]; loading: boolean }) {
  const max = Math.max(1, ...items.map((s) => s.SuccessAmount + s.FailedAmount));
  if (loading) return <div className="space-y-3 p-5">{Array.from({ length: 4 }).map((_, i) => <Skeleton key={i} className="h-8 rounded" />)}</div>;
  if (items.length === 0) return <p className="px-5 py-10 text-center text-sm text-slate-400">No transactions on this date.</p>;
  return (
    <ul className="divide-y divide-slate-100">
      {items.map((s) => {
        const total = s.SuccessAmount + s.FailedAmount;
        const rate = total > 0 ? Math.round((s.SuccessAmount / total) * 100) : 0;
        return (
          <li key={s.ServiceID} className="px-5 py-3">
            <div className="flex items-baseline justify-between gap-3 text-sm">
              <span className="truncate font-medium text-slate-700">{s.ServiceName}</span>
              <span className="shrink-0 font-semibold tabular-nums text-slate-900">{inr(s.SuccessAmount)}</span>
            </div>
            <div className="mt-1.5 flex h-1.5 overflow-hidden rounded-full bg-slate-100" style={{ width: `${Math.max(8, (total / max) * 100)}%` }}>
              <div className="bg-success-500" style={{ width: `${rate}%` }} />
              <div className="bg-danger-400" style={{ width: `${100 - rate}%` }} />
            </div>
            <div className="mt-1 flex justify-between text-[11px] text-slate-400">
              <span>{num(s.SuccessCount)} success · {num(s.FailedCount)} failed</span>
              <span className={cn(rate < 80 && total > 0 ? 'text-danger-600' : '')}>{rate}% success</span>
            </div>
          </li>
        );
      })}
    </ul>
  );
}

// ── Recent activity ────────────────────────────────────────────────────────────────────────

/** The caller's latest transactions (the API scopes them to the signed-in user and downline). */
export function RecentTransactions({ days = 7, limit = 8 }: { days?: number; limit?: number }) {
  const to = new Date();
  const from = new Date(to.getTime() - days * 86_400_000);
  const q = useQuery({
    queryKey: ['dash-recent', apiDate(from), apiDate(to), limit],
    queryFn: () => selectReport({ fromDate: apiDate(from), toDate: apiDate(to), pageNumber: 1, pageSize: limit }),
    refetchInterval: 60_000,
  });
  const rows = (q.data ?? []).slice(0, limit);
  if (q.isLoading) return <div className="space-y-2 p-5">{Array.from({ length: 5 }).map((_, i) => <Skeleton key={i} className="h-9 rounded" />)}</div>;
  if (rows.length === 0) return <p className="px-5 py-10 text-center text-sm text-slate-400">No transactions in the last {days} days.</p>;
  return (
    <div className="overflow-x-auto">
      <table className="w-full min-w-[560px] text-sm">
        <thead>
          <tr className="text-left text-[11px] font-semibold uppercase tracking-wider text-slate-400">
            <th className="px-5 py-2">Service</th>
            <th className="px-3 py-2">Number</th>
            <th className="px-3 py-2">Time</th>
            <th className="px-3 py-2 text-right">Amount</th>
            <th className="px-5 py-2 text-right">Status</th>
          </tr>
        </thead>
        <tbody>
          {rows.map((r: TransactionRow, i) => (
            <tr key={String(r.TxnID ?? i)} className="border-t border-slate-100">
              <td className="px-5 py-2.5">
                <div className="font-medium text-slate-700">{String(r.OperatorName || r.ServiceType || '—')}</div>
                {r.ServiceType && r.OperatorName && <div className="text-xs text-slate-400">{String(r.ServiceType)}</div>}
              </td>
              <td className="px-3 py-2.5 font-mono text-xs text-slate-600">{String(r.ConsumerNumber ?? '—')}</td>
              <td className="whitespace-nowrap px-3 py-2.5 text-xs text-slate-500">{r.DateTime ? dateTime(String(r.DateTime)) : '—'}</td>
              <td className="px-3 py-2.5 text-right font-semibold tabular-nums text-slate-800">{inr(Number(r.Amount ?? 0))}</td>
              <td className="px-5 py-2.5 text-right"><StatusBadge status={String(r.Status ?? '')} /></td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

// ── Quick links ────────────────────────────────────────────────────────────────────────────

export function QuickLinkGrid({ links }: { links: { title: string; to: string; icon: LucideIcon }[] }) {
  return (
    <div className="grid grid-cols-2 gap-2 p-3">
      {links.map((q) => (
        <Link key={q.to} to={q.to}
          className="group flex items-center gap-2.5 rounded-lg border border-slate-100 px-3 py-2.5 text-sm text-slate-600 transition-colors hover:border-brand-200 hover:bg-brand-50/40 hover:text-brand-700">
          <q.icon className="size-4 shrink-0 text-slate-400 group-hover:text-brand-600" />
          <span className="truncate">{q.title}</span>
        </Link>
      ))}
    </div>
  );
}
