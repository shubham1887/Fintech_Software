/**
 * Fingerprint capture through a UIDAI RD service (Mantra, Morpho, Startek… — the driver the
 * device maker installs on the retailer's PC). The RD service listens on 127.0.0.1, on one of
 * ports 11100–11120, and answers two non-standard HTTP methods:
 *
 *   RDSERVICE  /            → <RDService status="READY|NOTREADY"> with the capture path
 *   CAPTURE    /rd/capture  → <PidData> for the PidOptions sent in the body
 *
 * The PID block goes to the server untouched; the server never sees the fingerprint itself,
 * only UIDAI's encrypted block.
 */

/** Eko's eKYC wadh (from Eko's DMT / AePS eKYC docs). Plain authentication sends wadh="". */
export const EKO_EKYC_WADH = 'E0jzJ/P8UopUHAieZn8CKqS4WPMi5ZSYXgfnlfkWjrc=';

const PORTS = Array.from({ length: 21 }, (_, i) => 11100 + i);

interface FoundDevice {
  base: string;
  capturePath: string;
  info: string;
}

function request(method: string, url: string, body?: string, timeoutMs = 3000): Promise<string> {
  return new Promise((resolve, reject) => {
    const xhr = new XMLHttpRequest();
    xhr.open(method, url, true);
    xhr.timeout = timeoutMs;
    if (body) xhr.setRequestHeader('Content-Type', 'text/xml; charset=utf-8');
    xhr.onload = () => (xhr.status >= 200 && xhr.status < 300 ? resolve(xhr.responseText) : reject(new Error(String(xhr.status))));
    xhr.onerror = () => reject(new Error('unreachable'));
    xhr.ontimeout = () => reject(new Error('timeout'));
    xhr.send(body ?? null);
  });
}

function parse(xml: string): Document {
  return new DOMParser().parseFromString(xml, 'text/xml');
}

let cached: FoundDevice | null = null;

async function findDevice(): Promise<FoundDevice> {
  if (cached) return cached;
  let notReady = '';
  for (const port of PORTS) {
    const base = `http://127.0.0.1:${port}`;
    try {
      const doc = parse(await request('RDSERVICE', base + '/', undefined, 1500));
      const rd = doc.getElementsByTagName('RDService')[0];
      if (!rd) continue;
      const info = rd.getAttribute('info') ?? 'RD service';
      if ((rd.getAttribute('status') ?? '').toUpperCase() !== 'READY') {
        notReady = info;
        continue;
      }
      const iface = Array.from(doc.getElementsByTagName('Interface')).find((n) => n.getAttribute('id') === 'CAPTURE');
      cached = { base, capturePath: iface?.getAttribute('path') || '/rd/capture', info };
      return cached;
    } catch {
      // next port
    }
  }
  throw new Error(
    notReady
      ? `Fingerprint device found (${notReady}) but it is not ready. Reconnect it and try again.`
      : 'No fingerprint device found. Connect the RD-service device to this computer and start its RD service.',
  );
}

/** Capture one finger and return the PID XML block for the server. Throws a readable message. */
export async function captureFingerprint(opts: { wadh?: string; timeoutMs?: number } = {}): Promise<string> {
  const timeout = opts.timeoutMs ?? 10000;
  const pidOptions =
    `<?xml version="1.0"?><PidOptions ver="1.0">` +
    `<Opts fCount="1" fType="2" iCount="0" pCount="0" format="0" pidVer="2.0" timeout="${timeout}" ` +
    `posh="UNKNOWN" env="P" wadh="${opts.wadh ?? ''}" /></PidOptions>`;

  const device = await findDevice();
  let xml: string;
  try {
    xml = await request('CAPTURE', device.base + device.capturePath, pidOptions, timeout + 10000);
  } catch {
    cached = null;
    throw new Error('The fingerprint device did not answer. Check it is connected and try again.');
  }
  const resp = parse(xml).getElementsByTagName('Resp')[0];
  const code = resp?.getAttribute('errCode') ?? '';
  if (code !== '0') {
    throw new Error(resp?.getAttribute('errInfo') || `Fingerprint capture failed (code ${code || 'unknown'}).`);
  }
  return xml;
}
