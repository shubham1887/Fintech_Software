import { useCallback, useEffect, useRef, useState } from 'react';
import { MapPin } from 'lucide-react';
import { reportLocation, type LocationReport } from '@/api/location.api';
import { useAuth } from '@/features/auth/AuthContext';
import { Button } from '@/components/ui/Button';
import { rememberGeo, deviceId } from '@/lib/device';
import { appVersion, getPosition, locationChannel, type LocationStatus, type Position } from '@/lib/location';
import { isNativeApp } from '@/lib/native';
import { useBrand } from '@/theme/BrandProvider';

/**
 * Location for a session that is ALREADY signed in.
 *
 * The sign-in carries a position (the API refuses one without it), but a session kept alive by
 * refresh tokens never signs in again — so for the people who stay logged in for days the only
 * position on file was days old. While the console is open this reports a fix to
 * UserLocation/Report:
 *
 *   - once when the console opens, and whenever it comes back to the foreground
 *   - every `IntervalSeconds` (the server's answer; 10 minutes by default)
 *   - whenever the Android app hands over a fresh fix (`native:location`)
 *
 * When the server requires location (Security:Login:RequireLocation, on by default) and the
 * device refuses — permission blocked, or location switched off — the console is covered by a
 * screen that says how to turn it back on. The same rule as the sign-in, applied to the sessions
 * that started before it, or that switched location off afterwards.
 */

const MIN_GAP_MS = 2 * 60_000;
/** A missing fix that is just a slow GPS is not a refusal — tolerate this many in a row. */
const UNAVAILABLE_TOLERANCE = 2;

type Blocked = LocationStatus | null;

export function LocationGuard() {
  const { isAuthenticated } = useAuth();
  const [blocked, setBlocked] = useState<Blocked>(null);
  const [busy, setBusy] = useState(false);

  const required = useRef(true);
  const intervalMs = useRef(10 * 60_000);
  const lastSentAt = useRef(0);
  const lastStatus = useRef<LocationStatus | ''>('');
  const misses = useRef(0);
  const inFlight = useRef(false);

  const send = useCallback(async (source: LocationReport['Source'], pos: Position, sessionOpen = false) => {
    if (pos.status === 'ok') rememberGeo(pos.latitude, pos.longitude);
    lastSentAt.current = Date.now();
    lastStatus.current = pos.status;
    const res = await reportLocation({
      Latitude: pos.status === 'ok' ? pos.latitude : '',
      Longitude: pos.status === 'ok' ? pos.longitude : '',
      Accuracy: pos.accuracy,
      Status: pos.status === 'unknown' ? 'unavailable' : pos.status,
      Source: source,
      Channel: locationChannel(),
      Mock: !!pos.mock,
      AppVersion: appVersion(),
      DeviceID: deviceId(),
      FixTime: pos.time,
      SessionOpen: sessionOpen,
    }).catch(() => null);

    if (res?.ok && res.data) {
      required.current = res.data.Required !== false;
      if (res.data.IntervalSeconds > 30) intervalMs.current = res.data.IntervalSeconds * 1000;
    }

    // Decide whether the console must be covered.
    if (pos.status === 'ok') {
      misses.current = 0;
      setBlocked(null);
    } else if (!required.current) {
      setBlocked(null);
    } else if (pos.status === 'unavailable' || pos.status === 'unknown') {
      misses.current += 1;
      if (misses.current >= UNAVAILABLE_TOLERANCE) setBlocked(pos.status);
    } else {
      setBlocked(pos.status);
    }
  }, []);

  const capture = useCallback(async (source: LocationReport['Source'], fresh: boolean, sessionOpen = false) => {
    if (inFlight.current) return;
    inFlight.current = true;
    try {
      const pos = await getPosition({ fresh, timeoutMs: 12_000 });
      await send(source, pos, sessionOpen);
    } finally {
      inFlight.current = false;
    }
  }, [send]);

  // Open → report; then on a timer; and on return to the foreground.
  useEffect(() => {
    if (!isAuthenticated) {
      setBlocked(null);
      return;
    }
    // The console just opened (fresh sign-in or a stored session): the server ties this fix to
    // the session's login-history row.
    void capture('Resume', false, true);

    let timer = 0;
    const schedule = () => {
      window.clearTimeout(timer);
      timer = window.setTimeout(async () => {
        if (document.visibilityState === 'visible') await capture('Heartbeat', true);
        schedule();
      }, intervalMs.current);
    };
    schedule();

    const onVisible = () => {
      if (document.visibilityState === 'visible' && Date.now() - lastSentAt.current > MIN_GAP_MS) {
        // Back to the foreground is not a new opening — but a tab left open overnight that is
        // used the next morning is, as far as Login History goes, the session being resumed.
        // The server writes at most one such row per device per day, so passing true is safe.
        void capture('Resume', false, true);
      }
    };
    document.addEventListener('visibilitychange', onVisible);

    // The Android app takes its own fix every few minutes and on every resume; use it as is.
    const onNative = (e: Event) => {
      const fix = (e as CustomEvent).detail as {
        status?: string; latitude?: string; longitude?: string; accuracy?: number; mock?: boolean; time?: number;
      } | undefined;
      if (!fix) return;
      const status = (fix.status as LocationStatus) || 'unavailable';
      const pos: Position = status === 'ok' && fix.latitude && fix.longitude
        ? { status: 'ok', latitude: String(fix.latitude), longitude: String(fix.longitude), accuracy: fix.accuracy, mock: !!fix.mock, time: fix.time }
        : { status: status === 'ok' ? 'unavailable' : status, latitude: '', longitude: '' };
      const changed = pos.status !== lastStatus.current;
      if (changed || Date.now() - lastSentAt.current > MIN_GAP_MS) void send('Heartbeat', pos);
    };
    window.addEventListener('native:location', onNative);

    return () => {
      window.clearTimeout(timer);
      document.removeEventListener('visibilitychange', onVisible);
      window.removeEventListener('native:location', onNative);
    };
  }, [isAuthenticated, capture, send]);

  if (!isAuthenticated || !blocked) return null;

  const onRetry = async () => {
    setBusy(true);
    misses.current = 0;
    try {
      await capture('Manual', true);
    } finally {
      setBusy(false);
    }
  };

  return <LocationRequiredScreen status={blocked} busy={busy} onRetry={onRetry} />;
}

function LocationRequiredScreen({ status, busy, onRetry }: { status: LocationStatus; busy: boolean; onRetry: () => void }) {
  const { signOut } = useAuth();
  const { appName } = useBrand();
  const inApp = isNativeApp();

  const message =
    status === 'denied'
      ? inApp
        ? `Location permission is off for ${appName}. Press the button below and choose "Allow", or open Settings › Apps › ${appName} › Permissions › Location.`
        : `Location is blocked for this site. Click the lock icon beside the address bar, set Location to "Allow", then press the button below.`
      : status === 'off'
        ? 'Location is switched off on this phone. Turn on Location from the quick settings, then press the button below.'
        : status === 'insecure'
          ? 'This page is not open on a secure (https) address, so the browser will not share a location. Open the https address of this site.'
          : status === 'unsupported'
            ? 'This browser cannot share a location. Please use an up-to-date Chrome, Edge, Firefox or Safari, or the mobile app.'
            : 'Your location could not be read. Make sure Location / GPS is on, then press the button below.';

  return (
    <div className="fixed inset-0 z-[70] flex items-center justify-center bg-ink-950/60 p-4 backdrop-blur-sm" role="alertdialog" aria-modal="true" aria-labelledby="loc-required-title">
      <div className="w-full max-w-sm rounded-2xl bg-white p-6 text-center shadow-xl">
        <div className="mx-auto grid size-12 place-items-center rounded-full bg-amber-50 text-amber-600">
          <MapPin className="size-6" />
        </div>
        <h2 id="loc-required-title" className="mt-4 font-display text-lg font-bold text-slate-900">Location required</h2>
        <p className="mt-2 text-sm leading-relaxed text-slate-600">
          {appName} records where it is being used, for the security of your account and every transaction. {message}
        </p>
        {status !== 'insecure' && status !== 'unsupported' && (
          <Button type="button" className="mt-5 w-full" loading={busy} onClick={onRetry}>
            Allow location
          </Button>
        )}
        <button type="button" onClick={() => void signOut()} className="mt-3 text-sm text-slate-500 hover:text-slate-700">
          Sign out
        </button>
      </div>
    </div>
  );
}
