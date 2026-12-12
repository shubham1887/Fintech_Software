import { useEffect, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import QRCode from 'qrcode';
import { CircleAlert, LogOut, QrCode, RefreshCw, ShieldCheck, Smartphone } from 'lucide-react';
import { connectWa, describeState, getWaStatus, logoutWa, type WaStatus } from '@/api/whatsapp.api';
import { Button } from '@/components/ui/Button';
import { Spinner } from '@/components/ui/Spinner';
import { useToast } from '@/components/ui/Toast';
import { relativeTime } from '@/lib/format';
import { cn } from '@/lib/cn';
import { AutoMessagesPanel } from './AutoMessagesPanel';
import { WA_CHATS_KEY } from './ChatList';
import { WA_SUMMARY_KEY, WhatsAppGlyph, useIsAdmin } from './shared';

export const WA_STATUS_KEY = ['wa-status'] as const;

const BUSY = new Set(['starting', 'connecting', 'engine_starting', 'reconnecting']);

/** Poll fast while a QR is on screen or a link is coming up; slowly otherwise. */
export function useWaStatus() {
  return useQuery<WaStatus>({
    queryKey: WA_STATUS_KEY,
    queryFn: () => getWaStatus(true),
    refetchInterval: (q) => {
      const st = q.state.data?.state;
      return st === 'qr' || (st && BUSY.has(st)) ? 2_000 : 10_000;
    },
    retry: 1,
  });
}

function QrImage({ value }: { value: string }) {
  const [src, setSrc] = useState('');
  useEffect(() => {
    let live = true;
    QRCode.toDataURL(value, { margin: 1, width: 288, errorCorrectionLevel: 'L', color: { dark: '#0b141a', light: '#ffffff' } })
      .then((url) => live && setSrc(url))
      .catch(() => live && setSrc(''));
    return () => { live = false; };
  }, [value]);
  return src
    ? <img src={src} alt="WhatsApp link QR code" className="size-64 rounded-lg" />
    : <div className="flex size-64 items-center justify-center"><Spinner className="size-6 text-emerald-600" /></div>;
}

/**
 * Linking the operator's WhatsApp, the same way WhatsApp Web does: scan a QR code from the phone
 * once, then the server keeps the session alive on its own.
 */
export function ConnectPanel({ compact = false }: { compact?: boolean }) {
  const qc = useQueryClient();
  const toast = useToast();
  const isAdmin = useIsAdmin();
  const { data: status, isLoading, error } = useWaStatus();
  const [confirmLogout, setConfirmLogout] = useState(false);

  // The badge/header poll is slower; pull it (and the chat lists) along the moment the link
  // state changes here - an unlink from the phone empties the inbox on the server too.
  useEffect(() => {
    if (!status?.state) return;
    void qc.invalidateQueries({ queryKey: WA_SUMMARY_KEY });
    void qc.invalidateQueries({ queryKey: [WA_CHATS_KEY] });
  }, [status?.state, qc]);

  const refreshAll = (s?: WaStatus) => {
    if (s) qc.setQueryData(WA_STATUS_KEY, s);
    void qc.invalidateQueries({ queryKey: WA_SUMMARY_KEY });
  };

  const connect = useMutation({
    mutationFn: connectWa,
    onSuccess: refreshAll,
    onError: (e: Error) => toast.error(e.message),
  });
  const logout = useMutation({
    mutationFn: logoutWa,
    onSuccess: (s) => {
      refreshAll(s);
      // The server has deleted every chat; drop the cached lists so nothing lingers on screen.
      qc.removeQueries({ queryKey: [WA_CHATS_KEY] });
      setConfirmLogout(false);
      toast.success('WhatsApp unlinked. Its chats were removed from the panel.');
    },
    onError: (e: Error) => toast.error(e.message),
  });

  if (isLoading) {
    return <div className="flex min-h-48 items-center justify-center"><Spinner className="size-6 text-emerald-600" /></div>;
  }
  if (error || !status) {
    return (
      <Notice tone="bad" title="Could not reach the WhatsApp service">
        {(error as Error | null)?.message ?? 'Try again in a moment.'}
      </Notice>
    );
  }

  const { label, tone } = describeState(status.state);

  // ------------------------------------------------------------ connected
  if (status.connected) {
    return (
      <div className={cn('space-y-4', compact ? 'p-4' : '')}>
        <div className="flex items-center gap-4 rounded-xl border border-emerald-200 bg-emerald-50/70 p-4">
          <span className="flex size-12 items-center justify-center rounded-full bg-emerald-500 text-white">
            <WhatsAppGlyph className="size-7" />
          </span>
          <div className="min-w-0 flex-1">
            <p className="font-semibold text-slate-900">{status.name || 'WhatsApp'} · +{status.phone}</p>
            <p className="text-sm text-emerald-700">
              Connected{status.connectedSince ? ` since ${relativeTime(status.connectedSince)}` : ''} · runs 24×7 on the server
            </p>
          </div>
          <ShieldCheck className="size-6 shrink-0 text-emerald-600" />
        </div>
        <ul className="space-y-1.5 text-sm text-slate-600">
          <li>• Messages arrive here even when nobody has the panel open — they wait in the inbox.</li>
          <li>• Your phone keeps ringing as usual; replies from the phone show up here too.</li>
          <li>• Open WhatsApp on the phone at least once every 14 days, or WhatsApp unlinks all linked devices.</li>
        </ul>
        {isAdmin && <AutoMessagesPanel />}
        {isAdmin && (
          confirmLogout ? (
            <div className="rounded-xl border border-rose-200 bg-rose-50 p-3 text-sm">
              <p className="font-medium text-rose-800">Unlink WhatsApp from this panel?</p>
              <p className="mt-1 text-rose-700">All chats, messages and files of this number are removed from the panel, and nothing new arrives until the QR code is scanned again. The phone keeps its own chats.</p>
              <div className="mt-3 flex gap-2">
                <Button size="sm" variant="danger" loading={logout.isPending} onClick={() => logout.mutate()}>
                  <LogOut className="size-4" /> Unlink
                </Button>
                <Button size="sm" variant="outline" onClick={() => setConfirmLogout(false)}>Cancel</Button>
              </div>
            </div>
          ) : (
            <Button size="sm" variant="outline" onClick={() => setConfirmLogout(true)}>
              <LogOut className="size-4" /> Unlink this number
            </Button>
          )
        )}
        {status.engineVersion && !compact && <p className="text-xs text-slate-400">{status.engineVersion}</p>}
      </div>
    );
  }

  // ------------------------------------------------------------ QR on screen
  if (status.state === 'qr' && status.qr) {
    return (
      <div className={cn('flex flex-col items-center gap-5', compact ? 'p-4' : 'md:flex-row md:items-start md:gap-10')}>
        <div className="rounded-2xl border border-slate-200 bg-white p-3 shadow-sm">
          <QrImage value={status.qr} />
        </div>
        <div className="max-w-sm space-y-3">
          <h3 className="text-lg font-semibold text-slate-900">Scan with WhatsApp on the phone</h3>
          <Steps />
          <p className="flex items-center gap-1.5 text-xs text-slate-500">
            <RefreshCw className="size-3.5" /> The code refreshes by itself every 20 seconds.
          </p>
        </div>
      </div>
    );
  }

  // ------------------------------------------------------------ connecting
  if (BUSY.has(status.state) || connect.isPending) {
    return (
      <div className={cn('flex flex-col items-center gap-3 py-10 text-center', compact && 'px-4')}>
        <Spinner className="size-7 text-emerald-600" />
        <p className="font-medium text-slate-800">{label}</p>
        {status.lastError && status.state !== 'engine_starting' && (
          <p className="max-w-sm text-sm text-slate-500">{status.lastError}</p>
        )}
      </div>
    );
  }

  // ------------------------------------------------------------ not linked / problem
  const blocked = !status.canConnect || tone === 'bad';
  return (
    <div className={cn('flex flex-col items-center gap-5 text-center', compact ? 'p-5' : 'py-6')}>
      <span className="flex size-16 items-center justify-center rounded-full bg-emerald-50 text-emerald-600">
        <WhatsAppGlyph className="size-9" />
      </span>
      <div className="max-w-md space-y-1.5">
        <h3 className="text-lg font-semibold text-slate-900">Link your business WhatsApp</h3>
        <p className="text-sm text-slate-600">
          Scan a QR code once, like WhatsApp Web. After that the server stays connected 24×7 and every
          customer message lands in this inbox with an unread count.
        </p>
      </div>

      {(blocked || status.lastError) && (
        <Notice tone={blocked ? 'bad' : 'warn'} title={blocked ? 'WhatsApp cannot start on this server' : 'Last attempt'}>
          {status.lastError || 'Unknown problem.'}
        </Notice>
      )}

      {isAdmin ? (
        <Button
          className="bg-emerald-600 from-emerald-600 to-emerald-600 hover:from-emerald-700 hover:to-emerald-700"
          loading={connect.isPending}
          disabled={!status.canConnect}
          onClick={() => connect.mutate()}
        >
          <QrCode className="size-4" /> Show QR code
        </Button>
      ) : (
        <p className="text-sm text-slate-500">Ask the admin to link the WhatsApp number.</p>
      )}

      {!compact && (
        <div className="w-full max-w-md rounded-xl bg-slate-50 p-4 text-left">
          <p className="mb-2 flex items-center gap-2 text-sm font-medium text-slate-800">
            <Smartphone className="size-4 text-slate-500" /> How linking works
          </p>
          <Steps />
        </div>
      )}
    </div>
  );
}

function Steps() {
  return (
    <ol className="list-decimal space-y-1.5 pl-5 text-sm text-slate-600">
      <li>Open <b>WhatsApp</b> (or WhatsApp Business) on the phone with the business number.</li>
      <li>Tap <b>⋮ Menu</b> on Android or <b>Settings</b> on iPhone, then <b>Linked devices</b>.</li>
      <li>Tap <b>Link a device</b> and point the phone at the QR code.</li>
    </ol>
  );
}

function Notice({ tone, title, children }: { tone: 'bad' | 'warn'; title: string; children: React.ReactNode }) {
  return (
    <div className={cn(
      'flex w-full max-w-md gap-2.5 rounded-xl border p-3 text-left text-sm',
      tone === 'bad' ? 'border-rose-200 bg-rose-50 text-rose-800' : 'border-amber-200 bg-amber-50 text-amber-800',
    )}>
      <CircleAlert className="mt-0.5 size-4 shrink-0" />
      <div className="min-w-0">
        <p className="font-medium">{title}</p>
        <p className="mt-0.5 break-words opacity-90">{children}</p>
      </div>
    </div>
  );
}
