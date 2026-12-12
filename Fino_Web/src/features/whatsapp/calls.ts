import { native } from '@/lib/native';

/**
 * Calls from the panel.
 *
 * The panel is a linked device run by the server, and WhatsApp gives linked devices of this kind
 * no way to carry a call's audio or video. So a call is placed where it can be:
 *  - phoneCall: an ordinary call - the phone's dialer in the Android app; on a computer, whatever
 *    handles tel: links (Phone Link, Skype...).
 *  - openInWhatsApp: the same chat opened in the WhatsApp app (phone) or WhatsApp Desktop / Web,
 *    where the voice and video call buttons are one tap away.
 */
export function phoneCall(digits: string) {
  const d = digits.replace(/\D/g, '');
  if (!d) return;
  const app = native();
  if (app?.call) { app.call(`+${d}`); return; }
  const a = document.createElement('a');
  a.href = `tel:+${d}`;
  a.click();
}

export function openInWhatsApp(digits: string) {
  const d = digits.replace(/\D/g, '');
  if (!d) return;
  const app = native();
  if (app?.whatsapp) { app.whatsapp(d, ''); return; }
  window.open(`https://wa.me/${d}`, '_blank', 'noopener,noreferrer');
}
