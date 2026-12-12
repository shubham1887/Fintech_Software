import { useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import {
  AlertTriangle, ArrowDownToLine, ArrowUpFromLine, BadgeIndianRupee, BookOpenText, HandCoins, History,
  Receipt, Search, Send, TrendingDown, TrendingUp, UserPlus, Users, Wallet,
} from 'lucide-react';
import { getDashboard } from '@/api/dashboard.api';
import { useLiveWallets } from '@/features/live/useLiveSummary';
import { useOutstandingPosition } from '@/features/live/useOutstandingPosition';
import { useAuth } from '@/features/auth/AuthContext';
import { apiDate, inr, num } from '@/lib/format';
import { roleLabel, UserTypeCode } from '@/lib/roles';
import { cn } from '@/lib/cn';
import { Skeleton } from '@/components/ui/Skeleton';
import {
  DashAction, DashHeader, FigureStrip, QuickLinkGrid, RecentTransactions, Section, ServiceMix, type Figure,
} from '@/components/dashboard/DashboardKit';

/**
 * Dashboard for the Distributor and Super-Distributor roles, scoped to the signed-in user's own
 * network (Dashboard/SelectForDistributor aggregates by DistributerUserID / SuperDistributerUserID).
 *
 * Laid out like every other dashboard: balances, then the day's network figures, then the team
 * with each member's share of the day, the service mix, and recent activity.
 */
export default function DistributorDashboardPage() {
  const { user } = useAuth();
  const roleId = user?.UserTypeID ?? 0;
  const isSuper = roleId === UserTypeCode.SuperDistributor;

  const [dateStr, setDateStr] = useState(() => apiDate(new Date()));
  const date = useMemo(() => new Date(`${dateStr}T00:00:00`), [dateStr]);
  const [search, setSearch] = useState('');

  const dash = useQuery({
    queryKey: ['dashboard', roleId, dateStr],
    queryFn: () => getDashboard(roleId, date),
    refetchInterval: 30_000,
  });
  // Balances come from the shared live feed — same numbers the header shows, no second poll.
  const wallets = useLiveWallets();
  // A distributor sits in the middle: they owe upwards and are owed from below.
  const outstanding = useOutstandingPosition(true);

  const d = dash.data;
  const downline = useMemo(() => d?.Downline ?? [], [d]);
  const downlineSale = downline.reduce((s, r) => s + r.SuccessAmount, 0);
  const activeDownline = downline.filter((r) => r.IsActive).length;
  const teamLabel = isSuper ? 'Distributors' : 'Retailers';
  const prettyDate = date.toLocaleDateString('en-IN', { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' });

  const team = useMemo(() => {
    const q = search.trim().toLowerCase();
    return [...downline]
      .filter((r) => !q || `${r.FirmName} ${r.PersonName} ${r.MobileNumber}`.toLowerCase().includes(q))
      .sort((a, b) => b.SuccessAmount - a.SuccessAmount || b.WalletBalance - a.WalletBalance);
  }, [downline, search]);

  const balances: Figure[] = [
    ...(wallets.data ?? []).map((w) => ({ label: w.name, value: inr(w.balance), icon: Wallet, tone: 'text-brand-600', strong: true })),
    { label: 'Funds received', value: inr(d?.PurchaseAmount), sub: `${num(d?.PurchaseCount)} today`, icon: ArrowDownToLine, tone: 'text-info-600' },
    { label: 'Funds transferred', value: inr(d?.TransferAmount), sub: `${num(d?.TransferCount)} today`, icon: ArrowUpFromLine, tone: 'text-slate-500' },
    // Both halves of the credit position, never netted: different debts to different people.
    ...(outstanding.payable > 0
      ? [{ label: 'I owe', value: inr(outstanding.payable), sub: outstanding.payableTo ? `To ${outstanding.payableTo}` : 'To your upline', icon: AlertTriangle, tone: 'text-warning-600', strong: true, to: '/s/Outstanding' }]
      : []),
    ...(outstanding.receivable > 0
      ? [{ label: 'Owed to me', value: inr(outstanding.receivable), sub: `${num(outstanding.accounts)} account${outstanding.accounts === 1 ? '' : 's'}`, icon: HandCoins, tone: 'text-warning-600', strong: true, to: '/s/Outstanding' }]
      : []),
  ];

  const performance: Figure[] = [
    { label: 'Network sale', value: inr(d?.TotalSuccessAmount), icon: TrendingUp, tone: 'text-success-600', strong: true },
    { label: 'Failed / refunds', value: inr(d?.TotalFailedAmount), icon: TrendingDown, tone: 'text-danger-600' },
    { label: 'Commission earned', value: inr(d?.TotalCommission), icon: BadgeIndianRupee, tone: 'text-brand-600' },
    { label: 'Surcharge', value: inr(d?.Surcharge), icon: Receipt, tone: 'text-slate-500' },
    { label: teamLabel, value: num(downline.length), sub: `${num(activeDownline)} active`, icon: Users, tone: 'text-slate-500', to: '/s/Users' },
  ];

  return (
    <div className="mx-auto max-w-[1400px] space-y-4">
      <DashHeader
        title="Dashboard"
        subtitle={`${roleLabel(roleId, user?.UserType ?? '')}${user?.FirmName ? ` · ${user.FirmName}` : ''} · ${prettyDate}`}
        dateStr={dateStr}
        onDate={setDateStr}
        onRefresh={() => { dash.refetch(); wallets.refetch(); }}
        refreshing={dash.isFetching || wallets.isFetching}
        actions={
          <>
            <DashAction to="/s/Fund/Request" icon={ArrowDownToLine}>Request funds</DashAction>
            <DashAction to="/s/Fund/Transfer" icon={Send} primary>Fund transfer</DashAction>
          </>
        }
      />

      <FigureStrip
        items={balances}
        loading={wallets.isLoading || dash.isLoading}
        error={wallets.isError ? `Balance unavailable — ${(wallets.error as Error)?.message ?? 'try again'}` : undefined}
        onRetry={() => wallets.refetch()}
      />
      <FigureStrip items={performance} loading={dash.isLoading} />

      <div className="grid grid-cols-1 gap-4 xl:grid-cols-3">
        <Section
          className="xl:col-span-2"
          title={`My network · ${teamLabel.toLowerCase()}`}
          hint="Direct users, ranked by today's sale"
          link={{ to: '/s/Users', label: 'Manage users' }}
        >
          <div className="border-b border-slate-100 px-5 py-2.5">
            <div className="relative max-w-xs">
              <Search className="pointer-events-none absolute left-3 top-1/2 size-4 -translate-y-1/2 text-slate-400" />
              <input
                value={search}
                onChange={(e) => setSearch(e.target.value)}
                placeholder="Search name or mobile…"
                className="h-9 w-full rounded-lg border border-slate-200 bg-white pl-9 pr-3 text-sm outline-none focus:border-brand-400 focus:ring-2 focus:ring-brand-500/15"
              />
            </div>
          </div>
          {dash.isLoading ? (
            <div className="space-y-2 p-5">{Array.from({ length: 5 }).map((_, i) => <Skeleton key={i} className="h-9 rounded" />)}</div>
          ) : downline.length === 0 ? (
            <p className="py-12 text-center text-sm text-slate-400">No {teamLabel.toLowerCase()} under your account yet.</p>
          ) : team.length === 0 ? (
            <p className="py-12 text-center text-sm text-slate-400">Nobody matches “{search}”.</p>
          ) : (
            <div className="max-h-[460px] overflow-auto">
              <table className="w-full min-w-[640px] text-sm">
                <thead className="sticky top-0 bg-white">
                  <tr className="text-left text-[11px] font-semibold uppercase tracking-wider text-slate-400">
                    <th className="w-10 px-5 py-2">#</th>
                    <th className="px-3 py-2">{isSuper ? 'Distributor' : 'Retailer'}</th>
                    <th className="px-3 py-2 text-right">Balance</th>
                    <th className="px-3 py-2 text-right">Today's sale</th>
                    <th className="w-40 px-3 py-2">Share</th>
                    <th className="px-5 py-2 text-right">Txns</th>
                  </tr>
                </thead>
                <tbody>
                  {team.map((r, i) => {
                    const share = downlineSale > 0 ? (r.SuccessAmount / downlineSale) * 100 : 0;
                    return (
                      <tr key={r.UserID} className="border-t border-slate-100 hover:bg-slate-50/60">
                        <td className="px-5 py-2.5 tabular-nums text-slate-400">{i + 1}</td>
                        <td className="px-3 py-2.5">
                          <div className="flex items-center gap-2 font-medium text-slate-700">
                            {r.FirmName || r.PersonName || '—'}
                            {!r.IsActive && <span className="rounded bg-slate-100 px-1.5 py-0.5 text-[10px] font-semibold text-slate-500">Inactive</span>}
                          </div>
                          <div className="text-xs text-slate-400">{r.MobileNumber}</div>
                        </td>
                        <td className="px-3 py-2.5 text-right tabular-nums text-slate-700">{inr(r.WalletBalance)}</td>
                        <td className={cn('px-3 py-2.5 text-right font-semibold tabular-nums', r.SuccessAmount > 0 ? 'text-success-600' : 'text-slate-400')}>{inr(r.SuccessAmount)}</td>
                        <td className="px-3 py-2.5">
                          <div className="flex items-center gap-2">
                            <div className="h-1.5 flex-1 overflow-hidden rounded-full bg-slate-100">
                              <div className="h-full rounded-full bg-brand-500" style={{ width: `${share}%` }} />
                            </div>
                            <span className="w-9 text-right text-[11px] tabular-nums text-slate-400">{share.toFixed(0)}%</span>
                          </div>
                        </td>
                        <td className="px-5 py-2.5 text-right tabular-nums text-slate-500">{num(r.SuccessCount)}</td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </div>
          )}
        </Section>

        <div className="space-y-4">
          <Section title="Today by service" hint="Network sale, success against failed">
            <ServiceMix items={d?.ServiceSplit ?? []} loading={dash.isLoading} />
          </Section>
          <Section title="Quick actions">
            <QuickLinkGrid links={QUICK_LINKS} />
          </Section>
        </div>
      </div>

      <Section title="Recent transactions" hint="Your network, last 7 days" link={{ to: '/transactions', label: 'View all' }}>
        <RecentTransactions />
      </Section>
    </div>
  );
}

const QUICK_LINKS = [
  { title: 'Fund transfer', to: '/s/Fund/Transfer', icon: Send },
  { title: 'Fund requests', to: '/s/Fund', icon: ArrowDownToLine },
  { title: 'Add user', to: '/s/Users', icon: UserPlus },
  { title: 'Outstanding', to: '/s/Outstanding', icon: HandCoins },
  { title: 'Transaction history', to: '/transactions', icon: History },
  // Their own network is the team table above; the whole-network Downline report is admin-only.
  { title: 'Account statement', to: '/s/AccountStatement', icon: BookOpenText },
];
