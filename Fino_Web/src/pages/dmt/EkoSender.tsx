import { useEffect, useState } from 'react';
import { useMutation, useQuery } from '@tanstack/react-query';
import { Fingerprint, RotateCcw, ShieldCheck, UserPlus } from 'lucide-react';
import {
  ekoGetSender,
  ekoOnboardSender,
  ekoSenderEkyc,
  ekoSenderStage,
  ekoValidateEkycOtp,
  levinValidateAadhaar,
  levinVerifyAadhaarOtp,
  type EkoMode,
  type EkoReply,
} from '@/api/eko.api';
import type { SenderDetails } from '@/api/dmt.api';
import { captureFingerprint, EKO_EKYC_WADH } from '@/lib/rdservice';
import { inr } from '@/lib/format';
import { useToast } from '@/components/ui/Toast';
import { Card, CardBody, CardHeader, CardTitle } from '@/components/ui/Card';
import { Input } from '@/components/ui/Input';
import { Button } from '@/components/ui/Button';

/**
 * The sender's registration AT EKO, shown on the Money Transfer screen only when Eko is the DMT
 * rail in force. Our own sender registration (above) is unchanged; Eko keeps its own sender and
 * will not send money until that sender is onboarded and eKYC'd there.
 *
 *   Fino:  Get sender → Onboard (name, DOB, address) → eKYC (Aadhaar + fingerprint) → OTP → ready
 *   Levin: Get sender → Aadhaar → OTP → eKYC (fingerprint) → ready
 */
export function EkoSenderCard({
  sender,
  eko,
  onReadyChange,
}: {
  sender: SenderDetails;
  eko: EkoMode;
  onReadyChange: (ready: boolean) => void;
}) {
  const q = useQuery({
    queryKey: ['eko', 'sender', sender.Mobile],
    queryFn: () => ekoGetSender(sender.Mobile),
  });
  const reply = q.data;
  const stage = reply ? ekoSenderStage(reply, eko.levin) : null;

  useEffect(() => {
    onReadyChange(stage === 'ready');
  }, [stage, onReadyChange]);

  const refresh = () => q.refetch();

  if (q.isFetching && !reply) {
    return (
      <Card className="mb-4">
        <CardBody className="text-sm text-slate-400">Checking the sender at Eko…</CardBody>
      </Card>
    );
  }
  if (!reply) return null;

  if (stage === 'ready') {
    const p = reply.Data?.customer_profile;
    const limit = Number(p?.next_allowed_limit ?? reply.Data?.next_allowed_limit ?? 0);
    return (
      <Card className="mb-4">
        <CardBody className="flex flex-wrap items-center gap-x-8 gap-y-2 text-sm">
          <span className="inline-flex items-center gap-1.5 rounded-full bg-success-50 px-3 py-1 text-xs font-semibold text-success-700">
            <ShieldCheck className="size-3.5" />
            Eko KYC done
          </span>
          {limit > 0 && (
            <span className="text-slate-500">
              Eko limit left: <span className="font-semibold tabular-nums text-slate-800">{inr(limit)}</span>
            </span>
          )}
          <span className="text-xs text-slate-400">Each transfer needs an OTP sent to the sender.</span>
        </CardBody>
      </Card>
    );
  }

  return (
    <Card className="mb-4">
      <CardHeader className="flex items-center justify-between">
        <CardTitle>Eko registration for this sender</CardTitle>
        <Button size="sm" variant="ghost" loading={q.isFetching} onClick={refresh}>
          <RotateCcw className="size-4" />
          Recheck
        </Button>
      </CardHeader>
      <CardBody>
        <p className="mb-4 text-sm text-slate-500">
          Money transfers go through Eko. Eko needs this sender registered and KYC-verified with them before
          money can be sent. The sender must be present for the fingerprint.
        </p>
        {stage === 'onboard' && <OnboardStep sender={sender} onDone={refresh} />}
        {stage === 'ekyc' && <FinoEkycStep mobile={sender.Mobile} onDone={refresh} />}
        {stage === 'levin-aadhaar' && (
          <LevinStep mobile={sender.Mobile} otpRefID={String(reply.Data?.otp_ref_id ?? '')} onDone={refresh} />
        )}
        {stage === 'error' && (
          <p className="text-sm text-danger-600">{reply.Message || 'Eko could not read this sender.'}</p>
        )}
      </CardBody>
    </Card>
  );
}

// Eko marks a step done with status 0; the response type only says what comes next, and the
// card reads that again from Get Sender after every step.
function expect(r: EkoReply<unknown>): void {
  if (r.Status === 0) return;
  const detail = (r.Data as { description?: string } | null)?.description;
  throw new Error([r.Message, detail].filter(Boolean).join(' — ') || 'Eko refused this step.');
}

/** "DD-MM-YYYY" or "DD/MM/YYYY" → "YYYY-MM-DD"; "" when it is not a real date. */
function isoDob(s: string): string {
  const m = s.trim().match(/^(\d{2})[-/.](\d{2})[-/.](\d{4})$/);
  if (!m) return '';
  const [, d, mo, y] = m;
  const dt = new Date(Number(y), Number(mo) - 1, Number(d));
  if (dt.getFullYear() !== Number(y) || dt.getMonth() !== Number(mo) - 1 || dt.getDate() !== Number(d)) return '';
  return `${y}-${mo}-${d}`;
}

function OnboardStep({ sender, onDone }: { sender: SenderDetails; onDone: () => void }) {
  const toast = useToast();
  const [name, setName] = useState(sender.Name);
  const [dob, setDob] = useState('');
  const [line, setLine] = useState(sender.Address);
  const [city, setCity] = useState('');
  const [state, setState] = useState('');
  const [pincode, setPincode] = useState('');

  const mut = useMutation({
    mutationFn: async () => {
      const iso = isoDob(dob);
      if (!name.trim()) throw new Error('Enter the sender name.');
      if (!iso) throw new Error('Enter the date of birth as DD-MM-YYYY.');
      if (!line.trim() || !city.trim() || !state.trim()) throw new Error('Enter the full address.');
      if (pincode.length !== 6) throw new Error('Enter the 6-digit pincode.');
      const r = await ekoOnboardSender({
        mobile: sender.Mobile,
        name: name.trim(),
        dob: iso,
        address: { Line: line.trim(), City: city.trim(), State: state.trim(), Pincode: pincode },
      });
      expect(r);
      return r;
    },
    onSuccess: () => {
      toast.success('Sender registered at Eko. Next: eKYC.');
      onDone();
    },
    onError: (e: Error) => toast.error(e.message),
  });

  return (
    <form
      className="grid grid-cols-1 gap-4 sm:grid-cols-2"
      onSubmit={(e) => {
        e.preventDefault();
        mut.mutate();
      }}
    >
      <Input label="Name (as on Aadhaar)" value={name} onChange={(e) => setName(e.target.value)} />
      <Input
        label="Date of birth"
        placeholder="DD-MM-YYYY"
        inputMode="numeric"
        maxLength={10}
        value={dob}
        onChange={(e) => setDob(e.target.value.replace(/[^\d/.-]/g, ''))}
      />
      <div className="sm:col-span-2">
        <Input label="Address" value={line} onChange={(e) => setLine(e.target.value)} />
      </div>
      <Input label="City" value={city} onChange={(e) => setCity(e.target.value)} />
      <Input label="State" value={state} onChange={(e) => setState(e.target.value)} />
      <Input
        label="Pincode"
        inputMode="numeric"
        maxLength={6}
        value={pincode}
        onChange={(e) => setPincode(e.target.value.replace(/\D/g, ''))}
      />
      <div className="flex items-end justify-end">
        <Button type="submit" loading={mut.isPending}>
          <UserPlus className="size-4" />
          Register at Eko
        </Button>
      </div>
    </form>
  );
}

function AadhaarInput({ value, onChange }: { value: string; onChange: (v: string) => void }) {
  return (
    <Input
      label="Sender's Aadhaar number"
      placeholder="12-digit Aadhaar"
      inputMode="numeric"
      autoComplete="off"
      maxLength={12}
      value={value}
      onChange={(e) => onChange(e.target.value.replace(/\D/g, ''))}
      hint="Sent to Eko only; not saved here."
    />
  );
}

function OtpStep({
  label,
  onSubmit,
  loading,
}: {
  label: string;
  onSubmit: (otp: string) => void;
  loading: boolean;
}) {
  const [otp, setOtp] = useState('');
  return (
    <form
      className="flex flex-col gap-3 sm:flex-row sm:items-end"
      onSubmit={(e) => {
        e.preventDefault();
        onSubmit(otp);
      }}
    >
      <div className="flex-1">
        <Input
          label={label}
          placeholder="Enter OTP"
          inputMode="numeric"
          maxLength={8}
          value={otp}
          onChange={(e) => setOtp(e.target.value.replace(/\D/g, ''))}
        />
      </div>
      <Button type="submit" loading={loading} disabled={otp.length < 4}>
        <ShieldCheck className="size-4" />
        Verify
      </Button>
    </form>
  );
}

/** Fino: Aadhaar + fingerprint → OTP on the Aadhaar-linked mobile → done. */
function FinoEkycStep({ mobile, onDone }: { mobile: string; onDone: () => void }) {
  const toast = useToast();
  const [aadhaar, setAadhaar] = useState('');
  const [ids, setIds] = useState<{ otpRefID: string; kycRequestID: string } | null>(null);

  const kycMut = useMutation({
    mutationFn: async () => {
      if (aadhaar.length !== 12) throw new Error('Enter the 12-digit Aadhaar number.');
      const pid = await captureFingerprint({ wadh: EKO_EKYC_WADH });
      const r = await ekoSenderEkyc({ mobile, aadhaar, pidData: pid });
      expect(r);
      const otpRefID = String(r.Data?.otp_ref_id ?? '');
      const kycRequestID = String(r.Data?.kyc_request_id ?? '');
      if (!otpRefID) throw new Error(r.Message || 'Eko did not send the eKYC OTP.');
      return { otpRefID, kycRequestID };
    },
    onSuccess: (v) => {
      setIds(v);
      setAadhaar('');
      toast.info('Fingerprint accepted. Enter the OTP sent to the Aadhaar-linked mobile.');
    },
    onError: (e: Error) => toast.error(e.message),
  });

  const otpMut = useMutation({
    mutationFn: async (otp: string) => {
      if (!ids) throw new Error('Capture the fingerprint first.');
      const r = await ekoValidateEkycOtp({ mobile, otp, ...ids });
      expect(r);
      return r;
    },
    onSuccess: () => {
      toast.success('Sender eKYC complete at Eko.');
      onDone();
    },
    onError: (e: Error) => toast.error(e.message),
  });

  if (ids) return <OtpStep label="eKYC OTP" loading={otpMut.isPending} onSubmit={(o) => otpMut.mutate(o)} />;
  return (
    <div className="flex flex-col gap-3 sm:flex-row sm:items-end">
      <div className="flex-1">
        <AadhaarInput value={aadhaar} onChange={setAadhaar} />
      </div>
      <Button loading={kycMut.isPending} disabled={aadhaar.length !== 12} onClick={() => kycMut.mutate()}>
        <Fingerprint className="size-4" />
        Capture fingerprint
      </Button>
    </div>
  );
}

/** Levin: Aadhaar → OTP → fingerprint → done. */
function LevinStep({ mobile, otpRefID, onDone }: { mobile: string; otpRefID: string; onDone: () => void }) {
  const toast = useToast();
  const [aadhaar, setAadhaar] = useState('');
  const [step, setStep] = useState<{ kind: 'aadhaar' } | { kind: 'otp'; ref: string } | { kind: 'finger'; ref: string }>({
    kind: 'aadhaar',
  });

  const aadhaarMut = useMutation({
    mutationFn: async () => {
      if (aadhaar.length !== 12) throw new Error('Enter the 12-digit Aadhaar number.');
      const r = await levinValidateAadhaar({ mobile, aadhaar, otpRefID });
      expect(r);
      const ref = String(r.Data?.otp_ref_id ?? '');
      if (!ref) throw new Error(r.Message || 'Eko did not send the Aadhaar OTP.');
      return ref;
    },
    onSuccess: (ref) => {
      setAadhaar('');
      setStep({ kind: 'otp', ref });
      toast.info('Enter the OTP sent to the Aadhaar-linked mobile.');
    },
    onError: (e: Error) => toast.error(e.message),
  });

  const otpMut = useMutation({
    mutationFn: async ({ otp, ref }: { otp: string; ref: string }) => {
      const r = await levinVerifyAadhaarOtp({ mobile, otp, otpRefID: ref });
      expect(r);
      return String(r.Data?.otp_ref_id ?? ref);
    },
    onSuccess: (ref) => setStep({ kind: 'finger', ref }),
    onError: (e: Error) => toast.error(e.message),
  });

  const fingerMut = useMutation({
    mutationFn: async (ref: string) => {
      const pid = await captureFingerprint({ wadh: EKO_EKYC_WADH });
      const r = await ekoSenderEkyc({ mobile, pidData: pid, otpRefID: ref });
      expect(r);
      return r;
    },
    onSuccess: () => {
      toast.success('Sender registration complete at Eko.');
      onDone();
    },
    onError: (e: Error) => toast.error(e.message),
  });

  if (step.kind === 'otp') {
    const ref = step.ref;
    return <OtpStep label="Aadhaar OTP" loading={otpMut.isPending} onSubmit={(otp) => otpMut.mutate({ otp, ref })} />;
  }
  if (step.kind === 'finger') {
    const ref = step.ref;
    return (
      <div className="flex items-center justify-between gap-3">
        <p className="text-sm text-slate-600">Aadhaar verified. Now take the sender's fingerprint.</p>
        <Button loading={fingerMut.isPending} onClick={() => fingerMut.mutate(ref)}>
          <Fingerprint className="size-4" />
          Capture fingerprint
        </Button>
      </div>
    );
  }
  return (
    <div className="flex flex-col gap-3 sm:flex-row sm:items-end">
      <div className="flex-1">
        <AadhaarInput value={aadhaar} onChange={setAadhaar} />
      </div>
      <Button loading={aadhaarMut.isPending} disabled={aadhaar.length !== 12} onClick={() => aadhaarMut.mutate()}>
        <ShieldCheck className="size-4" />
        Send Aadhaar OTP
      </Button>
    </div>
  );
}
