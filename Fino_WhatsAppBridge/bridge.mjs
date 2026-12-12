/**
 * Fino WhatsApp bridge.
 *
 * Keeps ONE WhatsApp account linked as a companion device (exactly like WhatsApp Web: the admin
 * scans a QR code once from the panel) and stays connected around the clock. It talks to nobody
 * but the Fino API, over 127.0.0.1, and every call must carry the shared key.
 *
 * The API owns this process: Services/WhatsApp/WhatsAppBridgeSupervisor.cs starts it, restarts it
 * when it dies, and pulls its events. Nothing here needs to be installed or configured by hand.
 *
 * Direction of traffic is deliberately one-way (API -> bridge):
 *   - incoming messages, delivery ticks, names ... are written to an on-disk journal
 *     (data/events.jsonl) and the API collects them with GET /events, then POST /ack.
 *   - so a message that arrives while the API is down or recycling is not lost; it waits in the
 *     journal until the API is back. The bridge never needs to know the API's address.
 *
 * Environment (all set by the supervisor):
 *   WA_PORT          listen port on 127.0.0.1             (default 5390)
 *   WA_KEY           shared secret; else data/bridge.key  (required one way or the other)
 *   WA_DATA          data folder: auth session, media, journal, log
 *   WA_PARENT_PID    exit when this process is gone, so an API stop/upgrade frees node.exe
 *   WA_HISTORY_DAYS  how far back to import messages on first link (default 14). Every chat and
 *                    group is listed whatever its age; only the messages are cut off.
 *   WA_MEDIA_MAX_MB  largest attachment to download/accept (default 16)
 *   WA_DEVICE_NAME   label shown on the phone under "Linked devices"
 */
import http from 'node:http';
import fs from 'node:fs';
import fsp from 'node:fs/promises';
import path from 'node:path';
import crypto from 'node:crypto';
import { fileURLToPath } from 'node:url';
import pino from 'pino';
import makeWASocket, {
  ALL_WA_PATCH_NAMES,
  Browsers,
  BufferJSON,
  DisconnectReason,
  downloadMediaMessage,
  fetchLatestBaileysVersion,
  fetchLatestWaWebVersion,
  getContentType,
  isJidBroadcast,
  isJidGroup,
  isJidNewsletter,
  isLidUser,
  isPnUser,
  jidNormalizedUser,
  normalizeMessageContent,
  useMultiFileAuthState,
} from '@whiskeysockets/baileys';

const BRIDGE_VERSION = '1.4.0';
const HERE = path.dirname(fileURLToPath(import.meta.url));

// ------------------------------------------------------------------------------ config

const PORT = Number(process.env.WA_PORT || 5390);
const DATA = path.resolve(process.env.WA_DATA || path.join(HERE, 'data'));
const AUTH_DIR = path.join(DATA, 'auth');
const MEDIA_DIR = path.join(DATA, 'media');
// What is needed to download an attachment later (its keys and URL), kept for every attachment
// that was not downloaded when it arrived - older history, or a download that failed - so the
// panel can still fetch it when somebody opens it.
const MEDIA_REF_DIR = path.join(DATA, 'mediaref');
const JOURNAL = path.join(DATA, 'events.jsonl');
const LOG_FILE = path.join(DATA, 'bridge.log');
const HISTORY_DAYS = clampInt(process.env.WA_HISTORY_DAYS, 14, 0, 365);
const MEDIA_MAX = clampInt(process.env.WA_MEDIA_MAX_MB, 16, 1, 100) * 1024 * 1024;
const DEVICE_NAME = (process.env.WA_DEVICE_NAME || 'Desktop').slice(0, 40);
const PARENT_PID = Number(process.env.WA_PARENT_PID || 0);
const JOURNAL_CAP = 20000;

fs.mkdirSync(AUTH_DIR, { recursive: true });
fs.mkdirSync(MEDIA_DIR, { recursive: true });
fs.mkdirSync(MEDIA_REF_DIR, { recursive: true });

const KEY = (() => {
  if (process.env.WA_KEY) return process.env.WA_KEY.trim();
  const keyFile = path.join(DATA, 'bridge.key');
  if (fs.existsSync(keyFile)) return fs.readFileSync(keyFile, 'utf8').trim();
  const k = crypto.randomBytes(32).toString('hex');
  fs.writeFileSync(keyFile, k);
  return k;
})();

// A log that cannot grow without bound on a server nobody watches.
try {
  if (fs.existsSync(LOG_FILE) && fs.statSync(LOG_FILE).size > 5 * 1024 * 1024) {
    fs.renameSync(LOG_FILE, LOG_FILE + '.old');
  }
} catch { /* a log rotation failure must never stop WhatsApp */ }

const logger = pino({ level: process.env.WA_LOG_LEVEL || 'warn' }, pino.destination({ dest: LOG_FILE, sync: false }));
const log = (msg, extra) => logger.warn(extra ?? {}, msg);

function clampInt(v, dflt, min, max) {
  const n = Number.parseInt(v ?? '', 10);
  if (!Number.isFinite(n)) return dflt;
  return Math.min(max, Math.max(min, n));
}

// ------------------------------------------------------------------------------ journal

/** Unacknowledged events, oldest first. Mirrors data/events.jsonl. */
let journal = [];
let lastSeq = 0;

function loadJournal() {
  try {
    if (!fs.existsSync(JOURNAL)) return;
    const lines = fs.readFileSync(JOURNAL, 'utf8').split('\n').filter(Boolean);
    for (const line of lines) {
      try {
        const e = JSON.parse(line);
        journal.push(e);
        if (e.seq > lastSeq) lastSeq = e.seq;
      } catch { /* a torn last line after a crash - skip it */ }
    }
  } catch (err) {
    log('journal load failed', { err: String(err) });
  }
}

/** Monotonic across restarts: never below the clock, never below the last one handed out. */
function nextSeq() {
  lastSeq = Math.max(lastSeq + 1, Date.now() * 1000);
  return lastSeq;
}

function emit(type, data) {
  const e = { seq: nextSeq(), type, at: new Date().toISOString(), data };
  journal.push(e);
  if (journal.length > JOURNAL_CAP) {
    // The API has not collected for a long time. Shed history imports first; live traffic last.
    const drop = journal.length - JOURNAL_CAP;
    const histIdx = journal.findIndex((x) => x.data?.historical);
    journal.splice(histIdx >= 0 ? histIdx : 0, drop);
    rewriteJournal();
    return;
  }
  try {
    fs.appendFileSync(JOURNAL, JSON.stringify(e) + '\n');
  } catch (err) {
    log('journal append failed', { err: String(err) });
  }
}

function rewriteJournal() {
  try {
    const tmp = JOURNAL + '.tmp';
    fs.writeFileSync(tmp, journal.map((e) => JSON.stringify(e)).join('\n') + (journal.length ? '\n' : ''));
    fs.renameSync(tmp, JOURNAL);
  } catch (err) {
    log('journal rewrite failed', { err: String(err) });
  }
}

// ------------------------------------------------------------------------------ state

const status = {
  state: 'stopped', // stopped | starting | qr | connecting | open | reconnecting | logged_out | error
  qr: '',
  qrAt: null,
  me: null, // { jid, name, phone }
  connectedSince: null,
  lastError: '',
  lastDisconnectAt: null,
  startedAt: new Date().toISOString(),
  waVersion: '',
};

let sock = null;
let starting = false;
let reconnectTimer = null;
let reconnectAttempt = 0;
let qrCount = 0;
/** Recently sent messages, so WhatsApp's "please resend" requests can be honoured. */
const sentCache = new Map();
/** True while "Sync now" replays the phone's app state. */
let resyncing = false;
/** Group subjects already handed to the API, so a busy group is not looked up per message. */
const groupNames = new Map();

function setState(state, extra = {}) {
  Object.assign(status, { state }, extra);
  if (state !== 'qr') {
    status.qr = '';
    status.qrAt = null;
  }
}

function hasSession() {
  try {
    const creds = JSON.parse(fs.readFileSync(path.join(AUTH_DIR, 'creds.json'), 'utf8'));
    return Boolean(creds?.me?.id);
  } catch {
    return false;
  }
}

async function wipeSession() {
  for (const dir of [AUTH_DIR, MEDIA_REF_DIR]) {
    try {
      await fsp.rm(dir, { recursive: true, force: true });
    } catch { /* ignore */ }
    fs.mkdirSync(dir, { recursive: true });
  }
}

// WhatsApp refuses a client that reports an outdated web version (close code 405), so the version
// is read from WhatsApp Web itself. Baileys' own version file on GitHub is only a second source:
// it has moved before (404), and then the bridge silently fell back to the version the package
// shipped with and could not connect at all. Re-read every few hours, and at once after a 405.
const VERSION_TTL_MS = 6 * 60 * 60 * 1000;
let cachedVersion = null;
let cachedVersionAt = 0;
async function waVersion() {
  if (cachedVersion && Date.now() - cachedVersionAt < VERSION_TTL_MS) return cachedVersion;
  const sources = [
    ['web.whatsapp.com', fetchLatestWaWebVersion],
    ['baileys github', fetchLatestBaileysVersion],
  ];
  for (const [source, fetchVersion] of sources) {
    try {
      const v = await fetchVersion({ signal: AbortSignal.timeout(8000) });
      // On failure Baileys returns its bundled version with isLatest false - not an answer.
      if (v?.isLatest && Array.isArray(v.version)) {
        cachedVersion = v.version;
        cachedVersionAt = Date.now();
        log('wa version', { source, version: v.version.join('.') });
        return cachedVersion;
      }
      log('wa version lookup failed', { source, err: String(v?.error?.message || v?.error || 'no version') });
    } catch (err) {
      log('wa version lookup failed', { source, err: String(err) });
    }
  }
  // Both sources down: keep the last good version; with none, Baileys uses its bundled one.
  return cachedVersion;
}

// ------------------------------------------------------------------------------ socket

async function startSocket() {
  if (starting) return;
  starting = true;
  clearTimeout(reconnectTimer);
  try {
    if (sock) {
      try { sock.end(undefined); } catch { /* ignore */ }
      sock = null;
    }
    setState(reconnectAttempt > 0 ? 'reconnecting' : 'starting');
    qrCount = 0;

    const { state: auth, saveCreds } = await useMultiFileAuthState(AUTH_DIR);
    const version = await waVersion();
    if (version) status.waVersion = version.join('.');

    const s = makeWASocket({
      auth,
      ...(version ? { version } : {}),
      logger,
      browser: Browsers.windows(DEVICE_NAME),
      // Online-on-connect would silence the phone's own notifications for as long as the bridge
      // is up - i.e. forever. The admin still wants their phone to ring.
      markOnlineOnConnect: false,
      // Must stay false. With true (and a "Desktop" browser name) Baileys logs in as a Windows
      // desktop app instead of the web browser the number was linked as, and WhatsApp closes
      // every connection at once (428 "Connection Terminated") - seen on 9 Dec 2026. Every chat
      // and group still reaches the panel: the link-time history lists all chats, and the group
      // list is read on each connect and by "Sync now".
      syncFullHistory: false,
      generateHighQualityLinkPreview: false,
      emitOwnEvents: true,
      connectTimeoutMs: 30_000,
      keepAliveIntervalMs: 25_000,
      getMessage: async (key) => sentCache.get(key.id)?.message ?? undefined,
    });
    sock = s;

    s.ev.on('creds.update', saveCreds);

    s.ev.on('connection.update', (u) => {
      if (sock !== s) return;
      if (u.qr) {
        qrCount += 1;
        setState('qr', { qr: u.qr, qrAt: new Date().toISOString(), lastError: '' });
      }
      if (u.connection === 'connecting' && status.state !== 'qr') setState('connecting');
      if (u.connection === 'open') {
        reconnectAttempt = 0;
        const me = s.user || {};
        const jid = jidNormalizedUser(me.id || '');
        status.me = { jid, name: me.name || me.notify || '', phone: jid.split('@')[0] };
        setState('open', { connectedSince: new Date().toISOString(), lastError: '' });
        emit('connection', { state: 'open', me: status.me });
        log('connected', { me: status.me.phone });
        // Every group this number is in, with its name - one call, so the chat list shows every
        // group (even a quiet one) and never a bare group id.
        syncGroups(s).catch((err) => log('group list failed', { err: String(err) }));
      }
      if (u.connection === 'close') onClose(s, u.lastDisconnect?.error);
    });

    s.ev.on('messages.upsert', async ({ messages, type }) => {
      for (const m of messages) {
        try {
          await ingest(s, m, { historical: false, live: type === 'notify' });
        } catch (err) {
          log('ingest failed', { err: String(err) });
        }
      }
    });

    s.ev.on('messaging-history.set', async ({ messages, contacts, chats, syncType }) => {
      for (const c of contacts || []) await contactEvent(c);
      for (const c of chats || []) {
        try {
          await chatEvent(s, c, { historical: true });
        } catch (err) {
          log('history chat failed', { err: String(err) });
        }
      }
      // Asked for from the panel ("load earlier messages"): every message counts, whatever its age.
      const onDemand = syncType === 6; // proto.HistorySync.HistorySyncType.ON_DEMAND
      const cutoff = onDemand ? 0 : Date.now() / 1000 - HISTORY_DAYS * 86400;
      // The newest message of each chat is kept even when it is older than the cut-off, so every
      // chat in the list has its last line and time, as on the phone.
      const newest = new Map();
      for (const m of messages || []) {
        const jid = m.key?.remoteJid;
        if (!jid) continue;
        const ts = Number(m.messageTimestamp || 0);
        if (!newest.has(jid) || ts > newest.get(jid).ts) newest.set(jid, { ts, id: m.key.id });
      }
      for (const m of messages || []) {
        try {
          const ts = Number(m.messageTimestamp || 0);
          const isNewest = newest.get(m.key?.remoteJid)?.id === m.key?.id;
          if (ts < cutoff && !isNewest) continue;
          await ingest(s, m, { historical: true, live: false });
        } catch (err) {
          log('history ingest failed', { err: String(err) });
        }
      }
    });

    s.ev.on('messages.update', async (updates) => {
      for (const { key, update } of updates) {
        try {
          if (!key?.id || skipJid(key.remoteJid)) continue;
          const chat = await canonical(s, key);
          if (update.status != null && key.fromMe) {
            emit('status', { id: key.id, jid: chat.jid, status: statusName(update.status) });
          }
          if (update.message === null || update.messageStubType === 1 /* REVOKE */) {
            emit('revoke', { id: key.id, jid: chat.jid });
          }
          const edited = update.message?.editedMessage?.message?.protocolMessage?.editedMessage
            ?? update.message?.editedMessage?.message;
          if (edited) {
            const t = textOf(normalizeMessageContent(edited));
            if (t) emit('edit', { id: key.id, jid: chat.jid, text: t });
          }
        } catch (err) {
          log('update failed', { err: String(err) });
        }
      }
    });

    // Read on the phone -> clear the unread badge in the panel too. Archived / pinned on the
    // phone -> the same here.
    s.ev.on('chats.update', async (chats) => {
      for (const c of chats) {
        try {
          if (!c.id || skipJid(c.id)) continue;
          if (c.unreadCount === 0) {
            const chat = await canonical(s, { remoteJid: c.id });
            emit('chatread', { jid: chat.jid });
          }
          if ('archived' in c || 'pinned' in c || (isJidGroup(c.id) && c.name)) {
            await chatEvent(s, { id: c.id, archived: c.archived, pinned: c.pinned, name: isJidGroup(c.id) ? c.name : undefined }, { historical: false });
          }
        } catch (err) {
          log('chat update failed', { err: String(err) });
        }
      }
    });
    s.ev.on('chats.upsert', async (chats) => {
      for (const c of chats) {
        try { await chatEvent(s, c, { historical: false }); } catch (err) { log('chat upsert failed', { err: String(err) }); }
      }
    });
    // Deleted on the phone -> gone from the panel too (it comes back if a new message arrives).
    s.ev.on('chats.delete', async (ids) => {
      if (resyncing) return; // replayed history, not a delete happening now
      for (const id of ids || []) {
        if (!id || skipJid(id)) continue;
        const chat = await canonical(s, { remoteJid: id });
        emit('chatdelete', { jid: chat.jid });
      }
    });

    s.ev.on('contacts.upsert', async (cs) => { for (const c of cs) await contactEvent(c); });
    s.ev.on('contacts.update', async (cs) => { for (const c of cs) await contactEvent(c); });

    // Groups: their names (subject) arrive apart from the messages.
    s.ev.on('groups.upsert', (gs) => gs.forEach((g) => {
      if (!g.id || skipJid(g.id)) return;
      if (g.subject) groupEvent(g.id, g.subject);
      // Added to a new group: list it at once, before its first message.
      emit('chat', { jid: g.id, isGroup: true, name: g.subject || '', historical: false });
    }));
    s.ev.on('groups.update', (gs) => gs.forEach((g) => g.id && g.subject && groupEvent(g.id, g.subject)));
    // Calls to this number (answered on the phone - the panel cannot carry audio or video) show
    // in the chat as a line, like WhatsApp's own call bubbles: ringing, then missed or answered.
    s.ev.on('call', async (calls) => {
      for (const c of calls || []) {
        try { await callEvent(s, c); } catch (err) { log('call event failed', { err: String(err) }); }
      }
    });

    // Someone joined, left, or became admin: the header's member list is read again next time.
    s.ev.on('group-participants.update', ({ id }) => { if (id) memberCache.delete(id); });
  } catch (err) {
    setState('error', { lastError: String(err?.message || err) });
    log('start failed', { err: String(err) });
    scheduleReconnect();
  } finally {
    starting = false;
  }
}

function onClose(s, error) {
  if (sock !== s) return;
  const code = error?.output?.statusCode ?? 0;
  const reason = error?.message || 'closed';
  status.lastDisconnectAt = new Date().toISOString();
  status.connectedSince = null;
  log('connection closed', { code, reason });

  if (code === DisconnectReason.loggedOut) {
    // Unlinked from the phone (or logged out from the panel). The session is dead for good.
    sock = null;
    wipeSession().finally(() => {
      groupNames.clear();
      status.me = null;
      setState('logged_out', { lastError: 'WhatsApp was logged out. Scan the QR code again to reconnect.' });
      emit('connection', { state: 'logged_out' });
    });
    return;
  }
  if (code === DisconnectReason.restartRequired) {
    // Normal right after a QR scan: WhatsApp asks the new companion to reconnect once.
    sock = null;
    startSocket();
    return;
  }
  if (!hasSession()) {
    // Never linked and the QR codes ran out - wait for the admin to ask for a fresh one.
    sock = null;
    setState('stopped', { lastError: qrCount > 0 ? 'The QR code expired. Click Connect to get a new one.' : reason });
    return;
  }
  if (code === DisconnectReason.connectionReplaced) {
    setState('error', { lastError: 'This WhatsApp session was opened somewhere else. Retrying shortly.' });
    sock = null;
    scheduleReconnect(30_000);
    return;
  }
  if (code === 405) {
    // WhatsApp turned this client version away: look it up again before the next try.
    cachedVersion = null;
    cachedVersionAt = 0;
  }
  sock = null;
  setState('reconnecting', { lastError: reason });
  scheduleReconnect();
}

function scheduleReconnect(fixedMs) {
  clearTimeout(reconnectTimer);
  const steps = [2_000, 5_000, 10_000, 30_000, 60_000];
  const ms = fixedMs ?? steps[Math.min(reconnectAttempt, steps.length - 1)];
  reconnectAttempt += 1;
  reconnectTimer = setTimeout(() => startSocket(), ms);
}

// ------------------------------------------------------------------------------ messages

/** Status updates, broadcast lists and channels are not conversations. Groups are. */
function skipJid(jid) {
  return !jid || jid === 'status@broadcast' || isJidBroadcast(jid) || isJidNewsletter(jid);
}

function groupEvent(jid, name) {
  const n = String(name || '').trim();
  if (!n || groupNames.get(jid) === n) return;
  groupNames.set(jid, n);
  emit('group', { jid, name: n });
}

/** The group's name, looked up once per group when a message comes from one we have not named yet. */
async function ensureGroupName(s, jid) {
  if (groupNames.has(jid)) return;
  groupNames.set(jid, ''); // one lookup at a time per group
  try {
    const meta = await s.groupMetadata(jid);
    if (meta?.subject) groupEvent(jid, meta.subject);
  } catch (err) {
    groupNames.delete(jid);
    log('group name lookup failed', { jid, err: String(err) });
  }
}

/** One call's outcome per call id, so "ringing" is shown once and then turned into its result. */
const callSeen = new Map();

async function callEvent(s, c) {
  if (!c?.id || !c.from) return;
  const where = c.isGroup && c.groupJid ? c.groupJid : c.from;
  if (skipJid(where)) return;
  const chat = await canonical(s, { remoteJid: where });
  const kind = c.isVideo ? 'video call' : 'voice call';
  const icon = c.isVideo ? '🎥' : '📞';
  const id = `CALL-${c.id}`.slice(0, 90);
  const sender = c.isGroup ? await senderOf(s, { participant: c.from }) : { jid: '', raw: '' };
  const before = callSeen.get(id);

  if (c.status === 'offer' || c.status === 'ringing') {
    if (before) return;
    callSeen.set(id, 'ringing');
    if (callSeen.size > 500) callSeen.delete(callSeen.keys().next().value);
    emit('message', {
      id,
      jid: chat.jid,
      remoteJid: chat.raw,
      fromMe: false,
      pushName: '',
      timestamp: Math.floor(new Date(c.date || Date.now()).getTime() / 1000),
      type: 'call',
      text: `${icon} Incoming ${kind}${c.isGroup ? ' (group)' : ''}`,
      media: null,
      quotedId: '',
      isGroup: isJidGroup(chat.jid),
      groupName: isJidGroup(chat.jid) ? (groupNames.get(chat.jid) || '') : '',
      senderJid: sender.jid,
      senderRaw: sender.raw,
      historical: false,
      live: true,
    });
    return;
  }
  const outcome = c.status === 'accept' ? `${icon} ${kind[0].toUpperCase()}${kind.slice(1)} · answered on the phone`
    // Ended before anybody picked up (caller hung up, nobody answered, declined): missed.
    : (c.status === 'timeout' || c.status === 'reject' || c.status === 'terminate') ? `${icon} Missed ${kind}`
    : '';
  if (!outcome || before === 'done' || !before) return;
  // An answered call also ends with "terminate"; only the first outcome counts.
  callSeen.set(id, 'done');
  emit('edit', { id, jid: chat.jid, text: outcome });
}

/** Every group this number is in: listed in the panel with its name. Returns how many. */
async function syncGroups(s) {
  const all = Object.values((await s.groupFetchAllParticipating()) || {});
  for (const g of all) {
    if (!g?.id || skipJid(g.id)) continue;
    if (g.subject) groupEvent(g.id, g.subject);
    emit('chat', { jid: g.id, isGroup: true, name: g.subject || '', historical: true });
  }
  return all.length;
}

/**
 * A chat as the phone lists it - from the history sync, or because it was archived, pinned or
 * renamed. Creates it in the panel when it is not there yet, even with no message to show.
 */
async function chatEvent(s, c, { historical }) {
  if (!c?.id || skipJid(c.id)) return;
  const alt = c.pnJid && isPnUser(c.pnJid) ? c.pnJid : undefined;
  const chat = await canonical(s, { remoteJid: c.id, remoteJidAlt: alt });
  const group = isJidGroup(chat.jid);
  const name = String((group ? (c.name || c.subject) : '') || '').trim();
  if (group && name) groupEvent(chat.jid, name);
  const data = { jid: chat.jid, isGroup: group, historical };
  if (name) data.name = name;
  if (typeof c.archived === 'boolean') data.archived = c.archived;
  if (c.pinned !== undefined) data.pinned = Boolean(Number(c.pinned || 0));
  if (historical && c.unreadCount != null) data.unread = Math.max(0, Number(c.unreadCount) || 0);
  const ts = Number(c.conversationTimestamp || 0);
  if (ts > 0) data.timestamp = ts;
  emit('chat', data);
}

/** Who wrote a group message: their phone-number JID when it can be known, else the LID alias. */
async function senderOf(s, key) {
  const raw = key.participant || '';
  if (!raw) return { jid: '', raw: '' };
  if (isLidUser(raw)) {
    const alt = key.participantAlt;
    if (alt && isPnUser(alt)) return { jid: jidNormalizedUser(alt), raw };
    try {
      const pn = await s.signalRepository?.lidMapping?.getPNForLID(raw);
      if (pn) return { jid: jidNormalizedUser(pn), raw };
    } catch { /* no mapping yet */ }
  }
  return { jid: jidNormalizedUser(raw), raw };
}

/** One chat per person: prefer the phone-number JID over WhatsApp's privacy "LID" alias. */
async function canonical(s, key) {
  const raw = key.remoteJid || '';
  if (isLidUser(raw)) {
    const alt = key.remoteJidAlt;
    if (alt && isPnUser(alt)) return { jid: jidNormalizedUser(alt), raw };
    try {
      const pn = await s.signalRepository?.lidMapping?.getPNForLID(raw);
      if (pn) return { jid: jidNormalizedUser(pn), raw };
    } catch { /* no mapping yet */ }
    return { jid: jidNormalizedUser(raw), raw };
  }
  return { jid: jidNormalizedUser(raw), raw };
}

function statusName(n) {
  return ({ 0: 'failed', 1: 'pending', 2: 'sent', 3: 'delivered', 4: 'read', 5: 'read' })[n] ?? 'sent';
}

function textOf(c) {
  if (!c) return '';
  const tpl = c.templateMessage?.hydratedTemplate ?? c.templateMessage?.hydratedFourRowTemplate;
  return c.conversation
    || c.extendedTextMessage?.text
    || c.imageMessage?.caption
    || c.videoMessage?.caption
    || c.ptvMessage?.caption
    || c.documentMessage?.caption
    || c.buttonsResponseMessage?.selectedDisplayText
    || c.listResponseMessage?.title
    || c.templateButtonReplyMessage?.selectedDisplayText
    || c.interactiveResponseMessage?.body?.text
    // Business / marketing messages (banks, couriers, OTP senders) arrive as templates.
    || [tpl?.hydratedTitleText, tpl?.hydratedContentText, tpl?.hydratedFooterText].filter(Boolean).join('\n')
    || [c.interactiveMessage?.header?.title, c.interactiveMessage?.body?.text, c.interactiveMessage?.footer?.text].filter(Boolean).join('\n')
    || c.buttonsMessage?.contentText
    || [c.listMessage?.title, c.listMessage?.description].filter(Boolean).join('\n')
    || '';
}

/** Messages that are not conversation at all - never shown, never create a chat. */
const SIGNALLING = new Set([
  'protocolMessage', 'senderKeyDistributionMessage', 'fastRatchetKeySenderKeyDistributionMessage',
  'reactionMessage', 'encReactionMessage', 'messageContextInfo', 'pollUpdateMessage', 'keepInChatMessage',
  'pinInChatMessage', 'albumMessage', 'associatedChildMessage', 'placeholderMessage', 'messageHistoryBundle',
  'stickerSyncRmrMessage', 'encEventResponseMessage', 'secretEncryptedMessage', 'requestPhoneNumberMessage',
  'peerDataOperationRequestMessage', 'peerDataOperationRequestResponseMessage', 'appStateSyncKeyShareMessage',
  'appStateSyncKeyRequestMessage', 'appStateFatalExceptionNotification', 'initialSecurityNotificationSettingSync',
  'deviceSentMessage', 'botInvokeMessage', 'call', 'chat',
]);

/** Short labels for things that are real but have no text of their own. */
function labelFor(ctype, inner) {
  switch (ctype) {
    case 'callLogMesssage':
    case 'bcallMessage':
    case 'scheduledCallCreationMessage':
    case 'scheduledCallEditMessage': return '📞 Call';
    case 'groupInviteMessage': return `Group invite: ${inner.groupName || ''}`.trim();
    case 'eventMessage': return `📅 ${inner.name || 'Event'}`;
    case 'productMessage': return `🛍️ ${inner.product?.title || 'Product'}`;
    case 'orderMessage': return '🛒 Order';
    case 'sendPaymentMessage':
    case 'requestPaymentMessage':
    case 'paymentInviteMessage': return '💳 Payment';
    case 'lottieStickerMessage': return 'Sticker';
    default: return '';
  }
}

const MEDIA_TYPES = {
  imageMessage: 'image',
  videoMessage: 'video',
  audioMessage: 'audio',
  documentMessage: 'document',
  stickerMessage: 'sticker',
  ptvMessage: 'video',
};

const EXT = {
  'image/jpeg': '.jpg', 'image/png': '.png', 'image/webp': '.webp', 'image/gif': '.gif',
  'video/mp4': '.mp4', 'video/3gpp': '.3gp',
  'audio/ogg': '.ogg', 'audio/ogg; codecs=opus': '.ogg', 'audio/mpeg': '.mp3', 'audio/mp4': '.m4a', 'audio/aac': '.aac',
  'application/pdf': '.pdf',
};

function extFor(mime, fileName) {
  const fromName = path.extname(fileName || '').toLowerCase();
  if (fromName && fromName.length <= 6) return fromName;
  return EXT[(mime || '').toLowerCase()] ?? EXT[(mime || '').split(';')[0].toLowerCase()] ?? '.bin';
}

function mediaFileName(jid, id, ext) {
  const h = crypto.createHash('sha1').update(`${jid}|${id}`).digest('hex');
  return h + ext;
}

async function ingest(s, m, { historical, live }) {
  const key = m.key;
  if (!key?.id || skipJid(key.remoteJid)) return;
  const content = normalizeMessageContent(m.message);
  if (!content) return;
  const ctype = getContentType(content);
  if (!ctype) return;
  // Signalling, not conversation.
  if (SIGNALLING.has(ctype)) {
    if (ctype === 'protocolMessage' && content.protocolMessage?.type === 0 /* REVOKE */ && content.protocolMessage.key?.id) {
      const chat = await canonical(s, key);
      emit('revoke', { id: content.protocolMessage.key.id, jid: chat.jid });
    }
    return;
  }

  const chat = await canonical(s, key);
  const group = isJidGroup(chat.jid);
  const sender = group && !key.fromMe ? await senderOf(s, key) : { jid: '', raw: '' };
  if (group) await ensureGroupName(s, chat.jid);
  const inner = content[ctype] || {};
  let type = MEDIA_TYPES[ctype] || 'text';
  let text = textOf(content);
  let media = null;

  if (ctype === 'locationMessage' || ctype === 'liveLocationMessage') {
    type = 'location';
    const lat = inner.degreesLatitude, lng = inner.degreesLongitude;
    text = `${inner.name ? inner.name + '\n' : ''}${inner.address ? inner.address + '\n' : ''}https://maps.google.com/?q=${lat},${lng}`;
  } else if (ctype === 'contactMessage') {
    type = 'contact';
    text = `${inner.displayName || 'Contact'}\n${(inner.vcard || '').match(/TEL[^:]*:([^\n]+)/)?.[1] ?? ''}`.trim();
  } else if (ctype === 'contactsArrayMessage') {
    type = 'contact';
    text = (inner.contacts || []).map((c) => c.displayName).join(', ');
  } else if (ctype === 'pollCreationMessage' || ctype === 'pollCreationMessageV3') {
    text = `Poll: ${inner.name || ''}`;
  } else if (!MEDIA_TYPES[ctype] && !text) {
    text = labelFor(ctype, inner);
    if (!text) {
      // Something WhatsApp added that this panel cannot draw. From history it is noise - a chat
      // made only of these is not a conversation - so it is dropped. Live, it is flagged once so
      // the admin knows to look at the phone.
      if (historical) return;
      type = 'other';
      text = 'A message type the panel cannot show yet. Open WhatsApp on the phone to see it.';
      log('unsupported message type', { ctype });
    }
  }

  if (MEDIA_TYPES[ctype]) {
    const mime = inner.mimetype || '';
    const fileName = inner.fileName || '';
    const size = Number(inner.fileLength || 0);
    media = { mime, fileName, size, file: '', ptt: Boolean(inner.ptt), seconds: Number(inner.seconds || 0), canDownload: false };
    // Photos and stickers from history come down straight away when small, so the chat looks
    // like the phone; everything else waits until somebody opens it.
    const eager = !historical || ((ctype === 'imageMessage' || ctype === 'stickerMessage') && size > 0 && size <= 1024 * 1024);
    if (eager && size <= MEDIA_MAX) {
      try {
        const buf = await downloadMediaMessage(m, 'buffer', {}, { logger, reuploadRequest: s.updateMediaMessage });
        if (buf && buf.length <= MEDIA_MAX) {
          const name = mediaFileName(chat.jid, key.id, extFor(mime, fileName));
          await fsp.writeFile(path.join(MEDIA_DIR, name), buf);
          media.file = name;
          media.size = buf.length;
        }
      } catch (err) {
        log('media download failed', { id: key.id, historical, err: String(err) });
      }
    }
    if (!media.file && size <= MEDIA_MAX) media.canDownload = await saveMediaRef(chat.jid, m);
  }

  emit('message', {
    id: key.id,
    jid: chat.jid,
    remoteJid: chat.raw,
    fromMe: Boolean(key.fromMe),
    pushName: key.fromMe ? '' : (m.pushName || ''),
    timestamp: Number(m.messageTimestamp || Math.floor(Date.now() / 1000)),
    type,
    text,
    media,
    quotedId: inner.contextInfo?.stanzaId || '',
    isGroup: group,
    groupName: group ? (groupNames.get(chat.jid) || '') : '',
    senderJid: sender.jid,
    senderRaw: sender.raw,
    historical,
    live,
  });
}

// ------------------------------------------------------------------------------ media later

function mediaRefPath(jid, id) {
  return path.join(MEDIA_REF_DIR, crypto.createHash('sha1').update(`${jid}|${id}`).digest('hex') + '.json');
}

/** Keep what is needed to fetch this attachment later. True when it was kept. */
async function saveMediaRef(jid, m) {
  try {
    await fsp.writeFile(mediaRefPath(jid, m.key.id), JSON.stringify(m, BufferJSON.replacer));
    return true;
  } catch (err) {
    log('media ref save failed', { err: String(err) });
    return false;
  }
}

/** Download an attachment that was not fetched when it arrived. */
async function downloadLater({ jid, id }) {
  requireOpen();
  const refFile = mediaRefPath(String(jid || ''), String(id || ''));
  let m;
  try {
    m = JSON.parse(await fsp.readFile(refFile, 'utf8'), BufferJSON.reviver);
  } catch {
    throw Object.assign(new Error('This file can no longer be fetched here. Open it on the phone.'), { statusCode: 404 });
  }
  const content = normalizeMessageContent(m.message);
  const inner = content?.[getContentType(content)] || {};
  const mime = inner.mimetype || '';
  const fileName = inner.fileName || '';
  let buf;
  try {
    buf = await downloadMediaMessage(m, 'buffer', {}, { logger, reuploadRequest: sock.updateMediaMessage });
  } catch (err) {
    log('later media download failed', { id, err: String(err) });
    throw Object.assign(new Error('WhatsApp no longer has this file. Ask the sender to send it again.'), { statusCode: 410 });
  }
  if (!buf?.length) throw Object.assign(new Error('The file is empty.'), { statusCode: 410 });
  if (buf.length > MEDIA_MAX) throw Object.assign(new Error('The file is too large for the panel. Open it on the phone.'), { statusCode: 413 });
  const name = mediaFileName(String(jid), String(id), extFor(mime, fileName));
  await fsp.writeFile(path.join(MEDIA_DIR, name), buf);
  try { await fsp.rm(refFile, { force: true }); } catch { /* ignore */ }
  return { file: name, size: buf.length, mime, fileName };
}

// ------------------------------------------------------------------------------ sync

/**
 * "Sync now" in the panel: list every group again and re-read the phone's address book and chat
 * states (archived, pinned) from scratch, so names and numbers match the phone.
 */
async function syncNow() {
  requireOpen();
  const s = sock;
  const groups = await syncGroups(s);
  let contacts = false;
  try {
    // Forget how far the app state had got, so WhatsApp sends a full snapshot (every contact
    // name) instead of only the changes since the last sync.
    const reset = Object.fromEntries(ALL_WA_PATCH_NAMES.map((n) => [n, null]));
    await s.authState.keys.set({ 'app-state-sync-version': reset });
    // As an initial sync: a snapshot also holds every chat ever deleted on the phone, and
    // replayed as fresh actions those would remove chats that are active again.
    resyncing = true;
    await s.resyncAppState(ALL_WA_PATCH_NAMES, true);
    contacts = true;
  } catch (err) {
    log('app state resync failed', { err: String(err) });
  } finally {
    resyncing = false;
  }
  return { groups, contacts };
}

/** Ask the phone for older messages of one chat; they arrive a few seconds later as a history sync. */
async function fetchHistory({ jid, id, fromMe, timestamp, count }) {
  requireOpen();
  if (!jid || !id) throw Object.assign(new Error('Nothing to load from.'), { statusCode: 400 });
  const n = clampInt(count, 50, 1, 50);
  const ts = Number(timestamp || 0);
  await sock.fetchMessageHistory(n, { remoteJid: String(jid), id: String(id), fromMe: Boolean(fromMe) }, ts * 1000);
  return { requested: n };
}

async function contactEvent(c) {
  const id = c?.id;
  if (!id || skipJid(id) || isJidGroup(id)) return;
  const name = c.name || c.verifiedName || c.notify || '';
  if (!name) return;
  let jid = isPnUser(id) ? jidNormalizedUser(id) : (c.phoneNumber && isPnUser(c.phoneNumber) ? jidNormalizedUser(c.phoneNumber) : jidNormalizedUser(id));
  if (isLidUser(jid) && sock) {
    try {
      const pn = await sock.signalRepository?.lidMapping?.getPNForLID(jid);
      if (pn) jid = jidNormalizedUser(pn);
    } catch { /* no mapping yet */ }
  }
  // saved: the name is the one in the phone's address book, which outranks what people call
  // themselves - exactly as WhatsApp shows them.
  emit('contact', { jid, name, saved: Boolean(c.name || c.verifiedName), historical: true });
}

// ------------------------------------------------------------------------------ actions

function requireOpen() {
  if (!sock || status.state !== 'open') {
    const e = new Error('WhatsApp is not connected.');
    e.statusCode = 409;
    throw e;
  }
}

function toJid(input) {
  const v = String(input || '').trim();
  if (v.includes('@')) return v;
  const digits = v.replace(/\D/g, '');
  if (digits.length < 8) {
    const e = new Error('Enter a full mobile number with country code.');
    e.statusCode = 400;
    throw e;
  }
  return `${digits}@s.whatsapp.net`;
}

async function sendText({ jid, text, quotedId, quotedParticipant }) {
  requireOpen();
  const to = toJid(jid);
  const body = String(text || '');
  if (!body.trim()) throw Object.assign(new Error('Message is empty.'), { statusCode: 400 });
  if (body.length > 4096) throw Object.assign(new Error('Message is longer than 4096 characters.'), { statusCode: 400 });
  const opts = {};
  if (quotedId) {
    const qkey = { remoteJid: to, id: quotedId, fromMe: false };
    // In a group a reply must name who wrote the quoted message, or it renders as a plain message.
    if (quotedParticipant) qkey.participant = quotedParticipant;
    opts.quoted = { key: qkey, message: { conversation: '' } };
  }
  const sent = await sock.sendMessage(to, { text: body }, opts);
  remember(sent);
  return { id: sent?.key?.id || '', jid: jidNormalizedUser(to), timestamp: Number(sent?.messageTimestamp || Math.floor(Date.now() / 1000)) };
}

async function sendMedia({ jid, base64, mime, fileName, caption }) {
  requireOpen();
  const to = toJid(jid);
  const buf = Buffer.from(String(base64 || ''), 'base64');
  if (!buf.length) throw Object.assign(new Error('The file is empty.'), { statusCode: 400 });
  if (buf.length > MEDIA_MAX) throw Object.assign(new Error(`The file is larger than ${MEDIA_MAX / 1024 / 1024} MB.`), { statusCode: 400 });
  const m = String(mime || 'application/octet-stream').toLowerCase();
  const name = String(fileName || 'file').slice(0, 200);
  let content;
  let type;
  if (m.startsWith('image/') && m !== 'image/svg+xml') { content = { image: buf, caption: caption || undefined, mimetype: m }; type = 'image'; }
  else if (m.startsWith('video/')) { content = { video: buf, caption: caption || undefined, mimetype: m }; type = 'video'; }
  else if (m.startsWith('audio/')) { content = { audio: buf, mimetype: m }; type = 'audio'; }
  else { content = { document: buf, mimetype: m, fileName: name, caption: caption || undefined }; type = 'document'; }

  const sent = await sock.sendMessage(to, content);
  remember(sent);
  const id = sent?.key?.id || '';
  const file = mediaFileName(jidNormalizedUser(to), id, extFor(m, name));
  await fsp.writeFile(path.join(MEDIA_DIR, file), buf);
  return {
    id,
    jid: jidNormalizedUser(to),
    timestamp: Number(sent?.messageTimestamp || Math.floor(Date.now() / 1000)),
    type,
    media: { mime: m, fileName: name, size: buf.length, file },
  };
}

function remember(sent) {
  if (!sent?.key?.id) return;
  sentCache.set(sent.key.id, sent);
  if (sentCache.size > 500) sentCache.delete(sentCache.keys().next().value);
}

async function markRead({ keys }) {
  requireOpen();
  const list = (keys || [])
    .filter((k) => k?.id && k?.remoteJid)
    .slice(0, 200)
    .map((k) => (k.participant
      ? { remoteJid: k.remoteJid, id: k.id, fromMe: false, participant: k.participant }
      : { remoteJid: k.remoteJid, id: k.id, fromMe: false }));
  if (list.length) await sock.readMessages(list);
  return { marked: list.length };
}

/** Group members, for the chat header ("You, Asha, +91 98…"). Cached briefly per group. */
const memberCache = new Map();
const MEMBER_TTL_MS = 5 * 60 * 1000;

async function groupMembers({ jid }) {
  requireOpen();
  const g = String(jid || '').trim();
  if (!isJidGroup(g)) throw Object.assign(new Error('Not a group.'), { statusCode: 400 });
  const hit = memberCache.get(g);
  if (hit && Date.now() - hit.at < MEMBER_TTL_MS) return hit.data;

  const meta = await sock.groupMetadata(g);
  const me = new Set([sock.user?.id, sock.user?.lid].filter(Boolean).map((j) => jidNormalizedUser(j)));
  const members = [];
  for (const p of meta?.participants || []) {
    const raw = p.id || '';
    let pn = isPnUser(raw) ? raw : (p.phoneNumber && isPnUser(p.phoneNumber) ? p.phoneNumber : '');
    if (!pn && isLidUser(raw)) {
      try { pn = (await sock.signalRepository?.lidMapping?.getPNForLID(raw)) || ''; } catch { /* no mapping yet */ }
    }
    const id = jidNormalizedUser(pn || raw);
    members.push({
      jid: id,
      raw,
      admin: p.admin || '',
      isMe: me.has(id) || me.has(jidNormalizedUser(raw)) || (p.lid ? me.has(jidNormalizedUser(p.lid)) : false),
      name: p.name || '',
      notify: p.notify || '',
    });
  }
  if (meta?.subject) groupEvent(g, meta.subject);
  const data = {
    jid: g,
    subject: meta?.subject || '',
    desc: String(meta?.desc || '').slice(0, 2000),
    creation: Number(meta?.creation || 0),
    announce: Boolean(meta?.announce), // only admins can send
    members,
  };
  memberCache.set(g, { at: Date.now(), data });
  return data;
}

async function check({ phone }) {
  requireOpen();
  const jid = toJid(phone);
  const [r] = (await sock.onWhatsApp(jid)) || [];
  return { exists: Boolean(r?.exists), jid: r?.jid ? jidNormalizedUser(r.jid) : jidNormalizedUser(jid) };
}

async function connect() {
  if (sock && ['open', 'qr', 'connecting', 'starting', 'reconnecting'].includes(status.state)) return publicStatus();
  reconnectAttempt = 0;
  await startSocket();
  return publicStatus();
}

async function logout() {
  clearTimeout(reconnectTimer);
  const s = sock;
  sock = null;
  if (s) {
    try { await s.logout(); } catch { /* already gone - wipe locally anyway */ }
    try { s.end(undefined); } catch { /* ignore */ }
  }
  await wipeSession();
  groupNames.clear();
  memberCache.clear();
  status.me = null;
  setState('logged_out', { lastError: '' });
  emit('connection', { state: 'logged_out' });
  return publicStatus();
}

function publicStatus() {
  return {
    ...status,
    hasSession: hasSession(),
    pending: journal.length,
    bridgeVersion: BRIDGE_VERSION,
    pid: process.pid,
  };
}

// ------------------------------------------------------------------------------ http

function send(res, code, body) {
  const json = JSON.stringify(body);
  res.writeHead(code, { 'Content-Type': 'application/json; charset=utf-8', 'Cache-Control': 'no-store' });
  res.end(json);
}

function authorised(req) {
  const given = Buffer.from(String(req.headers['x-bridge-key'] || ''));
  const want = Buffer.from(KEY);
  return given.length === want.length && crypto.timingSafeEqual(given, want);
}

function readBody(req, limit = MEDIA_MAX * 1.4 + 64 * 1024) {
  return new Promise((resolve, reject) => {
    let size = 0;
    const chunks = [];
    req.on('data', (c) => {
      size += c.length;
      if (size > limit) {
        reject(Object.assign(new Error('Request too large.'), { statusCode: 413 }));
        req.destroy();
        return;
      }
      chunks.push(c);
    });
    req.on('end', () => {
      if (!chunks.length) return resolve({});
      try { resolve(JSON.parse(Buffer.concat(chunks).toString('utf8'))); }
      catch { reject(Object.assign(new Error('Body is not JSON.'), { statusCode: 400 })); }
    });
    req.on('error', reject);
  });
}

const server = http.createServer(async (req, res) => {
  const url = new URL(req.url || '/', 'http://127.0.0.1');
  try {
    if (url.pathname === '/health') return send(res, 200, { ok: true, pid: process.pid, version: BRIDGE_VERSION });
    if (!authorised(req)) return send(res, 401, { error: 'Unauthorised.' });

    const route = `${req.method} ${url.pathname}`;
    switch (route) {
      case 'GET /status': return send(res, 200, publicStatus());
      case 'POST /connect': return send(res, 200, await connect());
      case 'POST /logout': return send(res, 200, await logout());
      case 'POST /send': return send(res, 200, await sendText(await readBody(req)));
      case 'POST /send-media': return send(res, 200, await sendMedia(await readBody(req)));
      case 'POST /read': return send(res, 200, await markRead(await readBody(req)));
      case 'POST /check': return send(res, 200, await check(await readBody(req)));
      case 'POST /group-members': return send(res, 200, await groupMembers(await readBody(req)));
      case 'POST /download': return send(res, 200, await downloadLater(await readBody(req)));
      case 'POST /sync': return send(res, 200, await syncNow());
      case 'POST /history': return send(res, 200, await fetchHistory(await readBody(req)));
      case 'GET /events': {
        const limit = clampInt(url.searchParams.get('limit'), 200, 1, 1000);
        return send(res, 200, { events: journal.slice(0, limit), pending: journal.length });
      }
      case 'POST /ack': {
        const { upTo } = await readBody(req);
        const n = Number(upTo || 0);
        const before = journal.length;
        journal = journal.filter((e) => e.seq > n);
        if (journal.length !== before) rewriteJournal();
        return send(res, 200, { acked: before - journal.length, pending: journal.length });
      }
      default: return send(res, 404, { error: 'Not found.' });
    }
  } catch (err) {
    const code = err?.statusCode || 500;
    if (code >= 500) log('request failed', { path: url.pathname, err: String(err?.stack || err) });
    return send(res, code, { error: String(err?.message || err) });
  }
});

server.on('error', (err) => {
  if (err.code === 'EADDRINUSE') {
    // Another bridge already owns this port (and therefore this WhatsApp session). Two copies on
    // one session would knock each other off WhatsApp every few seconds, so this one steps aside.
    console.error(`Port ${PORT} is already in use - another bridge is running. Exiting.`);
    process.exit(3);
  }
  console.error(err);
  process.exit(1);
});

// ------------------------------------------------------------------------------ lifecycle

loadJournal();

server.listen(PORT, '127.0.0.1', () => {
  console.log(`Fino WhatsApp bridge ${BRIDGE_VERSION} listening on 127.0.0.1:${PORT}`);
  log('bridge started', { port: PORT, pid: process.pid });
  // A linked account reconnects by itself - that is the "24x7" part. An unlinked one waits for
  // the admin to press Connect, so the server is not generating QR codes nobody is looking at.
  if (hasSession()) startSocket();
});

if (PARENT_PID > 0) {
  setInterval(() => {
    try { process.kill(PARENT_PID, 0); }
    catch { shutdown('parent exited'); }
  }, 5000).unref();
}

function shutdown(why) {
  log('bridge stopping', { why });
  try { sock?.end(undefined); } catch { /* ignore */ }
  server.close();
  setTimeout(() => process.exit(0), 500).unref();
}

process.on('SIGINT', () => shutdown('SIGINT'));
process.on('SIGTERM', () => shutdown('SIGTERM'));
process.on('unhandledRejection', (err) => log('unhandled rejection', { err: String(err?.stack || err) }));
process.on('uncaughtException', (err) => {
  log('uncaught exception', { err: String(err?.stack || err) });
  // Stay up: the supervisor would restart us anyway, but a restart costs a reconnect.
});
