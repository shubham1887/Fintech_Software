import { useMemo, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertTriangle, ArrowDown, ArrowUp, ArrowUpDown, CheckCircle2, Download, GitBranch,
  History, Layers, Pencil, Plus, Search, SlidersHorizontal, Trash2, UserPlus, Users,
} from 'lucide-react';
import { apiPost } from '@/lib/apiClient';
import { fetchList } from '@/api/list.api';
import { getField } from '@/lib/row';
import { cn } from '@/lib/cn';
import { dateOnly, dateTime } from '@/lib/format';
import { exportToCsv } from '@/lib/csv';
import { roleLabel, UserTypeCode } from '@/lib/roles';
import { useToast } from '@/components/ui/Toast';
import { PageHeader } from '@/components/ui/PageHeader';
import { Button } from '@/components/ui/Button';
import { Input } from '@/components/ui/Input';
import { Badge } from '@/components/ui/Badge';
import { Modal } from '@/components/ui/Modal';
import { EmptyState } from '@/components/ui/EmptyState';
import { Skeleton } from '@/components/ui/Skeleton';
import { StatTile, STAT_STRIP } from '@/components/ui/StatTile';
import { pickIcon } from '@/components/layout/iconMap';
import type { CustomScreenProps } from './registry';

/**
 * Commission Slabs — the register of every rate card on the platform.
 *
 * The page used to be a generic CRUD grid that printed whatever fields the API sent back
 * (SlabMasterID, IsDelegatedSlab, a raw DateTime…), so an operator could not tell from it what a
 * slab was, who owned it, who was on it or whether it actually priced anything. Each row now
 * answers these questions directly:
 *
 *   Slab      — the name, and for a reseller card the card it was cut from;
 *   Owner     — the platform, or the super-distributor / distributor who manages it;
 *   Users     — how many accounts hold it, split by role; the count opens the list of names;
 *   Health    — flagged under the name when the slab has no rates, or bands over the parent's
 *               limit (the engine refuses those, so they stop paying).
 *
 * Rates themselves are edited on the Slab Commission screen; this page names, activates and
 * retires the cards.
 */

type Row = Record<string, unknown>;

const SLAB_LIST = { IsActive: true, PageNumber: 1, PageSize: 500 };
const QUERY_KEY = ['crud', 'Slabs/GetAll', SLAB_LIST] as const;

interface Slab {
  id: number;
  name: string;
  isActive: boolean;
  createdAt: string;
  updatedAt: string;
  ownerName: string;
  ownerType: number;
  isReseller: boolean;
  parentName: string;
  status: string;
  userCount: number;
  activeUserCount: number;
  usersByRole: [number, number][];
  bandCount: number;
  serviceCount: number;
  operatorCount: number;
  serviceNames: string[];
  invalidBands: number;
  childCount: number;
}

const n = (r: Row, k: string) => Number(getField(r, k) ?? 0) || 0;
const s = (r: Row, k: string) => String(getField(r, k) ?? '');

function toSlab(r: Row): Slab {
  const byRole = (getField(r, 'UsersByRole') ?? {}) as Record<string, number>;
  return {
    id: n(r, 'SlabMasterID'),
    name: s(r, 'SlabName'),
    isActive: Boolean(getField(r, 'IsActive')),
    createdAt: s(r, 'DateTime'),
    updatedAt: s(r, 'UpdatedateTime') || s(r, 'DateTime'),
    ownerName: s(r, 'OwnerName') || 'Admin',
    ownerType: n(r, 'OwnerUserType') || UserTypeCode.Admin,
    isReseller: Boolean(getField(r, 'IsDelegatedSlab')),
    parentName: s(r, 'ParentSlabName'),
    status: s(r, 'Status').toUpperCase() || 'ACTIVE',
    userCount: n(r, 'UserCount'),
    activeUserCount: n(r, 'ActiveUserCount'),
    usersByRole: Object.entries(byRole)
      .map(([k, v]) => [Number(k), Number(v)] as [number, number])
      .filter(([, v]) => v > 0)
      .sort((a, b) => ROLE_ORDER.indexOf(a[0]) - ROLE_ORDER.indexOf(b[0])),
    bandCount: n(r, 'BandCount'),
    serviceCount: n(r, 'ServiceCount'),
    operatorCount: n(r, 'OperatorCount'),
    serviceNames: ((getField(r, 'ServiceNames') ?? []) as unknown[]).map(String),
    invalidBands: n(r, 'InvalidBandCount'),
    childCount: n(r, 'ChildSlabCount'),
  };
}

/** Network order, top tier first — how a role split reads naturally. */
const ROLE_ORDER = [
  UserTypeCode.Admin, UserTypeCode.SuperDistributor, UserTypeCode.Distributor, UserTypeCode.Retailer,
  UserTypeCode.ApiUser, UserTypeCode.Client, UserTypeCode.SupportUser, UserTypeCode.Accountant,
  UserTypeCode.SDFOS, UserTypeCode.DFOS, 0,
];

const ROLE_SHORT: Record<number, string> = {
  [UserTypeCode.Admin]: 'Admin',
  [UserTypeCode.SuperDistributor]: 'SD',
  [UserTypeCode.Distributor]: 'DT',
  [UserTypeCode.Retailer]: 'RT',
  [UserTypeCode.ApiUser]: 'API',
  [UserTypeCode.Client]: 'Client',
};

type Health = { tone: 'success' | 'danger' | 'warning' | 'neutral'; label: string; detail: string };

function healthOf(x: Slab): Health {
  if (x.invalidBands > 0) {
    return {
      tone: 'danger',
      label: `${x.invalidBands} over limit`,
      detail: `${x.invalidBands} band(s) pay more than the parent slab allows and are refused until corrected.`,
    };
  }
  if (x.bandCount === 0) {
    return { tone: 'warning', label: 'No rates', detail: 'No commission bands are set — users on this slab earn nothing.' };
  }
  if (!x.isActive) return { tone: 'neutral', label: 'Inactive', detail: 'Slab is switched off.' };
  return { tone: 'success', label: 'Healthy', detail: 'Every band is within limit.' };
}

type TypeFilter = 'all' | 'platform' | 'reseller';
type StatusFilter = 'all' | 'active' | 'inactive' | 'attention' | 'unused';
type SortKey = 'name' | 'users' | 'updated';

// ──────────────────────────────────────────────────────────────────────────────────────────────

export function SlabMasterScreen({ def }: CustomScreenProps) {
  const toast = useToast();
  const qc = useQueryClient();
  const navigate = useNavigate();

  const slabsQ = useQuery({ queryKey: QUERY_KEY, queryFn: () => fetchList('Slabs/GetAll', SLAB_LIST) });
  const slabs = useMemo(() => (slabsQ.data ?? []).map(toSlab), [slabsQ.data]);

  const [query, setQuery] = useState('');
  const [type, setType] = useState<TypeFilter>('all');
  const [status, setStatus] = useState<StatusFilter>('all');
  const [sort, setSort] = useState<{ key: SortKey; dir: 'asc' | 'desc' }>({ key: 'name', dir: 'asc' });
  const [viewUsers, setViewUsers] = useState<Slab | null>(null);
  const [form, setForm] = useState<{ mode: 'create' } | { mode: 'edit'; slab: Slab } | null>(null);

  const refresh = () => qc.invalidateQueries({ queryKey: ['crud', 'Slabs/GetAll'] });

  // ── Figures ──
  const stats = useMemo(() => {
    const assigned = slabs.reduce((t, x) => t + x.userCount, 0);
    return {
      total: slabs.length,
      active: slabs.filter((x) => x.isActive).length,
      reseller: slabs.filter((x) => x.isReseller).length,
      users: assigned,
      attention: slabs.filter((x) => x.invalidBands > 0 || x.bandCount === 0).length,
    };
  }, [slabs]);

  // ── Filter + sort ──
  const rows = useMemo(() => {
    const q = query.trim().toLowerCase();
    const list = slabs.filter((x) => {
      if (type === 'platform' && x.isReseller) return false;
      if (type === 'reseller' && !x.isReseller) return false;
      if (status === 'active' && !x.isActive) return false;
      if (status === 'inactive' && x.isActive) return false;
      if (status === 'attention' && !(x.invalidBands > 0 || x.bandCount === 0)) return false;
      if (status === 'unused' && x.userCount > 0) return false;
      if (!q) return true;
      return [x.name, x.ownerName, x.parentName, roleLabel(x.ownerType), ...x.serviceNames]
        .join(' ').toLowerCase().includes(q);
    });
    const dir = sort.dir === 'asc' ? 1 : -1;
    const cmp: Record<SortKey, (a: Slab, b: Slab) => number> = {
      name: (a, b) => a.name.localeCompare(b.name, undefined, { sensitivity: 'base', numeric: true }),
      users: (a, b) => a.userCount - b.userCount,
      updated: (a, b) => new Date(a.updatedAt).getTime() - new Date(b.updatedAt).getTime(),
    };
    return [...list].sort((a, b) => cmp[sort.key](a, b) * dir || a.name.localeCompare(b.name));
  }, [slabs, query, type, status, sort]);

  const toggleSort = (key: SortKey) =>
    setSort((p) => (p.key === key ? { key, dir: p.dir === 'asc' ? 'desc' : 'asc' } : { key, dir: key === 'name' ? 'asc' : 'desc' }));

  // ── Mutations ──
  const saveMut = useMutation({
    mutationFn: (v: { id?: number; name: string; isActive: boolean }) =>
      v.id
        ? apiPost('Slabs/Update', { SlabMasterID: v.id, SlabName: v.name, IsActive: v.isActive })
        : apiPost('Slabs/Create', { SlabName: v.name, IsActive: v.isActive }),
    onSuccess: (res, v) => {
      if (res.ok) { toast.success(v.id ? 'Slab updated.' : 'Slab created.'); setForm(null); refresh(); }
      else toast.error(res.message);
    },
    onError: (e: Error) => toast.error(e.message),
  });

  const toggleMut = useMutation({
    mutationFn: (x: Slab) => apiPost('Slabs/Update', { SlabMasterID: x.id, SlabName: x.name, IsActive: !x.isActive }),
    onSuccess: (res, x) => {
      if (res.ok) { toast.success(x.isActive ? `“${x.name}” deactivated.` : `“${x.name}” activated.`); refresh(); }
      else toast.error(res.message);
    },
    onError: (e: Error) => toast.error(e.message),
  });

  const deleteMut = useMutation({
    mutationFn: (x: Slab) => apiPost('Slabs/Delete', { SlabMasterID: x.id }),
    onSuccess: (res, x) => {
      if (res.ok) { toast.success(`“${x.name}” deleted.`); refresh(); } else toast.error(res.message);
    },
    onError: (e: Error) => toast.error(e.message),
  });

  const onToggle = (x: Slab) => {
    if (x.isActive && x.userCount > 0
      && !window.confirm(`“${x.name}” is assigned to ${x.userCount} user(s). Deactivating it removes it from slab pickers. Continue?`)) return;
    toggleMut.mutate(x);
  };

  const onDelete = (x: Slab) => {
    if (window.confirm(`Delete slab “${x.name}”? Its rate bands will no longer be used.`)) deleteMut.mutate(x);
  };

  const ratesLink = (x: Slab) => `/s/Slabs/Commission?id=${x.id}&name=${encodeURIComponent(x.name)}`;
  const usersLink = (x: Slab) => `/s/Slabs/Assign?slab=${encodeURIComponent(x.name)}`;

  const exportCsv = () =>
    exportToCsv(
      rows.map((x) => ({
        'Slab Name': x.name,
        Type: x.isReseller ? 'Reseller' : 'Platform',
        Owner: x.ownerName,
        'Owner Role': roleLabel(x.ownerType, '—'),
        'Parent Slab': x.parentName,
        'Assigned Users': x.userCount,
        'Active Users': x.activeUserCount,
        'Users by Role': x.usersByRole.map(([r, c]) => `${roleLabel(r, 'Other')}: ${c}`).join('; '),
        'Rate Bands': x.bandCount,
        Services: x.serviceCount,
        Operators: x.operatorCount,
        'Service List': x.serviceNames.join('; '),
        'Bands Over Limit': x.invalidBands,
        'Reseller Slabs Cut From It': x.childCount,
        Status: x.isActive ? 'Active' : 'Inactive',
        Health: healthOf(x).label,
        Created: dateTime(x.createdAt),
        'Last Updated': dateTime(x.updatedAt),
      })),
      'Commission Slabs',
    );

  const loading = slabsQ.isLoading;
  const filtersOn = query !== '' || type !== 'all' || status !== 'all';

  return (
    <>
      <PageHeader
        title={def.title}
        subtitle="Every commission rate card on the platform — who owns it, who is on it and what it prices"
        icon={pickIcon(def.title)}
        actions={
          <div className="flex flex-wrap gap-2">
            <Button variant="outline" onClick={() => navigate('/s/Slabs/Audit')}>
              <History className="size-4" />Audit trail
            </Button>
            <Button variant="outline" onClick={() => navigate('/s/Slabs/Assign')}>
              <UserPlus className="size-4" />Assign to users
            </Button>
            <Button onClick={() => setForm({ mode: 'create' })}>
              <Plus className="size-4" />New slab
            </Button>
          </div>
        }
      />

      {/* ── Figures ── */}
      <div className={cn(STAT_STRIP, 'grid-cols-2 lg:grid-cols-5')}>
        <StatTile label="Total slabs" value={stats.total} icon={Layers} tone="text-brand-600" loading={loading} />
        <StatTile label="Active" value={`${stats.active} / ${stats.total}`} icon={CheckCircle2} tone="text-success-600" loading={loading} />
        <StatTile label="Users on slabs" value={stats.users.toLocaleString('en-IN')} icon={Users} tone="text-info-600" loading={loading} />
        <StatTile label="Reseller slabs" value={stats.reseller} icon={GitBranch} tone="text-slate-500" loading={loading} />
        <StatTile label="Needs attention" value={stats.attention} icon={AlertTriangle} tone={stats.attention ? 'text-danger-600' : 'text-slate-400'} loading={loading} />
      </div>

      {/* ── Register ── */}
      <div className="overflow-hidden rounded-card border border-slate-200/70 bg-white shadow-card">
        {/* Toolbar */}
        <div className="flex flex-col gap-3 border-b border-slate-200/70 px-4 py-3 lg:flex-row lg:items-center">
          <div className="w-full lg:max-w-xs">
            <Input
              placeholder="Search slab, owner or service…"
              value={query}
              onChange={(e) => setQuery(e.target.value)}
              leftIcon={<Search className="size-4" />}
            />
          </div>

          <Segmented<TypeFilter>
            value={type}
            onChange={setType}
            options={[
              { value: 'all', label: 'All' },
              { value: 'platform', label: 'Platform' },
              { value: 'reseller', label: 'Reseller' },
            ]}
          />

          <select
            aria-label="Status filter"
            value={status}
            onChange={(e) => setStatus(e.target.value as StatusFilter)}
            className="h-10 rounded-lg border border-slate-300 bg-white px-3 text-sm text-slate-700 focus:border-brand-500 focus:outline-none md:h-9"
          >
            <option value="all">All statuses</option>
            <option value="active">Active</option>
            <option value="inactive">Inactive</option>
            <option value="attention">Needs attention</option>
            <option value="unused">Not assigned to anyone</option>
          </select>

          <div className="flex flex-1 items-center justify-end gap-3">
            {filtersOn && (
              <button
                type="button"
                className="text-xs font-medium text-brand-600 hover:underline"
                onClick={() => { setQuery(''); setType('all'); setStatus('all'); }}
              >
                Clear filters
              </button>
            )}
            <span className="text-sm text-slate-400 tabular-nums">
              {rows.length} of {slabs.length}
            </span>
            <Button variant="outline" size="sm" onClick={exportCsv} disabled={rows.length === 0}>
              <Download className="size-4" />Export
            </Button>
          </div>
        </div>

        <div className="overflow-x-auto">
          <table className="w-full min-w-[1000px] [&_td]:px-3 [&_th]:px-3 border-collapse text-sm">
            <thead>
              <tr className="border-b border-slate-200 bg-slate-50/80 text-left text-[11px] font-semibold uppercase tracking-wide text-slate-500 [&>th]:whitespace-nowrap">
                <th className="w-10 px-4 py-3">#</th>
                <SortTh label="Slab" k="name" sort={sort} onSort={toggleSort} />
                <th className="px-4 py-3">Owner</th>
                <SortTh label="Assigned users" k="users" sort={sort} onSort={toggleSort} align="right" />
                <th className="px-4 py-3">Status</th>
                <SortTh label="Last updated" k="updated" sort={sort} onSort={toggleSort} />
                <th className="sticky right-0 bg-slate-50 px-4 py-3 text-right shadow-[-8px_0_8px_-8px_rgba(15,23,42,0.15)]">Actions</th>
              </tr>
            </thead>
            <tbody>
              {loading ? (
                Array.from({ length: 5 }).map((_, i) => (
                  <tr key={i} className="border-b border-slate-100">
                    {Array.from({ length: 7 }).map((__, j) => (
                      <td key={j} className="px-4 py-4"><Skeleton className="h-4 w-full max-w-[140px]" /></td>
                    ))}
                  </tr>
                ))
              ) : rows.length === 0 ? (
                <tr>
                  <td colSpan={7}>
                    {slabs.length === 0 ? (
                      <EmptyState title="No commission slabs yet" description="Create your first slab, then set its commission rates and assign it to users." />
                    ) : (
                      <EmptyState title="No slab matches these filters" description="Try a different search or clear the filters." />
                    )}
                  </td>
                </tr>
              ) : (
                rows.map((x, i) => {
                  const h = healthOf(x);
                  const inUse = x.userCount > 0 || x.childCount > 0;
                  return (
                    <tr key={x.id} className={cn('border-b border-slate-100 align-top last:border-0', x.isActive ? 'bg-white' : 'bg-slate-50')}>
                      <td className="px-4 py-3.5 text-slate-400 tabular-nums">{i + 1}</td>

                      {/* Slab */}
                      <td className="min-w-[240px] px-4 py-3.5">
                        <Link to={ratesLink(x)} className={cn('font-semibold hover:text-brand-700 hover:underline', x.isActive ? 'text-slate-900' : 'text-slate-500')}>
                          {x.name}
                        </Link>
                        <div className="mt-1 flex flex-wrap items-center gap-x-2 gap-y-1 text-xs text-slate-400">
                          <Badge tone={x.isReseller ? 'info' : 'brand'} className="px-1.5 py-0 text-[10px] font-semibold uppercase tracking-wide">
                            {x.isReseller ? 'Reseller' : 'Platform'}
                          </Badge>
                          {x.isReseller && x.parentName ? (
                            <span className="inline-flex items-center gap-1"><GitBranch className="size-3" />from <span className="font-medium text-slate-500">{x.parentName}</span></span>
                          ) : (
                            <span>Created {dateOnly(x.createdAt)}</span>
                          )}
                          {x.childCount > 0 && (
                            <span className="inline-flex items-center gap-1"><GitBranch className="size-3 rotate-180" />{x.childCount} reseller slab{x.childCount > 1 ? 's' : ''}</span>
                          )}
                          {(h.tone === 'warning' || h.tone === 'danger') && (
                            <span title={h.detail}>
                              <Badge tone={h.tone} className="whitespace-nowrap px-1.5 py-0 text-[10px] font-semibold"><AlertTriangle className="size-3" />{h.label}</Badge>
                            </span>
                          )}
                        </div>
                      </td>

                      {/* Owner */}
                      <td className="px-4 py-3.5">
                        <div className="max-w-[200px] truncate font-medium text-slate-700" title={x.ownerName}>
                          {x.ownerType === UserTypeCode.Admin ? 'Platform (Admin)' : x.ownerName}
                        </div>
                        <div className="text-xs text-slate-400">
                          {x.ownerType === UserTypeCode.Admin ? 'Managed centrally' : roleLabel(x.ownerType, 'Reseller')}
                        </div>
                      </td>

                      {/* Users */}
                      <td className="px-4 py-3.5 text-right">
                        {x.userCount > 0 ? (
                          <button
                            type="button"
                            onClick={() => setViewUsers(x)}
                            className="inline-flex items-center gap-1 rounded-md px-1.5 py-0.5 font-semibold tabular-nums text-brand-700 hover:bg-brand-50 hover:underline"
                            title="Show assigned users"
                          >
                            <Users className="size-3.5 opacity-60" />{x.userCount.toLocaleString('en-IN')}
                          </button>
                        ) : (
                          <span className="tabular-nums text-slate-300">0</span>
                        )}
                        <div className="mt-0.5 text-xs text-slate-400">
                          {x.userCount === 0 ? 'Unassigned' : (
                            <span title={x.usersByRole.map(([r, c]) => `${roleLabel(r, 'Other')}: ${c}`).join('\n')}>
                              {x.usersByRole.map(([r, c]) => `${c} ${ROLE_SHORT[r] ?? roleLabel(r, 'Other')}`).join(' · ')}
                            </span>
                          )}
                        </div>
                        {x.userCount > x.activeUserCount && (
                          <div className="text-[11px] text-warning-600">{x.userCount - x.activeUserCount} inactive</div>
                        )}
                      </td>

                      {/* Status */}
                      <td className="px-4 py-3.5">
                        <button
                          type="button"
                          onClick={() => onToggle(x)}
                          disabled={toggleMut.isPending}
                          title={x.isActive ? 'Click to deactivate' : 'Click to activate'}
                          className="group inline-flex items-center gap-2 disabled:opacity-60"
                        >
                          <span className={cn('relative h-5 w-9 rounded-full transition-colors', x.isActive ? 'bg-success-500' : 'bg-slate-300')}>
                            <span className={cn('absolute top-0.5 size-4 rounded-full bg-white shadow transition-all', x.isActive ? 'left-[18px]' : 'left-0.5')} />
                          </span>
                          <span className={cn('text-xs font-medium', x.isActive ? 'text-success-600' : 'text-slate-500')}>
                            {x.isActive ? 'Active' : 'Inactive'}
                          </span>
                        </button>
                      </td>

                      {/* Updated */}
                      <td className="whitespace-nowrap px-4 py-3.5 text-slate-600" title={dateTime(x.updatedAt)}>
                        {dateOnly(x.updatedAt)}
                      </td>

                      {/* Actions — pinned, so they stay reachable when the table scrolls sideways */}
                      <td className={cn("sticky right-0 px-4 py-3.5 shadow-[-8px_0_8px_-8px_rgba(15,23,42,0.15)]", x.isActive ? "bg-white" : "bg-slate-50")}>
                        <div className="flex justify-end gap-1">
                          <Button size="sm" variant="outline" onClick={() => navigate(ratesLink(x))} title="Set commission rates">
                            <SlidersHorizontal className="size-4" />Rates
                          </Button>
                          <IconBtn title="Edit slab" onClick={() => setForm({ mode: 'edit', slab: x })}><Pencil className="size-4" /></IconBtn>
                          <IconBtn
                            title={inUse
                              ? `Cannot delete — ${x.userCount > 0 ? `assigned to ${x.userCount} user(s)` : `${x.childCount} reseller slab(s) cut from it`}`
                              : 'Delete slab'}
                            onClick={() => onDelete(x)}
                            disabled={inUse || deleteMut.isPending}
                            danger
                          >
                            <Trash2 className="size-4" />
                          </IconBtn>
                        </div>
                      </td>
                    </tr>
                  );
                })
              )}
            </tbody>
          </table>
        </div>

        {!loading && rows.length > 0 && (
          <div className="flex flex-wrap items-center justify-between gap-2 border-t border-slate-100 bg-slate-50/40 px-4 py-2.5 text-xs text-slate-500">
            <span>
              Showing <span className="font-semibold tabular-nums text-slate-700">{rows.length}</span> of{' '}
              <span className="font-semibold tabular-nums text-slate-700">{slabs.length}</span> slabs ·{' '}
              <span className="font-semibold tabular-nums text-slate-700">{rows.reduce((t, x) => t + x.userCount, 0).toLocaleString('en-IN')}</span> users
            </span>
            <span className="text-slate-400">Platform slabs are managed here · reseller slabs are priced by their owners under “My Commission Slabs”</span>
          </div>
        )}
      </div>

      {viewUsers && (
        <AssignedUsersModal slab={viewUsers} manageLink={usersLink(viewUsers)} onClose={() => setViewUsers(null)} />
      )}

      {form && (
        <SlabFormModal
          key={form.mode === 'edit' ? form.slab.id : 'new'}
          slab={form.mode === 'edit' ? form.slab : undefined}
          existing={slabs}
          saving={saveMut.isPending}
          onClose={() => setForm(null)}
          onSave={(v) => saveMut.mutate(v)}
        />
      )}
    </>
  );
}

// ── Pieces ────────────────────────────────────────────────────────────────────────────────

function SortTh({ label, k, sort, onSort, align }: {
  label: string;
  k: SortKey;
  sort: { key: SortKey; dir: 'asc' | 'desc' };
  onSort: (k: SortKey) => void;
  align?: 'right';
}) {
  const active = sort.key === k;
  const Icon = !active ? ArrowUpDown : sort.dir === 'asc' ? ArrowUp : ArrowDown;
  return (
    <th className={cn('px-4 py-3', align === 'right' && 'text-right')} aria-sort={active ? (sort.dir === 'asc' ? 'ascending' : 'descending') : 'none'}>
      <button
        type="button"
        onClick={() => onSort(k)}
        className={cn('inline-flex items-center gap-1 uppercase tracking-wide hover:text-slate-800', active && 'text-slate-800')}
      >
        {label}
        <Icon className={cn('size-3', !active && 'opacity-40')} />
      </button>
    </th>
  );
}

function IconBtn({ children, title, onClick, disabled, danger }: {
  children: React.ReactNode;
  title: string;
  onClick: () => void;
  disabled?: boolean;
  danger?: boolean;
}) {
  return (
    <button
      type="button"
      title={title}
      aria-label={title}
      onClick={onClick}
      disabled={disabled}
      className={cn(
        'inline-flex size-9 items-center justify-center rounded-lg text-slate-500 transition-colors disabled:cursor-not-allowed disabled:opacity-35',
        danger ? 'hover:bg-danger-50 hover:text-danger-600 disabled:hover:bg-transparent disabled:hover:text-slate-500'
          : 'hover:bg-slate-100 hover:text-slate-800',
      )}
    >
      {children}
    </button>
  );
}

function Segmented<T extends string>({ value, onChange, options }: {
  value: T;
  onChange: (v: T) => void;
  options: { value: T; label: string }[];
}) {
  return (
    <div className="inline-flex shrink-0 rounded-lg border border-slate-200 bg-slate-50 p-0.5" role="tablist">
      {options.map((o) => (
        <button
          key={o.value}
          type="button"
          role="tab"
          aria-selected={value === o.value}
          onClick={() => onChange(o.value)}
          className={cn(
            'h-9 rounded-md px-3 text-sm font-medium transition-colors md:h-8',
            value === o.value ? 'bg-white text-slate-900 shadow-sm ring-1 ring-slate-200' : 'text-slate-500 hover:text-slate-800',
          )}
        >
          {o.label}
        </button>
      ))}
    </div>
  );
}

function SlabFormModal({ slab, existing, saving, onClose, onSave }: {
  slab?: Slab;
  existing: Slab[];
  saving: boolean;
  onClose: () => void;
  onSave: (v: { id?: number; name: string; isActive: boolean }) => void;
}) {
  const [name, setName] = useState(slab?.name ?? '');
  const [isActive, setIsActive] = useState(slab?.isActive ?? true);
  const [touched, setTouched] = useState(false);

  const trimmed = name.trim();
  const duplicate = existing.some((x) => x.id !== slab?.id && x.name.trim().toLowerCase() === trimmed.toLowerCase());
  const error = !trimmed ? 'Slab name is required.'
    : trimmed.length > 80 ? 'Keep the name within 80 characters.'
      : duplicate ? 'A slab with this name already exists.'
        : '';

  const submit = () => {
    setTouched(true);
    if (error) return;
    onSave({ id: slab?.id, name: trimmed, isActive });
  };

  return (
    <Modal open onClose={onClose} title={slab ? `Edit slab — ${slab.name}` : 'New commission slab'} size="md">
      <form
        className="space-y-5"
        onSubmit={(e) => { e.preventDefault(); submit(); }}
      >
        <Input
          label="Slab name"
          placeholder="e.g. Retailer Gold, Distributor Standard"
          value={name}
          onChange={(e) => setName(e.target.value)}
          onBlur={() => setTouched(true)}
          error={touched ? error : undefined}
          hint="Users see this name on their commission statement."
          autoFocus
        />

        <label className="flex cursor-pointer items-start gap-3 rounded-lg border border-slate-200 p-3 hover:bg-slate-50">
          <input
            type="checkbox"
            checked={isActive}
            onChange={(e) => setIsActive(e.target.checked)}
            className="mt-0.5 size-4 rounded border-slate-300 text-brand-600 focus:ring-brand-500"
          />
          <span>
            <span className="block text-sm font-medium text-slate-800">Active</span>
            <span className="block text-xs text-slate-500">Inactive slabs are hidden from the slab pickers when assigning users.</span>
          </span>
        </label>

        {slab && (
          <dl className="grid grid-cols-3 gap-3 rounded-lg bg-slate-50 p-3 text-center">
            <div><dt className="text-[11px] uppercase tracking-wide text-slate-400">Users</dt><dd className="font-semibold tabular-nums text-slate-800">{slab.userCount}</dd></div>
            <div><dt className="text-[11px] uppercase tracking-wide text-slate-400">Rate bands</dt><dd className="font-semibold tabular-nums text-slate-800">{slab.bandCount}</dd></div>
            <div><dt className="text-[11px] uppercase tracking-wide text-slate-400">Owner</dt><dd className="truncate font-semibold text-slate-800" title={slab.ownerName}>{slab.ownerName}</dd></div>
          </dl>
        )}

        {slab && slab.isActive && !isActive && slab.userCount > 0 && (
          <div className="flex gap-2 rounded-lg border border-warning-500/30 bg-warning-50 px-3 py-2.5 text-xs text-warning-600">
            <AlertTriangle className="mt-0.5 size-4 shrink-0" />
            This slab is assigned to {slab.userCount} user(s). Deactivating it hides it from slab pickers; move those users to another slab if they should stop earning on it.
          </div>
        )}

        <div className="flex justify-end gap-2 border-t border-slate-100 pt-4">
          <Button type="button" variant="outline" onClick={onClose}>Cancel</Button>
          <Button type="submit" loading={saving} disabled={touched && Boolean(error)}>
            {slab ? 'Save changes' : 'Create slab'}
          </Button>
        </div>
      </form>
    </Modal>
  );
}

// ── Assigned users popup ─────────────────────────────────────────────────────────────────

// IsActive is left out on purpose: inactive accounts still hold the slab and belong in the list.
const ALL_USERS = { PageNumber: 1, PageSize: 10000, TakeCount: 10000, SkipCount: 0, ShowDeleted: false };

interface Holder {
  id: number;
  name: string;
  subName: string;
  code: string;
  mobile: string;
  roleId: number;
  role: string;
  upline: string;
  isActive: boolean;
  assignedOn: string;
}

function AssignedUsersModal({ slab, manageLink, onClose }: { slab: Slab; manageLink: string; onClose: () => void }) {
  const navigate = useNavigate();
  const [q, setQ] = useState('');
  const [role, setRole] = useState<number | 'all'>('all');

  // Same lists (and cache keys) the Assign Slab screen reads, so opening one warms the other.
  const mapQ = useQuery({ queryKey: ['crud', 'UserSlabMapping/GetAll', {}], queryFn: () => fetchList('UserSlabMapping/GetAll', {}), staleTime: 30_000 });
  const usersQ = useQuery({ queryKey: ['crud', 'Users/Select', ALL_USERS], queryFn: () => fetchList('Users/Select', ALL_USERS), staleTime: 60_000 });

  const holders = useMemo<Holder[]>(() => {
    const byId = new Map<number, Row>();
    for (const u of usersQ.data ?? []) byId.set(n(u, 'UserMasterID'), u);
    const seen = new Set<number>();
    const out: Holder[] = [];
    for (const m of mapQ.data ?? []) {
      if (n(m, 'SlabMasterID') !== slab.id) continue;
      const uid = n(m, 'UserID');
      if (seen.has(uid)) continue;
      seen.add(uid);
      const u = byId.get(uid);
      if (!u) continue; // a mapping left behind by a deleted account
      const firm = s(u, 'FirmName').trim();
      const person = s(u, 'PersonName').trim();
      const roleId = n(u, 'UserTypeID');
      out.push({
        id: uid,
        name: firm || person || `User ${uid}`,
        subName: firm && person && firm.toLowerCase() !== person.toLowerCase() ? person : '',
        code: s(u, 'UniqueReferenceNo'),
        mobile: s(u, 'MobileNumber'),
        roleId,
        role: roleLabel(roleId, s(u, 'UserType') || '—'),
        upline: s(u, 'ParentName'),
        isActive: Boolean(getField(u, 'IsActive')),
        assignedOn: s(m, 'DateTime'),
      });
    }
    return out.sort((a, b) =>
      ROLE_ORDER.indexOf(a.roleId) - ROLE_ORDER.indexOf(b.roleId) || a.name.localeCompare(b.name));
  }, [mapQ.data, usersQ.data, slab.id]);

  const roles = useMemo(() => {
    const c = new Map<number, number>();
    for (const h of holders) c.set(h.roleId, (c.get(h.roleId) ?? 0) + 1);
    return [...c.entries()].sort((a, b) => ROLE_ORDER.indexOf(a[0]) - ROLE_ORDER.indexOf(b[0]));
  }, [holders]);

  const shown = useMemo(() => {
    const t = q.trim().toLowerCase();
    return holders.filter((h) =>
      (role === 'all' || h.roleId === role)
      && (!t || `${h.name} ${h.subName} ${h.code} ${h.mobile} ${h.upline}`.toLowerCase().includes(t)));
  }, [holders, q, role]);

  const loading = mapQ.isLoading || usersQ.isLoading;

  return (
    <Modal open onClose={onClose} title={`Users on “${slab.name}”`} size="xl">
      <div className="mb-3 flex flex-col gap-3 sm:flex-row sm:items-center">
        <div className="w-full sm:max-w-xs">
          <Input
            placeholder="Search name, mobile, code…"
            value={q}
            onChange={(e) => setQ(e.target.value)}
            leftIcon={<Search className="size-4" />}
            autoFocus
          />
        </div>
        {roles.length > 1 && (
          <Segmented<string>
            value={String(role)}
            onChange={(v) => setRole(v === 'all' ? 'all' : Number(v))}
            options={[
              { value: 'all', label: `All (${holders.length})` },
              ...roles.map(([r, c]) => ({ value: String(r), label: `${ROLE_SHORT[r] ?? roleLabel(r, 'Other')} (${c})` })),
            ]}
          />
        )}
        <span className="text-sm text-slate-400 tabular-nums sm:ml-auto">
          {loading ? 'Loading…' : `${shown.length} of ${holders.length}`}
        </span>
      </div>

      <div className="max-h-[60vh] overflow-auto rounded-lg border border-slate-200">
        <table className="w-full border-collapse text-sm">
          <thead className="sticky top-0 z-10">
            <tr className="border-b border-slate-200 bg-slate-50 text-left text-[11px] font-semibold uppercase tracking-wide text-slate-500 [&>th]:whitespace-nowrap [&>th]:px-3 [&>th]:py-2.5">
              <th className="w-10">#</th>
              <th>User</th>
              <th>Mobile</th>
              <th>Role</th>
              <th>Upline</th>
              <th>Status</th>
              <th>Assigned on</th>
            </tr>
          </thead>
          <tbody>
            {loading ? (
              Array.from({ length: 6 }).map((_, i) => (
                <tr key={i} className="border-b border-slate-100">
                  {Array.from({ length: 7 }).map((__, j) => <td key={j} className="px-3 py-3"><Skeleton className="h-4 w-full max-w-[120px]" /></td>)}
                </tr>
              ))
            ) : shown.length === 0 ? (
              <tr><td colSpan={7}>
                <EmptyState
                  title={holders.length === 0 ? 'No users on this slab' : 'No user matches'}
                  description={holders.length === 0 ? 'Assign this slab to users from Assign Slab.' : 'Try a different search or role.'}
                />
              </td></tr>
            ) : (
              shown.map((h, i) => (
                <tr key={h.id} className="border-b border-slate-100 last:border-0 hover:bg-slate-50/70">
                  <td className="px-3 py-2.5 text-slate-400 tabular-nums">{i + 1}</td>
                  <td className="px-3 py-2.5">
                    <div className="font-medium text-slate-800">{h.name}</div>
                    {(h.subName || h.code) && (
                      <div className="text-xs text-slate-400">{[h.subName, h.code].filter(Boolean).join(' · ')}</div>
                    )}
                  </td>
                  <td className="whitespace-nowrap px-3 py-2.5 tabular-nums text-slate-600">{h.mobile || '—'}</td>
                  <td className="whitespace-nowrap px-3 py-2.5 text-slate-600">{h.role}</td>
                  <td className="max-w-[180px] truncate px-3 py-2.5 text-slate-600" title={h.upline}>{h.upline || '—'}</td>
                  <td className="px-3 py-2.5">
                    <Badge tone={h.isActive ? 'success' : 'neutral'}>{h.isActive ? 'Active' : 'Inactive'}</Badge>
                  </td>
                  <td className="whitespace-nowrap px-3 py-2.5 text-slate-500">{h.assignedOn ? dateOnly(h.assignedOn) : '—'}</td>
                </tr>
              ))
            )}
          </tbody>
        </table>
      </div>

      <div className="mt-4 flex items-center justify-between gap-3">
        <span className="text-xs text-slate-400">To move users to another slab, use Assign Slab.</span>
        <div className="flex gap-2">
          <Button variant="outline" onClick={onClose}>Close</Button>
          <Button onClick={() => navigate(manageLink)}><UserPlus className="size-4" />Manage assignments</Button>
        </div>
      </div>
    </Modal>
  );
}
