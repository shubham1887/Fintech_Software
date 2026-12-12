import { useEffect, useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { KeyRound } from 'lucide-react';
import { setMpinPrompter, type MpinPromptRequest } from '@/lib/apiClient';
import { setMpin } from '@/api/security.api';
import { Modal } from '@/components/ui/Modal';
import { Input } from '@/components/ui/Input';
import { Button } from '@/components/ui/Button';

interface Pending extends MpinPromptRequest {
  resolve: (pin: string | null) => void;
}

/**
 * The one MPIN prompt for every money-moving action (recharge, bill pay, DMT, payout, fund
 * transfer / request / approval, cash collection, settlements).
 *
 * Mounted once at the app root. The API client calls it only when the server says the MPIN is in
 * force for this user and the request needs it — so with MPIN off nothing here ever renders. If the
 * user has to have an MPIN but has not set one yet, they set it right here and the action goes on.
 * Prompts are taken one at a time: two actions fired together get two prompts, in order.
 */
export function MpinPromptHost() {
  const qc = useQueryClient();
  const [current, setCurrent] = useState<Pending | null>(null);
  const queue = useRef<Pending[]>([]);
  const [pin, setPin] = useState('');
  const [confirm, setConfirm] = useState('');
  const [localError, setLocalError] = useState('');
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    setMpinPrompter(
      (req) =>
        new Promise<string | null>((resolve) => {
          const item: Pending = { ...req, resolve };
          setCurrent((cur) => {
            if (cur) { queue.current.push(item); return cur; }
            return item;
          });
        }),
    );
    return () => setMpinPrompter(null);
  }, []);

  function finish(value: string | null) {
    if (!current) return;
    current.resolve(value);
    setPin(''); setConfirm(''); setLocalError(''); setBusy(false);
    setCurrent(queue.current.shift() ?? null);
  }

  async function submit() {
    if (!current || busy) return;
    if (!/^\d{4,6}$/.test(pin)) { setLocalError('Enter a 4–6 digit MPIN.'); return; }
    if (current.mode === 'setup') {
      if (pin !== confirm) { setLocalError('MPIN and confirm MPIN do not match.'); return; }
      setBusy(true); setLocalError('');
      try {
        // Enable stays false: setting the PIN here satisfies the admin's requirement without
        // touching the user's own on/off switch.
        const res = await setMpin({ NewMpin: pin, ConfirmMpin: confirm, Enable: false });
        if (!res.ok) { setLocalError(res.message || 'Could not save the MPIN.'); setBusy(false); return; }
        qc.invalidateQueries({ queryKey: ['mpin-status'] });
      } catch (e) {
        setLocalError(e instanceof Error ? e.message : 'Could not save the MPIN.');
        setBusy(false);
        return;
      }
    }
    finish(pin);
  }

  if (!current) return null;
  const setup = current.mode === 'setup';
  const error = localError || current.error || undefined;

  return (
    <Modal open onClose={() => finish(null)} title={setup ? 'Set your MPIN' : 'Enter MPIN'} size="sm">
      <div className="space-y-4">
        <div className="flex items-start gap-3 rounded-xl bg-brand-50 px-3 py-2.5 text-sm text-slate-600">
          <KeyRound className="mt-0.5 size-4 shrink-0 text-brand-600" />
          <span>
            {setup
              ? 'Your account requires an MPIN for transactions. Set a 4–6 digit MPIN to continue.'
              : 'Confirm this transaction with your MPIN.'}
          </span>
        </div>
        <Input
          label={setup ? 'New MPIN' : 'MPIN'}
          type="password"
          inputMode="numeric"
          autoComplete="off"
          autoFocus
          maxLength={6}
          placeholder="••••"
          value={pin}
          error={!setup ? error : undefined}
          onChange={(e) => setPin(e.target.value.replace(/\D/g, '').slice(0, 6))}
          onKeyDown={(e) => { if (e.key === 'Enter' && !setup) void submit(); }}
        />
        {setup && (
          <Input
            label="Confirm MPIN"
            type="password"
            inputMode="numeric"
            autoComplete="off"
            maxLength={6}
            placeholder="••••"
            value={confirm}
            error={error}
            onChange={(e) => setConfirm(e.target.value.replace(/\D/g, '').slice(0, 6))}
            onKeyDown={(e) => { if (e.key === 'Enter') void submit(); }}
          />
        )}
        <div className="flex justify-end gap-2 pt-1">
          <Button variant="outline" onClick={() => finish(null)}>Cancel</Button>
          <Button onClick={() => void submit()} loading={busy}>{setup ? 'Set MPIN & continue' : 'Confirm'}</Button>
        </div>
      </div>
    </Modal>
  );
}
