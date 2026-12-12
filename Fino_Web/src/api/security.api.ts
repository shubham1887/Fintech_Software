import { apiPost } from '@/lib/apiClient';

/** Voluntary password change — reuses the backend's old→new change endpoint. */
export function changePassword(input: { OldPassword: string; NewPassword: string; ConfirmPassword: string }) {
  return apiPost('Credential/InitialChangePassword', input);
}

export interface MpinStatus {
  Required: boolean;
  IsSet: boolean;
  GlobalEnabled: boolean;
  UserEnabled: boolean;
}

/** Whether the signed-in user must use an MPIN, and whether they have set one yet. */
export async function getMpinStatus(): Promise<MpinStatus> {
  const res = await apiPost<MpinStatus>('Credential/MpinStatus', {});
  return res.data ?? { Required: false, IsSet: false, GlobalEnabled: false, UserEnabled: false };
}

/**
 * Set or change the MPIN. `OldMpin` is required by the server only when one already exists.
 * `Enable: true` also turns the user's own MPIN switch on; it defaults to false so changing the
 * PIN never silently opts a user in (that is what made MPIN appear "on" for users who never chose it).
 */
export function setMpin(input: { OldMpin?: string; NewMpin: string; ConfirmMpin: string; Enable?: boolean }) {
  return apiPost('Credential/SetMpin', { Enable: false, OldMpin: '', ...input });
}

/** The user's own "Use MPIN" switch (only when the admin has not made it mandatory). Needs the current MPIN. */
export function setMpinEnabled(enable: boolean, mpin: string) {
  return apiPost('Credential/SetMpinEnabled', { Enable: enable, Mpin: mpin });
}

/** Verify the MPIN (app open / a transaction). */
export function verifyMpin(mpin: string) {
  return apiPost('Credential/VerifyMpin', { Mpin: mpin });
}
