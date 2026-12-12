import { useLayoutEffect, useRef, useState } from 'react';
import { Settings2 } from 'lucide-react';
import { describeState } from '@/api/whatsapp.api';
import { PageHeader } from '@/components/ui/PageHeader';
import { Button } from '@/components/ui/Button';
import { Modal } from '@/components/ui/Modal';
import { ConnectPanel, useWaStatus } from '@/features/whatsapp/ConnectPanel';
import { WhatsAppInbox } from '@/features/whatsapp/WhatsAppInbox';
import { useIsMobileApp } from '@/lib/native';
import { cn } from '@/lib/cn';
import type { CustomScreenProps } from './registry';

/**
 * Support → WhatsApp Inbox. The full-width version of the floating panel: chat list and
 * conversation side by side, plus the link settings (QR / unlink) behind one button.
 *
 * On the phone layout (Android app) it is one pane at a time, like WhatsApp itself, and fills
 * exactly the space between the app bar and the bottom tabs, so the message box never hides
 * under the tabs or the keyboard.
 */
export function WhatsAppScreen({ def }: CustomScreenProps) {
  const { data: status } = useWaStatus();
  const [settings, setSettings] = useState(false);
  const { label, tone } = describeState(status?.state ?? 'engine_starting');
  const isMobile = useIsMobileApp();
  const boxRef = useRef<HTMLDivElement>(null);
  const fitHeight = useFillToBottom(boxRef, isMobile);

  const chip = (
    <span className={cn(
      'inline-flex min-w-0 items-center gap-1.5 truncate whitespace-nowrap rounded-full px-3 py-1 text-xs font-medium',
      tone === 'ok' && 'bg-emerald-50 text-emerald-700',
      tone === 'warn' && 'bg-amber-50 text-amber-700',
      tone === 'bad' && 'bg-rose-50 text-rose-700',
      tone === 'idle' && 'bg-slate-100 text-slate-600',
    )}>
      <span className={cn('size-2 shrink-0 rounded-full',
        tone === 'ok' ? 'bg-emerald-500' : tone === 'warn' ? 'bg-amber-500' : tone === 'bad' ? 'bg-rose-500' : 'bg-slate-400')} />
      <span className="truncate">{status?.connected ? `Connected · +${status.phone}` : label}</span>
    </span>
  );

  const modal = (
    <Modal open={settings} onClose={() => setSettings(false)} title="WhatsApp connection">
      <ConnectPanel compact />
    </Modal>
  );

  if (isMobile) {
    return (
      // The phone layout pads the bottom by 7rem for scrolling pages; this one fits the screen,
      // so take that back or the whole inbox could be dragged up under the app bar.
      <div className="-mb-[100px]">
        <div className="mb-3 flex items-center gap-2">
          <h1 className="min-w-0 flex-1 truncate font-display text-lg font-bold leading-tight text-slate-900">WhatsApp</h1>
          {chip}
          <button
            type="button"
            onClick={() => setSettings(true)}
            aria-label="WhatsApp connection"
            className="grid size-9 shrink-0 place-items-center rounded-lg border border-slate-200 bg-white text-slate-600 active:bg-slate-50"
          >
            <Settings2 className="size-[18px]" />
          </button>
        </div>
        <div
          ref={boxRef}
          style={{ height: fitHeight ?? undefined }}
          className="h-[calc(100dvh-14rem)] min-h-[360px] overflow-hidden rounded-2xl border border-slate-200 bg-white shadow-sm"
        >
          <WhatsAppInbox onOpenSettings={() => setSettings(true)} />
        </div>
        {modal}
      </div>
    );
  }

  return (
    <div className="space-y-4">
      <PageHeader
        title={def.title}
        subtitle={def.subtitle}
        actions={(
          <div className="flex items-center gap-2">
            {chip}
            <Button size="sm" variant="outline" onClick={() => setSettings(true)}>
              <Settings2 className="size-4" /> Connection
            </Button>
          </div>
        )}
      />

      <div className="h-[calc(100vh-15rem)] min-h-[520px] overflow-hidden rounded-2xl border border-slate-200 bg-white shadow-sm">
        <WhatsAppInbox onOpenSettings={() => setSettings(true)} />
      </div>

      {modal}
    </div>
  );
}

/**
 * Height that makes `ref` end 12px above the bottom of the phone layout's scroll area (the
 * top of the bottom tabs). Re-measured when the viewport changes - the Android keyboard
 * resizes the WebView - so the message box stays just above it. Null until measured; the CSS
 * fallback height covers that first frame.
 */
function useFillToBottom(ref: React.RefObject<HTMLDivElement | null>, enabled: boolean): number | null {
  const [height, setHeight] = useState<number | null>(null);

  useLayoutEffect(() => {
    if (!enabled) return;
    const measure = () => {
      const el = ref.current;
      const scroller = el?.closest('#app-scroll') as HTMLElement | null;
      if (!el || !scroller) return;
      const top = el.getBoundingClientRect().top - scroller.getBoundingClientRect().top + scroller.scrollTop;
      const h = Math.max(360, Math.floor(scroller.clientHeight - top - 12));
      setHeight((prev) => (prev === h ? prev : h));
    };
    measure();
    const scroller = ref.current?.closest('#app-scroll') as HTMLElement | null;
    const ro = scroller ? new ResizeObserver(measure) : null;
    if (scroller && ro) ro.observe(scroller);
    window.addEventListener('resize', measure);
    window.visualViewport?.addEventListener('resize', measure);
    return () => {
      ro?.disconnect();
      window.removeEventListener('resize', measure);
      window.visualViewport?.removeEventListener('resize', measure);
    };
  }, [enabled, ref]);

  return enabled ? height : null;
}
