import { useEffect, useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AlertTriangle, Info, Layers, Pencil, Power, RefreshCw, Route, Save, Server, Trash2, X, Plus } from 'lucide-react';
import { apiPost } from '@/lib/apiClient';
import { fetchList } from '@/api/list.api';
import { getField } from '@/lib/row';
import { inr, dateTime } from '@/lib/format';
import { cn } from '@/lib/cn';
import { useToast } from '@/components/ui/Toast';
import { PageHeader } from '@/components/ui/PageHeader';
import { Button } from '@/components/ui/Button';
import { Input } from '@/components/ui/Input';
import { Select } from '@/components/ui/Select';
import { Badge } from '@/components/ui/Badge';
import { Card, CardBody, CardHeader, CardTitle } from '@/components/ui/Card';
import { EmptyState } from '@/components/ui/EmptyState';
import { StatTile, STAT_STRIP } from '@/components/ui/StatTile';
import { pickIcon } from '@/components/layout/iconMap';
import type { CustomScreenProps } from './registry';

/**
 * DMT Range Routing — a transfer whose amount falls inside a band goes ONLY through that band's
 * gateway; any other amount follows the DMT Settings sequence. A retailer with a User-wise DMT
 * Routing rule never reaches this step.
 *
 * Providers and operators come from RangeWiseSequence/Setup, which returns only money-transfer
 * gateways (JaiJui / Nexmint / RabiPay / Eko) and DMT operators. Add and edit share one form on
 * the page — no dialogs.
 */

type Row = Record<string, unknown>;

interface Band {
  id: number;
  providerId: number;
  providerName: string;
  serviceId: number;
  operatorId: number;
  operatorName: string;
  from: number;
  to: number;
  paused: boolean;
  updated: string;
}

interface Gateway { id: number; name: string; family: string; active: boolean; live: boolean; sequence: number }
interface DmtOperator { id: number; name: string; serviceId: number; serviceName: string; active: boolean }
interface Draft { id: number; from: string; to: string; providerId: string; paused: boolean }

const EMPTY: Draft = { id: 0, from: '', to: '', providerId: '', paused: false };
const num = (v: unknown) => Number(v ?? 0) || 0;
const str = (v: unknown) => String(v ?? '');
const parseAmount = (s: string) => (s.trim() === '' ? NaN : Number(s));

function toBand(r: Row): Band {
  return {
    id: num(getField(r, 'RangeWiseSequenceID')),
    providerId: num(getField(r, 'ProviderID')),
    providerName: str(getField(r, 'ProviderName')),
    serviceId: num(getField(r, 'ServiceID')),
    operatorId: num(getField(r, 'OperatorID')),
    operatorName: str(getField(r, 'OperatorName')),
    from: num(getField(r, 'FromAmount')),
    to: num(getField(r, 'ToAmount')),
    paused: Boolean(getField(r, 'IsDelete')),
    updated: str(getField(r, 'UpdatedateTime')),
  };
}

async function mustPost(endpoint: string, payload: unknown) {
  const res = await apiPost(endpoint, payload);
  if (!res.ok) throw new Error(res.message || 'Request failed.');
  return res;
}

async function fetchSetup(): Promise<{ gateways: Gateway[]; operators: DmtOperator[] }> {
  const res = await apiPost<Row>('RangeWiseSequence/Setup', {});
  if (!res.ok || !res.data) throw new Error(res.message || 'Could not load the DMT gateways.');
  const d = res.data;
  return {
    gateways: ((getField(d, 'Providers') as Row[]) ?? []).map((p) => ({
      id: num(getField(p, 'ProviderID')),
      name: str(getField(p, 'ProviderName')),
      family: str(getField(p, 'Family')),
      active: Boolean(getField(p, 'IsActive')),
      live: Boolean(getField(p, 'IsLive')),
      sequence: num(getField(p, 'Sequence')),
    })),
    operators: ((getField(d, 'Operators') as Row[]) ?? []).map((o) => ({
      id: num(getField(o, 'OperatorID')),
      name: str(getField(o, 'OperatorName')),
      serviceId: num(getField(o, 'ServiceID')),
      serviceName: str(getField(o, 'ServiceName')),
      active: Boolean(getField(o, 'IsActive')),
    })),
  };
}

export function DmtRangeRoutingScreen({ def }: CustomScreenProps) {
  const toast = useToast();
  const qc = useQueryClient();

  const setupQ = useQuery({ queryKey: ['dmt-range', 'setup'], queryFn: fetchSetup, staleTime: 30_000 });
  const bandsQ = useQuery({
    queryKey: ['dmt-range', 'bands'],
    queryFn: async () => (await fetchList('RangeWiseSequence/GetAll', {})).map(toBand),
  });

  const gateways = useMemo(() => setupQ.data?.gateways ?? [], [setupQ.data]);
  const operators = useMemo(() => setupQ.data?.operators ?? [], [setupQ.data]);
  const bands = useMemo(() => bandsQ.data ?? [], [bandsQ.data]);
  const gatewayById = useMemo(() => new Map(gateways.map((g) => [g.id, g])), [gateways]);

  // Operator: the first one that already has bands, else the first active one.
  const [opId, setOpId] = useState('');
  useEffect(() => {
    if (opId !== '' && operators.some((o) => String(o.id) === opId)) return;
    const pick = operators.find((o) => bands.some((b) => b.operatorId === o.id)) ?? operators.find((o) => o.active) ?? operators[0];
    if (pick) setOpId(String(pick.id));
  }, [operators, bands, opId]);
  const operator = operators.find((o) => String(o.id) === opId);

  const opBands = useMemo(
    () => bands.filter((b) => String(b.operatorId) === opId).sort((a, b) => a.from - b.from || a.id - b.id),
    [bands, opId],
  );
  const liveBands = opBands.filter((b) => !b.paused);
  const defaultChain = gateways.filter((g) => g.live).sort((a, b) => a.sequence - b.sequence);

  /** What the router will do with a band. null = it routes. */
  const issueOf = (b: Band): { tone: 'danger' | 'warning' | 'neutral'; label: string; detail: string } | null => {
    const g = gatewayById.get(b.providerId);
    if (b.paused) return { tone: 'neutral', label: 'Paused', detail: g ? 'Uses the DMT Settings sequence' : 'Not a DMT gateway — edit before resuming' };
    if (!operators.some((o) => o.id === b.operatorId)) return { tone: 'danger', label: 'Never applies', detail: 'Not a money-transfer operator' };
    if (!g) return { tone: 'danger', label: 'Refused', detail: 'Not a DMT gateway — edit and choose one' };
    if (!g.live) return { tone: 'danger', label: 'Refused', detail: `${g.name} is off in DMT Settings` };
    const clash = bands.find((x) => x.id !== b.id && !x.paused && x.operatorId === b.operatorId && b.from <= x.to && b.to >= x.from);
    if (clash) return { tone: 'warning', label: 'Overlap', detail: `Clashes with ${inr(clash.from)} – ${inr(clash.to)}` };
    return null;
  };

  // ---- Figures --------------------------------------------------------------------------------
  const activeCount = bands.filter((b) => !b.paused).length;
  const coveredOps = operators.filter((o) => bands.some((b) => b.operatorId === o.id && !b.paused)).length;
  const attention = bands.filter((b) => { const i = issueOf(b); return i && i.tone !== 'neutral'; }).length;

  // ---- Form (add + edit) ----------------------------------------------------------------------
  const [draft, setDraft] = useState<Draft>(EMPTY);
  const [confirmId, setConfirmId] = useState(0);
  useEffect(() => { setDraft(EMPTY); setConfirmId(0); }, [opId]);

  const from = parseAmount(draft.from);
  const to = parseAmount(draft.to);
  const errors: string[] = [];
  const warnings: string[] = [];
  if (draft.from !== '' && (Number.isNaN(from) || from < 0)) errors.push('From amount must be ₹0 or more.');
  if (draft.to !== '' && (Number.isNaN(to) || to < 0)) errors.push('To amount must be ₹0 or more.');
  if (!Number.isNaN(from) && !Number.isNaN(to) && to <= from) errors.push('To amount must be greater than From amount.');
  if (!Number.isNaN(from) && !Number.isNaN(to) && to > from && !draft.paused) {
    const clash = opBands.find((x) => x.id !== draft.id && !x.paused && from <= x.to && to >= x.from);
    if (clash) errors.push(`Overlaps the ${inr(clash.from)} – ${inr(clash.to)} band. Both ends are inclusive — start at ${inr(Math.floor(clash.to) + 1)}.`);
  }
  const chosen = gatewayById.get(Number(draft.providerId));
  if (chosen && !chosen.live) warnings.push(`${chosen.name} is not live in DMT Settings — transfers in this band will be refused until it is switched on.`);
  const ready = !!operator && !Number.isNaN(from) && !Number.isNaN(to) && !!chosen && errors.length === 0;
  const nextFrom = liveBands.length ? Math.floor(Math.max(...liveBands.map((b) => b.to))) + 1 : 0;
  const editing = opBands.find((b) => b.id === draft.id);

  const refresh = () => qc.invalidateQueries({ queryKey: ['dmt-range', 'bands'] });
  const body = (b: { id: number; from: number; to: number; providerId: number; paused: boolean }) => ({
    ...(b.id ? { RangeWiseSequenceID: b.id } : {}),
    ProviderID: b.providerId,
    ServiceID: operator?.serviceId ?? 0,
    OperatorID: Number(opId),
    FromAmount: b.from,
    ToAmount: b.to,
    IsDelete: b.paused,
  });

  const saveMut = useMutation({
    mutationFn: (b: { id: number; from: number; to: number; providerId: number; paused: boolean }) =>
      mustPost(b.id ? 'RangeWiseSequence/Update' : 'RangeWiseSequence/Create', body(b)),
    onSuccess: (_r, b) => { toast.success(b.id ? 'Band updated.' : 'Band added.'); setDraft(EMPTY); refresh(); },
    onError: (e: Error) => toast.error(e.message),
  });
  const toggleMut = useMutation({
    mutationFn: (b: Band) => mustPost('RangeWiseSequence/Update', body({ id: b.id, from: b.from, to: b.to, providerId: b.providerId, paused: !b.paused })),
    onSuccess: (_r, b) => { toast.success(b.paused ? 'Band resumed.' : 'Band paused.'); refresh(); },
    onError: (e: Error) => toast.error(e.message),
  });
  const deleteMut = useMutation({
    mutationFn: (id: number) => mustPost('RangeWiseSequence/Delete', { RangeWiseSequenceID: id }),
    onSuccess: () => { toast.success('Band deleted.'); setConfirmId(0); refresh(); },
    onError: (e: Error) => toast.error(e.message),
  });

  const submit = () => {
    if (!ready) return;
    saveMut.mutate({ id: draft.id, from, to, providerId: Number(draft.providerId), paused: draft.paused });
  };
  const edit = (b: Band) => {
    setConfirmId(0);
    setDraft({ id: b.id, from: String(b.from), to: String(b.to), providerId: gatewayById.has(b.providerId) ? String(b.providerId) : '', paused: b.paused });
    window.scrollTo({ top: 0, behavior: 'smooth' });
  };

  // ---- Route tester ---------------------------------------------------------------------------
  const [testAmount, setTestAmount] = useState('5000');
  const ta = parseAmount(testAmount);
  const hit = Number.isNaN(ta) ? undefined : liveBands.find((b) => ta >= b.from && ta <= b.to);
  const hitGateway = hit ? gatewayById.get(hit.providerId) : undefined;

  const loading = setupQ.isLoading || bandsQ.isLoading;

  return (
    <>
      <PageHeader
        title={def.title}
        subtitle={def.subtitle}
        icon={pickIcon(def.title)}
        actions={
          <Button variant="outline" onClick={() => { setupQ.refetch(); bandsQ.refetch(); }} loading={setupQ.isFetching || bandsQ.isFetching}>
            <RefreshCw className="size-4" /> Refresh
          </Button>
        }
      />

      <div className={cn(STAT_STRIP, 'grid-cols-2 lg:grid-cols-4')}>
        <StatTile label="Active bands" value={activeCount} icon={Layers} tone="bg-brand-50 text-brand-600" loading={loading} />
        <StatTile label="Operators covered" value={`${coveredOps} / ${operators.length}`} icon={Route} tone="bg-info-50 text-info-600" loading={loading} />
        <StatTile label="Live DMT gateways" value={`${defaultChain.length} / ${gateways.length}`} icon={Server} tone="bg-success-50 text-success-600" loading={loading} />
        <StatTile label="Needs attention" value={attention} icon={AlertTriangle} tone={attention ? 'bg-danger-50 text-danger-600' : 'bg-slate-100 text-slate-400'} loading={loading} />
      </div>

      {setupQ.isError && (
        <div className="mb-4 flex items-start gap-2.5 rounded-card border border-danger-500/20 bg-danger-50 px-4 py-3 text-sm text-danger-600">
          <AlertTriangle className="mt-0.5 size-4 shrink-0" /> {(setupQ.error as Error).message}
        </div>
      )}

      {/* Add / edit band */}
      <div className="mb-6 rounded-card border border-slate-200/70 bg-white p-5 shadow-card">
        <div className="mb-3 flex items-center justify-between gap-3">
          <h2 className="font-display text-base font-bold text-slate-900">
            {editing ? `Edit band ${inr(editing.from)} – ${inr(editing.to)}` : 'Add band'}
          </h2>
          {editing && <Badge tone="brand">Editing</Badge>}
        </div>
        <div className="grid gap-3 md:grid-cols-2 lg:grid-cols-5">
          <Select label="Operator" value={opId} onChange={(e) => setOpId(e.target.value)} disabled={draft.id > 0}>
            {operators.length === 0 && <option value="">No DMT operator</option>}
            {operators.map((o) => (
              <option key={o.id} value={String(o.id)}>{`${o.name}${o.active ? '' : ' (inactive)'}`}</option>
            ))}
          </Select>
          <Input
            label="From amount (₹)"
            type="number"
            min={0}
            value={draft.from}
            placeholder={String(nextFrom)}
            onFocus={() => { if (!draft.id && draft.from === '' && liveBands.length) setDraft((d) => ({ ...d, from: String(nextFrom) })); }}
            onChange={(e) => setDraft((d) => ({ ...d, from: e.target.value }))}
          />
          <Input
            label="To amount (₹)"
            type="number"
            min={0}
            value={draft.to}
            placeholder="e.g. 25000"
            onChange={(e) => setDraft((d) => ({ ...d, to: e.target.value }))}
          />
          <Select label="Route through (DMT gateway)" value={draft.providerId} onChange={(e) => setDraft((d) => ({ ...d, providerId: e.target.value }))}>
            <option value="">Select DMT gateway</option>
            {gateways.map((g) => (
              <option key={g.id} value={String(g.id)}>{`${g.name}${g.live ? '' : ' (not live)'}`}</option>
            ))}
          </Select>
          <div className="flex items-end gap-2">
            <Button onClick={submit} disabled={!ready} loading={saveMut.isPending}>
              {draft.id ? <Save className="size-4" /> : <Plus className="size-4" />} {draft.id ? 'Save' : 'Add band'}
            </Button>
            {(draft.id > 0 || draft.from || draft.to || draft.providerId) && (
              <Button variant="outline" onClick={() => setDraft(EMPTY)} disabled={saveMut.isPending}>
                <X className="size-4" /> {draft.id ? 'Cancel' : 'Clear'}
              </Button>
            )}
          </div>
        </div>
        {(errors.length > 0 || warnings.length > 0) && (
          <div className="mt-3 space-y-1">
            {errors.map((m) => <p key={m} className="flex items-start gap-1.5 text-xs font-medium text-danger-600"><AlertTriangle className="mt-px size-3.5 shrink-0" /> {m}</p>)}
            {warnings.map((m) => <p key={m} className="flex items-start gap-1.5 text-xs font-medium text-warning-600"><AlertTriangle className="mt-px size-3.5 shrink-0" /> {m}</p>)}
          </div>
        )}
      </div>

      <div className="mb-4 flex items-start gap-2.5 rounded-card border border-brand-100 bg-brand-50/50 px-4 py-3 text-xs leading-relaxed text-slate-600">
        <Info className="mt-0.5 size-4 shrink-0 text-brand-600" />
        <p>
          Order: <b>1. User-wise DMT Routing</b> → <b>2. DMT Range Routing</b> (only the band's gateway, no failover) →{' '}
          <b>3. DMT Settings sequence</b> (failover on an explicit decline). Both ends of a band are inclusive, and bands of
          one operator may not overlap.
        </p>
      </div>

      <div className="grid gap-6 lg:grid-cols-[minmax(0,1fr)_320px]">
        {/* Bands */}
        <div className="min-w-0">
          <h2 className="mb-3 font-display text-base font-bold text-slate-900">
            Routing bands{operator ? ` — ${operator.name}` : ''}
          </h2>
          <div className="overflow-hidden rounded-card border border-slate-200/70 bg-white shadow-card">
            <div className="overflow-x-auto">
              <table className="w-full border-collapse text-sm">
                <thead>
                  <tr className="border-b border-slate-200 bg-slate-50/80">
                    {['#', 'Amount band', 'Routed through', 'Status', 'Updated'].map((h) => (
                      <th key={h} className="whitespace-nowrap px-4 py-3 text-left text-xs font-semibold uppercase tracking-wide text-slate-500">{h}</th>
                    ))}
                    <th className="whitespace-nowrap px-4 py-3 text-right text-xs font-semibold uppercase tracking-wide text-slate-500">Actions</th>
                  </tr>
                </thead>
                <tbody>
                  {loading ? (
                    Array.from({ length: 3 }).map((_, i) => (
                      <tr key={i} className="border-b border-slate-100 last:border-0">
                        {Array.from({ length: 6 }).map((__, c) => (
                          <td key={c} className="px-4 py-3"><div className="h-4 w-20 animate-pulse rounded bg-slate-100" /></td>
                        ))}
                      </tr>
                    ))
                  ) : opBands.length === 0 ? (
                    <tr>
                      <td colSpan={6}>
                        <EmptyState icon={Layers} title="No bands for this operator" description="Every transfer follows the DMT Settings sequence. Add a band above to pin an amount range to one gateway." />
                      </td>
                    </tr>
                  ) : (
                    opBands.map((b, i) => {
                      const g = gatewayById.get(b.providerId);
                      const issue = issueOf(b);
                      return (
                        <tr key={b.id} className={cn('border-b border-slate-100 transition-colors last:border-0 even:bg-slate-50/40 hover:bg-brand-50/40', b.paused && 'opacity-60', draft.id === b.id && 'bg-brand-50/60')}>
                          <td className="px-4 py-3 text-slate-500">{i + 1}</td>
                          <td className="whitespace-nowrap px-4 py-3 font-medium tabular-nums text-slate-800">{inr(b.from)} – {inr(b.to)}</td>
                          <td className="px-4 py-3">
                            <span className="font-medium text-slate-800">{g?.name ?? (b.providerName || `Provider #${b.providerId}`)}</span>
                            {g && <p className="mt-0.5 text-xs text-slate-400">{g.family}</p>}
                          </td>
                          <td className="px-4 py-3">
                            {issue ? (
                              <>
                                <Badge tone={issue.tone}>{issue.label}</Badge>
                                <p className="mt-1 text-xs text-slate-400">{issue.detail}</p>
                              </>
                            ) : <Badge tone="success">Routing</Badge>}
                          </td>
                          <td className="whitespace-nowrap px-4 py-3 text-xs text-slate-500">{dateTime(b.updated)}</td>
                          <td className="px-4 py-3">
                            {confirmId === b.id ? (
                              <div className="flex items-center justify-end gap-1.5">
                                <span className="whitespace-nowrap text-xs text-slate-600">Delete?</span>
                                <Button size="sm" variant="danger" loading={deleteMut.isPending} onClick={() => deleteMut.mutate(b.id)}>Yes</Button>
                                <Button size="sm" variant="outline" onClick={() => setConfirmId(0)}>No</Button>
                              </div>
                            ) : (
                              <div className="flex items-center justify-end gap-1.5">
                                <button
                                  title={b.paused ? 'Resume' : 'Pause'}
                                  onClick={() => toggleMut.mutate(b)}
                                  disabled={toggleMut.isPending}
                                  className="grid size-8 place-items-center rounded-lg border border-slate-200 text-slate-500 hover:border-brand-300 hover:text-brand-600 disabled:opacity-50"
                                ><Power className="size-4" /></button>
                                <button
                                  title="Edit"
                                  onClick={() => edit(b)}
                                  className="grid size-8 place-items-center rounded-lg border border-slate-200 text-slate-500 hover:border-brand-300 hover:text-brand-600"
                                ><Pencil className="size-4" /></button>
                                <button
                                  title="Delete"
                                  onClick={() => setConfirmId(b.id)}
                                  className="grid size-8 place-items-center rounded-lg border border-slate-200 text-slate-400 hover:border-danger-300 hover:text-danger-600"
                                ><Trash2 className="size-4" /></button>
                              </div>
                            )}
                          </td>
                        </tr>
                      );
                    })
                  )}
                </tbody>
              </table>
            </div>
            {!loading && opBands.length > 0 && (
              <div className="border-t border-slate-100 bg-slate-50/40 px-4 py-2.5 text-xs text-slate-500">
                Showing <span className="font-semibold tabular-nums text-slate-700">{opBands.length}</span> {opBands.length === 1 ? 'band' : 'bands'}
                {liveBands.length > 0 && <> · amounts above <span className="font-semibold text-slate-700">{inr(Math.max(...liveBands.map((b) => b.to)))}</span> and between bands use the DMT Settings sequence</>}
              </div>
            )}
          </div>
        </div>

        {/* Side */}
        <div className="space-y-6">
          <Card>
            <CardHeader><CardTitle>Route tester</CardTitle></CardHeader>
            <CardBody className="space-y-3">
              <Input label="Transfer amount (₹)" type="number" min={0} value={testAmount} onChange={(e) => setTestAmount(e.target.value)} />
              <div className="rounded-lg border border-slate-200 bg-slate-50/60 px-3 py-2.5 text-sm">
                {Number.isNaN(ta) ? (
                  <p className="text-slate-400">Enter an amount.</p>
                ) : hit ? (
                  <>
                    <p className="text-xs text-slate-500">Band {inr(hit.from)} – {inr(hit.to)}</p>
                    <p className="mt-0.5 font-semibold text-slate-800">{hitGateway?.name ?? hit.providerName} only</p>
                    <div className="mt-1.5">
                      {hitGateway?.live ? <Badge tone="success">Will be sent</Badge> : <Badge tone="danger">Will be refused — gateway not live</Badge>}
                    </div>
                  </>
                ) : (
                  <>
                    <p className="text-xs text-slate-500">No band — DMT Settings sequence</p>
                    <p className="mt-0.5 font-semibold text-slate-800">
                      {defaultChain.length ? defaultChain.map((g) => g.name).join(' → ') : 'No live DMT gateway'}
                    </p>
                  </>
                )}
              </div>
              <p className="text-xs text-slate-400">A retailer with a User-wise DMT Routing rule uses that rule instead.</p>
            </CardBody>
          </Card>

          <Card>
            <CardHeader><CardTitle>DMT gateways</CardTitle></CardHeader>
            <CardBody className="p-0">
              {gateways.length === 0 && !setupQ.isLoading ? (
                <p className="px-5 py-4 text-sm text-slate-500">No DMT gateway is set up in Add API.</p>
              ) : (
                <ul className="divide-y divide-slate-100">
                  {gateways.map((g) => (
                    <li key={g.id} className="flex items-center justify-between gap-3 px-5 py-3">
                      <div className="min-w-0">
                        <p className="truncate text-sm font-medium text-slate-800">{g.name}</p>
                        <p className="text-xs text-slate-400">{g.family}{g.live ? ` · sequence ${g.sequence}` : ''}</p>
                      </div>
                      {g.live ? <Badge tone="success">Live</Badge> : <Badge>{g.active ? 'Off in DMT Settings' : 'Inactive'}</Badge>}
                    </li>
                  ))}
                </ul>
              )}
            </CardBody>
          </Card>
        </div>
      </div>
    </>
  );
}
