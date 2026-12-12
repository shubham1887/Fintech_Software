import { useMemo, useState } from 'react';
import { Link } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import {
  PlusCircle, ArrowLeftRight, Wallet,
  TrendingUp, TrendingDown, BadgeIndianRupee, ArrowDownToLine, ChevronRight, AlertTriangle,
  Search, BookOpenText, ScrollText, History, KeyRound, FileText, Lock, type LucideIcon,
} from 'lucide-react';
import { useLiveWallets } from '@/features/live/useLiveSummary';
import { useOutstandingPosition } from '@/features/live/useOutstandingPosition';
import { getDashboard, getTodaySummary } from '@/api/dashboard.api';
import { fetchCatalog, imageUrl, orderedServices } from '@/api/catalog.api';
import { useAuth } from '@/features/auth/AuthContext';
import { apiDate, inr } from '@/lib/format';
import { isRetailer, UserTypeCode } from '@/lib/roles';
import { cn } from '@/lib/cn';
import { lockMessage, serviceHref, serviceLook } from '@/lib/serviceTiles';
import { QuickServices } from '@/components/dashboard/QuickServices';
import { DashAction, DashHeader, FigureStrip, RecentTransactions, Section, ServiceMix, type Figure } from '@/components/dashboard/DashboardKit';
import { Card, CardBody, CardHeader, CardTitle } from '@/components/ui/Card';
import { Skeleton } from '@/components/ui/Skeleton';


export default function RetailerDashboardPage() {
  const { user } = useAuth();
  const roleId = user?.UserTypeID ?? 0;
  // Only true retail POS roles get the service grid; API users / others get a summary + links.
  const isRetail = roleId === UserTypeCode.Retailer || roleId === UserTypeCode.Client;
  const [dateStr, setDateStr] = useState(() => apiDate(new Date()));
  const date = useMemo(() => new Date(`${dateStr}T00:00:00`), [dateStr]);
  const firstName = user?.PersonName?.split(' ')[0] || user?.FirmName || 'there';

  // Auto-refresh so the dashboard stays in sync with the DB without a manual reload:
  // balances change on every transaction, so poll them and the day's summary periodically.
  // Balances come from the shared live feed — same numbers the header shows, no second poll.
  const wallets = useLiveWallets();
  // A retailer has no downline, so only the payable half of the credit position applies.
  const outstanding = useOutstandingPosition(false);
  const dash = useQuery({ queryKey: ['dashboard', user?.UserTypeID, dateStr], queryFn: () => getDashboard(user?.UserTypeID ?? 0, date), refetchInterval: 30_000 });
  const catalogQ = useQuery({ queryKey: ['service-catalog'], queryFn: fetchCatalog, staleTime: 300_000, enabled: isRetail });
  // Today's account movement — shown to non-retail roles (API user etc.) in place of the grid.
  const summaryQ = useQuery({
    queryKey: ['today-summary', roleId, dateStr],
    queryFn: () => getTodaySummary(roleId, date),
    enabled: !isRetail,
    refetchInterval: 30_000,
  });

  // The live catalog drives the grid — only services the admin keeps active + displayed
  // arrive here (the backend filters for non-admin roles). One flat, admin-ordered grid.
  const [showAll, setShowAll] = useState(false);
  // One flat grid in the ADMIN's order. The catalogue arrives grouped by category and sorted
  // within each group, so flattening it alone produced category-by-category order — a service
  // the admin had moved to position 1 still sat below every service of an earlier category,
  // which is not what "display order" means on a grid that shows no category headings.
  const allServices = useMemo(() => orderedServices(catalogQ.data ?? []), [catalogQ.data]);
  const VISIBLE = 11; // 11 tiles + a "More" tile = two clean rows of 6
  const visibleServices = showAll || allServices.length <= VISIBLE + 1 ? allServices : allServices.slice(0, VISIBLE);

  const d = dash.data;
  const totalBalance = (wallets.data ?? []).reduce((s, w) => s + w.balance, 0);
  const prettyDate = date.toLocaleDateString('en-IN', { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' });
  const refreshing = wallets.isFetching || dash.isFetching;

  const balances: Figure[] = [
    { label: 'Total balance', value: inr(totalBalance), icon: Wallet, tone: 'text-brand-600', strong: true },
    ...(wallets.data ?? []).map((w) => ({ label: w.name, value: inr(w.balance), icon: Wallet, tone: 'text-slate-500' })),
    ...(outstanding.payable > 0
      ? [{
          label: 'Outstanding', value: inr(outstanding.payable),
          sub: outstanding.payableTo ? `Payable to ${outstanding.payableTo}` : 'Payable to your upline',
          icon: AlertTriangle, tone: 'text-warning-600', strong: true, to: '/s/Outstanding',
        }]
      : []),
  ];
  const today: Figure[] = [
    { label: 'Sale', value: inr(d?.TotalSuccessAmount), icon: TrendingUp, tone: 'text-success-600', strong: true },
    { label: 'Failed', value: inr(d?.TotalFailedAmount), icon: TrendingDown, tone: 'text-danger-600' },
    { label: 'Commission earned', value: inr(d?.TotalCommission), icon: BadgeIndianRupee, tone: 'text-brand-600' },
    {
      label: 'Funds received', value: inr(d?.PurchaseAmount),
      sub: d?.PurchaseCount ? `${d.PurchaseCount} credit${d.PurchaseCount === 1 ? '' : 's'}` : undefined,
      icon: ArrowDownToLine, tone: 'text-info-600',
    },
  ];

  return (
    <div className="mx-auto max-w-[1400px] space-y-4">
      <DashHeader
        title={`Hello, ${firstName}`}
        subtitle={`${user?.FirmName ? `${user.FirmName} · ` : ''}${prettyDate}`}
        dateStr={dateStr}
        onDate={setDateStr}
        onRefresh={() => { wallets.refetch(); dash.refetch(); }}
        refreshing={refreshing}
        actions={
          <>
            <DashAction to="/s/WalletTransfer" icon={ArrowLeftRight}>Wallet to wallet</DashAction>
            <DashAction to="/s/Fund/Request" icon={PlusCircle} primary>Request funds</DashAction>
          </>
        }
      />

      {/* A failed read must never render as ₹0.00 — see getMyWallets. */}
      <FigureStrip
        items={balances}
        loading={wallets.isLoading}
        error={wallets.isError ? `Balance unavailable — ${(wallets.error as Error)?.message ?? 'try again'}` : undefined}
        onRetry={() => wallets.refetch()}
      />
      <FigureStrip items={today} loading={dash.isLoading} />

      {isRetailer(roleId) && <QuickServices />}

      {/* Retail POS roles get the service grid; everyone else (API user, etc.) gets a
          Today's Summary + quick links to their reports. */}
      {!isRetail ? (
        <NonRetailHome summary={summaryQ.data ?? []} loading={summaryQ.isLoading} />
      ) : (
      <div className="grid grid-cols-1 gap-4 xl:grid-cols-3">
      {/* Services — live from the admin catalog (icons, on/off and visibility respected) */}
      <Card className="xl:col-span-2">
        <CardHeader>
          <CardTitle>Services</CardTitle>
          <Link to="/transactions" className="flex items-center gap-1 text-sm text-brand-600 hover:text-brand-700">
            Transaction history <ChevronRight className="size-4" />
          </Link>
        </CardHeader>
        <CardBody>
          {catalogQ.isLoading ? (
            <div className="grid grid-cols-3 gap-3 sm:grid-cols-4 md:grid-cols-6">
              {Array.from({ length: 12 }).map((_, i) => <Skeleton key={i} className="h-24 rounded-xl" />)}
            </div>
          ) : allServices.length === 0 ? (
            <p className="py-6 text-center text-sm text-slate-400">No services are enabled for your account yet.</p>
          ) : (
            <div className="grid grid-cols-3 gap-3 sm:grid-cols-4 md:grid-cols-6">
              {visibleServices.map((svc) => {
                const look = serviceLook(svc.Name);
                const img = imageUrl(svc.ServiceImagePath);
                const tile = (
                  <>
                    <span className={cn('relative grid size-13 place-items-center overflow-hidden rounded-2xl shadow-sm ring-1 ring-black/[0.04] transition-transform', svc.IsLocked ? 'bg-slate-100' : 'group-hover:scale-105', img && !svc.IsLocked ? 'bg-white' : !img && !svc.IsLocked ? look.tone : '')}>
                      {img
                        ? <img src={img} alt="" className={cn('size-full object-contain p-2', svc.IsLocked && 'opacity-40 grayscale')} />
                        : <look.icon className={cn('size-6', svc.IsLocked && 'text-slate-400')} />}
                      {svc.IsLocked && (
                        <span className="absolute inset-0 grid place-items-center bg-slate-900/5">
                          <Lock className="size-4 text-slate-500" />
                        </span>
                      )}
                    </span>
                    <span className={cn('line-clamp-2 text-xs font-medium leading-tight', svc.IsLocked ? 'text-slate-400' : 'text-slate-600')}>{svc.Name}</span>
                  </>
                );
                // A locked service stays on the grid so the retailer can see it exists, but it
                // doesn't open - the API refuses it anyway. The reason comes from the server, so a
                // service held back only by a pending KYC says so (the user can clear that
                // themselves) rather than reading as an admin lock they can do nothing about.
                if (svc.IsLocked) {
                  return (
                    <div
                      key={svc.ServiceID}
                      title={
                        lockMessage(svc.LockReason)
                      }
                      className="flex cursor-not-allowed flex-col items-center gap-2.5 rounded-2xl p-3.5 text-center"
                    >
                      {tile}
                    </div>
                  );
                }
                return (
                  <Link
                    key={svc.ServiceID}
                    to={serviceHref(svc.Name)}
                    className="group flex flex-col items-center gap-2.5 rounded-2xl p-3.5 text-center transition-all hover:-translate-y-0.5 hover:bg-brand-50/50"
                  >
                    {tile}
                  </Link>
                );
              })}
              {allServices.length > VISIBLE + 1 && (
                <button
                  type="button"
                  onClick={() => setShowAll((v) => !v)}
                  className="group flex flex-col items-center gap-2.5 rounded-2xl p-3.5 text-center transition-all hover:-translate-y-0.5 hover:bg-brand-50/50"
                >
                  <span className="grid size-13 place-items-center rounded-2xl bg-slate-100 text-slate-500 shadow-sm ring-1 ring-black/[0.04] transition-transform group-hover:scale-105">
                    {showAll ? <ChevronRight className="size-6 -rotate-90" /> : <span className="font-display text-sm font-bold">+{allServices.length - VISIBLE}</span>}
                  </span>
                  <span className="text-xs font-medium leading-tight text-slate-600">{showAll ? 'Show less' : 'View all'}</span>
                </button>
              )}
            </div>
          )}
        </CardBody>
      </Card>
      <Section title="Today by service" hint="Success against failed, by amount" link={{ to: '/transactions', label: 'History' }}>
        <ServiceMix items={d?.ServiceSplit ?? []} loading={dash.isLoading} />
      </Section>
      </div>
      )}

      <Section title="Recent transactions" hint="Your last 7 days" link={{ to: '/transactions', label: 'View all' }}>
        <RecentTransactions />
      </Section>
    </div>
  );
}

/** Quick links for non-retail roles (API user, field officers) — reports they can reach. */
const QUICK_LINKS: { title: string; to: string; icon: LucideIcon }[] = [
  { title: 'Wallet to Wallet', to: '/s/WalletTransfer', icon: ArrowLeftRight },
  { title: 'Quick Search', to: '/s/Search', icon: Search },
  { title: 'Sales by User', to: '/s/UserwiseSale', icon: TrendingUp },
  { title: 'Daybook', to: '/s/Daybook/Report', icon: ScrollText },
  { title: 'Ledger', to: '/s/UserLedger', icon: BookOpenText },
  { title: 'Transaction History', to: '/transactions', icon: History },
  { title: 'API Access', to: '/s/ApiAccess', icon: KeyRound },
  { title: 'API Documentation', to: '/s/ApiDocs', icon: FileText },
];

/** Today's account movement + quick links — the non-retail home body. */
function NonRetailHome({ summary, loading }: { summary: { Type: string; TotalAmount: number }[]; loading: boolean }) {
  return (
    <div className="grid grid-cols-1 gap-4 lg:grid-cols-3">
      <Card className="lg:col-span-2">
        <CardHeader>
          <CardTitle>Today's Summary</CardTitle>
          <span className="text-xs text-slate-400">Your account movement for today, across every wallet</span>
        </CardHeader>
        <CardBody className="p-0">
          {loading ? (
            <div className="space-y-2 p-5">{Array.from({ length: 5 }).map((_, i) => <Skeleton key={i} className="h-6 rounded" />)}</div>
          ) : summary.length === 0 ? (
            <p className="py-10 text-center text-sm text-slate-400">No account movement today.</p>
          ) : (
            <div className="grid grid-cols-1 gap-x-10 px-5 py-2 sm:grid-cols-2">
              {summary.map((s, i) => {
                const t = s.Type.toLowerCase();
                const isTotal = t.includes('opening') || t.includes('closing');
                const isIn = (t.includes('success') || t === 'commission') && s.TotalAmount > 0;
                const isOut = (t.includes('refund') || t.includes('deducted') || t.includes('pending')) && s.TotalAmount > 0;
                return (
                  <div key={`${s.Type}-${i}`} className="flex items-center justify-between border-b border-slate-100 py-2.5 text-sm last:border-0 sm:[&:nth-last-child(2)]:border-0">
                    <span className={cn('text-slate-500', isTotal && 'font-semibold text-slate-800')}>{s.Type}</span>
                    <span className={cn('font-medium tabular-nums text-slate-700', isTotal && 'font-display font-bold text-slate-900', isIn && 'text-success-600', isOut && 'text-danger-600')}>
                      {inr(s.TotalAmount)}
                    </span>
                  </div>
                );
              })}
            </div>
          )}
        </CardBody>
      </Card>

      <Card>
        <CardHeader>
          <CardTitle>Quick Links</CardTitle>
        </CardHeader>
        <CardBody className="p-2">
          <nav>
            {QUICK_LINKS.map((q) => (
              <Link
                key={q.to}
                to={q.to}
                className="group flex items-center justify-between rounded-lg px-3 py-2.5 text-sm text-slate-600 transition-colors hover:bg-slate-50 hover:text-brand-700"
              >
                <span className="flex items-center gap-2.5">
                  <q.icon className="size-4 text-slate-400 transition-colors group-hover:text-brand-600" />
                  {q.title}
                </span>
                <ChevronRight className="size-4 text-slate-300 transition-transform group-hover:translate-x-0.5 group-hover:text-brand-400" />
              </Link>
            ))}
          </nav>
        </CardBody>
      </Card>
    </div>
  );
}
