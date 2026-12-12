import { isNativeApp, native } from '@/lib/native';

/**
 * The device's position — one place for the sign-in, the signed-in heartbeat and anything else
 * that needs it.
 *
 * Inside the Android app the native side is asked first (`NativeApp.requestLocation()`): it uses
 * the phone's location services directly, knows the difference between "permission refused" and
 * "location switched off", and flags mock-location apps. The browser's navigator.geolocation is
 * the fallback, and the only source on the web.
 */

export type LocationStatus = 'ok' | 'denied' | 'off' | 'unavailable' | 'unsupported' | 'insecure' | 'unknown';

export interface Position {
  status: LocationStatus;
  latitude: string;
  longitude: string;
  accuracy?: number;
  mock?: boolean;
  /** When the device took the fix, epoch ms. */
  time?: number;
}

interface NativeFix {
  ok?: boolean;
  status?: string;
  latitude?: string;
  longitude?: string;
  accuracy?: number;
  mock?: boolean;
  time?: number;
}

type NativeWithLocation = {
  location?: () => NativeFix;
  requestLocation?: () => Promise<NativeFix>;
};

const blank = (status: LocationStatus): Position => ({ status, latitude: '', longitude: '' });

function fromNative(fix: NativeFix | undefined): Position | null {
  if (!fix) return null;
  const status = (fix.status as LocationStatus) || 'unavailable';
  if (status === 'ok' && fix.latitude && fix.longitude) {
    return {
      status: 'ok',
      latitude: String(fix.latitude),
      longitude: String(fix.longitude),
      accuracy: typeof fix.accuracy === 'number' ? fix.accuracy : undefined,
      mock: !!fix.mock,
      time: typeof fix.time === 'number' ? fix.time : undefined,
    };
  }
  return blank(status === 'ok' ? 'unavailable' : status);
}

function nativeLocation(): NativeWithLocation | undefined {
  const n = native() as unknown as NativeWithLocation | undefined;
  return n && typeof n.requestLocation === 'function' ? n : undefined;
}

function withTimeout<T>(p: Promise<T>, ms: number, fallback: T): Promise<T> {
  return new Promise((resolve) => {
    const t = setTimeout(() => resolve(fallback), ms);
    p.then((v) => { clearTimeout(t); resolve(v); }, () => { clearTimeout(t); resolve(fallback); });
  });
}

function browserPosition(maxAgeMs: number, timeoutMs: number): Promise<Position> {
  if (typeof navigator === 'undefined' || !navigator.geolocation) {
    // Browsers only expose geolocation on a secure (https) page.
    return Promise.resolve(blank(typeof window !== 'undefined' && window.isSecureContext === false ? 'insecure' : 'unsupported'));
  }
  return new Promise((resolve) => {
    const done = setTimeout(() => resolve(blank('unavailable')), timeoutMs + 1000);
    try {
      navigator.geolocation.getCurrentPosition(
        (p) => {
          clearTimeout(done);
          resolve({
            status: 'ok',
            latitude: p.coords.latitude.toFixed(6),
            longitude: p.coords.longitude.toFixed(6),
            accuracy: Number.isFinite(p.coords.accuracy) ? Math.round(p.coords.accuracy) : undefined,
            time: p.timestamp,
          });
        },
        (err) => {
          clearTimeout(done);
          resolve(blank(err && err.code === 1 ? 'denied' : 'unavailable'));
        },
        { enableHighAccuracy: false, timeout: timeoutMs, maximumAge: maxAgeMs },
      );
    } catch {
      clearTimeout(done);
      resolve(blank('unavailable'));
    }
  });
}

/**
 * Read the position.
 *
 * `fresh` takes a new fix (and, the first time, lets the phone or browser ask for permission);
 * without it a recent cached fix is fine. Never throws and never waits longer than `timeoutMs`.
 */
export async function getPosition(opts: { fresh?: boolean; timeoutMs?: number } = {}): Promise<Position> {
  const timeoutMs = opts.timeoutMs ?? 12_000;
  const app = nativeLocation();

  if (app) {
    if (!opts.fresh) {
      const cached = fromNative(app.location?.());
      if (cached?.status === 'ok' && (!cached.time || Date.now() - cached.time < 10 * 60_000)) return cached;
    }
    const fresh = await withTimeout(app.requestLocation!().then(fromNative), timeoutMs + 3000, null);
    if (fresh) return fresh;
    // The bridge did not answer in time: whatever the phone already holds is better than nothing.
    return fromNative(app.location?.()) ?? blank('unavailable');
  }

  // An older app build without the native location bridge still has the WebView's geolocation.
  return browserPosition(opts.fresh ? 0 : 10 * 60_000, timeoutMs);
}

/** "Android" inside the app, "Web" in a browser — the channel the server records. */
export function locationChannel(): 'Android' | 'Web' {
  return isNativeApp() ? 'Android' : 'Web';
}

/** The installed app's version, for the location trail (blank on the web). */
export function appVersion(): string {
  try {
    return native()?.info?.versionName ?? '';
  } catch {
    return '';
  }
}
