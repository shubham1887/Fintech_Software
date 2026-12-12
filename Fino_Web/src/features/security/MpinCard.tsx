import { useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { KeyRound, Loader2 } from "lucide-react";
import { Card, CardBody, CardHeader, CardTitle } from "@/components/ui/Card";
import { Button } from "@/components/ui/Button";
import { Input } from "@/components/ui/Input";
import { Badge } from "@/components/ui/Badge";
import { useToast } from "@/components/ui/Toast";
import { getMpinStatus, setMpin, setMpinEnabled } from "@/api/security.api";

/** A digits-only field for a 4–6 digit MPIN. */
function PinInput(props: { label: string; value: string; onChange: (v: string) => void; hint?: string }) {
  return (
    <Input
      label={props.label}
      type="password"
      inputMode="numeric"
      autoComplete="off"
      maxLength={6}
      placeholder="••••"
      value={props.value}
      hint={props.hint}
      onChange={(e) => props.onChange(e.target.value.replace(/\D/g, '').slice(0, 6))}
    />
  );
}

/**
 * MPIN on/off + set/change, for the signed-in user. Shown on My profile and on Account security.
 *  - Admin switch ON  → "On — required by admin", user can only set/change it.
 *  - Admin switch OFF → "Off" with "Turn on MPIN"; once on, mandatory for this user only, and
 *    "Turn off MPIN" (with the current MPIN) switches it back off.
 */
export function MpinCard() {
  const toast = useToast();
  const qc = useQueryClient();
  // MPIN
  const { data: mpin, isLoading: mpinLoading } = useQuery({ queryKey: ['mpin-status'], queryFn: getMpinStatus });
  const [oldPin, setOldPin] = useState('');
  const [newPin, setNewPin] = useState('');
  const [confPin, setConfPin] = useState('');
  const [pinBusy, setPinBusy] = useState(false);
  const hasMpin = Boolean(mpin?.IsSet);

  // MPIN is in force when the admin requires it for everyone (GlobalEnabled) or this user switched
  // it on (UserEnabled). Off → only the "turn on" panel shows; nothing else in the app asks for it.
  const globalOn = Boolean(mpin?.GlobalEnabled);
  const mpinOn = Boolean(mpin?.Required);
  const [togglePin, setTogglePin] = useState('');

  /** Set / change the PIN. `enable` also switches MPIN on for this user (the "turn on" path). */
  async function submitMpin(enable = false) {
    if (hasMpin && !oldPin) { toast.error('Enter your current MPIN.'); return; }
    if (!/^\d{4,6}$/.test(newPin)) { toast.error('MPIN must be 4 to 6 digits.'); return; }
    if (newPin !== confPin) { toast.error('MPIN and confirm MPIN do not match.'); return; }
    setPinBusy(true);
    try {
      const res = await setMpin({ OldMpin: oldPin, NewMpin: newPin, ConfirmMpin: confPin, Enable: enable });
      if (!res.ok) { toast.error(res.message || 'Could not save the MPIN.'); return; }
      toast.success(enable ? 'MPIN set and turned on.' : hasMpin ? 'MPIN changed.' : 'MPIN set.');
      setOldPin(''); setNewPin(''); setConfPin('');
      if (enable) { try { sessionStorage.setItem('fino.mpin.verified', '1'); } catch { /* private mode */ } }
      qc.invalidateQueries({ queryKey: ['mpin-status'] });
    } catch (e) {
      toast.error(e instanceof Error ? e.message : 'Could not save the MPIN.');
    } finally { setPinBusy(false); }
  }

  /** Switch MPIN on/off for this user only, confirmed with the current MPIN. */
  async function toggleMpin(enable: boolean) {
    if (!/^\d{4,6}$/.test(togglePin)) { toast.error('Enter your current MPIN.'); return; }
    setPinBusy(true);
    try {
      const res = await setMpinEnabled(enable, togglePin);
      if (!res.ok) { toast.error(res.message || 'Could not update the MPIN setting.'); return; }
      toast.success(enable ? 'MPIN turned on.' : 'MPIN turned off.');
      setTogglePin('');
      if (enable) { try { sessionStorage.setItem('fino.mpin.verified', '1'); } catch { /* private mode */ } }
      qc.invalidateQueries({ queryKey: ['mpin-status'] });
    } catch (e) {
      toast.error(e instanceof Error ? e.message : 'Could not update the MPIN setting.');
    } finally { setPinBusy(false); }
  }

  return (
        <Card>
          <CardHeader>
            <CardTitle className="flex items-center gap-2">
              <KeyRound className="size-4 text-brand-600" /> MPIN
            </CardTitle>
            {!mpinLoading && (
              <Badge tone={mpinOn ? (hasMpin ? 'success' : 'warning') : 'neutral'}>
                {mpinOn ? (hasMpin ? (globalOn ? 'On — required by admin' : 'On') : 'Required — not set') : 'Off'}
              </Badge>
            )}
          </CardHeader>
          <CardBody className="space-y-4">
            {mpinLoading ? (
              <div className="flex items-center gap-2 py-6 text-sm text-slate-400"><Loader2 className="size-4 animate-spin" /> Loading…</div>
            ) : !mpinOn ? (
              /* OFF: nothing in the app asks for an MPIN. The user may switch it on for themself. */
              <>
                <p className="text-sm text-slate-500">
                  MPIN is off for your account. Turn it on to be asked for your 4–6 digit MPIN when you open the app and on every transaction.
                </p>
                {hasMpin ? (
                  <>
                    <PinInput label="Your MPIN" value={togglePin} onChange={setTogglePin} />
                    <div className="flex justify-end">
                      <Button onClick={() => void toggleMpin(true)} loading={pinBusy}>Turn on MPIN</Button>
                    </div>
                  </>
                ) : (
                  <>
                    <PinInput label="New MPIN" value={newPin} onChange={setNewPin} hint="4 to 6 digits." />
                    <PinInput label="Confirm MPIN" value={confPin} onChange={setConfPin} />
                    <div className="flex justify-end">
                      <Button onClick={() => void submitMpin(true)} loading={pinBusy}>Set MPIN &amp; turn on</Button>
                    </div>
                  </>
                )}
              </>
            ) : (
              /* ON: mandatory at app open and on every transaction. */
              <>
                <p className="text-sm text-slate-500">
                  {globalOn
                    ? 'The administrator requires an MPIN for all users. It is asked for when you open the app and on every transaction.'
                    : 'You turned MPIN on. It is asked for when you open the app and on every transaction.'}
                </p>
                {hasMpin && <PinInput label="Current MPIN" value={oldPin} onChange={setOldPin} />}
                <PinInput label={hasMpin ? 'New MPIN' : 'MPIN'} value={newPin} onChange={setNewPin} hint="4 to 6 digits." />
                <PinInput label="Confirm MPIN" value={confPin} onChange={setConfPin} />
                <div className="flex justify-end">
                  <Button onClick={() => void submitMpin(false)} loading={pinBusy}>{hasMpin ? 'Change MPIN' : 'Set MPIN'}</Button>
                </div>
                {!globalOn && hasMpin && (
                  <div className="space-y-3 border-t border-slate-200 pt-4">
                    <p className="text-sm text-slate-500">Turn MPIN off for your account. You will no longer be asked for it.</p>
                    <PinInput label="Current MPIN" value={togglePin} onChange={setTogglePin} />
                    <div className="flex justify-end">
                      <Button variant="outline" onClick={() => void toggleMpin(false)} loading={pinBusy}>Turn off MPIN</Button>
                    </div>
                  </div>
                )}
              </>
            )}
          </CardBody>
        </Card>
  );
}
