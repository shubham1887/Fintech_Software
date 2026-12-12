import { useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  ArrowLeft,
  Banknote,
  CheckCircle2,
  Clock3,
  Landmark,
  Plus,
  RotateCcw,
  Search,
  Send,
  ShieldAlert,
  ShieldCheck,
  Trash2,
  UserPlus,
  X,
  XCircle,
} from 'lucide-react';
import {
  addBeneficiary,
  addSender,
  checkBranch,
  deleteBeneficiary,
  fetchDmtBanks,
  fetchRecentTransactions,
  moneyTransfer,
  resendBeneficiaryOtp,
  resendSenderOtp,
  selectBeneficiaries,
  selectSender,
  verifyBeneficiaryAccount,
  verifyBeneficiaryOtp,
  verifySenderOtp,
  type BeneficiaryDetail,
  beneficiaryState,
  type DmtBankOption,
  type PaymentType,
  type SenderDetails,
  type TransferResult,
  DMT_SERVICE_ID,
} from '@/api/dmt.api';
import { getField } from '@/lib/row';
import { inr } from '@/lib/format';
import { cn } from '@/lib/cn';
import { useIsMobileApp } from '@/lib/native';
import { txnWhen } from '@/lib/txn';
import { useDmtEnabled } from '@/lib/dmt';
import { getPosition } from '@/lib/location';
import {
  EKO_MAX_PER_TRANSFER,
  ekoEnsureRecipient,
  ekoSendTransferOtp,
  fetchEkoMode,
  type EkoMode,
} from '@/api/eko.api';
import { EkoSenderCard } from './dmt/EkoSender';
import { Navigate } from 'react-router-dom';
import { useToast } from '@/components/ui/Toast';
import { PageHeader } from '@/components/ui/PageHeader';
import { Card, CardBody, CardHeader, CardTitle } from '@/components/ui/Card';
import { Input } from '@/components/ui/Input';
import { Autocomplete, type AutocompleteOption } from '@/components/ui/Autocomplete';
import { Button } from '@/components/ui/Button';
import { StatusBadge } from '@/components/ui/Badge';
import { EmptyState } from '@/components/ui/EmptyState';

/** Where the sender lookup left us — drives which panel the page shows. */
type Stage =
  | { kind: 'idle' }
  | { kind: 'register'; mobile: string } // not registered → show the registration form
  | { kind: 'verify-sender'; mobile: string } // registered, OTP pending → verify to continue
  | { kind: 'ready'; sender: SenderDetails }; // verified → beneficiaries + transfer

/** DMT wallet switched off → the page is closed even by direct URL (the menu entry is gone too). */
export default function DmtPage() {
  const dmtOn = useDmtEnabled();
  if (!dmtOn) return <Navigate to="/dashboard" replace />;
  return <DmtPageContent />;
}

function DmtPageContent() {
  const toast = useToast();
  const qc = useQueryClient();
  const isMobile = useIsMobileApp();

  const [mobile, setMobile] = useState('');
  const [stage, setStage] = useState<Stage>({ kind: 'idle' });

  const recentQ = useQuery({ queryKey: ['dmt', 'recent'], queryFn: () => fetchRecentTransactions(15) });
  // Which rail a transfer goes to. Eko (pure DMT) adds its own sender eKYC + per-transfer OTP.
  const ekoQ = useQuery({ queryKey: ['eko', 'mode'], queryFn: fetchEkoMode, staleTime: 5 * 60_000 });

  // --- Sender lookup ---------------------------------------------------------
  const lookupMut = useMutation({
    mutationFn: async (m: string) => selectSender(m),
    onSuccess: (res, m) => {
      if (res.ok && res.data) {
        setStage({ kind: 'ready', sender: res.data });
        return;
      }
      const msg = (res.message || '').toLowerCase();
      if (msg.includes('not registered')) {
        setStage({ kind: 'register', mobile: m });
      } else if (msg.includes('otp not verified')) {
        setStage({ kind: 'verify-sender', mobile: m });
        toast.info('This sender is registered but not verified. Enter the OTP to continue.');
      } else {
        toast.error(res.message || 'Sender lookup failed.');
        setStage({ kind: 'idle' });
      }
    },
    onError: (e: Error) => toast.error(e.message),
  });

  const search = () => {
    if (mobile.length !== 10) return toast.error('Enter a valid 10-digit mobile number.');
    setStage({ kind: 'idle' });
    lookupMut.mutate(mobile);
  };

  const reset = () => {
    setMobile('');
    setStage({ kind: 'idle' });
  };

  return (
    <>
      {/* In the app the shell header already says where you are (as on Recharge). */}
      {!isMobile && <PageHeader title="Money Transfer" subtitle="Domestic Money Transfer — send to any bank account" />}

      {/* Sender search — the entry point for the whole flow. Shown only while no number has been
          looked up: once it has, the panel for that number (register / verify OTP / workspace)
          replaces it, and its "Change number" / "Change sender" button is the way back. Leaving
          the box editable beside an OTP panel let the number be cleared or changed while the OTP
          for the OLD number stayed on screen. */}
      {stage.kind === 'idle' && (
      <Card className="mb-4">
        <CardBody>
          <form
            className="flex flex-col gap-3 sm:flex-row sm:items-end"
            onSubmit={(e) => {
              e.preventDefault();
              search();
            }}
          >
            <div className="flex-1">
              <Input
                label="Sender mobile number"
                placeholder="10-digit mobile number"
                leftIcon={<Search className="size-4" />}
                inputMode="numeric"
                maxLength={10}
                value={mobile}
                onChange={(e) => setMobile(e.target.value.replace(/\D/g, ''))}
              />
            </div>
            <div className="flex gap-2 [&>button]:flex-1 md:[&>button]:flex-none">
              <Button type="submit" loading={lookupMut.isPending} disabled={mobile.length !== 10}>
                <Search className="size-4" />
                Search
              </Button>
            </div>
          </form>
          <p className="mt-2 text-xs text-slate-400">
            Enter the customer's mobile number to check their DMT registration.
          </p>
        </CardBody>
      </Card>
      )}

      {/* Stage-specific panel */}
      {stage.kind === 'register' && (
        <RegisterSender
          mobile={stage.mobile}
          onChangeNumber={reset}
          onRegistered={(needsOtp) =>
            setStage(needsOtp ? { kind: 'verify-sender', mobile: stage.mobile } : { kind: 'idle' })
          }
          onVerified={() => lookupMut.mutate(stage.mobile)}
        />
      )}

      {stage.kind === 'verify-sender' && (
        <VerifySender mobile={stage.mobile} onChangeNumber={reset} onVerified={() => lookupMut.mutate(stage.mobile)} />
      )}

      {stage.kind === 'ready' && (
        <SenderWorkspace
          sender={stage.sender}
          eko={ekoQ.data?.active ? ekoQ.data : null}
          onChangeSender={reset}
          onTransferDone={() => qc.invalidateQueries({ queryKey: ['dmt', 'recent'] })}
        />
      )}

      {/* Recent DMT transactions */}
      <Card className="mt-4">
        <CardHeader>
          <CardTitle>Recent transfers</CardTitle>
        </CardHeader>
        <CardBody className="p-0">
          <RecentTransfers rows={recentQ.data ?? []} loading={recentQ.isFetching} />
        </CardBody>
      </Card>
    </>
  );
}

/* -------------------------------------------------------------------------- */
/* Sender registration                                                         */
/* -------------------------------------------------------------------------- */

/** Header button that drops the looked-up number and brings the search box back. */
function ChangeNumberButton({ onClick }: { onClick: () => void }) {
  return (
    <Button size="sm" variant="outline" onClick={onClick}>
      <RotateCcw className="size-4" />
      Change number
    </Button>
  );
}

function RegisterSender({
  mobile,
  onChangeNumber,
  onRegistered,
  onVerified,
}: {
  mobile: string;
  onChangeNumber: () => void;
  onRegistered: (needsOtp: boolean) => void;
  onVerified: () => void;
}) {
  const toast = useToast();
  const [name, setName] = useState('');
  const [address, setAddress] = useState('');
  const [pinCode, setPinCode] = useState('');

  const addMut = useMutation({
    mutationFn: async () => {
      if (!name.trim()) throw new Error('Enter the sender name.');
      if (!address.trim()) throw new Error('Enter the sender address.');
      return addSender({ name: name.trim(), mobile, address: address.trim(), pinCode });
    },
    onSuccess: (res) => {
      if (!res.ok) return toast.error(res.message || 'Registration failed.');
      const marker = String(res.data ?? '');
      if (marker.toUpperCase().includes('VERIFY_OTP')) {
        // The page moves on to the inline "Verify sender" step for this number.
        onRegistered(true);
        toast.info('OTP sent to the sender. Enter it to complete registration.');
      } else {
        toast.success(marker || 'Sender registered.');
        onRegistered(false);
        onVerified();
      }
    },
    onError: (e: Error) => toast.error(e.message),
  });

  return (
      <Card>
        <CardHeader>
          <CardTitle>Register new sender</CardTitle>
          <ChangeNumberButton onClick={onChangeNumber} />
        </CardHeader>
        <CardBody>
          <p className="mb-4 text-sm text-slate-500">
            No sender is registered against <span className="font-semibold text-slate-700">{mobile}</span>. Add the
            details below to register.
          </p>
          <form
            className="grid grid-cols-1 gap-4 sm:grid-cols-2"
            onSubmit={(e) => {
              e.preventDefault();
              addMut.mutate();
            }}
          >
            <Input label="Sender name" placeholder="Full name" value={name} onChange={(e) => setName(e.target.value)} />
            <Input label="Mobile number" value={mobile} readOnly disabled />
            <Input
              label="Pincode"
              placeholder="6-digit pincode"
              inputMode="numeric"
              maxLength={6}
              value={pinCode}
              onChange={(e) => setPinCode(e.target.value.replace(/\D/g, ''))}
            />
            <Input
              label="Address"
              placeholder="Sender address"
              value={address}
              onChange={(e) => setAddress(e.target.value)}
            />
            <div className="sm:col-span-2 flex justify-end [&>button]:w-full md:[&>button]:w-auto">
              <Button type="submit" loading={addMut.isPending}>
                <UserPlus className="size-4" />
                Register sender
              </Button>
            </div>
          </form>
        </CardBody>
      </Card>
  );
}

/** Sender exists but was never OTP-verified — verify it straight away. */
function VerifySender({
  mobile, onChangeNumber, onVerified,
}: { mobile: string; onChangeNumber: () => void; onVerified: () => void }) {
  const toast = useToast();
  return (
    <Card>
      <CardHeader>
        <div>
          <CardTitle>Verify sender</CardTitle>
          <p className="mt-0.5 text-sm text-slate-500">
            Sender <span className="font-semibold tabular-nums text-slate-700">{mobile}</span> is registered but not verified yet.
          </p>
        </div>
        <ChangeNumberButton onClick={onChangeNumber} />
      </CardHeader>
      <CardBody>
        <OtpInline
          subtitle={`Enter the OTP sent to ${mobile}`}
          onResend={() => resendSenderOtp(mobile)}
          onSubmit={(otp) => verifySenderOtp(mobile, otp)}
          onVerified={() => {
            toast.success('Sender verified.');
            onVerified();
          }}
        />
      </CardBody>
    </Card>
  );
}

/* -------------------------------------------------------------------------- */
/* Verified-sender workspace: info strip + beneficiaries + add + transfer       */
/* -------------------------------------------------------------------------- */

/** What the side panel beside the beneficiary list is showing. Everything happens on the page — no popups. */
type Panel =
  | { kind: 'none' }
  | { kind: 'add' }
  | { kind: 'send'; b: BeneficiaryDetail }
  | { kind: 'verify'; b: BeneficiaryDetail }
  | { kind: 'result'; result: TransferResult };

function SenderWorkspace({
  sender,
  eko,
  onChangeSender,
  onTransferDone,
}: {
  sender: SenderDetails;
  eko: EkoMode | null;
  onChangeSender: () => void;
  onTransferDone: () => void;
}) {
  // With Eko in force nothing can be sent until Eko has the sender KYC-verified too.
  const [ekoReady, setEkoReady] = useState(false);
  const canSend = !eko || ekoReady;
  const isMobile = useIsMobileApp();
  const toast = useToast();
  const qc = useQueryClient();
  const [panel, setPanel] = useState<Panel>({ kind: 'none' });
  const [confirmDelete, setConfirmDelete] = useState('');
  const [filter, setFilter] = useState('');
  const panelRef = useRef<HTMLDivElement>(null);

  // On a narrow screen the panel sits above the list — bring it into view when it opens.
  useEffect(() => {
    if (panel.kind !== 'none' && window.innerWidth < 1024)
      panelRef.current?.scrollIntoView({ behavior: 'smooth', block: 'start' });
  }, [panel]);

  const beneQ = useQuery({
    queryKey: ['dmt', 'bene', sender.SenderGUID],
    queryFn: async () => {
      const res = await selectBeneficiaries(sender.SenderGUID);
      return res.ok && Array.isArray(res.data) ? res.data : [];
    },
  });
  const beneficiaries = beneQ.data ?? [];
  const shown = useMemo(() => {
    const q = filter.trim().toLowerCase();
    return q
      ? beneficiaries.filter((b) => `${b.Name} ${b.BankName} ${b.AccountNo} ${b.IFSC}`.toLowerCase().includes(q))
      : beneficiaries;
  }, [beneficiaries, filter]);
  const refreshBene = () => qc.invalidateQueries({ queryKey: ['dmt', 'bene', sender.SenderGUID] });

  const delMut = useMutation({
    mutationFn: async (b: BeneficiaryDetail) => {
      const res = await deleteBeneficiary(b.BeneficiaryGUID);
      if (!res.ok) throw new Error(res.message || 'Delete failed.');
      return res;
    },
    onSuccess: (_r, b) => {
      toast.success('Beneficiary removed.');
      setConfirmDelete('');
      if ((panel.kind === 'send' || panel.kind === 'verify') && panel.b.BeneficiaryGUID === b.BeneficiaryGUID)
        setPanel({ kind: 'none' });
      refreshBene();
    },
    onError: (e: Error) => {
      toast.error(e.message);
      setConfirmDelete('');
    },
  });

  // Kick off verification: dispatch a fresh OTP to the sender, then show the OTP step in the panel.
  const startVerifyMut = useMutation({
    mutationFn: async (b: BeneficiaryDetail) => {
      const res = await resendBeneficiaryOtp(b.BeneficiaryGUID);
      if (!res.ok) throw new Error(res.message || 'Could not send OTP.');
      return b;
    },
    onSuccess: (b) => {
      setPanel({ kind: 'verify', b });
      toast.info(`OTP sent to ${sender.Mobile}. Enter it to verify the beneficiary.`);
    },
    onError: (e: Error) => toast.error(e.message),
  });

  const selectedGuid = panel.kind === 'send' || panel.kind === 'verify' ? panel.b.BeneficiaryGUID : '';

  /** Row / card actions, shared by the table and the phone list. */
  const actions = (b: BeneficiaryDetail, wide: boolean) =>
    confirmDelete === b.BeneficiaryGUID ? (
      <div className={cn('flex items-center gap-1.5', wide ? 'justify-end' : 'w-full')}>
        <span className="whitespace-nowrap text-xs text-slate-600">Remove?</span>
        <Button size="sm" variant="danger" loading={delMut.isPending} onClick={() => delMut.mutate(b)}>Yes</Button>
        <Button size="sm" variant="outline" onClick={() => setConfirmDelete('')}>No</Button>
      </div>
    ) : (
      <div className={cn('flex items-center gap-2', wide ? 'justify-end' : 'w-full')}>
        {b.IsVerified ? (
          <Button
            size="sm"
            className={wide ? undefined : 'flex-1'}
            variant={selectedGuid === b.BeneficiaryGUID ? 'secondary' : 'primary'}
            disabled={!canSend}
            onClick={() => setPanel({ kind: 'send', b })}
          >
            <Send className="size-4" />
            Send
          </Button>
        ) : (
          <Button
            size="sm"
            variant="outline"
            className={wide ? undefined : 'flex-1'}
            loading={startVerifyMut.isPending && startVerifyMut.variables?.BeneficiaryGUID === b.BeneficiaryGUID}
            onClick={() => startVerifyMut.mutate(b)}
          >
            <ShieldCheck className="size-4" />
            Verify
          </Button>
        )}
        <button
          type="button"
          title="Remove beneficiary"
          aria-label="Remove beneficiary"
          onClick={() => setConfirmDelete(b.BeneficiaryGUID)}
          className="grid size-9 shrink-0 place-items-center rounded-lg border border-slate-200 text-slate-400 hover:border-danger-300 hover:text-danger-600 md:size-8"
        >
          <Trash2 className="size-4" />
        </button>
      </div>
    );

  const closePanel = () => setPanel({ kind: 'none' });

  /** Whatever the panel is showing — beside the list on a desktop, as its own step in the app. */
  const panelNode = (
    <>
      {panel.kind === 'add' && (
        <AddBeneficiaryPanel
          sender={sender}
          onClose={() => setPanel({ kind: 'none' })}
          onAdded={() => {
            setPanel({ kind: 'none' });
            refreshBene();
          }}
        />
      )}

      {panel.kind === 'send' && (
        <TransferPanel
          key={panel.b.BeneficiaryGUID}
          sender={sender}
          beneficiary={panel.b}
          eko={eko}
          onClose={() => setPanel({ kind: 'none' })}
          onDone={(res) => {
            setPanel({ kind: 'result', result: res });
            onTransferDone();
            qc.invalidateQueries({ queryKey: ['my-wallets'] });
          }}
        />
      )}

      {panel.kind === 'verify' && (
        <PanelCard
          title="Verify beneficiary"
          subtitle={`${panel.b.Name} · ${panel.b.AccountNo}`}
          onClose={() => setPanel({ kind: 'none' })}
        >
          <OtpInline
            key={panel.b.BeneficiaryGUID}
            subtitle={`Enter the OTP sent to ${sender.Mobile}`}
            onResend={() => resendBeneficiaryOtp(panel.b.BeneficiaryGUID)}
            onSubmit={(otp) => verifyBeneficiaryOtp(panel.b.BeneficiaryGUID, otp)}
            onVerified={() => {
              toast.success('Beneficiary verified.');
              setPanel({ kind: 'send', b: { ...panel.b, IsVerified: true } });
              refreshBene();
            }}
          />
        </PanelCard>
      )}

      {panel.kind === 'result' && (
        <TransferResultPanel result={panel.result} onClose={() => setPanel({ kind: 'none' })} />
      )}
    </>
  );

  // In the app each action is its own step, like a phone app: the list is replaced by the
  // panel and a Back bar, instead of a form appearing somewhere above a long list.
  if (isMobile && panel.kind !== 'none') {
    return (
      <div ref={panelRef} className="scroll-mt-4">
        <button
          type="button"
          onClick={closePanel}
          className="mb-3 inline-flex items-center gap-1.5 rounded-lg py-1 text-sm font-semibold text-slate-600 hover:text-brand-700"
        >
          <ArrowLeft className="size-4" />
          {panel.kind === 'result' ? 'Done' : 'Beneficiaries'}
        </button>
        {panelNode}
      </div>
    );
  }

  return (
    <>
      {isMobile ? (
        /* App: who is sending and how much they can still send, in one compact card. */
        <Card className="mb-4">
          <CardBody className="space-y-3 p-4">
            <div className="flex items-center gap-3">
              <span className="grid size-10 shrink-0 place-items-center rounded-full bg-brand-50 text-sm font-bold text-brand-700">
                {initialOf(sender.Name)}
              </span>
              <span className="min-w-0 flex-1">
                <span className="flex items-center gap-1 text-sm font-semibold text-slate-800">
                  <span className="truncate">{sender.Name}</span>
                  <ShieldCheck className="size-4 shrink-0 text-success-600" aria-label="Verified sender" />
                </span>
                <span className="block text-xs tabular-nums text-slate-500">{sender.Mobile}</span>
              </span>
              <Button size="sm" variant="outline" onClick={onChangeSender}>
                <RotateCcw className="size-4" />
                Change
              </Button>
            </div>
            <div className="grid grid-cols-3 divide-x divide-slate-100 rounded-lg border border-slate-200 text-center">
              <MiniStat label="Remaining" value={inr(sender.RemainingLimit)} />
              <MiniStat label="Per transfer" value={sender.DisplayLimit > 0 ? inr(sender.DisplayLimit) : '—'} />
              <MiniStat label="Used" value={inr(sender.Consumed)} />
            </div>
          </CardBody>
        </Card>
      ) : (
      /* Sender info strip — flat, plain, no colourful tiles */
      <Card className="mb-4">
        <CardBody className="flex flex-wrap items-center gap-x-8 gap-y-3">
          <InfoField label="Sender" value={sender.Name} />
          <InfoField label="Mobile" value={sender.Mobile} mono />
          <InfoField label="Remaining limit" value={inr(sender.RemainingLimit)} mono />
          {sender.DisplayLimit > 0 && (
            <InfoField label="Max per transfer" value={inr(sender.DisplayLimit)} mono />
          )}
          <InfoField label="Consumed" value={inr(sender.Consumed)} mono />
          <div className="ml-auto flex items-center gap-2">
            <span className="inline-flex items-center gap-1.5 rounded-full bg-success-50 px-3 py-1 text-xs font-semibold text-success-700">
              <ShieldCheck className="size-3.5" />
              Verified sender
            </span>
            {/* The only way back to the lookup form, which is hidden while a sender is loaded. */}
            <Button size="sm" variant="outline" onClick={onChangeSender}>
              <RotateCcw className="size-4" />
              Change sender
            </Button>
          </div>
        </CardBody>
      </Card>
      )}

      {eko && <EkoSenderCard sender={sender} eko={eko} onReadyChange={setEkoReady} />}

      <div className="grid gap-4 lg:grid-cols-[minmax(0,1fr)_400px] lg:items-start">
        {/* Beneficiaries */}
        <Card className="min-w-0">
          <CardHeader className="flex flex-wrap items-center justify-between gap-3">
            <CardTitle>
              Beneficiaries
              {beneficiaries.length > 0 && <span className="ml-1.5 text-sm font-normal text-slate-400">({beneficiaries.length})</span>}
            </CardTitle>
            <div className="flex items-center gap-2">
              {beneficiaries.length > 3 && !isMobile && (
                <div className="w-48">
                  <Input
                    placeholder="Search name / account"
                    leftIcon={<Search className="size-4" />}
                    value={filter}
                    onChange={(e) => setFilter(e.target.value)}
                    className="h-9"
                  />
                </div>
              )}
              <Button size="sm" variant={panel.kind === 'add' ? 'secondary' : 'primary'} onClick={() => setPanel({ kind: 'add' })}>
                <Plus className="size-4" />
                {isMobile ? 'Add' : 'Add beneficiary'}
              </Button>
            </div>
          </CardHeader>
          <CardBody className="p-0">
            {/* App: the search gets the full width under the title rather than squeezing it. */}
            {isMobile && beneficiaries.length > 3 && (
              <div className="border-b border-slate-100 px-4 py-3">
                <Input
                  placeholder="Search name / account"
                  leftIcon={<Search className="size-4" />}
                  value={filter}
                  onChange={(e) => setFilter(e.target.value)}
                />
              </div>
            )}
            {/* Beneficiaries carry the page's main action (Send), so on a phone they become
                cards with the action attached rather than a seven-column scroll. */}
            {isMobile ? (
              beneQ.isFetching && beneficiaries.length === 0 ? (
                <p className="px-4 py-8 text-center text-sm text-slate-400">Loading…</p>
              ) : shown.length === 0 ? (
                <EmptyState title={filter ? 'No match' : 'No beneficiaries yet'} description={filter ? 'Try another name or account number.' : 'Add a beneficiary to start sending money.'} />
              ) : (
                shown.map((b, i) => (
                  <div
                    key={b.BeneficiaryGUID}
                    className={cn('px-4 py-3', i > 0 && 'border-t border-slate-100', selectedGuid === b.BeneficiaryGUID && 'bg-brand-50/50')}
                  >
                    <div className="flex items-start gap-3">
                      <span className="grid size-10 shrink-0 place-items-center rounded-full bg-brand-50 text-sm font-bold text-brand-700">
                        {initialOf(b.Name)}
                      </span>
                      <span className="min-w-0 flex-1">
                        <span className="block truncate text-sm font-semibold text-slate-800">{b.Name}</span>
                        <span className="block truncate text-xs text-slate-400">{b.BankName || '—'}</span>
                        <span className="block truncate text-xs tabular-nums text-slate-500">
                          {[b.AccountNo, b.IFSC].filter(Boolean).join(' · ')}
                        </span>
                        {/* Under the name, so a long status never squeezes the name to "Amit …". */}
                        <span className="mt-1.5 block">
                          <BeneStatus b={b} />
                        </span>
                      </span>
                    </div>
                    <div className="mt-3 pl-[52px]">{actions(b, false)}</div>
                  </div>
                ))
              )
            ) : (
              <div className="overflow-x-auto">
                <table className="w-full border-collapse text-sm">
                  <thead>
                    <tr className="border-b border-slate-200 bg-slate-50/80 text-left text-xs font-semibold uppercase tracking-wide text-slate-500">
                      <th className="px-4 py-2.5">#</th>
                      <th className="px-4 py-2.5">Beneficiary</th>
                      <th className="px-4 py-2.5">Account / IFSC</th>
                      <th className="px-4 py-2.5">Status</th>
                      <th className="px-4 py-2.5 text-right">Action</th>
                    </tr>
                  </thead>
                  <tbody>
                    {beneQ.isFetching && beneficiaries.length === 0 ? (
                      <tr>
                        <td colSpan={5} className="px-4 py-8 text-center text-sm text-slate-400">
                          Loading…
                        </td>
                      </tr>
                    ) : shown.length === 0 ? (
                      <tr>
                        <td colSpan={5}>
                          <EmptyState
                            title={filter ? 'No match' : 'No beneficiaries yet'}
                            description={filter ? 'Try another name or account number.' : 'Add a beneficiary to start sending money.'}
                          />
                        </td>
                      </tr>
                    ) : (
                      shown.map((b, i) => (
                        <tr
                          key={b.BeneficiaryGUID}
                          className={cn(
                            'border-b border-slate-100 transition-colors last:border-0 even:bg-slate-50/40 hover:bg-brand-50/40',
                            selectedGuid === b.BeneficiaryGUID && 'bg-brand-50/60 even:bg-brand-50/60',
                          )}
                        >
                          <td className="px-4 py-3 text-slate-500">{i + 1}</td>
                          <td className="px-4 py-3">
                            <span className="font-medium text-slate-800">{b.Name}</span>
                            <span className="block text-xs text-slate-400">{b.BankName || '—'}</span>
                          </td>
                          <td className="px-4 py-3 tabular-nums">
                            <span className="text-slate-700">{b.AccountNo}</span>
                            <span className="block text-xs text-slate-400">{b.IFSC}</span>
                          </td>
                          <td className="px-4 py-3">
                            <BeneStatus b={b} />
                          </td>
                          <td className="px-4 py-3">{actions(b, true)}</td>
                        </tr>
                      ))
                    )}
                  </tbody>
                </table>
              </div>
            )}
          </CardBody>
        </Card>

        {/* Side panel: send / add / verify / result (the app shows it as its own step, above) */}
        {!isMobile && (
        <div ref={panelRef} className={cn('lg:sticky lg:top-4', panel.kind !== 'none' && 'order-first lg:order-none')}>
          {panel.kind === 'none' ? (
            <Card>
              <CardBody>
                <EmptyState
                  icon={Send}
                  title="Select a beneficiary"
                  description="Click Send on a verified beneficiary to transfer money, or add a new one."
                />
              </CardBody>
            </Card>
          ) : (
            panelNode
          )}
        </div>
        )}
      </div>
    </>
  );
}

/** First letter of a name for the round avatar in the app ("?" when there is none). */
function initialOf(name: string | null | undefined) {
  return (name ?? '').trim().charAt(0).toUpperCase() || '?';
}

/** One figure in the app's sender card. */
function MiniStat({ label, value }: { label: string; value: string }) {
  return (
    <div className="min-w-0 px-2 py-2">
      <p className="text-[11px] font-medium uppercase tracking-wide text-slate-400">{label}</p>
      <p className="truncate text-sm font-semibold tabular-nums text-slate-800">{value}</p>
    </div>
  );
}

/** The side panel's frame: title, a one-line context, and a close button. */
function PanelCard({
  title,
  subtitle,
  onClose,
  children,
}: {
  title: string;
  subtitle?: string;
  onClose?: () => void;
  children: ReactNode;
}) {
  // In the app the panel is its own step with a Back bar above it, so no second close button.
  const isMobile = useIsMobileApp();
  return (
    <Card>
      <CardHeader>
        <div className="min-w-0">
          <CardTitle>{title}</CardTitle>
          {subtitle && <p className="mt-0.5 truncate text-xs text-slate-500">{subtitle}</p>}
        </div>
        {onClose && !isMobile && (
          <button
            type="button"
            aria-label="Close"
            title="Close"
            onClick={onClose}
            className="grid size-8 shrink-0 place-items-center rounded-lg border border-slate-200 text-slate-500 hover:border-brand-300 hover:text-brand-600"
          >
            <X className="size-4" />
          </button>
        )}
      </CardHeader>
      <CardBody>{children}</CardBody>
    </Card>
  );
}

/** One status for one beneficiary, the same on the table and the phone card (see beneficiaryState). */
function BeneStatus({ b }: { b: BeneficiaryDetail }) {
  const state = beneficiaryState(b);
  if (state === 'verified') {
    return (
      <span className="inline-flex shrink-0 items-center gap-1 whitespace-nowrap rounded-full bg-success-50 px-2.5 py-0.5 text-xs font-semibold text-success-700">
        <ShieldCheck className="size-3.5" />
        Verified
      </span>
    );
  }
  return (
    <span
      title={state === 'otp-pending'
        ? 'Added, but the OTP was not entered. Verify to send money to this account.'
        : 'The bank account was not verified when this beneficiary was added.'}
      className="inline-flex shrink-0 items-center gap-1 whitespace-nowrap rounded-full bg-warning-50 px-2.5 py-0.5 text-xs font-semibold text-warning-700"
    >
      <ShieldAlert className="size-3.5" />
      {state === 'otp-pending' ? 'Not verified · OTP pending' : 'Not verified'}
    </span>
  );
}

function InfoField({ label, value, mono }: { label: string; value: string; mono?: boolean }) {
  return (
    <div>
      <p className="text-xs font-medium uppercase tracking-wide text-slate-400">{label}</p>
      <p className={cn('mt-0.5 text-sm font-semibold text-slate-800', mono && 'tabular-nums')}>{value || '—'}</p>
    </div>
  );
}

/* -------------------------------------------------------------------------- */
/* Add beneficiary                                                             */
/* -------------------------------------------------------------------------- */

function AddBeneficiaryPanel({
  sender,
  onClose,
  onAdded,
}: {
  sender: SenderDetails;
  onClose: () => void;
  onAdded: () => void;
}) {
  const toast = useToast();
  const qc = useQueryClient();
  const onListChanged = () => qc.invalidateQueries({ queryKey: ['dmt', 'bene', sender.SenderGUID] });
  const [name, setName] = useState('');
  const [bankId, setBankId] = useState('');
  const [ifsc, setIfsc] = useState('');
  const [bankName, setBankName] = useState('');
  const [branch, setBranch] = useState('');
  const [accountNo, setAccountNo] = useState('');
  const [confirmAccountNo, setConfirmAccountNo] = useState('');
  const [otpFor, setOtpFor] = useState<string | null>(null);
  // Once the account is penny-drop verified, the bank-returned name is authoritative: it fills and
  // locks the name field. Cleared whenever the account/IFSC/bank changes (a new account = re-verify).
  const [verifiedName, setVerifiedName] = useState<string | null>(null);

  // Bank master for the dropdown — pick a bank to prefill its name + default IFSC.
  const banksQ = useQuery({
    queryKey: ['dmt', 'banks'],
    queryFn: async () => {
      const res = await fetchDmtBanks();
      return res.ok && Array.isArray(res.data) ? res.data : [];
    },
  });
  const banks: DmtBankOption[] = banksQ.data ?? [];
  const bankOptions: AutocompleteOption[] = useMemo(
    () => banks.map((b) => ({ value: b.DMTBankID, label: b.Name, sublabel: b.DefaultIFSC })),
    [banks],
  );

  const onBankChange = (id: string) => {
    setBankId(id);
    setVerifiedName(null); // bank/IFSC changed → previous verification no longer applies
    const bank = banks.find((b) => String(b.DMTBankID) === id);
    if (bank) {
      setBankName(bank.Name);
      setIfsc(bank.DefaultIFSC.toUpperCase().replace(/[^A-Z0-9]/g, ''));
      setBranch('');
    } else {
      setBankName('');
    }
  };

  const branchMut = useMutation({
    mutationFn: async () => {
      if (ifsc.length !== 11) throw new Error('Enter a valid 11-character IFSC.');
      const res = await checkBranch(ifsc.toUpperCase());
      if (!res.ok || !res.data) throw new Error(res.message || 'IFSC details not found.');
      return res.data;
    },
    onSuccess: (d) => {
      setBankName(d.BankName || '');
      setBranch(d.Branch ? `${d.Branch}${d.Address ? ` · ${d.Address}` : ''}` : '');
      toast.success('Bank details found.');
    },
    onError: (e: Error) => toast.error(e.message),
  });

  // Penny-drop account verification: fetch the bank's account-holder name (charges a small fee).
  const verifyMut = useMutation({
    mutationFn: async () => {
      if (accountNo.length < 7) throw new Error('Enter a valid account number first.');
      if (ifsc.length !== 11) throw new Error('Enter a valid 11-character IFSC first.');
      const res = await verifyBeneficiaryAccount({
        senderGuid: sender.SenderGUID,
        senderMobile: sender.Mobile,
        accountNo,
        ifsc: ifsc.toUpperCase(),
        bankName,
      });
      if (!res.ok || !res.data) throw new Error(res.message || 'Account could not be verified.');
      return res.data;
    },
    onSuccess: (d) => {
      setName(d.VerifiedName);
      setVerifiedName(d.VerifiedName);
      if (d.BankName) setBankName(d.BankName);
      toast.success(`Verified: ${d.VerifiedName}${d.Charge ? ` (₹${d.Charge} charged)` : ''}`);
    },
    onError: (e: Error) => toast.error(e.message),
  });

  const addMut = useMutation({
    mutationFn: async () => {
      if (!name.trim()) throw new Error('Enter the beneficiary name.');
      if (ifsc.length !== 11) throw new Error('Enter a valid 11-character IFSC.');
      if (accountNo.length < 7) throw new Error('Enter a valid account number.');
      if (accountNo !== confirmAccountNo) throw new Error('Account numbers do not match.');
      const res = await addBeneficiary({
        senderGuid: sender.SenderGUID,
        senderMobile: sender.Mobile,
        name: name.trim(),
        accountNo,
        ifsc: ifsc.toUpperCase(),
        bankName,
        isNameVerified: !!verifiedName,
      });
      if (!res.ok || !res.data) throw new Error(res.message || 'Could not add beneficiary.');
      return res.data;
    },
    onSuccess: (data) => {
      if (data.Message.toLowerCase().includes('verify otp')) {
        // The beneficiary EXISTS now, OTP or not. Refresh the list straight away so closing the
        // OTP dialog leaves it there as "Not verified" with a Verify button — it used to vanish
        // until the sender was searched again.
        onListChanged();
        setOtpFor(data.BeneficiaryGUID);
        toast.info('OTP sent to the sender. Verify to activate the beneficiary.');
      } else {
        toast.success(data.Message || 'Beneficiary added.');
        onAdded();
      }
    },
    onError: (e: Error) => toast.error(e.message),
  });

  // After the add, the bank may want the sender's OTP: that step replaces the form in this panel.
  if (otpFor) {
    return (
      <PanelCard title="Verify beneficiary" subtitle={`${name} · ${accountNo}`}>
        <OtpInline
          subtitle={`Enter the OTP sent to ${sender.Mobile}`}
          onSubmit={(otp) => verifyBeneficiaryOtp(otpFor, otp)}
          onVerified={() => {
            setOtpFor(null);
            toast.success('Beneficiary verified.');
            onAdded();
          }}
        />
        {/* Skipping the OTP is "verify later": the beneficiary stays in the list as Not verified. */}
        <button
          type="button"
          className="mt-3 text-xs font-medium text-slate-500 hover:text-brand-600 hover:underline"
          onClick={() => { setOtpFor(null); onAdded(); }}
        >
          Verify later
        </button>
      </PanelCard>
    );
  }

  return (
    <PanelCard title="Add beneficiary" subtitle={`For ${sender.Name} · ${sender.Mobile}`} onClose={onClose}>
      <form
        className="flex flex-col gap-4"
        onSubmit={(e) => {
          e.preventDefault();
          addMut.mutate();
        }}
      >
        <div className="sm:col-span-2">
          <Input
            label={
              <span className="flex items-center gap-1.5">
                Beneficiary name
                {verifiedName && (
                  <span className="inline-flex items-center gap-1 rounded-full bg-success-50 px-1.5 py-0.5 text-[11px] font-semibold text-success-700">
                    <CheckCircle2 className="size-3" /> Verified
                  </span>
                )}
              </span>
            }
            placeholder="As per bank account"
            value={name}
            readOnly={!!verifiedName}
            className={verifiedName ? 'bg-success-50/40' : undefined}
            hint={verifiedName ? 'Name confirmed by the bank — locked.' : undefined}
            onChange={(e) => setName(e.target.value)}
          />
        </div>
        <div className="sm:col-span-2">
          <Autocomplete
            label="Bank"
            placeholder="Type to search bank…"
            options={bankOptions}
            value={bankId}
            loading={banksQ.isFetching}
            onChange={(v) => onBankChange(v === '' ? '' : String(v))}
          />
        </div>
        <div className="sm:col-span-2 grid grid-cols-[1fr_auto] items-end gap-2">
          <Input
            label="IFSC"
            placeholder="11-character IFSC"
            leftIcon={<Landmark className="size-4" />}
            maxLength={11}
            value={ifsc}
            onChange={(e) => {
              setIfsc(e.target.value.toUpperCase().replace(/[^A-Z0-9]/g, ''));
              setBankId('');
              setBankName('');
              setBranch('');
              setVerifiedName(null);
            }}
          />
          <Button type="button" variant="secondary" loading={branchMut.isPending} onClick={() => branchMut.mutate()}>
            <Search className="size-4" />
            Check
          </Button>
        </div>
        {(bankName || branch) && (
          <div className="sm:col-span-2 rounded-lg border border-slate-200 bg-slate-50/60 px-3 py-2 text-sm">
            <p className="font-semibold text-slate-800">{bankName || 'Bank'}</p>
            {branch && <p className="mt-0.5 text-xs text-slate-500">{branch}</p>}
          </div>
        )}
        <Input
          label="Account number"
          placeholder="Account number"
          inputMode="numeric"
          maxLength={20}
          value={accountNo}
          onChange={(e) => { setAccountNo(e.target.value.replace(/\D/g, '')); setVerifiedName(null); }}
        />
        <Input
          label="Confirm account number"
          placeholder="Re-enter account number"
          inputMode="numeric"
          maxLength={20}
          value={confirmAccountNo}
          onChange={(e) => setConfirmAccountNo(e.target.value.replace(/\D/g, ''))}
          error={confirmAccountNo && accountNo !== confirmAccountNo ? 'Does not match' : undefined}
        />

        {/* Penny-drop account verification — fetches & locks the bank's account-holder name. */}
        <div className="sm:col-span-2 flex flex-wrap items-center justify-between gap-2 rounded-lg border border-slate-200 bg-slate-50/60 px-3 py-2.5">
          <div className="min-w-0 text-sm">
            {verifiedName ? (
              <p className="flex items-center gap-1.5 font-semibold text-success-700">
                <CheckCircle2 className="size-4 shrink-0" /> {verifiedName}
              </p>
            ) : (
              <p className="text-slate-500">Verify the account to confirm the holder's name (a small fee applies).</p>
            )}
          </div>
          <Button
            type="button"
            variant={verifiedName ? 'outline' : 'secondary'}
            loading={verifyMut.isPending}
            disabled={accountNo.length < 7 || ifsc.length !== 11 || !!verifiedName}
            onClick={() => verifyMut.mutate()}
          >
            <ShieldCheck className="size-4" />
            {verifiedName ? 'Verified' : 'Verify account'}
          </Button>
        </div>

        <div className="sm:col-span-2 flex justify-end gap-2">
          <Button type="button" variant="outline" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" loading={addMut.isPending}>
            <Plus className="size-4" />
            Add beneficiary
          </Button>
        </div>
      </form>
    </PanelCard>
  );
}

/* -------------------------------------------------------------------------- */
/* Transfer                                                                     */
/* -------------------------------------------------------------------------- */

function TransferPanel({
  sender,
  beneficiary,
  onClose,
  onDone,
  eko,
}: {
  sender: SenderDetails;
  beneficiary: BeneficiaryDetail;
  onClose: () => void;
  onDone: (res: TransferResult) => void;
  /** Set when Eko is the rail in force: the transfer then needs Eko's recipient id + an OTP. */
  eko?: EkoMode | null;
}) {
  const toast = useToast();
  const isMobile = useIsMobileApp();
  const [amount, setAmount] = useState('');
  const [paymentType, setPaymentType] = useState<PaymentType>('IMPS');
  const isEko = !!eko?.active;
  // Eko: the OTP was sent to the sender for this recipient + amount; the amount is locked now.
  const [ekoOtp, setEkoOtp] = useState<{ recipientID: string; otpRefID: string; amount: number } | null>(null);
  const [otp, setOtp] = useState('');

  const amt = Number(amount) || 0;
  // Admin per-transfer cap from Key Setting 'ShowLimitInDMT' (0 ⇒ no extra cap); Eko adds its own ₹5,000.
  const perTxnCap = Math.min(
    sender.DisplayLimit > 0 ? sender.DisplayLimit : Infinity,
    isEko ? EKO_MAX_PER_TRANSFER : Infinity,
  );
  const overCap = amt > perTxnCap;
  const overLimit = amt > sender.RemainingLimit || overCap;
  const notWhole = isEko && amt > 0 && !Number.isInteger(amt);

  const check = () => {
    if (amt <= 0) throw new Error('Enter a valid amount.');
    if (notWhole) throw new Error('Eko sends whole rupees only.');
    if (overCap) throw new Error(`Amount exceeds the maximum per transfer (${inr(perTxnCap)}).`);
    if (overLimit) throw new Error('Amount exceeds the sender limit.');
  };

  // Eko step 1: make sure Eko has this beneficiary, then have Eko send the transfer OTP.
  const ekoOtpMut = useMutation({
    mutationFn: async () => {
      check();
      const recipientID = await ekoEnsureRecipient({
        senderMobile: sender.Mobile,
        name: beneficiary.Name,
        account: beneficiary.AccountNo,
        ifsc: beneficiary.IFSC,
      });
      const r = await ekoSendTransferOtp({ mobile: sender.Mobile, recipientID, amount: amt });
      const otpRefID = String(r.Data?.otp_ref_id ?? '');
      if (r.Status !== 0 || !otpRefID) throw new Error(r.Message || 'Eko did not send the OTP.');
      return { recipientID, otpRefID, amount: amt };
    },
    onSuccess: (v) => {
      setEkoOtp(v);
      setOtp('');
      toast.info(`OTP sent to the sender (${sender.Mobile}).`);
    },
    onError: (e: Error) => toast.error(e.message),
  });

  const transferMut = useMutation({
    mutationFn: async () => {
      check();
      let provider: { recipientID: string; otp: string; otpRefID: string } | undefined;
      let latitude = '';
      let longitude = '';
      if (isEko) {
        if (!ekoOtp) throw new Error('Send the OTP first.');
        if (otp.length < 4) throw new Error('Enter the OTP the sender received.');
        provider = { recipientID: ekoOtp.recipientID, otp, otpRefID: ekoOtp.otpRefID };
        const pos = await getPosition({ timeoutMs: 5000 });
        if (pos.status === 'ok') {
          latitude = pos.latitude;
          longitude = pos.longitude;
        }
      }
      // No remark: the counter never used it, and the API takes it as optional.
      const res = await moneyTransfer({ sender, beneficiary, amount: amt, paymentType, provider, latitude, longitude });
      if (!res.ok || !res.data) throw new Error(res.message || 'Transfer failed.');
      return res.data;
    },
    onSuccess: (data) => onDone(data),
    onError: (e: Error) => toast.error(e.message),
  });

  return (
    <PanelCard title="Send money" subtitle={`From ${sender.Name} · ${sender.Mobile}`} onClose={onClose}>
      <div className="mb-4 rounded-lg border border-slate-200 bg-slate-50/60 px-4 py-3">
        <p className="text-sm font-semibold text-slate-800">{beneficiary.Name}</p>
        <p className="mt-0.5 text-xs text-slate-500 tabular-nums">
          {beneficiary.BankName ? `${beneficiary.BankName} · ` : ''}
          {beneficiary.AccountNo} · {beneficiary.IFSC}
        </p>
      </div>

      <form
        className="space-y-4"
        onSubmit={(e) => {
          e.preventDefault();
          if (isEko && !ekoOtp) ekoOtpMut.mutate();
          else transferMut.mutate();
        }}
      >
        <Input
          label="Amount (₹)"
          disabled={!!ekoOtp}
          type="number"
          step="1"
          placeholder="0"
          leftIcon={<Banknote className="size-4" />}
          value={amount}
          onChange={(e) => setAmount(e.target.value)}
          error={
            notWhole
              ? 'Whole rupees only'
              : overCap
              ? `Exceeds max per transfer (${inr(perTxnCap)})`
              : overLimit
                ? `Exceeds remaining limit (${inr(sender.RemainingLimit)})`
                : undefined
          }
          hint={
            Number.isFinite(perTxnCap)
              ? `Remaining limit: ${inr(sender.RemainingLimit)} · Max per transfer: ${inr(perTxnCap)}`
              : `Remaining limit: ${inr(sender.RemainingLimit)}`
          }
        />

        {/* Eko sends IMPS only, so the mode choice is not offered there. */}
        {!isEko && (
        <div>
          <span className="mb-1.5 block text-sm font-medium text-slate-700">Transfer mode</span>
          <div className="flex gap-2">
            {(['IMPS', 'NEFT'] as PaymentType[]).map((m) => (
              <button
                key={m}
                type="button"
                onClick={() => setPaymentType(m)}
                className={cn(
                  'flex-1 rounded-lg border px-4 py-2 text-sm font-semibold transition-colors',
                  paymentType === m
                    ? 'border-brand-400 bg-brand-50 text-brand-700'
                    : 'border-slate-300 bg-white text-slate-600 hover:bg-slate-50',
                )}
              >
                {m}
              </button>
            ))}
          </div>
        </div>
        )}

        {ekoOtp && (
          <div className="rounded-lg border border-brand-200 bg-brand-50/40 p-3">
            <Input
              label="OTP sent to the sender"
              placeholder="Enter OTP"
              inputMode="numeric"
              autoFocus
              maxLength={8}
              value={otp}
              onChange={(e) => setOtp(e.target.value.replace(/\D/g, ''))}
              hint={`Ask the sender for the OTP Eko sent to ${sender.Mobile}.`}
            />
            <div className="mt-2 flex gap-3 text-xs">
              <button
                type="button"
                className="font-semibold text-brand-700 hover:underline disabled:opacity-50"
                disabled={ekoOtpMut.isPending}
                onClick={() => ekoOtpMut.mutate()}
              >
                Resend OTP
              </button>
              <button
                type="button"
                className="text-slate-500 hover:underline"
                onClick={() => {
                  setEkoOtp(null);
                  setOtp('');
                }}
              >
                Change amount
              </button>
            </div>
          </div>
        )}

        {/* In the app the pay button stays on screen above the keyboard, as on Recharge. */}
        <div
          className={cn(
            'space-y-3 border-t border-slate-100 pt-4',
            isMobile && 'sticky bottom-0 z-10 -mx-5 -mb-5 border-slate-200 bg-white px-5 pb-5',
          )}
        >
          <div className="flex items-center justify-between text-sm">
            <span className="text-slate-500">Payable</span>
            <span className="font-display text-lg font-bold tabular-nums text-slate-900">{inr(amt)}</span>
          </div>
          <div className="flex gap-2">
            <Button type="button" variant="outline" onClick={onClose}>
              Cancel
            </Button>
            {isEko && !ekoOtp ? (
              <Button type="submit" className="flex-1" loading={ekoOtpMut.isPending} disabled={amt <= 0 || overLimit || notWhole}>
                <ShieldCheck className="size-4" />
                Send OTP
              </Button>
            ) : (
              <Button
                type="submit"
                className="flex-1"
                loading={transferMut.isPending}
                disabled={amt <= 0 || overLimit || notWhole || (isEko && otp.length < 4)}
              >
                <Send className="size-4" />
                {isEko ? 'Confirm & send' : 'Send'} {amt > 0 ? inr(amt) : ''}
              </Button>
            )}
          </div>
        </div>
      </form>
    </PanelCard>
  );
}

// How long an open "In Process" popup keeps asking. Payout rails (RabiPay) answer "pending" on
// send and settle by webhook a few seconds later; past this the Recent transfers list takes over.
const STATUS_POLL_MS = 3000;
const STATUS_POLL_FOR_MS = 120_000;

function statusKind(status: string): 'SUCCESS' | 'PENDING' | 'FAILED' {
  const st = status.toUpperCase();
  return st === 'SUCCESS' ? 'SUCCESS' : st === 'PENDING' || st === 'PROCESS' ? 'PENDING' : 'FAILED';
}

function TransferResultPanel({ result, onClose }: { result: TransferResult; onClose: () => void }) {
  const qc = useQueryClient();
  const [openedAt] = useState(() => Date.now());
  const watch = statusKind(result.Status) === 'PENDING' && result.TransactionMasterID > 0;

  // While the transfer is in process, re-read it from the caller's own transactions until the
  // webhook / status check settles it, so the popup turns into Successful or Failed by itself.
  const liveQ = useQuery({
    queryKey: ['dmt', 'transfer-status', result.TransactionMasterID],
    enabled: watch,
    queryFn: async () => {
      const rows = await fetchRecentTransactions(30);
      return rows.find((r) => Number(getField(r, 'TransactionMasterID') ?? 0) === result.TransactionMasterID) ?? null;
    },
    refetchInterval: (q) => {
      const row = q.state.data;
      const settled = row && statusKind(String(getField(row, 'Status') ?? 'PENDING')) !== 'PENDING';
      return settled || Date.now() - openedAt > STATUS_POLL_FOR_MS ? false : STATUS_POLL_MS;
    },
  });

  const live = liveQ.data;
  const liveStatus = live ? String(getField(live, 'Status') ?? '') : '';
  const kind = statusKind(liveStatus && statusKind(liveStatus) !== 'PENDING' ? liveStatus : result.Status);
  const settledNow = watch && kind !== 'PENDING';
  const refNo = (settledNow && String(getField(live!, 'ProviderRefNo') ?? '')) || result.ProviderRefNo;
  const message = settledNow
    ? String(getField(live!, 'Description') ?? '') ||
      (kind === 'SUCCESS' ? 'The amount has been credited to the account.' : 'The transfer failed and the amount was refunded.')
    : result.Message;
  const stillPolling = watch && kind === 'PENDING' && Date.now() - openedAt <= STATUS_POLL_FOR_MS;

  // Once it settles, refresh the list and the wallet (a failure refunds it).
  const [refreshed, setRefreshed] = useState(false);
  if (settledNow && !refreshed) {
    setRefreshed(true);
    qc.invalidateQueries({ queryKey: ['dmt', 'recent'] });
    qc.invalidateQueries({ queryKey: ['my-wallets'] });
  }
  return (
    <PanelCard title="Transfer status" onClose={onClose}>
      <div className="flex flex-col items-center text-center">
        {kind === 'SUCCESS' ? (
          <CheckCircle2 className="size-12 text-success-500" />
        ) : kind === 'PENDING' ? (
          <Clock3 className="size-12 text-warning-500" />
        ) : (
          <XCircle className="size-12 text-danger-500" />
        )}
        <p
          className={cn(
            'mt-3 font-display text-lg font-bold',
            kind === 'SUCCESS' && 'text-success-600',
            kind === 'PENDING' && 'text-warning-600',
            kind === 'FAILED' && 'text-danger-600',
          )}
        >
          {kind === 'SUCCESS' ? 'Transfer Successful' : kind === 'PENDING' ? 'Transfer In Process' : 'Transfer Failed'}
        </p>
        <p className="mt-1 font-display text-2xl font-bold text-slate-800 tabular-nums">{inr(result.Amount)}</p>
        {message && <p className="mt-2 max-w-sm text-sm text-slate-500">{message}</p>}
        {stillPolling && (
          <p className="mt-2 flex items-center gap-1.5 text-xs text-slate-400">
            <span className="size-2 animate-pulse rounded-full bg-warning-500" />
            Checking status…
          </p>
        )}

        <div className="mt-4 w-full divide-y divide-slate-100 rounded-xl border border-slate-200 text-left text-sm">
          <ResultRow label="Account" value={result.AccountNo} mono />
          <ResultRow label="IFSC" value={result.IFSC} mono />
          {result.TransactionMasterID > 0 && (
            <ResultRow label="Transaction ID" value={String(result.TransactionMasterID)} mono />
          )}
          {refNo && <ResultRow label={settledNow && kind === 'SUCCESS' ? 'UTR' : 'Reference'} value={refNo} mono />}
          {result.ClosingBalance > 0 && <ResultRow label="Closing balance" value={inr(result.ClosingBalance)} mono />}
        </div>

        <Button className="mt-5 w-full" onClick={onClose}>
          New transfer
        </Button>
      </div>
    </PanelCard>
  );
}

function ResultRow({ label, value, mono }: { label: string; value: string; mono?: boolean }) {
  return (
    <div className="flex items-center justify-between px-4 py-2.5">
      <span className="text-slate-500">{label}</span>
      <span className={cn('font-medium text-slate-800', mono && 'tabular-nums')}>{value || '—'}</span>
    </div>
  );
}

/* -------------------------------------------------------------------------- */
/* OTP entry — modal + inline variants                                          */
/* -------------------------------------------------------------------------- */

interface OtpCoreProps {
  subtitle: string;
  onSubmit: (otp: string) => Promise<{ ok: boolean; message: string }>;
  onVerified: () => void;
  onResend?: () => Promise<{ ok: boolean; message: string }>;
}

function useOtp({ onSubmit, onVerified, onResend }: OtpCoreProps) {
  const toast = useToast();
  const [otp, setOtp] = useState('');
  const verifyMut = useMutation({
    mutationFn: async () => {
      if (otp.length < 4) throw new Error('Enter the OTP.');
      const res = await onSubmit(otp);
      if (!res.ok) throw new Error(res.message || 'Invalid OTP.');
      return res;
    },
    onSuccess: () => onVerified(),
    onError: (e: Error) => toast.error(e.message),
  });
  const resendMut = useMutation({
    mutationFn: async () => {
      if (!onResend) return;
      const res = await onResend();
      if (!res.ok) throw new Error(res.message || 'Could not resend OTP.');
      return res;
    },
    onSuccess: () => toast.info('OTP resent.'),
    onError: (e: Error) => toast.error(e.message),
  });
  return { otp, setOtp, verifyMut, resendMut };
}

function OtpInline(props: OtpCoreProps) {
  const { otp, setOtp, verifyMut, resendMut } = useOtp(props);
  return (
    <>
      <form
        className="flex flex-col gap-3 sm:flex-row sm:items-end"
        onSubmit={(e) => {
          e.preventDefault();
          verifyMut.mutate();
        }}
      >
        <div className="flex-1">
          <Input
            label="OTP"
            placeholder="Enter OTP"
            inputMode="numeric"
            maxLength={6}
            value={otp}
            onChange={(e) => setOtp(e.target.value.replace(/\D/g, ''))}
          />
        </div>
        <div className="flex gap-2">
          <Button type="submit" loading={verifyMut.isPending}>
            <ShieldCheck className="size-4" />
            Verify
          </Button>
          {props.onResend && (
            <Button type="button" variant="outline" loading={resendMut.isPending} onClick={() => resendMut.mutate()}>
              Resend
            </Button>
          )}
        </div>
      </form>
      <p className="mt-2 text-xs text-slate-400">{props.subtitle}</p>
    </>
  );
}


/* -------------------------------------------------------------------------- */
/* Recent transfers                                                             */
/* -------------------------------------------------------------------------- */

function RecentTransfers({ rows, loading }: { rows: Record<string, unknown>[]; loading: boolean }) {
  const isMobile = useIsMobileApp();
  const dmtRows = useMemo(
    () =>
      rows
        .filter((r) => Number(getField(r, 'ServiceID') ?? 0) === DMT_SERVICE_ID)
        .map((r) => ({
          id: Number(getField(r, 'TransactionMasterID') ?? 0),
          date: String(getField(r, 'DateTime') ?? ''),
          beneficiary: String(getField(r, 'DMT_BeneficiaryName', 'BeneficiaryName') ?? ''),
          account: String(getField(r, 'ConsumerNumber') ?? ''),
          bank: String(getField(r, 'DMT_Bank', 'BankName') ?? ''),
          status: String(getField(r, 'Status') ?? ''),
          amount: Number(getField(r, 'Amount') ?? 0),
          debit: Number(getField(r, 'DebitAmount') ?? 0),
          clBal: Number(getField(r, 'ClosingBalance') ?? 0),
        })),
    [rows],
  );

  // A seven-column table is unreadable at 375px — the same rows become a list there.
  if (isMobile) {
    if (loading && dmtRows.length === 0) {
      return <p className="px-4 py-8 text-center text-sm text-slate-400">Loading…</p>;
    }
    if (dmtRows.length === 0) {
      return <EmptyState title="No transfers yet" description="Your recent money transfers will show up here." />;
    }
    return (
      <>
        {dmtRows.map((r, i) => (
          <div
            key={`${r.id}-${i}`}
            className={cn('flex items-start gap-3 px-4 py-3', i > 0 && 'border-t border-slate-100')}
          >
            <span className="min-w-0 flex-1">
              <span className="block truncate text-sm font-semibold text-slate-800">
                {r.beneficiary || r.account || '—'}
              </span>
              <span className="block truncate text-xs text-slate-400">
                {/* Don't repeat whatever already became the title. */}
                {[r.bank, r.beneficiary ? r.account : '', txnWhen(r.date)].filter(Boolean).join(' · ')}
              </span>
            </span>
            <span className="shrink-0 text-right">
              <span className="block font-display text-sm font-bold tabular-nums text-slate-900">
                {inr(r.amount)}
              </span>
              <StatusBadge status={r.status} />
            </span>
          </div>
        ))}
      </>
    );
  }

  return (
    <div className="overflow-x-auto">
      <table className="w-full border-collapse text-sm">
        <thead>
          <tr className="border-b border-slate-200 bg-slate-50/80 text-left text-xs font-semibold uppercase tracking-wide text-slate-500">
            <th className="px-4 py-2.5">#</th>
            <th className="px-4 py-2.5">Date &amp; time</th>
            <th className="px-4 py-2.5">Beneficiary</th>
            <th className="px-4 py-2.5">Account</th>
            <th className="px-4 py-2.5">Status</th>
            <th className="px-4 py-2.5 text-right">Amount</th>
            <th className="px-4 py-2.5 text-right">Cl bal</th>
          </tr>
        </thead>
        <tbody>
          {loading && dmtRows.length === 0 ? (
            <tr>
              <td colSpan={7} className="px-4 py-8 text-center text-sm text-slate-400">
                Loading…
              </td>
            </tr>
          ) : dmtRows.length === 0 ? (
            <tr>
              <td colSpan={7}>
                <EmptyState title="No transfers yet" description="Your recent money transfers will show up here." />
              </td>
            </tr>
          ) : (
            dmtRows.map((r, i) => (
              <tr key={`${r.id}-${i}`} className="border-b border-slate-100 last:border-0 even:bg-slate-50/40">
                <td className="px-4 py-2.5 text-slate-500">{i + 1}</td>
                <td className="whitespace-nowrap px-4 py-2.5 text-slate-600">
                  {r.date ? new Date(r.date).toLocaleString('en-IN', { dateStyle: 'medium', timeStyle: 'short' }) : '—'}
                </td>
                <td className="px-4 py-2.5">
                  <span className="font-medium text-slate-800">{r.beneficiary || '—'}</span>
                  {r.bank && <span className="block text-xs text-slate-400">{r.bank}</span>}
                </td>
                <td className="px-4 py-2.5 text-slate-600 tabular-nums">{r.account}</td>
                <td className="px-4 py-2.5">
                  <StatusBadge status={r.status} />
                </td>
                <td className="px-4 py-2.5 text-right tabular-nums">{inr(r.amount)}</td>
                <td className="px-4 py-2.5 text-right tabular-nums">{inr(r.clBal)}</td>
              </tr>
            ))
          )}
        </tbody>
      </table>
    </div>
  );
}

