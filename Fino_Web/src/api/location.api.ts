import { apiPost } from '@/lib/apiClient';

/** What a signed-in client sends every few minutes (UserLocation/Report). The user is the token's. */
export interface LocationReport {
  Latitude: string;
  Longitude: string;
  Accuracy?: number;
  Status: string;
  Source: 'Login' | 'Heartbeat' | 'Resume' | 'Manual';
  Channel: 'Android' | 'Web';
  Mock?: boolean;
  AppVersion?: string;
  DeviceID?: string;
  FixTime?: number;
  /** First report after the console opened (page load / app start): lets the server write a
   *  "Session resumed" login-history row, with this position, for a session reopened later. */
  SessionOpen?: boolean;
}

/** The server's answer: the policy the client enforces. */
export interface LocationPolicy {
  Required: boolean;
  IntervalSeconds: number;
  Recorded: boolean;
}

export function reportLocation(body: LocationReport) {
  return apiPost<LocationPolicy>('UserLocation/Report', body);
}

export type LocationState = 'live' | 'stale' | 'denied' | 'never';

export interface UserLocationRow {
  UserID: number;
  PersonName: string;
  FirmName: string;
  MobileNumber: string;
  UserTypeID: number;
  UserType: string;
  IsActive: boolean;
  Latitude: string;
  Longitude: string;
  AccuracyMeters: number | null;
  PositionAt: string | null;
  PositionSource: string;
  Channel: string;
  IsMock: boolean;
  LastStatus: string;
  LastSeen: string | null;
  MinutesAgo: number | null;
  AppVersion: string;
  DeviceID: string;
  IPAddress: string;
  State: LocationState;
}

export interface LatestLocations {
  TotalRecords: number;
  PageNumber: number;
  PageSize: number;
  StaleMinutes: number;
  Counts: { All: number; Live: number; Stale: number; Denied: number; Never: number; Mock: number };
  Data: UserLocationRow[];
}

export interface LatestQuery {
  Search?: string;
  UserTypeID?: number;
  Filter?: 'all' | LocationState | 'mock';
  StaleMinutes?: number;
  PageNumber?: number;
  PageSize?: number;
}

export async function latestLocations(q: LatestQuery): Promise<LatestLocations> {
  const res = await apiPost<LatestLocations>('UserLocation/Latest', q);
  if (!res.ok || !res.data) throw new Error(res.message || 'Could not load user locations.');
  return res.data;
}

export interface LocationTrailRow {
  At: string;
  Latitude: string;
  Longitude: string;
  AccuracyMeters: number | null;
  Source: string;
  Status: string;
  Channel: string;
  IsMock: boolean;
  AppVersion: string;
  DeviceID: string;
  IPAddress: string;
}

export async function locationHistory(userId: number, fromDate: string, toDate: string): Promise<LocationTrailRow[]> {
  const res = await apiPost<{ TotalRecords: number; Data: LocationTrailRow[] }>('UserLocation/History', {
    UserID: userId,
    FromDate: fromDate,
    ToDate: toDate,
    Take: 1000,
  });
  if (!res.ok || !res.data) throw new Error(res.message || 'Could not load the location trail.');
  return res.data.Data ?? [];
}
