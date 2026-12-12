// Shared helpers for the guide screenshots: log in, wait for a screen to settle, draw numbered
// marks on real elements, and save the picture.
import { chromium } from 'playwright-core';
import fs from 'node:fs';

export const BASE = 'http://localhost:3220';
const pw = fs.readFileSync(new URL('./guide-pw.txt', import.meta.url), 'utf8').trim();

export async function open(mobile) {
  const browser = await chromium.launch({ executablePath: 'C:/Program Files/Google/Chrome/Application/chrome.exe' });
  const ctx = await browser.newContext({ viewport: { width: 1600, height: 900 }, deviceScaleFactor: 1.25 });
  const page = await ctx.newPage();
  await page.goto(BASE + '/login');
  await page.getByPlaceholder('10-digit mobile number').fill(mobile);
  await page.getByPlaceholder('Your password').fill(pw);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await page.waitForURL(u => !u.pathname.startsWith('/login'), { timeout: 30000 });
  await settle(page);
  return { browser, page };
}

export async function settle(page, extra = 800) {
  await page.waitForLoadState('networkidle', { timeout: 20000 }).catch(() => {});
  await page.waitForFunction(() => document.querySelectorAll('.animate-pulse, main .animate-spin').length === 0, null, { timeout: 20000 }).catch(() => {});
  // toasts cover the top-right corner of every picture
  await page.evaluate(() => document.querySelectorAll('[data-sonner-toast],[role=status]').forEach(t => t.remove())).catch(() => {});
  await page.waitForTimeout(extra);
}

export async function go(page, path) {
  await page.goto(BASE + path);
  await settle(page, 1200);
}

/** Open the sidebar group (Funds / Reports) so the menu item is visible in the picture. */
export async function openGroup(page, name) {
  const item = page.locator('aside, nav').getByText(name, { exact: true }).first();
  const expanded = await item.evaluate(el => (el.closest('button')?.getAttribute('aria-expanded')) ?? 'x').catch(() => 'x');
  if (expanded !== 'true') {
    // a group that is already open has its children visible
    const visible = await page.locator('aside, nav').locator(`a`).filter({ hasText: name }).count();
    await item.click().catch(() => {});
    await page.waitForTimeout(400);
  }
}

/** Draw a numbered mark around an element. `side` puts the label next to it. */
export async function mark(page, locator, n, label = '', opts = {}) {
  const box = await locator.first().boundingBox({ timeout: 5000 }).catch(() => null);
  if (!box) { console.warn('no box for mark', n, label); return; }
  await page.evaluate(({ box, n, label, opts }) => {
    const pad = opts.pad ?? 4;
    const layer = document.getElementById('__marks') ?? Object.assign(document.body.appendChild(document.createElement('div')), { id: '__marks' });
    layer.style.cssText = 'position:absolute;left:0;top:0;pointer-events:none;z-index:2147483647';
    const x = box.x + window.scrollX - pad, y = box.y + window.scrollY - pad;
    box = { ...box, width: Math.min(box.width, document.documentElement.clientWidth - box.x - pad * 2 - 12) };
    const r = document.createElement('div');
    r.style.cssText = `position:absolute;left:${x}px;top:${y}px;width:${box.width + pad * 2}px;height:${box.height + pad * 2}px;border:3px solid #e11d48;border-radius:10px;box-shadow:0 0 0 4px rgba(225,29,72,.18)`;
    layer.appendChild(r);
    const b = document.createElement('div');
    const bx = opts.badge === 'right' ? x + box.width + pad * 2 - 14 : x - 14;
    b.textContent = n;
    b.style.cssText = `position:absolute;left:${bx}px;top:${y - 14}px;width:28px;height:28px;border-radius:50%;background:#e11d48;color:#fff;font:700 15px/28px Inter,Arial,sans-serif;text-align:center;box-shadow:0 2px 6px rgba(0,0,0,.3)`;
    layer.appendChild(b);
    if (label) {
      const l = document.createElement('div');
      l.textContent = label;
      const side = opts.side ?? 'right';
      let lx = side === 'right' ? x + box.width + pad * 2 + 10 : side === 'left' ? x - 10 : x;
      let ly = side === 'below' ? y + box.height + pad * 2 + 8 : side === 'above' ? y - 40 : y + (box.height + pad * 2) / 2 - 15;
      l.style.cssText = `position:absolute;top:${ly}px;max-width:${opts.width ?? 260}px;padding:5px 10px;border-radius:8px;background:#e11d48;color:#fff;font:600 13px/1.35 Inter,Arial,sans-serif;box-shadow:0 2px 8px rgba(0,0,0,.25);white-space:normal`;
      if (side === 'left') { l.style.right = (document.documentElement.scrollWidth - lx) + 'px'; } else { l.style.left = lx + 'px'; }
      layer.appendChild(l);
    }
  }, { box, n, label, opts });
}

export async function clearMarks(page) {
  await page.evaluate(() => document.getElementById('__marks')?.remove());
}

export async function shot(page, name, opts = {}) {
  fs.mkdirSync(new URL('./shots/', import.meta.url), { recursive: true });
  await page.screenshot({ path: new URL(`./shots/${name}.png`, import.meta.url).pathname.slice(1), fullPage: !!opts.full, clip: opts.clip });
  await clearMarks(page);
  console.log('saved', name);
}

/** Pick an option in the app's custom Select (button[role=combobox]). */
export async function pick(page, comboIndex, text) {
  await page.locator('button[role=combobox]').nth(comboIndex).click();
  await page.waitForTimeout(300);
  await page.locator('[role=option]').filter({ hasText: new RegExp(`^\\s*${text}\\s*$`) }).first().click();
  await page.waitForTimeout(300);
}


