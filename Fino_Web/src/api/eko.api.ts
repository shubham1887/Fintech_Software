import { apiPost } from '@/lib/apiClient';

/**
 * Eko pure DMT — the steps that happen at Eko BEFORE money moves. The transfer itself is still
 * the normal YesBankDMT/MoneyTransfer call (wallet debit, commission, settlement); it just
 * carries Eko's recipient id, the OTP and its otp_ref_id.
 *
 * The server passes Eko's reply through as it came, so screens branch on ResponseTypeId the way
 * Eko's docs say:
 *   Get sender   308 not found · 309 ready · 2134 eKYC pending · 2129 eKYC OTP pending
 *                (Levin: 2136 not found, Aadhaar validation pending)
 *   Onboard      2134 KYC pending · 300 re-check · 309 ready
 *   eKYC         2129 OTP sent (data.otp_ref_id + data.kyc_request_id)
 *   Validate     2132 done
 *   Recipients   22 none · 23 list
 *   Add          43 added (data.recipient_id) · status 342 already there
 *   Transfer OTP 2133 sent (data.otp_ref_id)
 */

/** One Eko reply as the server forwards it. `Data` is Eko's own `data` block. */
export interface EkoReply<D = Record<string, unknown>> {
  Success: boolean;
  Status: number | null;
  ResponseTypeId: number | null;
  Message: string;
  Data: D | null;
}

export interface EkoMode {
  active: boolean;
  levin: boolean;
}

export const EKO_TYPE = {
  SENDER_NOT_FOUND: 308,
  SENDER_READY: 309,
  EKYC_PENDING: 2134,
  EKYC_OTP_PENDING: 2129,
  LEVIN_NOT_FOUND: 2136,
  ONBOARD_RECHECK: 300,
  REGISTRATION_DONE: 2132,
  RECIPIENT_ADDED: 43,
  TRANSFER_OTP_SENT: 2133,
} as const;

/** Eko's per-transfer ceiling. */
export const EKO_MAX_PER_TRANSFER = 5000;

async function call<D>(endpoint: string, payload: unknown): Promise<EkoReply<D>> {
  const res = await apiPost<EkoReply<D>>(endpoint, payload);
  if (!res.ok || !res.data) {
    return { Success: false, Status: null, ResponseTypeId: null, Message: res.message || 'Eko call failed.', Data: null };
  }
  return res.data;
}

/** Is Eko the DMT rail a transfer would go to right now? Fails closed to "not Eko". */
export async function fetchEkoMode(): Promise<EkoMode> {
  const r = await call<EkoMode>('EkoDmt/Mode', {});
  return { active: !!r.Data?.active, levin: !!r.Data?.levin };
}

export interface EkoSenderData {
  otp_ref_id?: string;
  customer_profile?: { name?: string; next_allowed_limit?: string | number; kyc_state?: number };
  next_allowed_limit?: string | number;
  state?: string;
  state_desc?: string;
}

export const ekoGetSender = (mobile: string) => call<EkoSenderData>('EkoDmt/GetSender', { Mobile: mobile });

export interface EkoAddressInput {
  Line: string;
  City: string;
  State: string;
  Pincode: string;
  District?: string;
  Area?: string;
}

export const ekoOnboardSender = (p: { mobile: string; name: string; dob: string; address: EkoAddressInput }) =>
  call<EkoSenderData>('EkoDmt/OnboardSender', { Mobile: p.mobile, Name: p.name, Dob: p.dob, Address: p.address });

export interface EkoKycData {
  otp_ref_id?: string;
  kyc_request_id?: string;
}

/** Biometric eKYC. Fino: Aadhaar + PID. Levin: the otp_ref_id from the Aadhaar OTP step + PID. */
export const ekoSenderEkyc = (p: { mobile: string; aadhaar?: string; pidData: string; otpRefID?: string }) =>
  call<EkoKycData>('EkoDmt/SenderEkyc', {
    Mobile: p.mobile,
    Aadhaar: p.aadhaar ?? '',
    PidData: p.pidData,
    OtpRefID: p.otpRefID ?? '',
  });

export const ekoValidateEkycOtp = (p: { mobile: string; otp: string; otpRefID: string; kycRequestID: string }) =>
  call('EkoDmt/ValidateSenderEkycOtp', {
    Mobile: p.mobile,
    Otp: p.otp,
    OtpRefID: p.otpRefID,
    KycRequestID: p.kycRequestID,
  });

export const levinValidateAadhaar = (p: { mobile: string; aadhaar: string; otpRefID: string }) =>
  call<EkoKycData>('EkoDmt/LevinValidateAadhaar', { Mobile: p.mobile, Aadhaar: p.aadhaar, OtpRefID: p.otpRefID });

export const levinVerifyAadhaarOtp = (p: { mobile: string; otp: string; otpRefID: string }) =>
  call<EkoKycData>('EkoDmt/LevinVerifyAadhaarOtp', { Mobile: p.mobile, Otp: p.otp, OtpRefID: p.otpRefID, IntentID: '20' });

export interface EkoRecipient {
  recipient_id: number | string;
  recipient_name?: string;
  account?: string;
  ifsc?: string;
}

export const ekoGetRecipients = (mobile: string) =>
  call<{ recipient_list?: EkoRecipient[] }>('EkoDmt/GetRecipients', { Mobile: mobile });

export const ekoAddRecipient = (p: { mobile: string; name: string; recipientMobile: string; ifsc: string; account: string }) =>
  call<{ recipient_id?: number | string }>('EkoDmt/AddRecipient', {
    Mobile: p.mobile,
    RecipientName: p.name,
    RecipientMobile: p.recipientMobile,
    Ifsc: p.ifsc,
    Account: p.account,
  });

export const ekoSendTransferOtp = (p: { mobile: string; recipientID: string; amount: number }) =>
  call<{ otp_ref_id?: string }>('EkoDmt/SendTransferOtp', {
    Mobile: p.mobile,
    RecipientID: Number(p.recipientID),
    Amount: p.amount,
  });

/** Sender stage at Eko, read from a Get Sender reply. */
export type EkoSenderStage = 'ready' | 'onboard' | 'ekyc' | 'ekyc-otp' | 'levin-aadhaar' | 'error';

export function ekoSenderStage(r: EkoReply<EkoSenderData>, levin: boolean): EkoSenderStage {
  switch (r.ResponseTypeId) {
    case EKO_TYPE.SENDER_READY:
      return 'ready';
    case EKO_TYPE.SENDER_NOT_FOUND:
      return 'onboard';
    case EKO_TYPE.EKYC_PENDING:
      return 'ekyc';
    case EKO_TYPE.EKYC_OTP_PENDING:
      // An OTP from an earlier attempt; without its ids we start the eKYC again.
      return 'ekyc';
    case EKO_TYPE.LEVIN_NOT_FOUND:
      return 'levin-aadhaar';
  }
  if (levin && r.Status === 0 && r.Data?.otp_ref_id) return 'levin-aadhaar';
  return 'error';
}

/**
 * Eko's recipient id for a beneficiary we already hold: reuse the one Eko has for the same
 * account + IFSC, else register it at Eko with the same details. The retailer adds the
 * beneficiary once, in our own form; Eko's copy is made here on the first transfer.
 */
export async function ekoEnsureRecipient(p: {
  senderMobile: string;
  name: string;
  account: string;
  ifsc: string;
}): Promise<string> {
  const list = await ekoGetRecipients(p.senderMobile);
  const found = matchRecipient(list.Data?.recipient_list, p.account, p.ifsc);
  if (found) return found;

  const added = await ekoAddRecipient({
    mobile: p.senderMobile,
    name: p.name,
    recipientMobile: p.senderMobile,
    ifsc: p.ifsc,
    account: p.account,
  });
  if (added.Status === 0 && added.Data?.recipient_id) return String(added.Data.recipient_id);

  // "Recipient already registered" (342) — the list call above missed it; read it once more.
  const again = matchRecipient((await ekoGetRecipients(p.senderMobile)).Data?.recipient_list, p.account, p.ifsc);
  if (again) return again;
  throw new Error(added.Message || 'Eko could not register this beneficiary.');
}

/** The Eko recipient matching a beneficiary's account + IFSC, if Eko already has it. */
export function matchRecipient(list: EkoRecipient[] | undefined, account: string, ifsc: string): string | null {
  const acc = account.trim();
  const code = ifsc.trim().toUpperCase();
  const hit = (list ?? []).find(
    (r) => String(r.account ?? '').trim() === acc && String(r.ifsc ?? '').trim().toUpperCase() === code,
  );
  return hit ? String(hit.recipient_id) : null;
}
