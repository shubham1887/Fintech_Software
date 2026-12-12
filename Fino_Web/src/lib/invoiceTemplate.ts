import { useQuery } from '@tanstack/react-query';
import { apiPost } from '@/lib/apiClient';

/**
 * The invoice layouts the company can print its bills in, plus "Custom": the company's own HTML
 * with placeholders. Both are stored through InvoiceTemplate/Select + /Save (two SettingMaster
 * keys, no schema change), which the accounting desk may write as well as the admin.
 */
export const INVOICE_TEMPLATE_KEY = 'InvoiceTemplate';

export const INVOICE_TEMPLATES = [
  { value: 'Classic', label: 'Classic', description: 'Black rule under the company name, boxed tables. The default.' },
  { value: 'Modern', label: 'Modern', description: 'Brand-coloured header band, light table lines, logo at the top.' },
  { value: 'Compact', label: 'Compact', description: 'Smaller type and tighter rows — fits a long annexure on one page.' },
  { value: 'Letterhead', label: 'Letterhead', description: 'Leaves the top 4 cm blank for pre-printed letterhead paper.' },
  { value: 'Custom', label: 'Custom HTML', description: 'Your own HTML design, edited below with placeholders and a live preview.' },
] as const;

export type InvoiceTemplate = (typeof INVOICE_TEMPLATES)[number]['value'];

export function normaliseTemplate(v: unknown): InvoiceTemplate {
  const s = String(v ?? '').trim();
  return (INVOICE_TEMPLATES.find((t) => t.value.toLowerCase() === s.toLowerCase())?.value ?? 'Classic') as InvoiceTemplate;
}

export const INVOICE_TEMPLATE_QUERY = ['invoice-template'];

/** The saved layout and the custom HTML (empty until somebody writes one). */
export function useInvoiceTemplate() {
  const { data, isLoading } = useQuery({
    queryKey: INVOICE_TEMPLATE_QUERY,
    staleTime: 60_000,
    queryFn: async () => {
      const res = await apiPost<{ Layout?: string; Html?: string }>('InvoiceTemplate/Select', {});
      return res.ok && res.data ? res.data : { Layout: 'Classic', Html: '' };
    },
  });
  return {
    template: normaliseTemplate(data?.Layout),
    customHtml: String(data?.Html ?? ''),
    loading: isLoading,
  };
}

/** CSS appended to the bill for the chosen template. `brand` is the theme's brand colour. */
export function invoiceTemplateCss(template: InvoiceTemplate, brand = '#1d4ed8'): string {
  switch (template) {
    case 'Modern':
      return `
  .top{border-bottom:0;background:${brand};color:#fff;padding:16px 18px;border-radius:8px}
  .top .muted{color:rgba(255,255,255,.8)} .top .co{font-size:20px}
  .title{color:#fff} .top table td{color:#fff !important}
  th,td{border:0;border-bottom:1px solid #e2e8f0} th{background:${brand}14;color:${brand}}
  .box{border:0;background:#f8fafc} .grand td{border-bottom:2px solid ${brand};color:${brand}}
  .logo{max-height:52px;max-width:180px;margin-bottom:6px;display:block;background:#fff;border-radius:4px;padding:3px}`;
    case 'Compact':
      return `
  body{font-size:10.5px;padding:14px} th,td{padding:3px 6px} .co{font-size:15px} .title{font-size:13px}
  .meta{margin:8px 0} .box{padding:6px} h3{margin:10px 0 2px} .foot{margin-top:12px} .sign{margin-top:22px}
  .logo{max-height:36px;max-width:140px;margin-bottom:4px;display:block}`;
    case 'Letterhead':
      return `
  .wrap{padding-top:4cm} .top .co,.top .muted,.top .logo{display:none}
  @media print{.wrap{padding-top:4cm}}`;
    default:
      return `
  .logo{max-height:48px;max-width:170px;margin-bottom:6px;display:block}`;
  }
}

// ── Custom HTML templates ─────────────────────────────────────────────────────────────────

/**
 * Every placeholder a custom template may use. Values are already HTML (escaped text, or markup
 * for the tables, logo and signature), so the template inserts them as they are.
 */
export const INVOICE_TOKENS: { token: string; label: string }[] = [
  { token: '[LOGO]', label: 'Company logo (image)' },
  { token: '[COMPANY-NAME]', label: 'Company name' },
  { token: '[COMPANY-ADDRESS]', label: 'Company address' },
  { token: '[COMPANY-GSTIN]', label: 'Company GSTIN' },
  { token: '[COMPANY-PAN]', label: 'Company PAN' },
  { token: '[COMPANY-EMAIL]', label: 'Company email' },
  { token: '[WEBSITE]', label: 'Website' },
  { token: '[TITLE]', label: 'TAX INVOICE / BILL OF SUPPLY / CREDIT NOTE' },
  { token: '[INVOICE-NO]', label: 'Invoice number' },
  { token: '[INVOICE-DATE]', label: 'Invoice date' },
  { token: '[CUSTOMER-NAME]', label: 'Billed-to name' },
  { token: '[CUSTOMER-GSTIN]', label: 'Billed-to GSTIN' },
  { token: '[PLACE-OF-SUPPLY]', label: 'Place of supply' },
  { token: '[ITEMS-TABLE]', label: 'Line items table (with taxes)' },
  { token: '[TAXABLE-TOTAL]', label: 'Taxable value' },
  { token: '[CGST]', label: 'CGST total' },
  { token: '[SGST]', label: 'SGST total' },
  { token: '[IGST]', label: 'IGST total' },
  { token: '[ROUND-OFF]', label: 'Round off' },
  { token: '[INVOICE-TOTAL]', label: 'Invoice total' },
  { token: '[AMOUNT-IN-WORDS]', label: 'Total in words' },
  { token: '[BANK-DETAILS]', label: 'Bank name, account, IFSC' },
  { token: '[NOTE]', label: 'Footer note' },
  { token: '[SIGNATURE]', label: 'Authorised signature (image)' },
  { token: '[QR-CODE]', label: 'UPI / verification QR (image, when available)' },
  { token: '[ANNEXURE]', label: 'Annexure of covered transactions' },
];

/** Fill a custom template. Unknown tags are left visible so a typo shows on the preview. */
export function renderCustomInvoice(html: string, values: Record<string, string>, baseCss = ''): string {
  let out = html;
  for (const { token } of INVOICE_TOKENS) out = out.split(token).join(values[token] ?? '');
  if (/<html[\s>]/i.test(out)) return out;
  return `<!doctype html><html><head><meta charset="utf-8"><style>${BASE_CUSTOM_CSS}${baseCss}</style></head><body>${out}</body></html>`;
}

const BASE_CUSTOM_CSS = `
*{box-sizing:border-box} body{font-family:Arial,Helvetica,sans-serif;color:#1e293b;font-size:12px;margin:0;padding:24px;background:#fff}
table{width:100%;border-collapse:collapse} th,td{border:1px solid #cbd5e1;padding:6px 8px;vertical-align:top;text-align:left}
th{background:#f1f5f9;font-size:10px;text-transform:uppercase;letter-spacing:.04em}
.r{text-align:right;white-space:nowrap} .c{text-align:center} .b{font-weight:700}
img.logo{max-height:56px;max-width:200px} img.sig{max-height:56px;max-width:180px}
@media print{body{padding:0}}`;

/** A starting point that uses most tags, so a new template begins from something that prints. */
export const STARTER_INVOICE_HTML = `<div style="max-width:820px;margin:0 auto">
  <table style="border:none">
    <tr>
      <td style="border:none">[LOGO]<div style="font-size:18px;font-weight:700">[COMPANY-NAME]</div>
        <div>[COMPANY-ADDRESS]</div><div><b>GSTIN:</b> [COMPANY-GSTIN] &nbsp; <b>PAN:</b> [COMPANY-PAN]</div></td>
      <td style="border:none;text-align:right"><div style="font-size:16px;font-weight:700">[TITLE]</div>
        <div>No. <b>[INVOICE-NO]</b></div><div>Date <b>[INVOICE-DATE]</b></div></td>
    </tr>
  </table>
  <hr />
  <p><b>Billed to:</b> [CUSTOMER-NAME] &nbsp; <b>GSTIN:</b> [CUSTOMER-GSTIN] &nbsp; <b>Place of supply:</b> [PLACE-OF-SUPPLY]</p>
  [ITEMS-TABLE]
  <table style="width:320px;margin:10px 0 0 auto">
    <tr><td>Taxable value</td><td class="r">[TAXABLE-TOTAL]</td></tr>
    <tr><td>CGST</td><td class="r">[CGST]</td></tr>
    <tr><td>SGST</td><td class="r">[SGST]</td></tr>
    <tr><td>IGST</td><td class="r">[IGST]</td></tr>
    <tr><td class="b">Invoice total</td><td class="r b">[INVOICE-TOTAL]</td></tr>
  </table>
  <p><b>In words:</b> [AMOUNT-IN-WORDS]</p>
  [ANNEXURE]
  <table style="border:none;margin-top:24px">
    <tr>
      <td style="border:none">[BANK-DETAILS]<div style="margin-top:6px">[NOTE]</div></td>
      <td style="border:none;text-align:right">For <b>[COMPANY-NAME]</b><div>[SIGNATURE]</div><div>Authorised signatory</div></td>
    </tr>
  </table>
</div>`;

/** Values for the preview on Invoice Settings — a believable invoice, not lorem ipsum. */
export const SAMPLE_INVOICE_VALUES: Record<string, string> = {
  '[COMPANY-NAME]': 'Your Company Pvt Ltd',
  '[COMPANY-ADDRESS]': '2nd Floor, Business Park, Andheri East, Mumbai 400069',
  '[COMPANY-GSTIN]': '27ABCDE1234F1Z5',
  '[COMPANY-PAN]': 'ABCDE1234F',
  '[COMPANY-EMAIL]': 'accounts@yourcompany.com',
  '[WEBSITE]': 'www.yourcompany.com',
  '[TITLE]': 'TAX INVOICE',
  '[INVOICE-NO]': 'SI/2627/00042',
  '[INVOICE-DATE]': '17-11-2026',
  '[CUSTOMER-NAME]': 'Ravi Telecom',
  '[CUSTOMER-GSTIN]': '27PQRSX5678L1Z2',
  '[PLACE-OF-SUPPLY]': '27 — Maharashtra',
  '[ITEMS-TABLE]': `<table><thead><tr><th class="c">#</th><th>Description</th><th class="c">SAC</th><th class="r">Taxable</th><th class="r">CGST</th><th class="r">SGST</th><th class="r">Total</th></tr></thead>
<tbody><tr><td class="c">1</td><td>Recharge services — October</td><td class="c">998422</td><td class="r">1,000.00</td><td class="r">90.00</td><td class="r">90.00</td><td class="r b">1,180.00</td></tr></tbody></table>`,
  '[TAXABLE-TOTAL]': '1,000.00',
  '[CGST]': '90.00',
  '[SGST]': '90.00',
  '[IGST]': '0.00',
  '[ROUND-OFF]': '0.00',
  '[INVOICE-TOTAL]': '&#8377; 1,180.00',
  '[AMOUNT-IN-WORDS]': 'One Thousand One Hundred Eighty Rupees Only',
  '[BANK-DETAILS]': 'Your Company Pvt Ltd · HDFC Bank · A/c 50200012345678 · IFSC HDFC0000123',
  '[NOTE]': 'Thank you for your business.',
  '[SIGNATURE]': '<div style="height:40px"></div>',
  '[QR-CODE]': '',
  '[LOGO]': '',
  '[ANNEXURE]': '',
};
