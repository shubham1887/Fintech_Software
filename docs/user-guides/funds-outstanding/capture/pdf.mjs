import { chromium } from 'playwright-core';
const dir = 'C:/Users/Administrator/Desktop/Fintech_Software/docs/user-guides/funds-outstanding/';
const b = await chromium.launch({ executablePath: 'C:/Program Files/Google/Chrome/Application/chrome.exe' });
const p = await b.newPage();
await p.goto('file:///' + dir + 'guide.html');
await p.waitForLoadState('networkidle');
await p.pdf({ path: dir + 'Funds-Outstanding-Collection-Guide.pdf', format: 'A4', printBackground: true, margin: { top: '14mm', bottom: '14mm', left: '12mm', right: '12mm' } });
// page previews for checking
const pdfPage = await b.newPage({ viewport: { width: 900, height: 1270 } });
await pdfPage.goto('file:///' + dir + 'guide.html');
await pdfPage.emulateMedia({ media: 'print' });
await pdfPage.screenshot({ path: 'shots/preview-guide.png', fullPage: false });
await b.close();
