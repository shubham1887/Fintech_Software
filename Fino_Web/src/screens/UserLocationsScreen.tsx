import { useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { subDays } from 'date-fns';
import { AlertTriangle, ExternalLink, MapPin, Route, Smartphone, Globe } from 'lucide-react';
import {
  latestLocations, locationHistory,
  type LatestQuery, type LocationState, type LocationTrailRow, type UserLocationRow,
} from '@/api/location.api';
import { apiDate, dateTime } from '@/lib/format';
import { useCsvExport } from '@/lib/exportAll';
import { roleLabel, UserTypeCode } from '@/lib/roles';
import { cn } from '@/lib/cn';
import { useIsMobileApp } from '@/lib/native';
import { PageHeader } from '@/components/ui/PageHeader';
import { ReportActions, ReportFilterBar } from '@/components/report';
import { Input } from '@/components/ui/Input';
import { Select } from '@/components/ui/Select';
import { EmptyState } from '@/components/ui/EmptyState';
import { Skeleton } from '@/components/ui/Skeleton';
import { Modal } from '@/components/ui/Modal';
import { Button } from '@/components/ui/Button';
import { pickIcon } from '@/components/layout/iconMap';
import type { CustomScreenProps } from './registry';

/**
 * Where every user is — or was last seen.
 *
 * Signed-in clients report a position every few minutes (Android app and browser), and every
 * sign-in adds one; this screen shows each user's newest, how long ago it was, and whether their
 * device is currently refusing location. Tap a user for their trail.
 *
 * Admin / Support only (menu + API). Refreshes itself every minute.
 */

const PAGE_SIZE = 100;
type Filter = 'all' | LocationState | 'mock';

const STATE_META: Record<LocationState, { label: string; tone: string }> = {
  live: { label: 'Live', tone: 'bg-success-50 text-success-700 ring-success-600/20' },
  stale: { label: 'Not recent', tone: 'bg-slate-100 text-slate-600 ring-slate-500/20' },
  denied: { label: 'Location off', tone: 'bg-danger-50 text-danger-700 ring-danger-600/20' },
  never: { label: 'Never reported', tone: 'bg-amber-50 text-amber-700 ring-amber-600/20' },
};

const USER_TYPES = [
  UserTypeCode.Admin, UserTypeCode.SupportUser, UserTypeCode.SuperDistributor, UserTypeCode.Distributor,
  UserTypeCode.Retailer, UserTypeCode.ApiUser, UserTypeCode.Client, UserTypeCode.Accountant,
  UserTypeCode.SDFOS, UserTypeCode.DFOS,
];

export const mapsUrl = (lat: string, lng: string) =>
  `https://www.google.com/maps/search/?api=1&query=${encodeURIComponent(`${lat},${lng}`)}`;

function ago(minutes: number | null): string {
  if (minutes == null) return '—';
  if (minutes < 1) return 'just now';
  if (minutes < 60) return `${Math.round(minutes)} min ago`;
  const h = minutes / 60;
  if (h < 24) return `${Math.round(h)} h ago`;
  return `${Math.round(h / 24)} d ago`;
}

function statusText(s: string): string {
  switch (s) {
    case 'denied': return 'Permission refused';
    case 'off': return 'Location switched off';
    case 'unavailable': return 'No fix';
    case 'insecure': return 'Insecure page';
    case 'unsupported': return 'Browser unsupported';
    default: return s || '—';
  }
}

interface Draft { search: string; userTypeId: number; staleMinutes: number }

export function UserLocationsScreen({ def }: CustomScreenProps) {
  const isMobile = useIsMobileApp();
  const [draft, setDraft] = useState<Draft>({ search: '', userTypeId: 0, staleMinutes: 30 });
  const [applied, setApplied] = useState<Draft>(draft);
  const [filter, setFilter] = useState<Filter>('all');
  const [page, setPage] = useState(1);
  const [trailFor, setTrailFor] = useState<UserLocationRow | null>(null);
  const { exporting, runExport } = useCsvExport();

  const query = (p: number, size = PAGE_SIZE): LatestQuery => ({
    Search: applied.search.trim(),
    UserTypeID: applied.userTypeId,
    StaleMinutes: applied.staleMinutes,
    Filter: filter,
    PageNumber: p,
    PageSize: size,
  });

  const { data, isLoading, isFetching, refetch, error } = useQuery({
    queryKey: ['user-locations', applied, filter, page],
    queryFn: () => latestLocations(query(page)),
    refetchInterval: 60_000,
  });

  const rows = data?.Data ?? [];
  const counts = data?.Counts;
  const pages = data ? Math.max(1, Math.ceil(data.TotalRecords / PAGE_SIZE)) : 1;

  const chips: { key: Filter; label: string; count?: number; tone?: string }[] = [
    { key: 'all', label: 'All users', count: counts?.All },
    { key: 'live', label: `Live (≤ ${applied.staleMinutes} min)`, count: counts?.Live },
    { key: 'stale', label: 'Not recent', count: counts?.Stale },
    { key: 'denied', label: 'Location off', count: counts?.Denied, tone: 'text-danger-700' },
    { key: 'never', label: 'Never reported', count: counts?.Never, tone: 'text-amber-700' },
    { key: 'mock', label: 'Fake GPS', count: counts?.Mock, tone: 'text-danger-700' },
  ];

  const exportRow = (r: UserLocationRow) => ({
    Name: r.PersonName,
    Firm: r.FirmName,
    Mobile: r.MobileNumber,
    'User Type': r.UserType || roleLabel(r.UserTypeID),
    State: STATE_META[r.State]?.label ?? r.State,
    'Last Seen': dateTime(r.LastSeen),
    Latitude: r.Latitude,
    Longitude: r.Longitude,
    'Accuracy (m)': r.AccuracyMeters ?? '',
    'Position At': dateTime(r.PositionAt),
    'Position From': r.PositionSource,
    Channel: r.Channel,
    'Fake GPS': r.IsMock ? 'Yes' : '',
    'Last Status': statusText(r.LastStatus),
    'App Version': r.AppVersion,
    'IP Address': r.IPAddress,
    Map: r.Latitude && r.Longitude ? mapsUrl(r.Latitude, r.Longitude) : '',
  });

  return (
    <>
      <PageHeader
        title={def.title}
        subtitle={def.subtitle}
        icon={pickIcon(def.title)}
        actions={
          <ReportActions
            total={data?.TotalRecords ?? 0}
            loading={isFetching}
            onRefresh={() => refetch()}
            exportLoading={exporting}
            onExport={() => runExport({
              filename: def.title,
              onScreen: rows,
              map: exportRow,
              fetchAll: async (skip, take) => {
                const res = await latestLocations(query(Math.floor(skip / take) + 1, take));
                return { rows: res.Data, count: res.TotalRecords };
              },
            })}
            exportDisabled={rows.length === 0}
          />
        }
      />

      <ReportFilterBar
        onSearch={() => { setApplied(draft); setPage(1); }}
        onReset={() => { const d = { search: '', userTypeId: 0, staleMinutes: 30 }; setDraft(d); setApplied(d); setFilter('all'); setPage(1); }}
        loading={isFetching}
      >
        <Input label="Search" placeholder="Name, firm or mobile" value={draft.search} onChange={(e) => setDraft({ ...draft, search: e.target.value })} />
        <Select label="User type" value={String(draft.userTypeId)} onChange={(e) => setDraft({ ...draft, userTypeId: Number(e.target.value) })}>
          <option value="0">All</option>
          {USER_TYPES.map((t) => <option key={t} value={t}>{roleLabel(t)}</option>)}
        </Select>
        <Select label="Live means reported within" value={String(draft.staleMinutes)} onChange={(e) => setDraft({ ...draft, staleMinutes: Number(e.target.value) })}>
          <option value="15">15 minutes</option>
          <option value="30">30 minutes</option>
          <option value="60">1 hour</option>
          <option value="240">4 hours</option>
          <option value="1440">24 hours</option>
        </Select>
      </ReportFilterBar>

      <div className="mb-3 flex flex-wrap gap-1.5">
        {chips.map((c) => (
          <button
            key={c.key}
            type="button"
            onClick={() => { setFilter(c.key); setPage(1); }}
            className={cn(
              'rounded-full px-3 py-1 text-xs font-medium ring-1 ring-inset transition-colors',
              filter === c.key ? 'bg-brand-50 text-brand-700 ring-brand-500/25' : cn('ring-slate-200 hover:bg-slate-50', c.tone ?? 'text-slate-500'),
            )}
          >
            {c.label}
            {c.count != null && <span className="ml-1.5 tabular-nums opacity-70">{c.count}</span>}
          </button>
        ))}
      </div>

      {error ? (
        <EmptyState title="Could not load locations" description={(error as Error).message} />
      ) : isMobile ? (
        <MobileList rows={rows} loading={isLoading} onOpen={setTrailFor} />
      ) : (
        <div className="overflow-hidden rounded-card border border-slate-200/70 bg-white shadow-card">
          <div className="overflow-x-auto">
            <table className="w-full border-collapse text-sm">
              <thead>
                <tr className="border-b border-slate-200 bg-slate-50/80 text-xs font-semibold uppercase tracking-wide text-slate-500">
                  <th className="px-4 py-3 text-left">User</th>
                  <th className="px-4 py-3 text-left">State</th>
                  <th className="px-4 py-3 text-left">Last seen</th>
                  <th className="px-4 py-3 text-left">Position</th>
                  <th className="px-4 py-3 text-left">From</th>
                  <th className="px-4 py-3 text-left">Device</th>
                  <th className="px-4 py-3 text-right">Trail</th>
                </tr>
              </thead>
              <tbody>
                {isLoading ? (
                  Array.from({ length: 8 }).map((_, r) => (
                    <tr key={r} className="border-b border-slate-100">
                      {Array.from({ length: 7 }).map((__, c) => (
                        <td key={c} className="px-4 py-3"><Skeleton className="h-4 w-full max-w-[120px]" /></td>
                      ))}
                    </tr>
                  ))
                ) : rows.length === 0 ? (
                  <tr><td colSpan={7}><EmptyState title="No users here" description="Nobody matches this filter." /></td></tr>
                ) : (
                  rows.map((r) => (
                    <tr key={r.UserID} className="border-b border-slate-100 align-top last:border-0 hover:bg-slate-50/60">
                      <td className="px-4 py-3">
                        <p className="font-medium text-slate-800">{r.PersonName || '—'}</p>
                        <p className="text-xs text-slate-500">{r.MobileNumber} · {r.UserType || roleLabel(r.UserTypeID)}</p>
                        {r.FirmName && <p className="text-xs text-slate-400">{r.FirmName}</p>}
                      </td>
                      <td className="px-4 py-3">
                        <StatePill state={r.State} />
                        {r.IsMock && <p className="mt-1 flex items-center gap-1 text-xs font-medium text-danger-600"><AlertTriangle className="size-3" /> Fake GPS app</p>}
                        {r.State === 'denied' && <p className="mt-1 text-xs text-danger-600">{statusText(r.LastStatus)}</p>}
                      </td>
                      <td className="px-4 py-3">
                        <p className="text-slate-700">{ago(r.MinutesAgo)}</p>
                        <p className="text-xs text-slate-400">{dateTime(r.LastSeen)}</p>
                      </td>
                      <td className="px-4 py-3"><PositionCell row={r} /></td>
                      <td className="px-4 py-3 text-xs text-slate-500">
                        <p className="flex items-center gap-1">
                          {r.Channel === 'Android' ? <Smartphone className="size-3.5" /> : <Globe className="size-3.5" />}
                          {r.Channel || '—'}{r.AppVersion ? ` ${r.AppVersion}` : ''}
                        </p>
                        <p>{r.PositionSource || '—'}{r.PositionAt ? ` · ${dateTime(r.PositionAt)}` : ''}</p>
                      </td>
                      <td className="px-4 py-3 text-xs text-slate-400">
                        <p className="max-w-[160px] truncate" title={r.DeviceID}>{r.DeviceID || '—'}</p>
                        <p>{r.IPAddress}</p>
                      </td>
                      <td className="px-4 py-3 text-right">
                        <Button type="button" size="sm" variant="secondary" onClick={() => setTrailFor(r)}>
                          <Route className="size-3.5" /> Trail
                        </Button>
                      </td>
                    </tr>
                  ))
                )}
              </tbody>
            </table>
          </div>
        </div>
      )}

      {pages > 1 && (
        <div className="mt-3 flex items-center justify-end gap-2 text-sm text-slate-500">
          <Button type="button" size="sm" variant="secondary" disabled={page <= 1} onClick={() => setPage(page - 1)}>Previous</Button>
          <span className="tabular-nums">Page {page} of {pages}</span>
          <Button type="button" size="sm" variant="secondary" disabled={page >= pages} onClick={() => setPage(page + 1)}>Next</Button>
        </div>
      )}

      {trailFor && <TrailModal user={trailFor} onClose={() => setTrailFor(null)} />}
    </>
  );
}

function StatePill({ state }: { state: LocationState }) {
  const m = STATE_META[state] ?? STATE_META.stale;
  return <span className={cn('inline-flex rounded-full px-2 py-0.5 text-xs font-medium ring-1 ring-inset', m.tone)}>{m.label}</span>;
}

function PositionCell({ row }: { row: UserLocationRow }) {
  if (!row.Latitude || !row.Longitude) return <span className="text-slate-400">No position on file</span>;
  return (
    <a href={mapsUrl(row.Latitude, row.Longitude)} target="_blank" rel="noopener noreferrer"
      className="inline-flex items-start gap-1.5 text-brand-700 hover:underline">
      <MapPin className="mt-0.5 size-3.5 shrink-0" />
      <span className="tabular-nums">
        {row.Latitude}, {row.Longitude}
        {row.AccuracyMeters != null && <span className="block text-xs text-slate-400">± {Math.round(row.AccuracyMeters)} m</span>}
      </span>
    </a>
  );
}

function MobileList({ rows, loading, onOpen }: { rows: UserLocationRow[]; loading: boolean; onOpen: (r: UserLocationRow) => void }) {
  if (loading) return <div className="space-y-2">{Array.from({ length: 6 }).map((_, i) => <Skeleton key={i} className="h-20 rounded-card" />)}</div>;
  if (rows.length === 0) return <EmptyState title="No users here" description="Nobody matches this filter." />;
  return (
    <div className="space-y-2">
      {rows.map((r) => (
        <div key={r.UserID} className="rounded-card border border-slate-200/70 bg-white p-3 shadow-card">
          <div className="flex items-start justify-between gap-2">
            <div className="min-w-0">
              <p className="truncate font-medium text-slate-800">{r.PersonName || '—'}</p>
              <p className="truncate text-xs text-slate-500">{r.MobileNumber} · {r.UserType || roleLabel(r.UserTypeID)}</p>
            </div>
            <StatePill state={r.State} />
          </div>
          <div className="mt-2 flex items-end justify-between gap-2 text-xs">
            <div className="min-w-0">
              <PositionCell row={r} />
              <p className="mt-1 text-slate-400">Seen {ago(r.MinutesAgo)} · {r.Channel || '—'}</p>
              {r.IsMock && <p className="mt-0.5 font-medium text-danger-600">Fake GPS app detected</p>}
            </div>
            <Button type="button" size="sm" variant="secondary" onClick={() => onOpen(r)}>
              <Route className="size-3.5" /> Trail
            </Button>
          </div>
        </div>
      ))}
    </div>
  );
}

function TrailModal({ user, onClose }: { user: UserLocationRow; onClose: () => void }) {
  const [from, setFrom] = useState(() => apiDate(subDays(new Date(), 1)));
  const [to, setTo] = useState(() => apiDate(new Date()));
  const { data = [], isLoading, error } = useQuery({
    queryKey: ['user-location-trail', user.UserID, from, to],
    queryFn: () => locationHistory(user.UserID, from, to),
  });

  // Google Maps draws a route through up to ~10 stops; take the newest positions, oldest first.
  const routeUrl = useMemo(() => {
    const pts = data.filter((r) => r.Latitude && r.Longitude).slice(0, 10).reverse();
    if (pts.length < 2) return '';
    return 'https://www.google.com/maps/dir/' + pts.map((p) => `${p.Latitude},${p.Longitude}`).join('/');
  }, [data]);

  return (
    <Modal open onClose={onClose} title={`Location trail — ${user.PersonName || user.MobileNumber}`} size="lg">
      <div className="flex flex-wrap items-end gap-2">
        <Input label="From" type="date" value={from} max={to} onChange={(e) => setFrom(e.target.value)} />
        <Input label="To" type="date" value={to} onChange={(e) => setTo(e.target.value)} />
        {routeUrl && (
          <a href={routeUrl} target="_blank" rel="noopener noreferrer"
            className="mb-0.5 inline-flex h-9 items-center gap-1.5 rounded-lg border border-slate-200 px-3 text-sm text-brand-700 hover:bg-slate-50">
            <ExternalLink className="size-3.5" /> Route on map
          </a>
        )}
      </div>
      <div className="mt-3 max-h-[60vh] overflow-auto rounded-lg border border-slate-200">
        {isLoading ? (
          <div className="space-y-2 p-3">{Array.from({ length: 6 }).map((_, i) => <Skeleton key={i} className="h-6" />)}</div>
        ) : error ? (
          <p className="p-6 text-center text-sm text-danger-600">{(error as Error).message}</p>
        ) : data.length === 0 ? (
          <p className="p-6 text-center text-sm text-slate-400">No reports in this range.</p>
        ) : (
          <table className="w-full text-sm">
            <thead className="sticky top-0 bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
              <tr>
                <th className="px-3 py-2 text-left">When</th>
                <th className="px-3 py-2 text-left">Position</th>
                <th className="px-3 py-2 text-left">Source</th>
              </tr>
            </thead>
            <tbody>
              {data.map((r: LocationTrailRow, i) => (
                <tr key={i} className="border-t border-slate-100 align-top">
                  <td className="whitespace-nowrap px-3 py-2 text-slate-600">{dateTime(r.At)}</td>
                  <td className="px-3 py-2">
                    {r.Latitude && r.Longitude ? (
                      <a href={mapsUrl(r.Latitude, r.Longitude)} target="_blank" rel="noopener noreferrer" className="tabular-nums text-brand-700 hover:underline">
                        {r.Latitude}, {r.Longitude}
                      </a>
                    ) : (
                      <span className="text-danger-600">{statusText(r.Status)}</span>
                    )}
                    {r.AccuracyMeters != null && <span className="ml-1 text-xs text-slate-400">± {Math.round(r.AccuracyMeters)} m</span>}
                    {r.IsMock && <span className="ml-1 text-xs font-medium text-danger-600">fake GPS</span>}
                  </td>
                  <td className="px-3 py-2 text-xs text-slate-500">
                    {r.Source} · {r.Channel}{r.AppVersion ? ` ${r.AppVersion}` : ''}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </div>
    </Modal>
  );
}
