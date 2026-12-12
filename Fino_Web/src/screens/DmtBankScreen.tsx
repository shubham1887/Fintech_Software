import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Landmark, Pencil, Plus, Save, Search, Trash2, X } from 'lucide-react';
import { apiPost } from '@/lib/apiClient';
import { fetchList } from '@/api/list.api';
import { getField } from '@/lib/row';
import { cn } from '@/lib/cn';
import { useToast } from '@/components/ui/Toast';
import { PageHeader } from '@/components/ui/PageHeader';
import { Card } from '@/components/ui/Card';
import { Button } from '@/components/ui/Button';
import { Input } from '@/components/ui/Input';
import { EmptyState } from '@/components/ui/EmptyState';
import { Skeleton } from '@/components/ui/Skeleton';
import { pickIcon } from '@/components/layout/iconMap';
import type { CustomScreenProps } from './registry';

type Row = Record<string, unknown>;

interface Bank {
  DMTBankID: number;
  Name: string;
  DefaultIFSC: string;
  IsIMPS: boolean;
  IsNEFT: boolean;
  IsActive: boolean;
}

const LIST = 'DMTBank/GetAll';
const BLANK: Bank = { DMTBankID: 0, Name: '', DefaultIFSC: '', IsIMPS: true, IsNEFT: true, IsActive: true };
const IFSC = /^[A-Z]{4}0[A-Z0-9]{6}$/;

function toBank(r: Row): Bank {
  return {
    DMTBankID: Number(getField(r, 'DMTBankID') ?? 0),
    Name: String(getField(r, 'Name') ?? ''),
    DefaultIFSC: String(getField(r, 'DefaultIFSC') ?? ''),
    IsIMPS: getField(r, 'IsIMPS') === true,
    // Rows from an API that predates the NEFT column read as NEFT on, which is the column default.
    IsNEFT: getField(r, 'IsNEFT') !== false,
    IsActive: getField(r, 'IsActive') === true,
  };
}

/**
 * DMT Bank Settings — the banks a money-transfer beneficiary can be added at.
 *
 * Inactive banks are hidden from every bank picker (DMTBank/GetDropdown and the API-user bank list
 * both return active banks only), so switching one off here is how a bank is withdrawn without
 * losing the beneficiaries already saved against it. The internal bank id is never shown: the
 * first column is a plain row number.
 */
export function DmtBankScreen({ def }: CustomScreenProps) {
  const toast = useToast();
  const qc = useQueryClient();
  const [editing, setEditing] = useState<Bank | null>(null);
  const [search, setSearch] = useState('');
  const [status, setStatus] = useState<'all' | 'active' | 'inactive'>('all');

  const { data: banks = [], isLoading } = useQuery({
    queryKey: ['crud', LIST],
    queryFn: async () => (await fetchList(LIST, { PageNumber: 1, PageSize: 1000 })).map(toBank),
  });

  const save = useMutation({
    mutationFn: (b: Bank) => apiPost(b.DMTBankID > 0 ? 'DMTBank/Update' : 'DMTBank/Create', { ...b }),
    onSuccess: (res, b) => {
      if (!res.ok) return toast.error(res.message || 'Could not save the bank.');
      toast.success(`${b.Name} saved.`);
      setEditing((cur) => (cur && cur.DMTBankID === b.DMTBankID && cur.Name === b.Name ? null : cur));
      qc.invalidateQueries({ queryKey: ['crud', LIST] });
    },
    onError: (e: Error) => toast.error(e.message),
  });

  const remove = useMutation({
    mutationFn: (id: number) => apiPost('DMTBank/Delete', { DMTBankID: id }),
    onSuccess: (res) => {
      if (!res.ok) return toast.error(res.message || 'Could not delete the bank.');
      toast.success('Bank deleted.');
      qc.invalidateQueries({ queryKey: ['crud', LIST] });
    },
    onError: (e: Error) => toast.error(e.message),
  });

  const flip = (b: Bank, key: 'IsIMPS' | 'IsNEFT' | 'IsActive') => save.mutate({ ...b, [key]: !b[key] });

  const q = search.trim().toLowerCase();
  const shown = banks.filter((b) =>
    (status === 'all' || (status === 'active') === b.IsActive)
    && (!q || `${b.Name} ${b.DefaultIFSC}`.toLowerCase().includes(q)));
  const activeCount = banks.filter((b) => b.IsActive).length;

  return (
    <>
      <PageHeader
        title={def.title === 'DMT Banks' ? 'DMT Bank Settings' : def.title}
        subtitle="Banks available for money-transfer beneficiaries — inactive banks are hidden from selection"
        icon={pickIcon('DMT')}
        actions={<Button size="sm" onClick={() => setEditing({ ...BLANK })}><Plus className="size-4" /> Add bank</Button>}
      />

      {editing && (
        <BankForm
          key={editing.DMTBankID || 'new'}
          bank={editing}
          saving={save.isPending}
          onCancel={() => setEditing(null)}
          onSave={(b) => save.mutate(b)}
        />
      )}

      <Card className="overflow-hidden">
        <div className="flex flex-wrap items-center justify-between gap-3 border-b border-slate-100 px-4 py-3">
          <div className="inline-flex rounded-lg border border-slate-200 bg-slate-50 p-0.5 text-xs font-medium">
            {([['all', `All (${banks.length})`], ['active', `Active (${activeCount})`], ['inactive', `Inactive (${banks.length - activeCount})`]] as const).map(([k, l]) => (
              <button key={k} type="button" onClick={() => setStatus(k)}
                className={cn('rounded-md px-3 py-1.5', status === k ? 'bg-white text-slate-900 shadow-sm' : 'text-slate-500 hover:text-slate-700')}>
                {l}
              </button>
            ))}
          </div>
          <div className="relative w-72 max-w-full">
            <Search className="pointer-events-none absolute left-3 top-1/2 size-4 -translate-y-1/2 text-slate-400" />
            <Input className="pl-9" placeholder="Search bank or IFSC…" value={search} onChange={(e) => setSearch(e.target.value)} />
          </div>
        </div>

        <div className="overflow-x-auto">
          <table className="w-full min-w-[760px] border-collapse text-sm">
            <thead>
              <tr className="border-b border-slate-200 bg-slate-50/80 text-left text-xs font-semibold uppercase tracking-wide text-slate-500">
                <th className="w-12 px-4 py-3">#</th>
                <th className="px-4 py-3">Name</th>
                <th className="px-4 py-3">Default IFSC</th>
                <th className="px-4 py-3">IMPS</th>
                <th className="px-4 py-3">NEFT</th>
                <th className="px-4 py-3">Active</th>
                <th className="w-24 px-4 py-3 text-right">Actions</th>
              </tr>
            </thead>
            <tbody>
              {isLoading ? (
                Array.from({ length: 6 }).map((_, r) => (
                  <tr key={r} className="border-b border-slate-100">
                    {Array.from({ length: 7 }).map((__, c) => <td key={c} className="px-4 py-3"><Skeleton className="h-4 w-full max-w-[120px]" /></td>)}
                  </tr>
                ))
              ) : shown.length === 0 ? (
                <tr><td colSpan={7}><EmptyState title="No banks" description={q ? 'No bank matches the search.' : 'Add the banks your money-transfer service supports.'} /></td></tr>
              ) : shown.map((b, i) => {
                const busy = save.isPending && save.variables?.DMTBankID === b.DMTBankID;
                return (
                  <tr key={b.DMTBankID} className={cn('border-b border-slate-100 last:border-0 hover:bg-slate-50/60', !b.IsActive && 'bg-slate-50/50')}>
                    <td className="px-4 py-3 tabular-nums text-slate-400">{i + 1}</td>
                    <td className={cn('px-4 py-3 font-medium', b.IsActive ? 'text-slate-800' : 'text-slate-400')}>
                      <span className="flex items-center gap-2"><Landmark className="size-4 shrink-0 text-slate-300" />{b.Name}</span>
                    </td>
                    <td className="px-4 py-3 font-mono text-xs text-slate-600">{b.DefaultIFSC || '—'}</td>
                    <td className="px-4 py-3"><Switch on={b.IsIMPS} busy={busy} onClick={() => flip(b, 'IsIMPS')} /></td>
                    <td className="px-4 py-3"><Switch on={b.IsNEFT} busy={busy} onClick={() => flip(b, 'IsNEFT')} /></td>
                    <td className="px-4 py-3"><Switch on={b.IsActive} busy={busy} onClick={() => flip(b, 'IsActive')} labels={['Active', 'Inactive']} /></td>
                    <td className="px-4 py-3">
                      <div className="flex justify-end gap-1.5">
                        <button type="button" title="Edit" onClick={() => setEditing(b)}
                          className="grid size-8 place-items-center rounded-lg border border-slate-200 text-slate-500 hover:border-brand-300 hover:bg-brand-50 hover:text-brand-600">
                          <Pencil className="size-3.5" />
                        </button>
                        <button type="button" title="Delete"
                          onClick={() => { if (window.confirm(`Delete ${b.Name}? To stop offering it without deleting, switch Active off instead.`)) remove.mutate(b.DMTBankID); }}
                          className="grid size-8 place-items-center rounded-lg border border-slate-200 text-slate-500 hover:border-danger-300 hover:bg-danger-50 hover:text-danger-600">
                          <Trash2 className="size-3.5" />
                        </button>
                      </div>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
        {shown.length > 0 && (
          <div className="border-t border-slate-100 bg-slate-50/40 px-4 py-2.5 text-xs text-slate-500">
            Showing <span className="font-semibold tabular-nums text-slate-700">{shown.length}</span> of {banks.length} banks
          </div>
        )}
      </Card>
    </>
  );
}

function BankForm({ bank, saving, onCancel, onSave }: { bank: Bank; saving: boolean; onCancel: () => void; onSave: (b: Bank) => void }) {
  const [b, setB] = useState<Bank>(bank);
  const [err, setErr] = useState<{ name?: string; ifsc?: string }>({});
  const set = (p: Partial<Bank>) => setB((s) => ({ ...s, ...p }));

  const submit = () => {
    const name = b.Name.trim();
    const ifsc = b.DefaultIFSC.trim().toUpperCase();
    const e: typeof err = {};
    if (!name) e.name = 'Bank name is required';
    if (ifsc && !IFSC.test(ifsc)) e.ifsc = 'IFSC is 11 characters: 4 letters, 0, then 6 letters or digits';
    setErr(e);
    if (e.name || e.ifsc) return;
    onSave({ ...b, Name: name, DefaultIFSC: ifsc });
  };

  return (
    <Card className="mb-4 p-5">
      <div className="mb-4 flex items-center justify-between">
        <h3 className="font-display text-sm font-bold text-slate-900">{bank.DMTBankID > 0 ? `Edit — ${bank.Name}` : 'Add bank'}</h3>
        <button type="button" onClick={onCancel} className="text-slate-400 hover:text-slate-600" title="Close"><X className="size-4" /></button>
      </div>
      <div className="grid gap-4 md:grid-cols-2">
        <Input label="Bank name *" value={b.Name} error={err.name} onChange={(e) => set({ Name: e.target.value })} placeholder="e.g. State Bank of India" />
        <Input label="Default IFSC" value={b.DefaultIFSC} error={err.ifsc} onChange={(e) => set({ DefaultIFSC: e.target.value.toUpperCase() })}
          placeholder="e.g. SBIN0000001" hint="Used when a beneficiary is added without a branch IFSC" maxLength={11} />
      </div>
      <div className="mt-4 flex flex-wrap gap-6">
        <Switch on={b.IsIMPS} onClick={() => set({ IsIMPS: !b.IsIMPS })} labels={['IMPS on', 'IMPS off']} />
        <Switch on={b.IsNEFT} onClick={() => set({ IsNEFT: !b.IsNEFT })} labels={['NEFT on', 'NEFT off']} />
        <Switch on={b.IsActive} onClick={() => set({ IsActive: !b.IsActive })} labels={['Active', 'Inactive']} />
      </div>
      <div className="mt-5 flex justify-end gap-2 border-t border-slate-100 pt-4">
        <Button variant="outline" onClick={onCancel}>Cancel</Button>
        <Button onClick={submit} loading={saving}><Save className="size-4" /> {bank.DMTBankID > 0 ? 'Save changes' : 'Add bank'}</Button>
      </div>
    </Card>
  );
}

function Switch({ on, busy, onClick, labels = ['On', 'Off'] }: { on: boolean; busy?: boolean; onClick: () => void; labels?: [string, string] }) {
  return (
    <button type="button" role="switch" aria-checked={on} disabled={busy} onClick={onClick}
      className="inline-flex items-center gap-2 text-xs font-medium disabled:opacity-60">
      <span className={cn('relative inline-flex h-5 w-9 items-center rounded-full transition-colors', on ? 'bg-success-500' : 'bg-slate-300')}>
        <span className={cn('inline-block size-4 rounded-full bg-white shadow transition-transform', on ? 'translate-x-4' : 'translate-x-0.5')} />
      </span>
      <span className={on ? 'text-success-700' : 'text-slate-500'}>{on ? labels[0] : labels[1]}</span>
    </button>
  );
}
