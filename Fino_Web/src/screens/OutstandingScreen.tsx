import { useEffect, useMemo, useState } from 'react';
import { useQuery, useMutation, useQueryClient } from '@tanstack/react-query';
import { format } from 'date-fns';
import {
  AlertTriangle, ArrowLeft, ChevronRight, Clock, FileText, HandCoins, RefreshCw, Search as SearchIcon, RotateCcw, Plus,
  MessageSquare, ShieldCheck, ToggleRight, Users,
} from 'lucide-react';
import { apiPost } from '@/lib/apiClient';
import { fetchList } from '@/api/list.api';
import { inr } from '@/lib/format';
import { getField } from '@/lib/row';
import { cn } from '@/lib/cn';
import { useAuth } from '@/features/auth/AuthContext';
import { isAdminTier, isRetailer, UserTypeCode } from '@/lib/roles';
import { MyOutstandingPanel } from './MyOutstandingCard';
import { useToast } from '@/components/ui/Toast';
import { PageHeader } from '@/components/ui/PageHeader';
import { Card } from '@/components/ui/Card';
import { Button } from '@/components/ui/Button';
import { Input } from '@/components/ui/Input';
import { Select } from '@/components/ui/Select';
import { Modal } from '@/components/ui/Modal';
import { Autocomplete, type AutocompleteOption } from '@/components/ui/Autocomplete';
import { EmptyState } from '@/components/ui/EmptyState';
import { Skeleton } from '@/components/ui/Skeleton';
import { StatTile, STAT_STRIP } from '@/components/ui/StatTile';

import { pickIcon } from '@/components/layout/iconMap';
import { OutstandingStatement } from './OutstandingStatement';
import type { CustomScreenProps } from './registry';

type Row = Record<string, unknown>;

/**
 * Outstanding — who owes how much, and the statement behind each figure.
 *
 * What the number means: a fund request or transfer whose Mode is "Credit" funds the receiver's
 * wallet AND records the same amount as a debt to the upline who approved it. Which wallet the
 * money went into does not matter — the debt is to a person. Reversing the funds takes the debt
 * with them; recording a collection here reduces it.
 *
 * Scoping is done by the server from the signed token. The list is the caller's DIRECT downline
 * (the people who owe the caller); a downline's own users appear only when the caller opens that
 * user. The statement opens as its own page with date filters, not in a dialog.
 *
 * Endpoints: CashCollection/OutstandingReport, /Statement, /Add, /SetLimit, /SendCollectionMessage.
 */
export function OutstandingScreen({ def }: CustomScreenProps) {
  const qc = useQueryClient();
  const toast = useToast();
  const { user } = useAuth();
  const roleId = Number(user?.UserTypeID ?? 0);
  const isAdmin = isAdminTier(roleId);
  const currentUserId = Number(user?.UserID ?? 0);
  // A retailer has nobody under them, so "who owes me" can only ever be empty for them.
  const hasDownline = !isRetailer(roleId);

  const [search, setSearch] = useState('');
  const [applied, setApplied] = useState('');
  const [showAll, setShowAll] = useState(false);
  /** Drill-down trail: the users whose direct downline is being looked at (empty = my own). */
  const [trail, setTrail] = useState<{ id: number; name: string }[]>([]);
  const parentUserId = trail.length ? trail[trail.length - 1].id : 0;

  /** The user whose statement is open — a full page, not a dialog. */
  const [viewing, setViewing] = useState<Row | null>(null);
  const [collecting, setCollecting] = useState<Row | null>(null);
  const [limiting, setLimiting] = useState<Row | null>(null);
  /** The cash-collection access list (every user in the network, with an on/off switch). */
  const [managingAccess, setManagingAccess] = useState(false);
  /** Distributor tiers: the downline list, or their own ledger with their upline. */
  const [tab, setTab] = useState<'downline' | 'mine'>('downline');
  // Admin, support and the accountant run the system and hold no wallet, so they never owe
  // anybody: "My outstanding" is meaningless for them and is not shown.
  const isSystemRole = isAdmin || roleId === UserTypeCode.Accountant;

  const { data: defaultLimit = 0 } = useQuery({
    queryKey: ['default-credit-limit'],
    enabled: isAdmin,
    staleTime: 300_000,
    queryFn: async () => {
      const rows = await fetchList('SettingMaster/GetAll', { PageNumber: 1, PageSize: 500 });
      const row = rows.find((r) => String(getField(r, 'Key') ?? '') === 'DefaultCreditLimit');
      if (!row) return 0;
      return getField(row, 'IsOn') === true ? Number(getField(row, 'Value') ?? 0) || 0 : 0;
    },
  });

  const { data: wrapper, isFetching, refetch } = useQuery({
    queryKey: ['outstanding-report', applied, parentUserId, showAll],
    enabled: hasDownline, // a retailer has nobody under them — the list is never drawn
    queryFn: async () => {
      const res = await apiPost<Record<string, unknown>>('CashCollection/OutstandingReport', {
        UserID: 0, SearchText: applied, TakeCount: 0, SkipCount: 0, IsExcelDownload: false,
        ParentUserID: parentUserId, ShowAll: showAll,
      });
      if (!res.ok) throw new Error(res.message || 'Could not load outstanding balances.');
      return (res.data ?? {}) as Record<string, unknown>;
    },
  });

  const rows = useMemo(() => {
    const d = wrapper ? getField(wrapper, 'data', 'Data') : null;
    return Array.isArray(d) ? (d as Row[]) : [];
  }, [wrapper]);
  const num = (k: string) => Number(getField(wrapper ?? {}, k) ?? 0);
  const totalOutstanding = num('TotalOutstanding');
  const withBalance = rows.filter((r) => Number(getField(r, 'Outstanding') ?? 0) > 0).length;
  const overLimit = num('OverLimitCount');
  const ageing: [string, number][] = [
    ['0–30 days', num('TotalAge0To30')], ['31–60', num('TotalAge31To60')],
    ['61–90', num('TotalAge61To90')], ['90+', num('TotalAge90Plus')],
  ];

  const refreshAll = () => {
    qc.invalidateQueries({ queryKey: ['outstanding-report'] });
    qc.invalidateQueries({ queryKey: ['outstanding-statement'] });
    qc.invalidateQueries({ queryKey: ['live-summary'] });
  };

  const remind = useMutation({
    mutationFn: (userId: number) => apiPost('CashCollection/SendCollectionMessage', { UserID: userId }),
    onSuccess: (res) => (res.ok ? toast.success('Reminder sent.') : toast.error(res.message || 'The reminder could not be sent.')),
    onError: (e: Error) => toast.error(e.message),
  });

  const access = useMutation({
    mutationFn: (v: { userId: number; enabled: boolean }) =>
      apiPost('CashCollection/SetAccess', { UserID: v.userId, Enabled: v.enabled }),
    onSuccess: (res, v) => {
      if (!res.ok) { toast.error(res.message || 'Could not change cash-collection access.'); return; }
      toast.success(v.enabled ? 'Cash collection enabled for this user.' : 'Cash collection disabled for this user.');
      refreshAll();
    },
    onError: (e: Error) => toast.error(e.message),
  });

  const runSearch = () => setApplied(search.trim());
  const reset = () => { setSearch(''); setApplied(''); };
  const nameOf = (r: Row) => String(getField(r, 'FirmName') || getField(r, 'UserName') || '');

  // ── Cash-collection access: its own page ───────────────────────────────────────────
  if (managingAccess && isAdmin) {
    return <CashAccessPage onBack={() => { setManagingAccess(false); refreshAll(); }} titleIcon={pickIcon(def.title)} />;
  }

  // ── Statement: its own page, with its own filters ─────────────────────────────────
  if (viewing) {
    const vid = Number(getField(viewing, 'UserID') ?? 0);
    return (
      <>
        <PageHeader
          title={`Outstanding statement — ${nameOf(viewing)}`}
          subtitle={[getField(viewing, 'UserType'), getField(viewing, 'MobileNumber'),
            getField(viewing, 'ParentName') ? `owes ${String(getField(viewing, 'ParentName'))}` : '']
            .filter(Boolean).map(String).join(' · ')}
          icon={pickIcon(def.title)}
          actions={
            <div className="flex flex-wrap items-center gap-2">
              <Button variant="outline" size="sm" onClick={() => setViewing(null)}>
                <ArrowLeft className="size-4" /> Back to outstanding
              </Button>
              <Button size="sm" onClick={() => setCollecting(viewing)} disabled={Number(getField(viewing, 'Outstanding') ?? 0) <= 0}>
                <Plus className="size-4" /> Record collection
              </Button>
            </div>
          }
        />
        <Card className="p-4">
          <OutstandingStatement userId={vid} />
        </Card>
        {collecting && (
          <CollectionModal row={collecting} onClose={() => setCollecting(null)} onDone={() => { setCollecting(null); refreshAll(); }} />
        )}
      </>
    );
  }

  const columns = ['User', 'Owes to', 'Outstanding', 'Credit limit', 'Utilisation', 'Last movement', 'Cash collection', 'Actions'];

  // ── Retailer: their own ledger IS the page ─────────────────────────────────────────
  // Nobody owes a retailer, so the downline list could only ever be an empty table under the
  // header. They get what they asked this menu for: what they owe, to whom, and every entry.
  if (!hasDownline) {
    return (
      <>
        <PageHeader
          title={def.title}
          subtitle="What you owe your upline, your credit limit, and every entry behind it"
          icon={pickIcon(def.title)}
          actions={
            <Button variant="outline" size="sm" onClick={refreshAll}>
              <RefreshCw className="size-4" />
              Refresh
            </Button>
          }
        />
        <MyOutstandingPanel userId={currentUserId} />
      </>
    );
  }

  return (
    <>
      <PageHeader
        title={def.title}
        subtitle={tab === 'mine'
          ? 'What you owe your upline, and every entry behind it'
          : trail.length
            ? `Direct users under ${trail[trail.length - 1].name}`
            : 'Your direct users — open one to see the users under them'}
        icon={pickIcon(def.title)}
        actions={
          <div className="flex items-center gap-2">
            {isAdmin && (
              <>
                <Button variant="outline" size="sm" onClick={() => setManagingAccess(true)}>
                  <ToggleRight className="size-4" />
                  Cash collection access
                </Button>
                <Button variant="outline" size="sm" onClick={() => setLimiting({})}>
                  <ShieldCheck className="size-4" />
                  Set credit limit
                </Button>
              </>
            )}
            <Button variant="outline" size="sm" onClick={() => refetch()} loading={isFetching}>
              <RefreshCw className="size-4" />
              Refresh
            </Button>
          </div>
        }
      />

      {/* A distributor / super distributor is on both sides of credit: owed by their users, and
          owing their own upline. Two tabs, so each report gets the whole page. */}
      {!isSystemRole && (
        <div role="tablist" aria-label="Outstanding view" className="mb-4 inline-flex rounded-lg border border-slate-200 bg-white p-1">
          {([['downline', 'Owed to me'], ['mine', 'My outstanding']] as const).map(([key, label]) => (
            <button
              key={key}
              type="button"
              role="tab"
              aria-selected={tab === key}
              onClick={() => setTab(key)}
              className={cn(
                'rounded-md px-4 py-1.5 text-sm font-medium transition-colors',
                tab === key ? 'bg-brand-600 text-white shadow-sm' : 'text-slate-600 hover:bg-slate-50',
              )}
            >
              {label}
            </button>
          ))}
        </div>
      )}

      {!isSystemRole && tab === 'mine' && <MyOutstandingPanel userId={currentUserId} />}

      {tab === 'downline' && (
        <>
          {/* One compact strip, the same as the report screens — not four oversized boxes. */}
          <div className={cn(STAT_STRIP, 'mb-4 grid-cols-2 lg:grid-cols-7')}>
            <StatTile label="Total outstanding" value={inr(totalOutstanding)} icon={HandCoins} tone="text-warning-600" loading={isFetching && !wrapper} />
            <StatTile label="Accounts owing" value={withBalance} icon={Users} tone="text-brand-600" loading={isFetching && !wrapper} />
            <StatTile label="Over limit" value={overLimit} icon={AlertTriangle} tone={overLimit > 0 ? 'text-danger-600' : 'text-slate-400'} loading={isFetching && !wrapper} />
            {ageing.map(([l, v]) => (
              <StatTile key={l} label={`Ageing ${l}`} value={inr(v)} icon={Clock}
                tone={v > 0 && l === '90+' ? 'text-danger-600' : 'text-slate-400'} loading={isFetching && !wrapper} />
            ))}
          </div>

          <Card className="overflow-hidden">
            <div className="flex flex-wrap items-center justify-between gap-x-6 gap-y-3 border-b border-slate-100 px-5 py-3.5">
              <nav className="flex flex-wrap items-center gap-1 text-sm" aria-label="Network level">
                <button type="button" onClick={() => setTrail([])}
                  className={cn('rounded px-1.5 py-0.5 font-medium', trail.length ? 'text-brand-600 hover:bg-brand-50' : 'text-slate-800')}>
                  My users
                </button>
                {trail.map((t, i) => (
                  <span key={t.id} className="flex items-center gap-1">
                    <ChevronRight className="size-3.5 text-slate-300" />
                    <button type="button" onClick={() => setTrail(trail.slice(0, i + 1))}
                      className={cn('rounded px-1.5 py-0.5 font-medium', i < trail.length - 1 ? 'text-brand-600 hover:bg-brand-50' : 'text-slate-800')}>
                      {t.name}
                    </button>
                  </span>
                ))}
              </nav>
              <form onSubmit={(e) => { e.preventDefault(); runSearch(); }} className="flex flex-1 flex-wrap items-center justify-end gap-2">
                <label className="mr-1 flex items-center gap-1.5 whitespace-nowrap text-xs text-slate-500">
                  <input type="checkbox" checked={showAll} onChange={(e) => setShowAll(e.target.checked)} className="size-3.5 rounded border-slate-300" />
                  Show ₹0.00 accounts
                </label>
                <Input placeholder="Search firm / person / mobile" value={search} onChange={(e) => setSearch(e.target.value)} className="w-56" />
                <Button type="submit" size="sm" loading={isFetching}><SearchIcon className="size-4" /> Search</Button>
                {applied && <Button type="button" size="sm" variant="outline" onClick={reset}><RotateCcw className="size-4" /></Button>}
              </form>
            </div>

            <div className="overflow-x-auto">
              <table className="w-full min-w-[1080px] border-collapse text-sm">
                <thead>
                  <tr className="border-b border-slate-200 bg-slate-50/80 text-xs font-semibold uppercase tracking-wide text-slate-500">
                    {columns.map((h) => (
                      <th key={h} className={cn('whitespace-nowrap px-4 py-3',
                        ['Outstanding', 'Credit limit', 'Actions'].includes(h) ? 'text-right' : 'text-left')}>{h}</th>
                    ))}
                  </tr>
                </thead>
                <tbody>
                  {isFetching && rows.length === 0 ? (
                    Array.from({ length: 5 }).map((_, r) => (
                      <tr key={r} className="border-b border-slate-100 last:border-0">
                        {columns.map((__, c) => <td key={c} className="px-4 py-3"><Skeleton className="h-4 w-full max-w-[110px]" /></td>)}
                      </tr>
                    ))
                  ) : rows.length === 0 ? (
                    <tr>
                      <td colSpan={columns.length}>
                        <EmptyState
                          title={applied ? 'No user matches the search' : 'Nothing outstanding here'}
                          description={isAdmin
                            ? 'No direct user carries a balance or has cash collection switched on. Tick "Show ₹0.00 accounts" to list every direct user and switch it on for the ones you choose.'
                            : 'None of your direct users is carrying a credit balance.'}
                        />
                      </td>
                    </tr>
                  ) : (
                    rows.map((row, i) => {
                      const userId = Number(getField(row, 'UserID') ?? 0);
                      const owed = Number(getField(row, 'Outstanding') ?? 0);
                      const limit = Number(getField(row, 'MaxOutstanding') ?? 0);
                      const available = Number(getField(row, 'AvailableCredit') ?? 0);
                      const enabled = getField(row, 'IsCashCollectionEnabled') === true;
                      const kids = Number(getField(row, 'DirectDownlineCount') ?? 0);
                      const used = limit > 0 ? Math.min(100, Math.round((owed / limit) * 100)) : (owed > 0 ? 100 : 0);
                      const last = String(getField(row, 'LastMovementDate') ?? '');
                      const lastDate = last ? new Date(last) : null;
                      return (
                        <tr key={userId || i} className="border-b border-slate-100 transition-colors last:border-0 hover:bg-slate-50/60">
                          <td className="px-4 py-3">
                            <button type="button" className="text-left font-medium text-slate-800 hover:text-brand-600" onClick={() => setViewing(row)}>
                              {nameOf(row) || '—'}
                            </button>
                            <div className="text-xs text-slate-500">
                              {String(getField(row, 'MobileNumber') ?? '')}
                              {getField(row, 'UserType') ? ` · ${String(getField(row, 'UserType'))}` : ''}
                            </div>
                            {kids > 0 && (
                              <button type="button" onClick={() => setTrail([...trail, { id: userId, name: nameOf(row) }])}
                                className="mt-0.5 inline-flex items-center gap-0.5 text-[11px] font-medium text-brand-600 hover:underline">
                                {kids} user{kids === 1 ? '' : 's'} under them <ChevronRight className="size-3" />
                              </button>
                            )}
                          </td>
                          <td className="whitespace-nowrap px-4 py-3 text-slate-600">{String(getField(row, 'ParentName') || '—')}</td>
                          <td className={cn('whitespace-nowrap px-4 py-3 text-right font-semibold tabular-nums', owed > 0 ? 'text-warning-600' : 'text-slate-400')}>
                            {inr(owed)}
                          </td>
                          <td className="whitespace-nowrap px-4 py-3 text-right tabular-nums text-slate-600">
                            {limit > 0 ? inr(limit) : <span className="text-slate-400">No credit</span>}
                          </td>
                          <td className="px-4 py-3">
                            <div className="flex items-center gap-2">
                              <div className="h-1.5 w-24 overflow-hidden rounded-full bg-slate-100">
                                <div className={cn('h-full rounded-full', used >= 100 ? 'bg-danger-500' : used >= 75 ? 'bg-warning-500' : 'bg-success-500')} style={{ width: `${used}%` }} />
                              </div>
                              <span className="whitespace-nowrap text-xs tabular-nums text-slate-500">
                                {limit > 0 ? (owed > limit ? 'Over limit' : `${inr(available)} free`) : '—'}
                              </span>
                            </div>
                          </td>
                          <td className="whitespace-nowrap px-4 py-3 text-xs text-slate-500">
                            {lastDate && Number.isFinite(lastDate.getTime()) && lastDate.getFullYear() > 2000 ? format(lastDate, 'dd MMM yy, HH:mm') : '—'}
                          </td>
                          <td className="px-4 py-3">
                            {isAdmin ? (
                              <button
                                type="button"
                                role="switch"
                                aria-checked={enabled}
                                disabled={access.isPending}
                                onClick={() => access.mutate({ userId, enabled: !enabled })}
                                title={enabled ? 'Cash collection is ON for this user. Click to switch off.' : 'Give this user the cash-collection (credit) facility.'}
                                className="inline-flex items-center gap-2 text-xs font-medium"
                              >
                                <span className={cn('relative inline-flex h-5 w-9 items-center rounded-full transition-colors', enabled ? 'bg-success-500' : 'bg-slate-300')}>
                                  <span className={cn('inline-block size-4 rounded-full bg-white shadow transition-transform', enabled ? 'translate-x-4' : 'translate-x-0.5')} />
                                </span>
                                <span className={enabled ? 'text-success-700' : 'text-slate-500'}>{enabled ? 'On' : 'Off'}</span>
                              </button>
                            ) : (
                              <span className={cn('rounded-full px-2 py-0.5 text-[11px] font-medium', enabled ? 'bg-success-50 text-success-700' : 'bg-slate-100 text-slate-500')}>
                                {enabled ? 'On' : 'Off'}
                              </span>
                            )}
                          </td>
                          <td className="whitespace-nowrap px-4 py-3 text-right">
                            <div className="flex items-center justify-end gap-1.5">
                              <IconBtn title="Open statement" onClick={() => setViewing(row)}><FileText className="size-3.5" /></IconBtn>
                              <IconBtn title="Record a collection" onClick={() => setCollecting(row)} disabled={owed <= 0}><Plus className="size-3.5" /></IconBtn>
                              <IconBtn title="Send a reminder now" onClick={() => remind.mutate(userId)} disabled={owed <= 0 || remind.isPending}><MessageSquare className="size-3.5" /></IconBtn>
                              {isAdmin && <IconBtn title="Set credit limit" onClick={() => setLimiting(row)}><ShieldCheck className="size-3.5" /></IconBtn>}
                            </div>
                          </td>
                        </tr>
                      );
                    })
                  )}
                </tbody>
              </table>
            </div>
          </Card>
        </>
      )}

      {collecting && (
        <CollectionModal row={collecting} onClose={() => setCollecting(null)} onDone={() => { setCollecting(null); refreshAll(); }} />
      )}

      {limiting && (
        <CreditLimitModal
          row={limiting}
          defaultLimit={defaultLimit}
          onClose={() => setLimiting(null)}
          onDone={() => { setLimiting(null); refreshAll(); }}
        />
      )}
    </>
  );
}

/**
 * Who has the cash-collection (credit) facility, across the whole network, with one switch per
 * user. Opened from "Cash collection access" next to "Set credit limit": the main Outstanding list
 * shows only direct users who owe something, so switching the facility on for anybody else used
 * to mean ticking "show zero accounts" and drilling down level by level.
 *
 * Admin, support and the accountant are never listed (the server leaves them out): they hold no
 * wallet and never take funds on credit.
 */
function CashAccessPage({ onBack, titleIcon }: { onBack: () => void; titleIcon: ReturnType<typeof pickIcon> }) {
  const toast = useToast();
  const qc = useQueryClient();
  const [search, setSearch] = useState('');
  const [filter, setFilter] = useState<'all' | 'on' | 'off'>('all');

  const { data: list = [], isFetching, refetch } = useQuery({
    queryKey: ['cash-access-list'],
    queryFn: async () => {
      const res = await apiPost<Record<string, unknown>>('CashCollection/OutstandingReport', {
        UserID: 0, SearchText: '', TakeCount: 0, SkipCount: 0, IsExcelDownload: false,
        ParentUserID: 0, ShowAll: true, WholeNetwork: true,
      });
      if (!res.ok) throw new Error(res.message || 'Could not load users.');
      const d = getField((res.data ?? {}) as Row, 'data', 'Data');
      return Array.isArray(d) ? (d as Row[]) : [];
    },
  });

  const access = useMutation({
    mutationFn: (v: { userId: number; enabled: boolean }) =>
      apiPost('CashCollection/SetAccess', { UserID: v.userId, Enabled: v.enabled }),
    onSuccess: (res, v) => {
      if (!res.ok) { toast.error(res.message || 'Could not change cash-collection access.'); return; }
      toast.success(v.enabled ? 'Cash collection switched on.' : 'Cash collection switched off.');
      qc.invalidateQueries({ queryKey: ['cash-access-list'] });
    },
    onError: (e: Error) => toast.error(e.message),
  });

  const q = search.trim().toLowerCase();
  const rows = list.filter((r) => {
    const on = getField(r, 'IsCashCollectionEnabled') === true;
    if (filter === 'on' && !on) return false;
    if (filter === 'off' && on) return false;
    if (!q) return true;
    return ['FirmName', 'PersonName', 'MobileNumber', 'UserType', 'ParentName']
      .some((k) => String(getField(r, k) ?? '').toLowerCase().includes(q));
  });
  const onCount = list.filter((r) => getField(r, 'IsCashCollectionEnabled') === true).length;

  return (
    <>
      <PageHeader
        title="Cash collection access"
        subtitle="Switch the credit (cash-collection) facility on or off for any user in the network"
        icon={titleIcon}
        actions={
          <div className="flex items-center gap-2">
            <Button variant="outline" size="sm" onClick={onBack}><ArrowLeft className="size-4" /> Back to outstanding</Button>
            <Button variant="outline" size="sm" onClick={() => refetch()} loading={isFetching}><RefreshCw className="size-4" /> Refresh</Button>
          </div>
        }
      />

      <div className={cn(STAT_STRIP, 'mb-4 grid-cols-3')}>
        <StatTile label="Users" value={list.length} icon={Users} tone="text-brand-600" loading={isFetching && list.length === 0} />
        <StatTile label="Access on" value={onCount} icon={ToggleRight} tone="text-success-600" loading={isFetching && list.length === 0} />
        <StatTile label="Access off" value={list.length - onCount} icon={ToggleRight} tone="text-slate-400" loading={isFetching && list.length === 0} />
      </div>

      <Card className="overflow-hidden">
        <div className="flex flex-wrap items-center justify-between gap-3 border-b border-slate-100 px-5 py-3.5">
          <div className="inline-flex rounded-lg border border-slate-200 bg-slate-50 p-0.5 text-xs font-medium">
            {(['all', 'on', 'off'] as const).map((f) => (
              <button key={f} type="button" onClick={() => setFilter(f)}
                className={cn('rounded-md px-3 py-1.5 capitalize', filter === f ? 'bg-white text-slate-900 shadow-sm' : 'text-slate-500 hover:text-slate-700')}>
                {f === 'all' ? 'All' : f === 'on' ? 'Access on' : 'Access off'}
              </button>
            ))}
          </div>
          <Input placeholder="Search firm / person / mobile / role" value={search} onChange={(e) => setSearch(e.target.value)} className="w-72" />
        </div>
        <div className="overflow-x-auto">
          <table className="w-full min-w-[820px] border-collapse text-sm">
            <thead>
              <tr className="border-b border-slate-200 bg-slate-50/80 text-left text-xs font-semibold uppercase tracking-wide text-slate-500">
                <th className="w-12 px-4 py-3">#</th>
                <th className="px-4 py-3">User</th>
                <th className="px-4 py-3">Role</th>
                <th className="px-4 py-3">Under</th>
                <th className="px-4 py-3 text-right">Outstanding</th>
                <th className="px-4 py-3 text-right">Credit limit</th>
                <th className="px-4 py-3">Cash collection</th>
              </tr>
            </thead>
            <tbody>
              {isFetching && list.length === 0 ? (
                Array.from({ length: 6 }).map((_, r) => (
                  <tr key={r} className="border-b border-slate-100">
                    {Array.from({ length: 7 }).map((__, c) => <td key={c} className="px-4 py-3"><Skeleton className="h-4 w-full max-w-[110px]" /></td>)}
                  </tr>
                ))
              ) : rows.length === 0 ? (
                <tr><td colSpan={7}><EmptyState title="No users" description={q ? 'No user matches the search.' : 'Nobody in this view.'} /></td></tr>
              ) : rows.map((r, i) => {
                const userId = Number(getField(r, 'UserID') ?? 0);
                const on = getField(r, 'IsCashCollectionEnabled') === true;
                const owed = Number(getField(r, 'Outstanding') ?? 0);
                const limit = Number(getField(r, 'MaxOutstanding') ?? 0);
                const busy = access.isPending && access.variables?.userId === userId;
                return (
                  <tr key={userId || i} className="border-b border-slate-100 last:border-0 hover:bg-slate-50/60">
                    <td className="px-4 py-3 tabular-nums text-slate-400">{i + 1}</td>
                    <td className="px-4 py-3">
                      <div className="font-medium text-slate-800">{String(getField(r, 'FirmName') || getField(r, 'PersonName') || '—')}</div>
                      <div className="text-xs text-slate-500">{String(getField(r, 'MobileNumber') ?? '')}</div>
                    </td>
                    <td className="px-4 py-3 text-slate-600">{String(getField(r, 'UserType') || '—')}</td>
                    <td className="px-4 py-3 text-slate-600">{String(getField(r, 'ParentName') || '—')}</td>
                    <td className={cn('whitespace-nowrap px-4 py-3 text-right tabular-nums', owed > 0 ? 'font-semibold text-warning-600' : 'text-slate-400')}>{inr(owed)}</td>
                    <td className="whitespace-nowrap px-4 py-3 text-right tabular-nums text-slate-600">{limit > 0 ? inr(limit) : '—'}</td>
                    <td className="px-4 py-3">
                      <button type="button" role="switch" aria-checked={on} disabled={busy}
                        onClick={() => access.mutate({ userId, enabled: !on })}
                        className="inline-flex items-center gap-2 text-xs font-medium disabled:opacity-60">
                        <span className={cn('relative inline-flex h-5 w-9 items-center rounded-full transition-colors', on ? 'bg-success-500' : 'bg-slate-300')}>
                          <span className={cn('inline-block size-4 rounded-full bg-white shadow transition-transform', on ? 'translate-x-4' : 'translate-x-0.5')} />
                        </span>
                        <span className={on ? 'text-success-700' : 'text-slate-500'}>{on ? 'Active' : 'Inactive'}</span>
                      </button>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
        {rows.length > 0 && (
          <div className="border-t border-slate-100 bg-slate-50/40 px-4 py-2.5 text-xs text-slate-500">
            Showing <span className="font-semibold tabular-nums text-slate-700">{rows.length}</span> of {list.length} users
          </div>
        )}
      </Card>
    </>
  );
}

/**
 * Recording a payment, laid out like the fund-request form because it is the same act from the
 * other side: money changed hands and the books have to say so.
 *
 * The MPIN is required by the server, not decoration — it is what makes this the collector's own
 * act rather than a session someone walked up to at a busy counter.
 */
function CollectionModal({ row, onClose, onDone }: { row: Row; onClose: () => void; onDone: () => void }) {
  const toast = useToast();
  const userId = Number(getField(row, 'UserID') ?? 0);
  const owed = Number(getField(row, 'Outstanding') ?? 0);

  const [amount, setAmount] = useState('');
  const [payMode, setPayMode] = useState('');
  const [utr, setUtr] = useState('');

  // "Received by" offers the same payment modes as a Fund Request (admin → Payment Modes), so a
  // collection and the request it settles are recorded in the same words and the two reports
  // line up. It used to be a hard-coded Cash / Bank / UPI / Cheque / Other list that matched
  // nothing the admin had configured. "Credit" is left out: a collection is money actually
  // received, and recording one "on credit" would be a debt paid with more debt.
  const { data: modeRows = [], isLoading: modesLoading } = useQuery({
    queryKey: ['fund-modes'], staleTime: 300_000,
    queryFn: () => fetchList('Mode/GetActive', {}),
  });
  // Name -> ModeID, first one wins, so the Sub Mode list can be fetched for the chosen mode.
  const modeIdByName = useMemo(() => {
    const byKey = new Map<string, { name: string; id: number }>();
    for (const r of modeRows) {
      const name = String(getField(r, 'ModeName', 'Name') ?? '').trim();
      const id = Number(getField(r, 'ModeID') ?? 0);
      if (name && !/credit/i.test(name) && !byKey.has(name.toLowerCase())) byKey.set(name.toLowerCase(), { name, id });
    }
    return byKey;
  }, [modeRows]);
  const modeNames = useMemo(() => [...modeIdByName.values()].map((m) => m.name), [modeIdByName]);
  // First mode preselected once the list arrives, in the admin's own order.
  useEffect(() => {
    if (!payMode && modeNames.length > 0) setPayMode(modeNames[0]);
  }, [modeNames, payMode]);

  // Sub Mode = WHERE the money landed (which bank account / UPI id / counter), from the same
  // admin → Payment Modes master a Fund Request uses. Without it a collection said only "Bank
  // Transfer" and nobody could tell which account to look in. It is saved on the statement line
  // as "Mode / Sub Mode", so no schema change was needed.
  const [subMode, setSubMode] = useState('');
  const modeId = modeIdByName.get(payMode.toLowerCase())?.id ?? 0;
  const { data: subModeRows = [], isFetching: subModesLoading } = useQuery({
    queryKey: ['fund-submodes', modeId], enabled: modeId > 0, staleTime: 300_000,
    queryFn: () => fetchList('SubMode/GetByModeId', { ModeID: modeId }),
  });
  const subModeNames = useMemo(() => {
    const seen = new Set<string>();
    const out: string[] = [];
    for (const r of subModeRows) {
      const name = String(getField(r, 'SubModeName', 'Name') ?? '').trim();
      if (name && !seen.has(name.toLowerCase())) { seen.add(name.toLowerCase()); out.push(name); }
    }
    return out;
  }, [subModeRows]);
  // A mode change makes the old sub mode meaningless; with exactly one option, take it.
  useEffect(() => { setSubMode(''); }, [payMode]);
  useEffect(() => {
    if (!subMode && subModeNames.length === 1) setSubMode(subModeNames[0]);
  }, [subModeNames, subMode]);
  const needsSubMode = modeId > 0 && subModeNames.length > 0;
  const [remark, setRemark] = useState('');
  // No MPIN field here: when MPIN is in force for this user the server asks for it and the shared
  // prompt (features/security/MpinPrompt) collects it. With MPIN off nothing is asked.

  const amountNum = Number(amount) || 0;
  // Collecting more than is owed would make the balance an advance payment — something nothing
  // downstream represents — so the server refuses it. Saying so here saves a round trip and
  // explains the rule while the number is still being typed.
  const tooMuch = amountNum > owed;

  const save = useMutation({
    mutationFn: () => apiPost('CashCollection/Add', {
      ReceiverID: userId,
      Amount: amountNum,
      PayMode: subMode ? `${payMode} / ${subMode}` : payMode,
      UTRNumber: utr,
      Remark: remark,
    }),
    onSuccess: (res) => {
      if (!res.ok) { toast.error(res.message || 'The collection could not be recorded.'); return; }
      toast.success('Collection recorded.');
      onDone();
    },
    onError: (e: Error) => toast.error(e.message),
  });

  const canSave = amountNum > 0 && !tooMuch && payMode !== '' && (!needsSubMode || subMode !== '')
    && !subModesLoading && !save.isPending;

  return (
    <Modal open onClose={onClose} title={`Collect from ${String(getField(row, 'FirmName') || getField(row, 'UserName') || '')}`} size="md">
      <div className="space-y-4">
        <div className="rounded-xl bg-slate-50 px-4 py-3 text-sm">
          <div className="flex items-center justify-between">
            <span className="text-slate-500">Currently outstanding</span>
            <span className="font-semibold tabular-nums text-warning-600">{inr(owed)}</span>
          </div>
          {amountNum > 0 && !tooMuch && (
            <div className="mt-1.5 flex items-center justify-between border-t border-slate-200 pt-1.5">
              <span className="text-slate-500">After this collection</span>
              <span className="font-semibold tabular-nums text-slate-800">{inr(owed - amountNum)}</span>
            </div>
          )}
        </div>

        <Input
          label="Amount (₹)"
          type="number"
          value={amount}
          onChange={(e) => setAmount(e.target.value)}
          error={tooMuch ? `More than the outstanding of ${inr(owed)}.` : undefined}
          autoFocus
        />

        <Select
          label="Received by"
          value={payMode}
          onChange={(e) => setPayMode(e.target.value)}
          disabled={modesLoading}
        >
          {modeNames.length === 0 && <option value="">{modesLoading ? 'Loading…' : 'No payment mode is set up'}</option>}
          {modeNames.map((m) => <option key={m} value={m}>{m}</option>)}
        </Select>

        {needsSubMode && (
          <Select
            label="Sub Mode (received in)"
            value={subMode}
            onChange={(e) => setSubMode(e.target.value)}
            disabled={subModesLoading}
            error={subMode === '' ? 'Choose where the money was received.' : undefined}
          >
            <option value="">— select —</option>
            {subModeNames.map((s) => <option key={s} value={s}>{s}</option>)}
          </Select>
        )}

        <Input
          label="UTR / reference"
          value={utr}
          onChange={(e) => setUtr(e.target.value)}
          hint="Optional for cash; worth recording for anything that went through a bank."
        />

        <Input label="Remark" value={remark} onChange={(e) => setRemark(e.target.value)} />

        <div className="flex justify-end gap-2 pt-1">
          <Button variant="outline" onClick={onClose}>Cancel</Button>
          <Button onClick={() => save.mutate()} disabled={!canSave} loading={save.isPending}>
            Record collection
          </Button>
        </div>
      </div>
    </Modal>
  );
}

/**
 * The credit limit — admin only, and the one real control on this feature.
 *
 * It decides two things: whether the Credit payment mode is offered to this user at all (a limit
 * of zero hides it), and the ceiling the posting refuses to go past when a credit request is
 * approved.
 */
function CreditLimitModal({
  row, defaultLimit, onClose, onDone,
}: { row: Row; defaultLimit: number; onClose: () => void; onDone: () => void }) {
  const toast = useToast();
  // Opened from a row, the user is fixed. Opened from the header, it has to be chosen — that is
  // the only way to give a limit to an account that has never had one.
  const rowUserId = Number(getField(row, 'UserID') ?? 0);
  const [pickedUserId, setPickedUserId] = useState('');
  const userId = rowUserId > 0 ? rowUserId : Number(pickedUserId) || 0;
  const owed = Number(getField(row, 'Outstanding') ?? 0);
  // Pre-filled with whatever is in force for this account — its own limit, or the network default
  // when it has never been given one. Typing over a figure is a smaller ask than finding out what
  // the current one is first.
  const existing = Number(getField(row, 'MaxOutstanding') ?? 0);
  const [limit, setLimit] = useState(String(existing > 0 ? existing : defaultLimit || 0));
  const usesDefault = getField(row, 'IsDefaultLimit') === true;

  const { data: users = [] } = useQuery({
    queryKey: ['outstanding-limit-users'],
    enabled: rowUserId <= 0,
    staleTime: 300_000,
    queryFn: () => fetchList('Users/Select', { PageNumber: 1, PageSize: 1000, IsActive: true, TakeCount: 1000, SkipCount: 0 }),
  });

  const userOpts: AutocompleteOption[] = useMemo(
    () => users.map((u, i) => ({
      value: String(getField(u, 'UserMasterID') ?? i),
      label: String(getField(u, 'FirmName') || getField(u, 'PersonName') || ''),
      sublabel: [getField(u, 'UserType'), getField(u, 'MobileNumber')].filter(Boolean).map(String).join(' · '),
    })),
    [users],
  );

  const limitNum = Number(limit) || 0;

  const save = useMutation({
    mutationFn: () => apiPost('CashCollection/SetLimit', { UserID: userId, MaxOutstanding: limitNum }),
    onSuccess: (res) => {
      if (!res.ok) { toast.error(res.message || 'The credit limit could not be saved.'); return; }
      toast.success('Credit limit saved.');
      onDone();
    },
    onError: (e: Error) => toast.error(e.message),
  });

  // Hands the account back to the network default. Without it, setting a limit once is
  // irreversible — the only way back would be to guess today's default and type it, which stops
  // being right the moment the default changes.
  const useDefault = useMutation({
    mutationFn: () => apiPost('CashCollection/ClearLimit', { UserID: userId, MaxOutstanding: 0 }),
    onSuccess: (res) => {
      if (!res.ok) { toast.error(res.message || 'Could not switch this account to the default.'); return; }
      toast.success('This account now uses the network default.');
      onDone();
    },
    onError: (e: Error) => toast.error(e.message),
  });

  return (
    <Modal
      open
      onClose={onClose}
      title={rowUserId > 0
        ? `Credit limit — ${String(getField(row, 'FirmName') || getField(row, 'UserName') || '')}`
        : 'Set a credit limit'}
      size="sm"
    >
      <div className="space-y-4">
        {rowUserId <= 0 && (
          <Autocomplete
            label="User"
            options={userOpts}
            value={pickedUserId}
            onChange={(v) => setPickedUserId(String(v || ''))}
          />
        )}
        <Input
          label="Credit limit (₹)"
          type="number"
          value={limit}
          onChange={(e) => setLimit(e.target.value)}
          hint={
            defaultLimit > 0
              ? `Saving a figure here overrides the network default of ${inr(defaultLimit)} for this account. Zero means no credit at all for them, even while the default is on.`
              : 'Zero means this account cannot take funds on credit. There is no network default set, so every account needs its own limit.'
          }
          autoFocus
        />

        {usesDefault && defaultLimit > 0 && (
          <p className="rounded-lg bg-info-50 px-3 py-2 text-xs text-info-700">
            This account is currently on the network default of {inr(defaultLimit)}. Nobody has set a
            limit for it specifically.
          </p>
        )}

        {limitNum > 0 && limitNum < owed && (
          <p className="rounded-lg bg-warning-50 px-3 py-2 text-xs text-warning-700">
            This is below the {inr(owed)} already outstanding. That is allowed and changes nothing
            they already owe — it simply stops them taking any more on credit.
          </p>
        )}

        <div className="flex items-center justify-between gap-2 pt-1">
          {!usesDefault && userId > 0 && defaultLimit > 0 ? (
            <Button
              variant="outline"
              onClick={() => useDefault.mutate()}
              loading={useDefault.isPending}
            >
              Use network default
            </Button>
          ) : <span />}
          <div className="flex gap-2">
            <Button variant="outline" onClick={onClose}>Cancel</Button>
            <Button onClick={() => save.mutate()} loading={save.isPending} disabled={userId <= 0}>
              Save limit
            </Button>
          </div>
        </div>
      </div>
    </Modal>
  );
}

function IconBtn({
  title, onClick, disabled, children,
}: { title: string; onClick: () => void; disabled?: boolean; children: React.ReactNode }) {
  return (
    <button
      type="button"
      title={title}
      aria-label={title}
      onClick={onClick}
      disabled={disabled}
      className={cn(
        'inline-flex size-7 items-center justify-center rounded-lg border transition-colors',
        disabled
          ? 'cursor-not-allowed border-slate-100 text-slate-300'
          : 'border-slate-200 text-slate-600 hover:bg-slate-50 hover:text-brand-600',
      )}
    >
      {children}
    </button>
  );
}
