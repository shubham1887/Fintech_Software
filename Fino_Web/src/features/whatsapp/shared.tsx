import { useEffect, useRef } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Check, CheckCheck, Clock3, CircleAlert, Users } from 'lucide-react';
import { getWaSummary, type WaSummary } from '@/api/whatsapp.api';
import { useAuth } from '@/features/auth/AuthContext';
import { cn } from '@/lib/cn';

/** WhatsApp's own green, used only on WhatsApp surfaces so they read as "WhatsApp" at a glance. */
export const WA_GREEN = '#25D366';
export const WA_DARK = '#075E54';

/** Admin (1) only - the business's own WhatsApp. The API refuses everyone else too. */
export function useCanUseWhatsApp(): boolean {
  const { user, isAuthenticated } = useAuth();
  return isAuthenticated && user?.UserTypeID === 1;
}

export function useIsAdmin(): boolean {
  return useAuth().user?.UserTypeID === 1;
}

export const WA_SUMMARY_KEY = ['wa-summary'] as const;

/**
 * The summary behind the floating button, the menu badge and the tab title.
 *
 * Fed mainly by useWaLongPoll (mounted once, by the launcher), which writes into this same
 * query. The slow interval here is only the safety net if that loop ever stops.
 */
export function useWaSummary() {
  const enabled = useCanUseWhatsApp();
  return useQuery<WaSummary>({
    queryKey: WA_SUMMARY_KEY,
    queryFn: () => getWaSummary(),
    enabled,
    refetchInterval: 30_000,
    refetchIntervalInBackground: true,
    staleTime: 4_000,
    retry: 1,
  });
}

const sleep = (ms: number) => new Promise<void>((r) => { setTimeout(r, ms); });

/**
 * Hear a new message the moment the server stores it, even from a background tab.
 *
 * Chrome slows the timers of a hidden tab to about once a minute, so any interval poll there
 * rings late. This loop does not wait on a timer: each call is held open by the server until the
 * inbox changes (or ~25 s pass), and the next call starts as soon as the answer lands.
 * Mounted once - by the floating launcher on desktop, by the app-bar button on the phone.
 */
export function useWaLongPoll() {
  const enabled = useCanUseWhatsApp();
  const qc = useQueryClient();

  useEffect(() => {
    if (!enabled) return;
    let alive = true;
    void (async () => {
      let version = -1; // the first call answers at once
      let failures = 0;
      while (alive) {
        const started = Date.now();
        try {
          const summary = await getWaSummary(version);
          if (!alive) break;
          qc.setQueryData(WA_SUMMARY_KEY, summary);
          failures = 0;
          // A server that cannot long-poll (version 0) - leave it to the interval poll.
          if (!summary.version) break;
          // Answered quickly with nothing new: never spin.
          if (summary.version === version && Date.now() - started < 2_000) await sleep(5_000);
          version = summary.version;
        } catch {
          failures += 1;
          await sleep(Math.min(30_000, 2_000 * failures));
        }
      }
    })();
    return () => { alive = false; };
  }, [enabled, qc]);
}

export function countLabel(n: number): string {
  return n > 99 ? '99+' : String(n);
}

/** The WhatsApp mark: a speech bubble with a handset. Drawn here so it needs no asset. */
export function WhatsAppGlyph({ className }: { className?: string }) {
  return (
    <svg viewBox="0 0 32 32" className={className} aria-hidden="true" fill="currentColor">
      <path d="M16.02 3C8.84 3 3 8.8 3 15.94c0 2.5.73 4.94 2.1 7.03L3.1 29l6.2-1.95a13.1 13.1 0 0 0 6.72 1.84h.01C23.2 28.89 29 23.09 29 15.95 29 8.8 23.2 3 16.02 3Zm0 23.7h-.01a10.9 10.9 0 0 1-5.57-1.52l-.4-.24-3.68 1.16 1.2-3.57-.26-.41a10.7 10.7 0 0 1-1.66-5.69C5.64 10.02 10.3 5.4 16.03 5.4c2.77 0 5.38 1.08 7.34 3.03a10.25 10.25 0 0 1 3.04 7.3c0 5.95-4.67 10.97-10.39 10.97Zm5.7-8.14c-.31-.16-1.84-.9-2.13-1-.29-.11-.5-.16-.7.15-.21.31-.8 1-.99 1.21-.18.2-.36.23-.67.08-.31-.16-1.32-.48-2.51-1.53-.93-.82-1.56-1.84-1.74-2.15-.18-.31-.02-.48.14-.63.14-.14.31-.36.47-.54.15-.18.2-.31.31-.52.1-.2.05-.39-.03-.54-.08-.16-.7-1.68-.96-2.3-.25-.6-.51-.52-.7-.53h-.6c-.2 0-.54.08-.82.39-.28.31-1.08 1.05-1.08 2.56 0 1.5 1.1 2.96 1.26 3.17.15.2 2.17 3.3 5.26 4.63.73.31 1.3.5 1.75.64.74.23 1.41.2 1.94.12.59-.09 1.84-.75 2.1-1.47.26-.72.26-1.34.18-1.47-.08-.13-.28-.2-.59-.36Z" />
    </svg>
  );
}

const AVATAR_TONES = [
  'bg-emerald-100 text-emerald-700', 'bg-sky-100 text-sky-700', 'bg-amber-100 text-amber-700',
  'bg-violet-100 text-violet-700', 'bg-rose-100 text-rose-700', 'bg-teal-100 text-teal-700',
  'bg-indigo-100 text-indigo-700', 'bg-orange-100 text-orange-700',
];

export function displayName(chat: { name: string; phone: string; linkedFirmName?: string; isGroup?: boolean }): string {
  return chat.name || chat.linkedFirmName || (chat.phone ? `+${chat.phone}` : chat.isGroup ? 'Group' : 'Unknown');
}

/** A number the way WhatsApp prints it: +91 98116 38888 for India, else +<digits>. */
export function formatPhone(digits: string): string {
  const d = (digits || '').replace(/\D/g, '');
  if (!d) return '';
  if (d.length === 12 && d.startsWith('91')) return `+91 ${d.slice(2, 7)} ${d.slice(7)}`;
  return `+${d}`;
}

/** Name colours for group senders, as WhatsApp does - one per person, the same every time. */
const SENDER_TONES = ['text-rose-600', 'text-sky-700', 'text-amber-700', 'text-violet-600', 'text-teal-700', 'text-fuchsia-700', 'text-orange-600', 'text-indigo-600'];
export function senderTone(seed: string): string {
  let h = 0;
  for (let i = 0; i < seed.length; i++) h = (h * 31 + seed.charCodeAt(i)) | 0;
  return SENDER_TONES[Math.abs(h) % SENDER_TONES.length];
}

export function Avatar({ seed, label, size = 'md', group = false }: { seed: string; label: string; size?: 'sm' | 'md' | 'lg'; group?: boolean }) {
  let h = 0;
  for (let i = 0; i < seed.length; i++) h = (h * 31 + seed.charCodeAt(i)) | 0;
  const tone = AVATAR_TONES[Math.abs(h) % AVATAR_TONES.length];
  const clean = label.replace(/^\+/, '').trim();
  const initials = /^\d/.test(clean)
    ? '#'
    : clean.split(/\s+/).slice(0, 2).map((w) => w[0]?.toUpperCase() ?? '').join('') || '?';
  return (
    <span
      className={cn(
        'inline-flex shrink-0 select-none items-center justify-center rounded-full font-semibold',
        size === 'sm' && 'size-8 text-xs',
        size === 'md' && 'size-11 text-sm',
        size === 'lg' && 'size-14 text-base',
        tone,
      )}
    >
      {group ? <Users className={size === 'sm' ? 'size-4' : 'size-5'} /> : initials}
    </span>
  );
}

/** Ticks as on the phone: clock, one grey, two grey, two blue - or a red mark when it failed. */
export function Ticks({ status, className }: { status: string; className?: string }) {
  if (status === 'pending') return <Clock3 className={cn('size-3.5 text-slate-400', className)} aria-label="Sending" />;
  if (status === 'failed') return <CircleAlert className={cn('size-3.5 text-rose-500', className)} aria-label="Not delivered" />;
  if (status === 'read') return <CheckCheck className={cn('size-4 text-sky-500', className)} aria-label="Read" />;
  if (status === 'delivered') return <CheckCheck className={cn('size-4 text-slate-400', className)} aria-label="Delivered" />;
  return <Check className={cn('size-4 text-slate-400', className)} aria-label="Sent" />;
}

function sameDay(a: Date, b: Date) {
  return a.getFullYear() === b.getFullYear() && a.getMonth() === b.getMonth() && a.getDate() === b.getDate();
}

/** Chat-list time: 4:05 pm today, "Yesterday", a weekday this week, else 12/11/26. */
export function listTime(iso: string): string {
  const d = new Date(iso);
  if (!iso || Number.isNaN(d.getTime())) return '';
  const now = new Date();
  if (sameDay(d, now)) return clock(d);
  const y = new Date(now);
  y.setDate(now.getDate() - 1);
  if (sameDay(d, y)) return 'Yesterday';
  if (now.getTime() - d.getTime() < 6 * 86_400_000) return d.toLocaleDateString('en-IN', { weekday: 'long' });
  return d.toLocaleDateString('en-IN', { day: '2-digit', month: '2-digit', year: '2-digit' });
}

export function clock(d: Date): string {
  return d.toLocaleTimeString('en-IN', { hour: 'numeric', minute: '2-digit', hour12: true }).toLowerCase();
}

export function dayLabel(iso: string): string {
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return '';
  const now = new Date();
  if (sameDay(d, now)) return 'Today';
  const y = new Date(now);
  y.setDate(now.getDate() - 1);
  if (sameDay(d, y)) return 'Yesterday';
  return d.toLocaleDateString('en-IN', { day: 'numeric', month: 'long', year: 'numeric' });
}

export function fileSize(bytes: number): string {
  if (!bytes) return '';
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${Math.round(bytes / 1024)} KB`;
  return `${(bytes / 1024 / 1024).toFixed(1)} MB`;
}

// ------------------------------------------------------------------ new-message chime

const MUTE_KEY = 'wa-mute';

export function isWaMuted(): boolean {
  try { return localStorage.getItem(MUTE_KEY) === '1'; } catch { return false; }
}

export function setWaMuted(muted: boolean) {
  try { localStorage.setItem(MUTE_KEY, muted ? '1' : '0'); } catch { /* private window - fine */ }
}

let audio: AudioContext | null = null;

/**
 * One AudioContext for the page, unlocked by the first click or key press. A context created
 * later, from a tab in the background, can start "suspended" under Chrome's autoplay rules and
 * stay silent - which is exactly when the chime matters.
 */
function audioContext(): AudioContext | null {
  try {
    const Ctx = window.AudioContext ?? (window as unknown as { webkitAudioContext?: typeof AudioContext }).webkitAudioContext;
    if (!Ctx) return null;
    audio ??= new Ctx();
    if (audio.state === 'suspended') void audio.resume();
    return audio;
  } catch {
    return null;
  }
}

if (typeof window !== 'undefined') {
  const unlock = () => {
    const ctx = audioContext();
    if (ctx && ctx.state === 'running') {
      window.removeEventListener('pointerdown', unlock, true);
      window.removeEventListener('keydown', unlock, true);
    }
  };
  window.addEventListener('pointerdown', unlock, true);
  window.addEventListener('keydown', unlock, true);
}

/** A two-note chime made on the fly, so there is no sound file to ship or to 404. */
export function playChime() {
  try {
    const ctx = audioContext();
    if (!ctx) return;
    const notes = [880, 1320];
    notes.forEach((freq, i) => {
      const osc = ctx.createOscillator();
      const gain = ctx.createGain();
      osc.type = 'sine';
      osc.frequency.value = freq;
      const t = ctx.currentTime + i * 0.12;
      gain.gain.setValueAtTime(0.0001, t);
      gain.gain.exponentialRampToValueAtTime(0.3, t + 0.02);
      gain.gain.exponentialRampToValueAtTime(0.0001, t + 0.25);
      osc.connect(gain).connect(ctx.destination);
      osc.start(t);
      osc.stop(t + 0.27);
    });
  } catch { /* autoplay blocked until the first click - nothing to do */ }
}

/**
 * Chime and "(3) " in the tab title when something new arrives. Mounted once, by the launcher.
 * The first answer after load is the baseline - reopening the panel must not ring.
 */
export function useWaArrivalSignals(summary: WaSummary | undefined) {
  const last = useRef<{ at: string; unread: number } | null>(null);

  useEffect(() => {
    if (!summary) return;
    const prev = last.current;
    last.current = { at: summary.lastIncomingAt, unread: summary.unreadMessages };
    if (!prev) return;
    const newer = summary.lastIncomingAt && summary.lastIncomingAt !== prev.at;
    if (newer && summary.unreadMessages > prev.unread && !isWaMuted()) playChime();
  }, [summary]);

  useEffect(() => {
    const n = summary?.unreadMessages ?? 0;
    const base = document.title.replace(/^\(\d+\+?\)\s+/, '');
    document.title = n > 0 ? `(${countLabel(n)}) ${base}` : base;
  }, [summary?.unreadMessages]);

  useEffect(() => () => {
    document.title = document.title.replace(/^\(\d+\+?\)\s+/, '');
  }, []);
}
