import { useRef, useState, type ReactNode } from 'react';
import { useNavigate } from 'react-router-dom';
import { useMutation, useQuery } from '@tanstack/react-query';
import { Hash, ImageIcon, ListChecks, Receipt, Save, Settings2, Upload, X, type LucideIcon } from 'lucide-react';
import { apiPost } from '@/lib/apiClient';
import { fetchList } from '@/api/list.api';
import { imageUrl, uploadImage } from '@/api/catalog.api';
import { getField } from '@/lib/row';
import { cn } from '@/lib/cn';
import { useToast } from '@/components/ui/Toast';
import { PageHeader } from '@/components/ui/PageHeader';
import { Card } from '@/components/ui/Card';
import { Button } from '@/components/ui/Button';
import { Input } from '@/components/ui/Input';
import { Autocomplete } from '@/components/ui/Autocomplete';
import { pickIcon } from '@/components/layout/iconMap';
import type { CustomScreenProps } from './registry';

interface OperatorDraft {
  OperatorName: string; ServiceID: string; Opcode: string; HSNCode: string; UISequence: string;
  OperatorImagePath: string; IsActive: boolean;
  MinimumRechargeAmount: string; MaximumRechargeAmount: string; RepeatRechargeInMinute: string;
  NumberLength: string; MinLength: string; MaxLength: string; Prefix: string; AccountStartWith: string; BlockedAmount: string;
  IsBBPS: boolean; IsBillFetch: boolean; IsPartialBill: boolean; IsViewRequired: boolean; AccountName: string; BusinessModel: string;
  SequenceLogic: string; TollFreeNumber: string; AllowedFor: string; Remark: string;
}

const BLANK: OperatorDraft = {
  OperatorName: '', ServiceID: '', Opcode: '', HSNCode: '', UISequence: '0', OperatorImagePath: '', IsActive: true,
  MinimumRechargeAmount: '0', MaximumRechargeAmount: '0', RepeatRechargeInMinute: '0',
  NumberLength: '0', MinLength: '0', MaxLength: '0', Prefix: '', AccountStartWith: '', BlockedAmount: '',
  IsBBPS: false, IsBillFetch: false, IsPartialBill: false, IsViewRequired: false, AccountName: '', BusinessModel: '',
  SequenceLogic: '', TollFreeNumber: '', AllowedFor: '', Remark: '',
};

const NUMBER_KEYS: (keyof OperatorDraft)[] = [
  'UISequence', 'MinimumRechargeAmount', 'MaximumRechargeAmount', 'RepeatRechargeInMinute', 'NumberLength', 'MinLength', 'MaxLength',
];

/**
 * Add Operator — a sectioned page instead of one long list of 26 boxes, and a real logo upload with
 * a preview instead of a "Logo Path" text box nobody could fill in correctly. A preview tile shows
 * the operator the way retailers will see it in the service grid.
 */
export function AddOperatorScreen({ def }: CustomScreenProps) {
  const toast = useToast();
  const navigate = useNavigate();
  const [d, setD] = useState<OperatorDraft>(BLANK);
  const [errors, setErrors] = useState<Partial<Record<keyof OperatorDraft, string>>>({});
  const set = <K extends keyof OperatorDraft>(k: K, v: OperatorDraft[K]) => {
    setD((s) => ({ ...s, [k]: v }));
    setErrors((e) => ({ ...e, [k]: undefined }));
  };
  const txt = (k: keyof OperatorDraft) => ({
    value: String(d[k] ?? ''),
    error: errors[k],
    onChange: (e: React.ChangeEvent<HTMLInputElement>) => set(k, e.target.value as never),
  });

  const servicesQ = useQuery({
    queryKey: ['crud', 'Service/GetAll', 'operator-form'],
    queryFn: () => fetchList('Service/GetAll', { PageNumber: 1, PageSize: 500 }),
    staleTime: 300_000,
  });
  const serviceName = String(getField((servicesQ.data ?? []).find((s) => String(getField(s, 'ServiceID')) === d.ServiceID) ?? {}, 'Name') ?? '');

  const create = useMutation({
    mutationFn: () => {
      const body: Record<string, unknown> = { ...d, ServiceID: Number(d.ServiceID) };
      for (const k of NUMBER_KEYS) body[k] = Number(d[k]) || 0;
      return apiPost('Operator/Create', body);
    },
    onSuccess: (res) => {
      if (!res.ok) return toast.error(res.message || 'Could not create the operator.');
      toast.success(`${d.OperatorName} created.`);
      navigate('/s/Operators/Index');
    },
    onError: (e: Error) => toast.error(e.message),
  });

  const submit = () => {
    const e: typeof errors = {};
    if (!d.OperatorName.trim()) e.OperatorName = 'Operator name is required';
    if (!d.ServiceID) e.ServiceID = 'Pick the service this operator belongs to';
    if (d.Opcode && d.Opcode.trim().length > 10) e.Opcode = 'Keep the opcode short (up to 10 characters)';
    const min = Number(d.MinimumRechargeAmount) || 0, max = Number(d.MaximumRechargeAmount) || 0;
    if (max > 0 && min > max) e.MaximumRechargeAmount = 'Maximum must be at least the minimum';
    const minL = Number(d.MinLength) || 0, maxL = Number(d.MaxLength) || 0;
    if (maxL > 0 && minL > maxL) e.MaxLength = 'Max length must be at least the min length';
    setErrors(e);
    if (Object.values(e).some(Boolean)) return toast.error('Please fix the highlighted fields.');
    create.mutate();
  };

  return (
    <>
      <PageHeader
        title={def.title}
        subtitle="Create an operator: identity, logo, amount and number rules, and bill-payment behaviour"
        icon={pickIcon(def.title)}
        actions={
          <div className="flex items-center gap-2">
            <Button variant="outline" size="sm" onClick={() => navigate('/s/Operators/Index')}>Cancel</Button>
            <Button size="sm" onClick={submit} loading={create.isPending}><Save className="size-4" /> Create operator</Button>
          </div>
        }
      />

      <div className="grid gap-4 lg:grid-cols-[minmax(0,1fr)_300px]">
        <div className="space-y-4">
          <Section icon={Settings2} title="Operator">
            <div className="grid gap-4 md:grid-cols-2">
              <Input label="Operator name *" placeholder="e.g. Airtel, Tata Play, MSEDCL" {...txt('OperatorName')} />
              <div>
                <Autocomplete
                  label="Service *"
                  placeholder="Search service…"
                  loading={servicesQ.isLoading}
                  value={d.ServiceID}
                  options={(servicesQ.data ?? []).map((s) => ({
                    value: String(getField(s, 'ServiceID') ?? ''),
                    label: String(getField(s, 'Name') ?? ''),
                    sublabel: String(getField(s, 'ServiceCategory') ?? '') || undefined,
                  }))}
                  onChange={(v) => set('ServiceID', String(v))}
                />
                {errors.ServiceID && <p className="mt-1 text-xs text-danger-600">{errors.ServiceID}</p>}
              </div>
              <Input label="Opcode" placeholder="e.g. AT" hint="Short code sent to providers" {...txt('Opcode')} />
              <Input label="HSN / SAC code" placeholder="e.g. 998422" {...txt('HSNCode')} />
              <Input label="Display order" type="number" min={0} hint="Lower shows first in the grid" {...txt('UISequence')} />
              <div className="flex items-end pb-2"><Switch on={d.IsActive} onClick={() => set('IsActive', !d.IsActive)} label={d.IsActive ? 'Active' : 'Inactive'} /></div>
            </div>
          </Section>

          <Section icon={Hash} title="Amount and number rules" note="0 means no limit.">
            <div className="grid gap-4 md:grid-cols-3">
              <Input label="Min amount (₹)" type="number" min={0} {...txt('MinimumRechargeAmount')} />
              <Input label="Max amount (₹)" type="number" min={0} {...txt('MaximumRechargeAmount')} />
              <Input label="Repeat block (minutes)" type="number" min={0} hint="Same number + amount refused within this time" {...txt('RepeatRechargeInMinute')} />
              <Input label="Number length" type="number" min={0} hint="Exact length, if fixed" {...txt('NumberLength')} />
              <Input label="Min length" type="number" min={0} {...txt('MinLength')} />
              <Input label="Max length" type="number" min={0} {...txt('MaxLength')} />
              <Input label="Number prefix" placeholder="e.g. 6,7,8,9" {...txt('Prefix')} />
              <Input label="Account starts with" placeholder="e.g. 1" {...txt('AccountStartWith')} />
              <Input label="Blocked amounts" placeholder="e.g. 10,20" hint="Comma separated" {...txt('BlockedAmount')} />
            </div>
          </Section>

          <Section icon={Receipt} title="Bill payment (BBPS)">
            <div className="flex flex-wrap gap-6">
              <Switch on={d.IsBBPS} onClick={() => set('IsBBPS', !d.IsBBPS)} label="BBPS biller" />
              <Switch on={d.IsBillFetch} onClick={() => set('IsBillFetch', !d.IsBillFetch)} label="Bill fetch" />
              <Switch on={d.IsPartialBill} onClick={() => set('IsPartialBill', !d.IsPartialBill)} label="Partial payment" />
              <Switch on={d.IsViewRequired} onClick={() => set('IsViewRequired', !d.IsViewRequired)} label="View bill first" />
            </div>
            <div className="grid gap-4 md:grid-cols-2">
              <Input label="Account field label" placeholder="e.g. Consumer number" hint="Shown to the retailer on the payment screen" {...txt('AccountName')} />
              <Input label="Business model" placeholder="e.g. Commission / Surcharge" {...txt('BusinessModel')} />
            </div>
          </Section>

          <Section icon={ListChecks} title="Other">
            <div className="grid gap-4 md:grid-cols-2">
              <Input label="Toll-free number" placeholder="Operator customer care" {...txt('TollFreeNumber')} />
              <Input label="Allowed for" placeholder="e.g. Retailer" {...txt('AllowedFor')} />
              <Input label="Sequence logic" placeholder="Optional" {...txt('SequenceLogic')} />
              <Input label="Remark" placeholder="Internal note" {...txt('Remark')} />
            </div>
          </Section>
        </div>

        <div className="space-y-4">
          <LogoCard value={d.OperatorImagePath} onChange={(v) => set('OperatorImagePath', v)} />
          <Card className="p-5">
            <p className="mb-3 text-xs font-semibold uppercase tracking-wide text-slate-400">Preview in the service grid</p>
            <div className="flex flex-col items-center gap-2.5 rounded-2xl bg-slate-50 p-5 text-center">
              <span className="grid size-14 place-items-center overflow-hidden rounded-2xl bg-white shadow-sm ring-1 ring-black/[0.04]">
                {d.OperatorImagePath
                  ? <img src={imageUrl(d.OperatorImagePath)} alt="" className="size-full object-contain p-2" />
                  : <ImageIcon className="size-6 text-slate-300" />}
              </span>
              <span className="text-sm font-semibold text-slate-700">{d.OperatorName || 'Operator name'}</span>
              <span className="text-xs text-slate-400">{serviceName || 'Service'}</span>
              <span className={cn('rounded-full px-2 py-0.5 text-[10px] font-semibold', d.IsActive ? 'bg-success-50 text-success-700' : 'bg-slate-200 text-slate-500')}>
                {d.IsActive ? 'Active' : 'Inactive'}
              </span>
            </div>
          </Card>
        </div>
      </div>

      <div className="mt-4 flex justify-end gap-2">
        <Button variant="outline" onClick={() => navigate('/s/Operators/Index')}>Cancel</Button>
        <Button onClick={submit} loading={create.isPending}><Save className="size-4" /> Create operator</Button>
      </div>
    </>
  );
}

function LogoCard({ value, onChange }: { value: string; onChange: (v: string) => void }) {
  const toast = useToast();
  const [busy, setBusy] = useState(false);
  const [drag, setDrag] = useState(false);
  const ref = useRef<HTMLInputElement>(null);
  const pick = async (file?: File) => {
    if (!file) return;
    if (!file.type.startsWith('image/')) return toast.error('Please choose an image (PNG, JPG, SVG or WebP).');
    if (file.size > 1024 * 1024) return toast.error('Keep the logo under 1 MB.');
    setBusy(true);
    try {
      onChange(await uploadImage(file, 'operators'));
      toast.success('Logo uploaded.');
    } catch (e) {
      toast.error((e as Error).message || 'Upload failed.');
    } finally {
      setBusy(false);
      if (ref.current) ref.current.value = '';
    }
  };
  return (
    <Card className="p-5">
      <p className="mb-3 text-xs font-semibold uppercase tracking-wide text-slate-400">Operator logo</p>
      <button
        type="button"
        onClick={() => ref.current?.click()}
        onDragOver={(e) => { e.preventDefault(); setDrag(true); }}
        onDragLeave={() => setDrag(false)}
        onDrop={(e) => { e.preventDefault(); setDrag(false); pick(e.dataTransfer.files?.[0]); }}
        className={cn(
          'relative grid h-40 w-full place-items-center overflow-hidden rounded-xl border-2 border-dashed transition-colors',
          drag ? 'border-brand-400 bg-brand-50/50' : 'border-slate-200 bg-slate-50 hover:border-brand-300',
        )}
      >
        {value ? (
          <img src={imageUrl(value)} alt="Operator logo" className="max-h-32 max-w-[85%] object-contain" />
        ) : (
          <span className="flex flex-col items-center gap-1.5 text-sm text-slate-500">
            <Upload className="size-6 text-slate-400" />
            {busy ? 'Uploading…' : 'Click or drop an image'}
            <span className="text-xs text-slate-400">PNG / SVG, square, under 1 MB</span>
          </span>
        )}
      </button>
      <input ref={ref} type="file" accept="image/*" className="hidden" onChange={(e) => pick(e.target.files?.[0])} />
      {value && (
        <div className="mt-3 flex gap-2">
          <Button variant="outline" size="sm" onClick={() => ref.current?.click()} loading={busy}><Upload className="size-4" /> Replace</Button>
          <Button variant="ghost" size="sm" onClick={() => onChange('')}><X className="size-4" /> Remove</Button>
        </div>
      )}
    </Card>
  );
}

function Section({ icon: Icon, title, note, children }: { icon: LucideIcon; title: string; note?: string; children: ReactNode }) {
  return (
    <Card className="p-5">
      <div className="mb-4 flex items-start gap-2.5">
        <span className="grid size-8 shrink-0 place-items-center rounded-lg bg-brand-50 text-brand-600"><Icon className="size-4" /></span>
        <div>
          <h3 className="font-display text-sm font-bold text-slate-900">{title}</h3>
          {note && <p className="mt-0.5 text-xs text-slate-500">{note}</p>}
        </div>
      </div>
      <div className="space-y-4">{children}</div>
    </Card>
  );
}

function Switch({ on, onClick, label }: { on: boolean; onClick: () => void; label: string }) {
  return (
    <button type="button" role="switch" aria-checked={on} onClick={onClick} className="inline-flex items-center gap-2 text-sm font-medium">
      <span className={cn('relative inline-flex h-5 w-9 items-center rounded-full transition-colors', on ? 'bg-success-500' : 'bg-slate-300')}>
        <span className={cn('inline-block size-4 rounded-full bg-white shadow transition-transform', on ? 'translate-x-4' : 'translate-x-0.5')} />
      </span>
      <span className={on ? 'text-slate-800' : 'text-slate-500'}>{label}</span>
    </button>
  );
}
