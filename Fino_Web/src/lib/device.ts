/**
 * What the server's security audit log needs to know about this browser: a stable device id, and
 * where the signed-in session last reported itself to be.
 *
 * Neither is a secret and neither is trusted by the server for anything - they are recorded, so
 * that "who changed this setting, from which machine, and where" has an answer.
 */

const DEVICE_KEY = 'fino.deviceId';
const GEO_KEY = 'fino.geo';

/** A random id minted once per browser profile (or app install) and kept. */
export function deviceId(): string {
  try {
    let id = localStorage.getItem(DEVICE_KEY);
    if (!id) {
      id =
        typeof crypto !== 'undefined' && 'randomUUID' in crypto
          ? crypto.randomUUID()
          : `${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 12)}`;
      localStorage.setItem(DEVICE_KEY, id);
    }
    return id;
  } catch {
    return '';
  }
}

/** Remember the position the last sign-in carried, for the lifetime of the tab. */
export function rememberGeo(latitude: string, longitude: string): void {
  try {
    if (latitude && longitude) sessionStorage.setItem(GEO_KEY, `${latitude},${longitude}`);
  } catch {
    /* private mode - the header is simply not sent */
  }
}

/** Headers attached to every API call. */
export function clientHeaders(): Record<string, string> {
  const headers: Record<string, string> = {};
  const id = deviceId();
  if (id) headers['X-Device-Id'] = id;
  try {
    const geo = sessionStorage.getItem(GEO_KEY);
    if (geo) headers['X-Geo'] = geo;
  } catch {
    /* ignore */
  }
  return headers;
}
