import { useEffect, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Bot, CircleAlert, Send } from 'lucide-react';
import { getWaSettings, saveWaSettings, sendWaTest, type WaSettings } from '@/api/whatsapp.api';
import { Button } from '@/components/ui/Button';
import { Spinner } from '@/components/ui/Spinner';
import { useToast } from '@/components/ui/Toast';
import { cn } from '@/lib/cn';

const KEY = ['wa-settings'] as const;

/**
 * Where the system's own WhatsApp messages go from - the OTPs, receipts and alerts switched on
 * per event under Message Settings. Either the WhatsApp gateway in Communication Setup (as before)
 * or the number linked here, in which case they also show up in this inbox marked "System".
 */
export function AutoMessagesPanel() {
  const qc = useQueryClient();
  const toast = useToast();
  const { data, isLoading, error } = useQuery({ queryKey: KEY, queryFn: getWaSettings });
  const [form, setForm] = useState<Pick<WaSettings, 'sendVia' | 'fallbackToGateway' | 'gapSeconds'> | null>(null);
  const [testPhone, setTestPhone] = useState('');

  useEffect(() => {
    if (data && !form) setForm({ sendVia: data.sendVia, fallbackToGateway: data.fallbackToGateway, gapSeconds: data.gapSeconds });
  }, [data, form]);

  const save = useMutation({
    mutationFn: () => saveWaSettings(form!),
    onSuccess: (s) => {
      qc.setQueryData(KEY, s);
      setForm({ sendVia: s.sendVia, fallbackToGateway: s.fallbackToGateway, gapSeconds: s.gapSeconds });
      toast.success(s.sendVia === 'linked'
        ? 'Saved. Automatic WhatsApp messages now go from the linked number.'
        : 'Saved. Automatic WhatsApp messages go through the WhatsApp gateway.');
    },
    onError: (e: Error) => toast.error(e.message),
  });

  const test = useMutation({
    mutationFn: () => sendWaTest(testPhone),
    onSuccess: (msg) => toast.success(msg || 'Test message sent.'),
    onError: (e: Error) => toast.error(e.message),
  });

  if (isLoading || (!form && !error)) return <div className="flex justify-center py-6"><Spinner className="size-5 text-emerald-600" /></div>;
  if (error || !data || !form) return <p className="text-sm text-rose-600">{(error as Error | null)?.message ?? 'Could not load the settings.'}</p>;

  const dirty = form.sendVia !== data.sendVia || form.fallbackToGateway !== data.fallbackToGateway || form.gapSeconds !== data.gapSeconds;
  const linked = form.sendVia === 'linked';

  return (
    <div className="space-y-3 rounded-xl border border-slate-200 p-4">
      <div className="flex items-start gap-2.5">
        <span className="flex size-9 shrink-0 items-center justify-center rounded-full bg-emerald-50 text-emerald-700"><Bot className="size-5" /></span>
        <div>
          <p className="font-semibold text-slate-900">Automatic messages</p>
          <p className="text-xs text-slate-500">
            OTPs, transaction receipts, fund and KYC alerts — every event with WhatsApp switched on under
            Message Settings. Choose which WhatsApp sends them.
          </p>
        </div>
      </div>

      <div className="grid gap-2 sm:grid-cols-2">
        <Choice
          active={linked}
          onClick={() => setForm({ ...form, sendVia: 'linked' })}
          title="This linked WhatsApp"
          sub={data.linkedPhone ? `From +${data.linkedPhone}. Shown in this inbox marked “System”.` : 'From the number linked here. Shown in this inbox marked “System”.'}
        />
        <Choice
          active={!linked}
          onClick={() => setForm({ ...form, sendVia: 'gateway' })}
          title="WhatsApp gateway (API)"
          sub={data.hasGateway ? 'The WhatsApp URL in Communication Setup.' : 'No WhatsApp gateway is set up in Communication Setup.'}
        />
      </div>

      {linked && (
        <div className="space-y-2.5 rounded-lg bg-slate-50 p-3 text-sm">
          <label className="flex items-start gap-2">
            <input type="checkbox" className="mt-0.5 size-4 rounded border-slate-300 text-emerald-600"
              checked={form.fallbackToGateway} onChange={(e) => setForm({ ...form, fallbackToGateway: e.target.checked })} />
            <span>
              <span className="font-medium text-slate-800">Use the gateway when this number is offline</span>
              <span className="block text-xs text-slate-500">
                {data.hasGateway ? 'So an OTP is never lost while the phone reconnects.' : 'Needs a WhatsApp gateway in Communication Setup; without one the message is skipped.'}
              </span>
            </span>
          </label>
          <label className="flex flex-wrap items-center gap-2">
            <span className="font-medium text-slate-800">Gap between messages</span>
            <select
              value={form.gapSeconds}
              onChange={(e) => setForm({ ...form, gapSeconds: Number(e.target.value) })}
              className="h-8 rounded-md border border-slate-300 px-2 text-sm"
            >
              {[0, 1, 2, 3, 5, 8, 10, 15, 20, 30].map((s) => <option key={s} value={s}>{s === 0 ? 'No gap' : `${s} seconds`}</option>)}
            </select>
            <span className="w-full text-xs text-slate-500">A personal number that sends many messages at once can be blocked by WhatsApp. 3 seconds or more is safer.</span>
          </label>
          {!data.linkedConnected && (
            <p className="flex items-center gap-1.5 text-xs text-amber-700">
              <CircleAlert className="size-3.5" /> The number is not connected right now.
            </p>
          )}
        </div>
      )}

      <div className="flex flex-wrap items-center gap-2">
        <Button size="sm" disabled={!dirty} loading={save.isPending} onClick={() => save.mutate()}
          className="from-emerald-600 to-emerald-600 hover:from-emerald-700 hover:to-emerald-700">
          Save
        </Button>
        {dirty && <Button size="sm" variant="outline" onClick={() => setForm({ sendVia: data.sendVia, fallbackToGateway: data.fallbackToGateway, gapSeconds: data.gapSeconds })}>Undo</Button>}
      </div>

      {data.sendVia === 'linked' && !dirty && (
        <form
          className="flex flex-wrap items-center gap-2 border-t border-slate-100 pt-3"
          onSubmit={(e) => { e.preventDefault(); if (testPhone.trim()) test.mutate(); }}
        >
          <input
            inputMode="tel"
            value={testPhone}
            onChange={(e) => setTestPhone(e.target.value)}
            placeholder="Mobile number for a test"
            className="h-8 min-w-0 flex-1 rounded-md border border-slate-300 px-2.5 text-sm"
          />
          <Button size="sm" variant="outline" type="submit" loading={test.isPending} disabled={!testPhone.trim()}>
            <Send className="size-3.5" /> Send test
          </Button>
        </form>
      )}
    </div>
  );
}

function Choice({ active, onClick, title, sub }: { active: boolean; onClick: () => void; title: string; sub: string }) {
  return (
    <button
      type="button"
      onClick={onClick}
      aria-pressed={active}
      className={cn(
        'rounded-lg border p-3 text-left transition-colors',
        active ? 'border-emerald-500 bg-emerald-50 ring-1 ring-emerald-500' : 'border-slate-200 hover:border-slate-300',
      )}
    >
      <span className="flex items-center gap-2 text-sm font-medium text-slate-900">
        <span className={cn('size-3.5 rounded-full border-2', active ? 'border-emerald-600 bg-emerald-600 shadow-[inset_0_0_0_2px_white]' : 'border-slate-300')} />
        {title}
      </span>
      <span className="mt-1 block text-xs text-slate-500">{sub}</span>
    </button>
  );
}
