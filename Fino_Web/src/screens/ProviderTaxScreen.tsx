import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AlertTriangle, FilePlus2, Info, Plus, RefreshCw, Search, Trash2 } from 'lucide-react';
import { apiPost } from '@/lib/apiClient';
import { fetchList } from '@/api/list.api';
import { getField } from '@/lib/row';
import { inr, dateOnly } from '@/lib/format';
import { cn } from '@/lib/cn';
import { canRaiseDocument } from '@/lib/gstDocs';
import { useAuth } from '@/features/auth/AuthContext';
import { useToast } from '@/components/ui/Toast';
import { PageHeader } from '@/components/ui/PageHeader';
import { Card, CardBody } from '@/components/ui/Card';
import { Select } from '@/components/ui/Select';
import { Input } from '@/components/ui/Input';
import { Button } from '@/components/ui/Button';
import { Badge } from '@/components/ui/Badge';
import { Modal } from '@/components/ui/Modal';
import { EmptyState } from '@/components/ui/EmptyState';
import { Spinner } from '@/components/ui/Spinner';
import { pickIcon } from '@/components/layout/iconMap';
import type { CustomScreenProps } from './registry';

/** Mirrors Fino_API `Services/ProviderTaxService.cs` ProviderTaxProfileRow. */
interface ProfileRow {
  ProviderTaxProfileID: number;
  ProviderID: number; ProviderName: string;
  ServiceID: number; ServiceName: string;
  LegalName: string; GSTIN: string; StateCode: string; Address: string;
  GSTMode: string; GSTRatePercent: number; SACCode: string;
  TDSEnabled: boolean; TDSSectionCode: string; TDSRatePercent: number;
  IsActive: boolean; Remark: string;
}

/** Mirrors ProviderInvoicePreview. */
interface InvoiceRow {
  ProviderID: number; ProviderName: string; ServiceID: number; ServiceName: string;
  BilledTo: string; GSTIN: string; GSTMode: string;
  Bills: number; BillAmount: number; Commission: number; TaxableValue: number;
  CGST: number; SGST: number; IGST: number; GST: number; InvoiceValue: number;
  TDSSection: string; TDSRatePercent: number; TDS: number;
  NetReceivable: number; AlreadyCredited: number; GSTToCollect: number;
  DocumentNo: string; TaxInvoiceHeaderID: number; Blocked: string;
}
interface RunResult {
  PeriodKey: string; PeriodFrom: string; PeriodTo: string; DryRun: boolean;
  DocumentsGenerated: number; SkippedAlreadyInvoiced: number;
  Invoices: InvoiceRow[]; Warnings: string[]; Refused: string;
}

const MODES = [
  { value: 'EXCLUSIVE', label: 'GST on top (exclusive)', hint: 'Invoice = commission + GST; the provider pays the GST separately' },
  { value: 'INCLUSIVE', label: 'GST inside (inclusive)', hint: 'The commission already contains the GST; it is carved out of it' },
  { value: 'NONE', label: 'No GST invoice', hint: 'No invoice is raised for this provider' },
] as const;

const blankForm = () => ({
  ProviderTaxProfileID: 0,
  ProviderID: '',
  ServiceID: '0',
  LegalName: '',
  GSTIN: '',
  StateCode: '',
  Address: '',
  GSTMode: 'EXCLUSIVE',
  GSTRatePercent: '18',
  SACCode: '998599',
  TDSEnabled: true,
  TDSSectionCode: '194H',
  TDSRatePercent: '2',
  IsActive: true,
  Remark: '',
});

/** The month that just ended, as yyyy-MM for a month input. */
const lastMonth = () => {
  const d = new Date();
  d.setDate(1);
  d.setMonth(d.getMonth() - 1);
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}`;
};

export function ProviderTaxScreen({ def }: CustomScreenProps) {
  const { user } = useAuth();
  const toast = useToast();
  const qc = useQueryClient();
  const mayWrite = canRaiseDocument(user?.UserTypeID);

  const profiles = useQuery({
    queryKey: ['provider-tax'],
    queryFn: async (): Promise<ProfileRow[]> => {
      const res = await apiPost<ProfileRow[]>('ProviderTax/Select', {});
      if (!res.ok) throw new Error(res.message || 'Could not load the provider tax profiles.');
      return res.data ?? [];
    },
  });

  const providers = useQuery({
    queryKey: ['crud', 'ProviderMaster/GetAll'],
    queryFn: () => fetchList('ProviderMaster/GetAll', { PageNumber: 1, PageSize: 500 }),
  });
  const services = useQuery({
    queryKey: ['crud', 'Service/GetAll'],
    queryFn: () => fetchList('Service/GetAll', { PageNumber: 1, PageSize: 500 }),
  });
  const options = useMemo(() => {
    const map = (rows: Record<string, unknown>[] | undefined, idKeys: string[], nameKeys: string[]) =>
      (rows ?? []).map((r) => ({
        id: Number(getField(r, ...idKeys) ?? 0),
        name: String(getField(r, ...nameKeys) ?? ''),
      })).filter((x) => x.id > 0);
    return {
      providers: map(providers.data, ['ProviderID'], ['ProviderName', 'Name']),
      services: map(services.data, ['ServiceID'], ['Name', 'ServiceName']),
    };
  }, [providers.data, services.data]);

  // ── Edit a profile ─────────────────────────────────────────────────────────────────
  const [form, setForm] = useState(blankForm());
  const [open, setOpen] = useState(false);
  const set = (k: keyof ReturnType<typeof blankForm>, v: unknown) => setForm((f) => ({ ...f, [k]: v }));

  const edit = (p: ProfileRow) => {
    setForm({
      ProviderTaxProfileID: p.ProviderTaxProfileID,
      ProviderID: String(p.ProviderID),
      ServiceID: String(p.ServiceID),
      LegalName: p.LegalName,
      GSTIN: p.GSTIN,
      StateCode: p.StateCode,
      Address: p.Address,
      GSTMode: p.GSTMode,
      GSTRatePercent: String(p.GSTRatePercent),
      SACCode: p.SACCode,
      TDSEnabled: p.TDSEnabled,
      TDSSectionCode: p.TDSSectionCode,
      TDSRatePercent: String(p.TDSRatePercent),
      IsActive: p.IsActive,
      Remark: p.Remark,
    });
    setOpen(true);
  };

  const save = useMutation({
    mutationFn: async () => {
      const res = await apiPost('ProviderTax/Save', {
        ProviderTaxProfileID: form.ProviderTaxProfileID,
        ProviderID: Number(form.ProviderID || 0),
        ServiceID: Number(form.ServiceID || 0),
        LegalName: form.LegalName,
        GSTIN: form.GSTIN,
        StateCode: form.StateCode,
        Address: form.Address,
        GSTMode: form.GSTMode,
        GSTRatePercent: Number(form.GSTRatePercent || 0),
        SACCode: form.SACCode,
        TDSEnabled: form.TDSEnabled,
        TDSSectionCode: form.TDSSectionCode,
        TDSRatePercent: Number(form.TDSRatePercent || 0),
        IsActive: form.IsActive,
        Remark: form.Remark,
      });
      if (!res.ok) throw new Error(res.message || 'It could not be saved.');
    },
    onSuccess: () => {
      toast.success('Saved. Use "Re-work TDS" if bills already settled should take the new rate.');
      setOpen(false);
      qc.invalidateQueries({ queryKey: ['provider-tax'] });
    },
    onError: (e: Error) => toast.error(e.message),
  });

  const remove = useMutation({
    mutationFn: async (id: number) => {
      const res = await apiPost('ProviderTax/Delete', { ProviderTaxProfileID: id });
      if (!res.ok) throw new Error(res.message || 'It could not be removed.');
    },
    onSuccess: () => {
      toast.success('Removed.');
      qc.invalidateQueries({ queryKey: ['provider-tax'] });
    },
    onError: (e: Error) => toast.error(e.message),
  });

  // ── Month run ──────────────────────────────────────────────────────────────────────
  const [month, setMonth] = useState(lastMonth());
  const [runProvider, setRunProvider] = useState('');
  const [result, setResult] = useState<RunResult | null>(null);
  const [confirmOpen, setConfirmOpen] = useState(false);

  const runBody = () => ({ PeriodKey: month.replace('-', ''), ProviderID: Number(runProvider || 0) });

  const preview = useMutation({
    mutationFn: async (): Promise<RunResult> => {
      const res = await apiPost<RunResult>('ProviderTax/PreviewInvoices', { ...runBody(), DryRun: true });
      if (!res.ok || !res.data) throw new Error(res.message || 'The preview could not be worked out.');
      return res.data;
    },
    onSuccess: (r) => setResult(r),
    onError: (e: Error) => toast.error(e.message),
  });

  const issue = useMutation({
    mutationFn: async (): Promise<RunResult> => {
      const res = await apiPost<RunResult>('ProviderTax/GenerateInvoices', { ...runBody(), DryRun: false });
      if (!res.ok || !res.data) throw new Error(res.message || 'The invoices could not be issued.');
      return res.data;
    },
    onSuccess: (r) => {
      setResult(r);
      setConfirmOpen(false);
      toast.success(r.DocumentsGenerated > 0
        ? `${r.DocumentsGenerated} invoice${r.DocumentsGenerated === 1 ? '' : 's'} issued. They are on GST Documents and in GSTR-1 B2B.`
        : 'Nothing new to invoice for this month.');
    },
    onError: (e: Error) => toast.error(e.message),
  });

  const restamp = useMutation({
    mutationFn: async () => {
      const [y, m] = month.split('-').map(Number);
      const from = `${y}-${String(m).padStart(2, '0')}-01`;
      const last = new Date(y, m, 0).getDate();
      const to = `${y}-${String(m).padStart(2, '0')}-${String(last).padStart(2, '0')}`;
      const res = await apiPost<{ Updated: number }>('ProviderTax/Restamp', {
        PeriodFrom: from, PeriodTo: to, ProviderID: Number(runProvider || 0),
      });
      if (!res.ok) throw new Error(res.message || 'TDS could not be re-worked.');
      return res.data?.Updated ?? 0;
    },
    onSuccess: (n) => toast.success(n > 0 ? `TDS re-worked on ${n} bill${n === 1 ? '' : 's'}.` : 'Every bill already carries the right TDS.'),
    onError: (e: Error) => toast.error(e.message),
  });

  const rows = profiles.data ?? [];
  const invoices = result?.Invoices ?? [];
  const issuable = invoices.filter((i) => !i.Blocked && i.TaxInvoiceHeaderID === 0);
  const total = (k: keyof InvoiceRow) => invoices.filter((i) => !i.Blocked).reduce((a, i) => a + Number(i[k] || 0), 0);
  const modeHint = MODES.find((m) => m.value === form.GSTMode)?.hint;

  // Worked example on the form, so the admin sees what one bill turns into before saving.
  const ex = useMemo(() => {
    const comm = 92.4;
    const rate = Number(form.GSTRatePercent || 0);
    const tds = form.TDSEnabled ? Math.round(comm * Number(form.TDSRatePercent || 0)) / 100 : 0;
    const taxable = form.GSTMode === 'INCLUSIVE' ? Math.round((comm * 100 / (100 + rate)) * 100) / 100 : comm;
    const gst = form.GSTMode === 'NONE' ? 0 : form.GSTMode === 'INCLUSIVE' ? comm - taxable : Math.round(comm * rate) / 100;
    return { comm, tds, taxable, gst, invoice: taxable + gst, net: taxable + gst - tds };
  }, [form.GSTMode, form.GSTRatePercent, form.TDSEnabled, form.TDSRatePercent]);

  return (
    <div className="space-y-4">
      <PageHeader
        title={def.title}
        subtitle="TDS a provider deducts from the commission it pays us, and the monthly GST invoice we raise on that commission"
        icon={pickIcon(def.title)}
        actions={mayWrite ? (
          <Button onClick={() => { setForm(blankForm()); setOpen(true); }}>
            <Plus className="mr-1.5 size-4" />
            Add provider
          </Button>
        ) : undefined}
      />

      <div className="flex gap-2.5 rounded-lg border border-slate-200 bg-white p-3 text-sm text-slate-600">
        <Info className="mt-0.5 size-4 shrink-0 text-slate-400" />
        <p>
          A provider such as Pay1 credits us a commission on every bill and deducts <strong>TDS</strong> from it
          (₹92.40 commission → ₹1.85 TDS at 2% u/s 194H). That TDS is recorded on each bill and is claimed against
          our income tax (26AS) — it is not a cost. The commission is our service to the provider, so each month we
          raise <strong>one GST invoice per provider per service</strong> on the full commission (before TDS). Every
          figure here is a setting: a new provider or a changed contract is a row on this screen.
        </p>
      </div>

      {/* ── Profiles ──────────────────────────────────────────────────────────────────── */}
      <Card>
        {profiles.isFetching ? (
          <div className="flex min-h-[20vh] items-center justify-center"><Spinner className="size-6 text-brand-500" /></div>
        ) : profiles.isError ? (
          <CardBody><EmptyState title="Could not load" description={(profiles.error as Error).message} /></CardBody>
        ) : rows.length === 0 ? (
          <CardBody>
            <EmptyState
              title="No provider set up yet"
              description="Add the provider that pays you commission, with its GSTIN and the TDS it deducts. If this errors instead, 84_patch_provider_tax.sql has not been run on this database."
            />
          </CardBody>
        ) : (
          <div className="overflow-x-auto">
            <table className="w-full min-w-[980px] text-sm">
              <thead>
                <tr className="border-b border-slate-100 text-left text-xs uppercase tracking-wide text-slate-400">
                  <th className="px-5 py-2.5 font-medium">Provider</th>
                  <th className="px-3 py-2.5 font-medium">Billed to</th>
                  <th className="px-3 py-2.5 font-medium">GST on commission</th>
                  <th className="px-3 py-2.5 font-medium">TDS they deduct</th>
                  {mayWrite && <th className="px-3 py-2.5" />}
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-100">
                {rows.map((p) => (
                  <tr key={p.ProviderTaxProfileID} className={cn('hover:bg-slate-50', !p.IsActive && 'opacity-50')}>
                    <td className="px-5 py-2.5">
                      <div className="font-medium text-slate-800">{p.ProviderName}</div>
                      <div className="text-xs text-slate-400">{p.ServiceName}</div>
                    </td>
                    <td className="px-3 py-2.5">
                      {p.GSTIN ? (
                        <>
                          <div className="text-slate-700">{p.LegalName || '—'}</div>
                          <div className="font-mono text-xs text-slate-500">{p.GSTIN} · state {p.StateCode}</div>
                        </>
                      ) : (
                        <span className="inline-flex items-center gap-1 text-xs text-warning-700">
                          <AlertTriangle className="size-3.5" /> GSTIN missing — no invoice can be raised
                        </span>
                      )}
                    </td>
                    <td className="px-3 py-2.5">
                      <Badge tone={p.GSTMode === 'EXCLUSIVE' ? 'warning' : p.GSTMode === 'NONE' ? 'neutral' : 'success'}>
                        {p.GSTMode === 'EXCLUSIVE' ? 'on top' : p.GSTMode === 'INCLUSIVE' ? 'inclusive' : 'no GST'}
                      </Badge>
                      {p.GSTMode !== 'NONE' && (
                        <span className="ml-2 text-xs text-slate-500">{p.GSTRatePercent}% · SAC {p.SACCode}</span>
                      )}
                    </td>
                    <td className="px-3 py-2.5">
                      {p.TDSEnabled
                        ? <span className="text-slate-700">{p.TDSRatePercent}% u/s {p.TDSSectionCode}</span>
                        : <Badge tone="neutral">none</Badge>}
                    </td>
                    {mayWrite && (
                      <td className="px-3 py-2.5 text-right">
                        <div className="flex items-center justify-end gap-3">
                          <button type="button" onClick={() => edit(p)} className="text-xs text-brand-600 hover:underline">Edit</button>
                          <button
                            type="button"
                            onClick={() => remove.mutate(p.ProviderTaxProfileID)}
                            className="text-slate-400 hover:text-danger-600"
                            aria-label="Remove"
                          >
                            <Trash2 className="size-3.5" />
                          </button>
                        </div>
                      </td>
                    )}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Card>

      {/* ── Month ─────────────────────────────────────────────────────────────────────── */}
      <Card>
        <CardBody className="space-y-4">
          <div>
            <h3 className="text-sm font-semibold text-slate-800">Monthly provider invoice</h3>
            <p className="text-xs text-slate-500">
              Preview first — it writes nothing. Issuing allocates numbers from the sale invoice series; they go into
              GSTR-1 (B2B) and can be cancelled from GST Documents until the month is filed.
            </p>
          </div>
          <div className="flex flex-wrap items-end gap-3">
            <div className="w-44">
              <Input label="Month" type="month" value={month} onChange={(e) => { setMonth(e.target.value); setResult(null); }} />
            </div>
            <div className="w-56">
              <Select label="Provider" value={runProvider} onChange={(e) => { setRunProvider(e.target.value); setResult(null); }}>
                <option value="">Every provider set up here</option>
                {rows.filter((p, i, a) => a.findIndex((x) => x.ProviderID === p.ProviderID) === i).map((p) => (
                  <option key={p.ProviderID} value={p.ProviderID}>{p.ProviderName}</option>
                ))}
              </Select>
            </div>
            <Button variant="outline" onClick={() => preview.mutate()} loading={preview.isPending}>
              <Search className="mr-1.5 size-4" />
              Preview
            </Button>
            {mayWrite && (
              <Button variant="ghost" onClick={() => restamp.mutate()} loading={restamp.isPending} title="Work the TDS out again on this month's bills from the current setting">
                <RefreshCw className="mr-1.5 size-4" />
                Re-work TDS
              </Button>
            )}
            <div className="flex-1" />
            {mayWrite && result?.DryRun && issuable.length > 0 && (
              <Button onClick={() => setConfirmOpen(true)}>
                <FilePlus2 className="mr-1.5 size-4" />
                Issue {issuable.length} invoice{issuable.length === 1 ? '' : 's'}
              </Button>
            )}
          </div>

          {result && (
            <>
              <p className="text-xs text-slate-500">
                {dateOnly(result.PeriodFrom)} to {dateOnly(result.PeriodTo)}
                {result.SkippedAlreadyInvoiced > 0 && ` · ${result.SkippedAlreadyInvoiced} bill(s) already on an earlier invoice`}
              </p>

              {invoices.length === 0 ? (
                <EmptyState title="Nothing to invoice" description="No bill in this month earned a commission that is not already invoiced." />
              ) : (
                <div className="overflow-x-auto rounded-lg border border-slate-200">
                  <table className="w-full min-w-[1100px] text-sm">
                    <thead>
                      <tr className="border-b border-slate-100 bg-slate-50 text-left text-xs uppercase tracking-wide text-slate-400">
                        <th className="px-4 py-2 font-medium">Provider / service</th>
                        <th className="px-3 py-2 text-right font-medium">Bills</th>
                        <th className="px-3 py-2 text-right font-medium">Commission</th>
                        <th className="px-3 py-2 text-right font-medium">Taxable</th>
                        <th className="px-3 py-2 text-right font-medium">GST</th>
                        <th className="px-3 py-2 text-right font-medium">Invoice value</th>
                        <th className="px-3 py-2 text-right font-medium">Less TDS</th>
                        <th className="px-3 py-2 text-right font-medium">Net receivable</th>
                        <th className="px-3 py-2 font-medium">Document</th>
                      </tr>
                    </thead>
                    <tbody className="divide-y divide-slate-100">
                      {invoices.map((i) => (
                        <tr key={`${i.ProviderID}-${i.ServiceID}`} className={cn(i.Blocked && 'bg-warning-50/50')}>
                          <td className="px-4 py-2">
                            <div className="font-medium text-slate-800">{i.BilledTo}</div>
                            <div className="text-xs text-slate-500">{i.ServiceName} · bills worth {inr(i.BillAmount)}</div>
                            {i.Blocked && <div className="mt-1 text-xs text-warning-700">{i.Blocked}</div>}
                          </td>
                          <td className="px-3 py-2 text-right tabular-nums">{i.Bills}</td>
                          <td className="px-3 py-2 text-right tabular-nums">{inr(i.Commission)}</td>
                          <td className="px-3 py-2 text-right tabular-nums">{inr(i.TaxableValue)}</td>
                          <td className="px-3 py-2 text-right tabular-nums">
                            {inr(i.GST)}
                            <div className="text-[11px] text-slate-400">
                              {i.IGST > 0 ? `IGST ${inr(i.IGST)}` : `CGST ${inr(i.CGST)} + SGST ${inr(i.SGST)}`}
                            </div>
                          </td>
                          <td className="px-3 py-2 text-right font-medium tabular-nums">{inr(i.InvoiceValue)}</td>
                          <td className="px-3 py-2 text-right tabular-nums text-danger-600">
                            {i.TDS > 0 ? `− ${inr(i.TDS)}` : '—'}
                            {i.TDS > 0 && <div className="text-[11px] text-slate-400">{i.TDSRatePercent}% u/s {i.TDSSection}</div>}
                          </td>
                          <td className="px-3 py-2 text-right font-semibold tabular-nums text-success-700">
                            {inr(i.NetReceivable)}
                            <div className="text-[11px] font-normal text-slate-400">
                              credited {inr(i.AlreadyCredited)}{i.GSTToCollect > 0 ? ` + GST due ${inr(i.GSTToCollect)}` : ''}
                            </div>
                          </td>
                          <td className="px-3 py-2">
                            {i.TaxInvoiceHeaderID > 0
                              ? <Badge tone="success">{i.DocumentNo}</Badge>
                              : i.Blocked ? <Badge tone="warning">blocked</Badge> : <Badge tone="neutral">preview</Badge>}
                          </td>
                        </tr>
                      ))}
                    </tbody>
                    {invoices.length > 1 && (
                      <tfoot>
                        <tr className="border-t border-slate-200 bg-slate-50 font-medium">
                          <td className="px-4 py-2">Total</td>
                          <td className="px-3 py-2 text-right tabular-nums">{total('Bills')}</td>
                          <td className="px-3 py-2 text-right tabular-nums">{inr(total('Commission'))}</td>
                          <td className="px-3 py-2 text-right tabular-nums">{inr(total('TaxableValue'))}</td>
                          <td className="px-3 py-2 text-right tabular-nums">{inr(total('GST'))}</td>
                          <td className="px-3 py-2 text-right tabular-nums">{inr(total('InvoiceValue'))}</td>
                          <td className="px-3 py-2 text-right tabular-nums text-danger-600">− {inr(total('TDS'))}</td>
                          <td className="px-3 py-2 text-right tabular-nums text-success-700">{inr(total('NetReceivable'))}</td>
                          <td />
                        </tr>
                      </tfoot>
                    )}
                  </table>
                </div>
              )}

              {result.Warnings.length > 0 && (
                <ul className="space-y-1 rounded-lg border border-warning-500/30 bg-warning-50 p-3 text-xs text-warning-700">
                  {result.Warnings.map((w, k) => (
                    <li key={k} className="flex gap-2"><AlertTriangle className="mt-0.5 size-3.5 shrink-0" />{w}</li>
                  ))}
                </ul>
              )}
            </>
          )}
        </CardBody>
      </Card>

      {!mayWrite && (
        <p className="text-xs text-slate-400">
          Read-only. Previewing is yours — it writes nothing. Changing a provider's tax setting and issuing invoices
          are limited to Admin, because an issued invoice number goes into GSTR-1.
        </p>
      )}

      {/* ── Issue confirmation ───────────────────────────────────────────────────────── */}
      <Modal open={confirmOpen} onClose={() => setConfirmOpen(false)} title="Issue provider invoices?" size="md">
        <div className="space-y-4 text-sm text-slate-600">
          <p>
            {issuable.length} invoice{issuable.length === 1 ? '' : 's'} for {month}, totalling{' '}
            <strong>{inr(issuable.reduce((a, i) => a + i.InvoiceValue, 0))}</strong> (GST{' '}
            {inr(issuable.reduce((a, i) => a + i.GST, 0))}). Numbers are taken from the sale invoice series and
            reported in GSTR-1.
          </p>
          <div className="flex justify-end gap-2">
            <Button variant="ghost" onClick={() => setConfirmOpen(false)}>Cancel</Button>
            <Button onClick={() => issue.mutate()} loading={issue.isPending}>Issue</Button>
          </div>
        </div>
      </Modal>

      {/* ── Add / edit ───────────────────────────────────────────────────────────────── */}
      <Modal open={open} onClose={() => setOpen(false)} title={form.ProviderTaxProfileID ? 'Edit provider tax' : 'Add provider tax'} size="lg">
        <div className="space-y-4">
          <div className="grid gap-3 sm:grid-cols-2">
            <Select label="Provider" value={form.ProviderID} onChange={(e) => set('ProviderID', e.target.value)}>
              <option value="">Choose…</option>
              {options.providers.map((o) => <option key={o.id} value={o.id}>{o.name}</option>)}
            </Select>
            <Select label="Service" value={form.ServiceID} onChange={(e) => set('ServiceID', e.target.value)}>
              <option value="0">All services of this provider</option>
              {options.services.map((o) => <option key={o.id} value={o.id}>{o.name}</option>)}
            </Select>
          </div>

          <div className="rounded-lg border border-slate-200 p-3">
            <p className="mb-3 text-xs font-medium uppercase tracking-wide text-slate-400">Invoice addressed to</p>
            <div className="grid gap-3 sm:grid-cols-3">
              <div className="sm:col-span-2">
                <Input label="Legal name" value={form.LegalName} onChange={(e) => set('LegalName', e.target.value)} hint="As on the provider's GST registration" />
              </div>
              <Input label="GSTIN" value={form.GSTIN} onChange={(e) => {
                const v = e.target.value.toUpperCase().trim();
                set('GSTIN', v);
                if (v.length >= 2 && /^\d\d/.test(v)) set('StateCode', v.slice(0, 2));
              }} hint="15 characters" />
            </div>
            <div className="mt-3 grid gap-3 sm:grid-cols-4">
              <Input label="State code" value={form.StateCode} onChange={(e) => set('StateCode', e.target.value)} hint="From the GSTIN" />
              <div className="sm:col-span-3">
                <Input label="Address" value={form.Address} onChange={(e) => set('Address', e.target.value)} />
              </div>
            </div>
          </div>

          <div className="grid gap-3 sm:grid-cols-3">
            <Select label="GST on our commission" value={form.GSTMode} onChange={(e) => set('GSTMode', e.target.value)}>
              {MODES.map((m) => <option key={m.value} value={m.value}>{m.label}</option>)}
            </Select>
            <Input label="GST rate %" value={form.GSTRatePercent} onChange={(e) => set('GSTRatePercent', e.target.value)} />
            <Input label="SAC" value={form.SACCode} onChange={(e) => set('SACCode', e.target.value)} hint="998599 = other support services" />
          </div>
          {modeHint && <p className="-mt-1 text-xs text-slate-400">{modeHint}</p>}

          <div className="rounded-lg border border-slate-200 p-3">
            <label className="flex items-center gap-2 text-sm font-medium text-slate-700">
              <input type="checkbox" className="size-4" checked={form.TDSEnabled} onChange={(e) => set('TDSEnabled', e.target.checked)} />
              The provider deducts TDS from the commission it pays us
            </label>
            {form.TDSEnabled && (
              <div className="mt-3 grid gap-3 sm:grid-cols-2">
                <Input label="Section" value={form.TDSSectionCode} onChange={(e) => set('TDSSectionCode', e.target.value.toUpperCase())} />
                <Input label="Rate %" value={form.TDSRatePercent} onChange={(e) => set('TDSRatePercent', e.target.value)} hint="On the commission, rounded per bill" />
              </div>
            )}
          </div>

          <div className="rounded-lg border border-slate-200 bg-slate-50 p-3 text-xs text-slate-600">
            <p className="mb-1 font-medium text-slate-700">One bill worked through (₹92.40 commission)</p>
            Taxable {inr(ex.taxable)} + GST {inr(ex.gst)} = invoice {inr(ex.invoice)}
            {ex.tds > 0 && <> · TDS − {inr(ex.tds)} → provider pays {inr(ex.net)} (already credited {inr(ex.comm - ex.tds)})</>}
          </div>

          <Input label="Remark" value={form.Remark} onChange={(e) => set('Remark', e.target.value)} hint="The contract clause, say" />

          <label className="flex items-center gap-2 text-sm text-slate-700">
            <input type="checkbox" className="size-4" checked={form.IsActive} onChange={(e) => set('IsActive', e.target.checked)} />
            Active
          </label>

          <div className="flex justify-end gap-2">
            <Button variant="ghost" onClick={() => setOpen(false)}>Cancel</Button>
            <Button onClick={() => save.mutate()} loading={save.isPending}>Save</Button>
          </div>
        </div>
      </Modal>
    </div>
  );
}
