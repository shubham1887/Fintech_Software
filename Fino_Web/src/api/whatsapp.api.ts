import { apiPost } from '@/lib/apiClient';
import { getField } from '@/lib/row';

/**
 * The admin WhatsApp inbox. Server side: `Fino_API/Controllers/WhatsAppController.cs`, fed by
 * the linked-device bridge in `Fino_WhatsAppBridge/`. Admin and support only.
 */

export type WaState =
  | 'disabled' | 'setup_problem' | 'engine_starting' | 'stopped' | 'starting' | 'qr'
  | 'connecting' | 'open' | 'reconnecting' | 'logged_out' | 'error';

export interface WaSummary {
  state: WaState;
  connected: boolean;
  phone: string;
  unreadMessages: number;
  unreadChats: number;
  lastIncomingAt: string;
  lastError: string;
  /** Changes whenever the inbox changes; 0 from a server too old to long-poll. */
  version: number;
}

export interface WaStatus {
  state: WaState;
  connected: boolean;
  canConnect: boolean;
  phone: string;
  name: string;
  qr: string;
  lastError: string;
  connectedSince: string;
  lastDisconnectAt: string;
  hasSession: boolean;
  pending: number;
  engineVersion: string;
}

export interface WaChat {
  id: number;
  jid: string;
  phone: string;
  name: string;
  unread: number;
  lastText: string;
  lastAt: string;
  lastFromMe: boolean;
  lastStatus: string;
  archived: boolean;
  pinned: boolean;
  isGroup: boolean;
  linkedUserId: number | null;
  linkedUserName: string;
  linkedFirmName: string;
  linkedUserType: string;
}

export interface WaChatPage {
  items: WaChat[];
  total: number;
  unreadChats: number;
  archivedCount: number;
}

export type WaMessageType = 'text' | 'image' | 'video' | 'audio' | 'document' | 'sticker' | 'location' | 'contact' | 'call' | 'other';

export interface WaMessage {
  id: number;
  waId: string;
  fromMe: boolean;
  type: WaMessageType;
  body: string;
  hasMedia: boolean;
  mime: string;
  fileName: string;
  size: number;
  quotedWaId: string;
  quotedText: string;
  quotedFromMe: boolean;
  /** Group chats: who wrote the quoted message. */
  quotedSender: string;
  status: string;
  sentBy: string;
  /** Group chats: who wrote this incoming message. */
  senderName: string;
  senderPhone: string;
  /** senderName is the admin's own name for them; false = what they call themselves ("~ name"). */
  senderSaved: boolean;
  historical: boolean;
  revoked: boolean;
  edited: boolean;
  /** Outgoing: 'panel' (typed in the inbox), 'system' (an automatic notification), '' (the phone). */
  source: string;
  at: string;
}

export interface WaMessagePage {
  chat: WaChat;
  items: WaMessage[];
  hasMore: boolean;
}

type Row = Record<string, unknown>;
const s = (r: Row, k: string) => String(getField(r, k) ?? '');
const n = (r: Row, k: string) => Number(getField(r, k) ?? 0);
const b = (r: Row, k: string) => Boolean(getField(r, k));

/** The same words on every surface for "what is the link doing". */
export function describeState(state: WaState): { label: string; tone: 'ok' | 'warn' | 'bad' | 'idle' } {
  switch (state) {
    case 'open': return { label: 'Connected', tone: 'ok' };
    case 'qr': return { label: 'Waiting for QR scan', tone: 'warn' };
    case 'starting':
    case 'connecting':
    case 'engine_starting': return { label: 'Connecting…', tone: 'warn' };
    case 'reconnecting': return { label: 'Reconnecting…', tone: 'warn' };
    case 'stopped':
    case 'logged_out': return { label: 'Not linked', tone: 'idle' };
    case 'disabled': return { label: 'Switched off', tone: 'idle' };
    default: return { label: 'Problem', tone: 'bad' };
  }
}

function toChat(r: Row): WaChat {
  const linked = getField(r, 'LinkedUserID');
  return {
    id: n(r, 'WhatsAppChatID'),
    jid: s(r, 'Jid'),
    phone: s(r, 'Phone'),
    name: s(r, 'Name'),
    unread: n(r, 'UnreadCount'),
    lastText: s(r, 'LastMessageText'),
    lastAt: s(r, 'LastMessageAt'),
    lastFromMe: b(r, 'LastFromMe'),
    lastStatus: s(r, 'LastStatus'),
    archived: b(r, 'IsArchived'),
    pinned: b(r, 'IsPinned'),
    isGroup: b(r, 'IsGroup') || /@g.us$/i.test(s(r, 'Jid')),
    linkedUserId: linked == null ? null : Number(linked),
    linkedUserName: s(r, 'LinkedUserName'),
    linkedFirmName: s(r, 'LinkedFirmName'),
    linkedUserType: s(r, 'LinkedUserType'),
  };
}

function toMessage(r: Row): WaMessage {
  return {
    id: n(r, 'WhatsAppMessageID'),
    waId: s(r, 'WaMessageID'),
    fromMe: b(r, 'FromMe'),
    type: (s(r, 'MessageType') || 'text') as WaMessageType,
    body: s(r, 'Body'),
    hasMedia: b(r, 'HasMedia'),
    mime: s(r, 'MediaMime'),
    fileName: s(r, 'MediaFileName'),
    size: n(r, 'MediaSize'),
    quotedWaId: s(r, 'QuotedWaMessageID'),
    quotedText: s(r, 'QuotedText'),
    quotedFromMe: b(r, 'QuotedFromMe'),
    quotedSender: s(r, 'QuotedSenderName'),
    status: s(r, 'Status'),
    sentBy: s(r, 'SentByName'),
    senderName: s(r, 'SenderName'),
    senderPhone: s(r, 'SenderPhone'),
    senderSaved: b(r, 'SenderIsSaved'),
    historical: b(r, 'IsHistorical'),
    revoked: b(r, 'IsRevoked'),
    edited: b(r, 'IsEdited'),
    source: s(r, 'Source'),
    at: s(r, 'At'),
  };
}

function toStatus(r: Row): WaStatus {
  return {
    state: (s(r, 'State') || 'error') as WaState,
    connected: b(r, 'Connected'),
    canConnect: b(r, 'CanConnect'),
    phone: s(r, 'Phone'),
    name: s(r, 'Name'),
    qr: s(r, 'Qr'),
    lastError: s(r, 'LastError'),
    connectedSince: s(r, 'ConnectedSince'),
    lastDisconnectAt: s(r, 'LastDisconnectAt'),
    hasSession: b(r, 'HasSession'),
    pending: n(r, 'Pending'),
    engineVersion: s(r, 'EngineVersion'),
  };
}

/** A failed call is thrown with the server's own words, so screens can show them as-is. */
async function call<T>(endpoint: string, payload: unknown, map: (r: Row) => T): Promise<T> {
  const res = await apiPost<Row>(endpoint, payload);
  if (!res.ok || !res.data || typeof res.data !== 'object') throw new Error(res.message || 'WhatsApp request failed.');
  return map(res.data);
}

/**
 * The badge's read. With `waitVersion` (the previous answer's version) the server holds the call
 * until something changes or ~25 s pass - see useWaLongPoll.
 */
export const getWaSummary = (waitVersion = -1) =>
  call('WhatsApp/Summary', { WaitVersion: waitVersion }, (r): WaSummary => ({
    state: (s(r, 'State') || 'error') as WaState,
    connected: b(r, 'Connected'),
    phone: s(r, 'Phone'),
    unreadMessages: n(r, 'UnreadMessages'),
    unreadChats: n(r, 'UnreadChats'),
    lastIncomingAt: s(r, 'LastIncomingAt'),
    lastError: s(r, 'LastError'),
    version: n(r, 'Version'),
  }));

export const getWaStatus = (fresh = false) => call('WhatsApp/Status', { Fresh: fresh }, toStatus);
export const connectWa = () => call('WhatsApp/Connect', {}, toStatus);
export const logoutWa = () => call('WhatsApp/Logout', {}, toStatus);

/** A call that only answers with words ("Saved.", "Sync started ..."). Throws the server's words on failure. */
async function act(endpoint: string, payload: unknown, fallback: string): Promise<string> {
  const res = await apiPost(endpoint, payload);
  if (!res.ok) throw new Error(res.message || fallback);
  return res.message || '';
}

/** Every group and the phone's contact names, read again from WhatsApp. */
export const syncWa = () => act('WhatsApp/Sync', {}, 'Could not sync WhatsApp.');

/** Ask the phone for messages older than the oldest one in the panel. They arrive a few seconds later. */
export const fetchOlderWa = (chatId: number) => act('WhatsApp/FetchOlder', { WhatsAppChatID: chatId }, 'Could not ask the phone for older messages.');

export interface WaContact {
  jid: string;
  phone: string;
  name: string;
  saved: boolean;
  /** 'contact' = saved on the phone, 'user' = a user of this system. */
  source: 'contact' | 'user' | string;
  firmName: string;
  userType: string;
  userId: number | null;
  /** The chat already open with them. */
  chatId: number | null;
}

export const getWaContacts = (search: string) =>
  call('WhatsApp/Contacts', { Search: search }, (r): WaContact[] => {
    const items = getField(r, 'Items');
    return Array.isArray(items)
      ? (items as Row[]).map((c) => {
        const chat = getField(c, 'WhatsAppChatID');
        const user = getField(c, 'UserID');
        return {
          jid: s(c, 'Jid'),
          phone: s(c, 'Phone'),
          name: s(c, 'Name'),
          saved: b(c, 'IsSaved'),
          source: s(c, 'Source'),
          firmName: s(c, 'FirmName'),
          userType: s(c, 'UserType'),
          userId: user == null ? null : Number(user),
          chatId: chat == null ? null : Number(chat),
        };
      })
      : [];
  });

export interface WaSettings {
  /** Where automatic messages (OTP, receipts, alerts) go from. */
  sendVia: 'gateway' | 'linked';
  fallbackToGateway: boolean;
  gapSeconds: number;
  hasGateway: boolean;
  linkedConnected: boolean;
  linkedPhone: string;
}

function toSettings(r: Row): WaSettings {
  return {
    sendVia: s(r, 'SendVia') === 'linked' ? 'linked' : 'gateway',
    fallbackToGateway: b(r, 'FallbackToGateway'),
    gapSeconds: n(r, 'GapSeconds'),
    hasGateway: b(r, 'HasGateway'),
    linkedConnected: b(r, 'LinkedConnected'),
    linkedPhone: s(r, 'LinkedPhone'),
  };
}

export const getWaSettings = () => call('WhatsApp/Settings', {}, toSettings);

export const saveWaSettings = (v: Pick<WaSettings, 'sendVia' | 'fallbackToGateway' | 'gapSeconds'>) =>
  call('WhatsApp/SaveSettings', { SendVia: v.sendVia, FallbackToGateway: v.fallbackToGateway, GapSeconds: v.gapSeconds }, toSettings);

/** Send a test exactly the way an automatic message would go. */
export const sendWaTest = (phone: string, text = '') => act('WhatsApp/SendTest', { Phone: phone, Text: text }, 'The test message was not sent.');

export const getWaChats = (opts: { search?: string; filter?: 'all' | 'unread' | 'archived'; pageSize?: number } = {}) =>
  call('WhatsApp/Chats', {
    Search: opts.search ?? '',
    Filter: opts.filter ?? 'all',
    PageNumber: 1,
    PageSize: Math.min(1000, opts.pageSize ?? 60),
  }, (r): WaChatPage => {
    const items = getField(r, 'Items');
    return {
      items: Array.isArray(items) ? (items as Row[]).map(toChat) : [],
      total: n(r, 'TotalCount'),
      unreadChats: n(r, 'UnreadChats'),
      archivedCount: n(r, 'ArchivedCount'),
    };
  });

export const getWaMessages = (chatId: number, opts: { beforeId?: number; afterId?: number; pageSize?: number } = {}) =>
  call('WhatsApp/Messages', {
    WhatsAppChatID: chatId,
    BeforeID: opts.beforeId ?? 0,
    AfterID: opts.afterId ?? 0,
    PageSize: opts.pageSize ?? 50,
  }, (r): WaMessagePage => {
    const items = getField(r, 'Items');
    const chat = getField(r, 'Chat');
    return {
      chat: toChat((chat ?? {}) as Row),
      items: Array.isArray(items) ? (items as Row[]).map(toMessage) : [],
      hasMore: b(r, 'HasMore'),
    };
  });

export interface WaGroupMember {
  jid: string;
  phone: string;
  /** Best name known; empty when only the number is known. */
  name: string;
  /** name is the admin's own name for them. */
  saved: boolean;
  admin: boolean;
  me: boolean;
  /** The chat already open with this member in the panel. */
  chatId: number | null;
  /** The system user with this mobile number. */
  linkedUserId: number | null;
  linkedUserName: string;
  linkedFirmName: string;
  linkedUserType: string;
}

export interface WaGroupInfo {
  subject: string;
  description: string;
  createdAt: string;
  /** Only admins may send messages in the group. */
  adminsOnly: boolean;
  /** Ordered as WhatsApp lists them (saved names, then numbers, yourself last). */
  members: WaGroupMember[];
}

const numOrNull = (r: Row, k: string) => {
  const v = getField(r, k);
  return v == null ? null : Number(v);
};

/** A group's details and members, read live from WhatsApp. */
export const getWaGroupMembers = (chatId: number) =>
  call('WhatsApp/GroupMembers', { WhatsAppChatID: chatId }, (r): WaGroupInfo => {
    const items = getField(r, 'Members');
    return {
      subject: s(r, 'Subject'),
      description: s(r, 'Description'),
      createdAt: s(r, 'CreatedAt'),
      adminsOnly: b(r, 'AdminsOnly'),
      members: Array.isArray(items)
        ? (items as Row[]).map((m) => ({
          jid: s(m, 'Jid'),
          phone: s(m, 'Phone'),
          name: s(m, 'Name'),
          saved: b(m, 'IsSaved'),
          admin: b(m, 'IsAdmin'),
          me: b(m, 'IsMe'),
          chatId: numOrNull(m, 'WhatsAppChatID'),
          linkedUserId: numOrNull(m, 'LinkedUserID'),
          linkedUserName: s(m, 'LinkedUserName'),
          linkedFirmName: s(m, 'LinkedFirmName'),
          linkedUserType: s(m, 'LinkedUserType'),
        }))
        : [],
    };
  });

export const sendWaText = (chatId: number, text: string, quotedWaId = '') =>
  call('WhatsApp/Send', { WhatsAppChatID: chatId, Text: text, QuotedWaMessageID: quotedWaId }, toMessage);

/** Largest attachment the server accepts. Mirrors WhatsAppBridgeHost.MaxMediaBytes. */
export const WA_MAX_FILE_BYTES = 10 * 1024 * 1024;

export async function sendWaFile(chatId: number, file: File, caption = ''): Promise<WaMessage> {
  if (file.size > WA_MAX_FILE_BYTES) throw new Error('Files up to 10 MB can be sent from the panel.');
  const base64 = await new Promise<string>((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result).replace(/^data:[^,]*,/, ''));
    reader.onerror = () => reject(new Error('Could not read that file.'));
    reader.readAsDataURL(file);
  });
  return call('WhatsApp/SendMedia', {
    WhatsAppChatID: chatId,
    FileBase64: base64,
    Mime: file.type || 'application/octet-stream',
    FileName: file.name,
    Caption: caption,
  }, toMessage);
}

export const startWaChat = (phone: string) => call('WhatsApp/StartChat', { Phone: phone }, toChat);

export async function markWaRead(chatId: number): Promise<void> {
  await apiPost('WhatsApp/MarkRead', { WhatsAppChatID: chatId });
}

export async function updateWaChat(chatId: number, patch: { archived?: boolean; pinned?: boolean; name?: string }) {
  const res = await apiPost('WhatsApp/UpdateChat', {
    WhatsAppChatID: chatId,
    IsArchived: patch.archived ?? null,
    IsPinned: patch.pinned ?? null,
    Name: patch.name ?? null,
  });
  if (!res.ok) throw new Error(res.message || 'Could not update the chat.');
}

/** An attachment as a blob URL. The bytes come through the encrypted API, never a public link. */
export async function getWaMediaUrl(messageId: number): Promise<{ url: string; mime: string; fileName: string }> {
  return call('WhatsApp/Media', { WhatsAppMessageID: messageId }, (r) => {
    const mime = s(r, 'Mime') || 'application/octet-stream';
    const bin = atob(s(r, 'Base64'));
    const bytes = new Uint8Array(bin.length);
    for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
    return { url: URL.createObjectURL(new Blob([bytes], { type: mime })), mime, fileName: s(r, 'FileName') };
  });
}
