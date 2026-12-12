import { apiPost } from '@/lib/apiClient';
import type { LoginResult } from '@/types/auth';
import { deviceId, rememberGeo } from '@/lib/device';
import { getPosition, locationChannel, type LocationStatus } from '@/lib/location';

export interface LoginCredentials {
  mobileNumber: string;
  password: string;
}

/**
 * Where this sign-in is happening. Bounded: someone who ignores the permission prompt gets a
 * refusal the login screen explains, never an endless spinner.
 */
async function currentPosition(): Promise<{ Latitude: string; Longitude: string }> {
  // Inside the Android app this asks the phone (which also raises the permission prompt and
  // knows "location switched off" from "refused"); in a browser it is navigator.geolocation.
  // A fix up to ten minutes old is fine for a sign-in. Long enough for the permission prompt to
  // be answered: three seconds was shorter than the time it takes to read it.
  const p = await getPosition({ timeoutMs: 11_000 });
  lastLocation = p.status;
  if (p.status === 'ok') {
    rememberGeo(p.latitude, p.longitude);
    return { Latitude: p.latitude, Longitude: p.longitude };
  }
  return { Latitude: '', Longitude: '' };
}

/**
 * How the last attempt to read the position ended. The server refuses a sign-in that carries no
 * location (Security:Login:RequireLocation, on by default); when it does, the login screen uses
 * this to tell the person WHY none was sent and how to fix it, rather than leaving them with a
 * refusal they cannot act on.
 */
export type { LocationStatus };
let lastLocation: LocationStatus = 'unknown';
export function lastLocationStatus(): LocationStatus {
  return lastLocation;
}

/** Ask for the position now - from a button press, which is what makes the browser show its prompt. */
export async function requestLocation(): Promise<LocationStatus> {
  await currentPosition();
  return lastLocation;
}

/** POST api/Auth/login — anonymous; returns encrypted { user, tokens }. */
export async function login(creds: LoginCredentials) {
  return apiPost<LoginResult>(
    'Auth/login',
    {
      MobileNumber: creds.mobileNumber,
      Password: creds.password,
      DeviceType: locationChannel(),
      IPAddress: '',
      DeviceID: deviceId(),
      ...(await currentPosition()),
    },
    { auth: false },
  );
}

/**
 * POST api/Auth/login-2fa — anonymous; the second step of a two-step sign-in.
 *
 * The password goes up again alongside the code because the server keeps no half-built session
 * between the two calls: there is nothing pending to steal and nothing to expire.
 */
export async function loginTwoFactor(input: LoginCredentials & { code: string }) {
  return apiPost<LoginResult>(
    'Auth/login-2fa',
    {
      MobileNumber: input.mobileNumber,
      Password: input.password,
      Code: input.code,
      DeviceType: locationChannel(),
      IPAddress: '',
      DeviceID: deviceId(),
      ...(await currentPosition()),
    },
    { auth: false },
  );
}

/**
 * POST api/Auth/switch-profile — continue as the other role this number holds.
 *
 * Authenticated: the person is already signed in as their primary account. The server checks
 * the target really is one of their own linked logins and issues a fresh token pair for it.
 */
export function switchProfile(userId: number) {
  return apiPost<LoginResult>('Auth/SwitchProfile', { UserID: userId });
}

/** POST api/Auth/logout — revokes refresh tokens server-side. */
export function logout() {
  return apiPost('Auth/logout', {});
}
