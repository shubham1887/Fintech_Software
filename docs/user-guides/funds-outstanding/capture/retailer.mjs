// Retailer pictures.
import { open, go, settle, mark, shot } from './lib.mjs';
const { browser, page } = await open('9000000009');
const side = href => page.locator(`a[href="${href}"]`).first();

// R1 dashboard
await go(page, '/dashboard');
await mark(page, page.getByText('Outstanding', { exact: true }).first().locator('xpath=ancestor::div[2]'), 1, '', { badge: 'right' });
await mark(page, page.getByText('Funds received', { exact: true }).first().locator('xpath=ancestor::div[2]'), 2, '', { badge: 'right' });
await mark(page, page.getByRole('button', { name: 'Request funds' }).or(page.getByRole('link', { name: 'Request funds' })).first(), 3, '', { badge: 'right' });
await shot(page, 'R1-dashboard');

// R2 Funds -> Outstanding (what I owe my distributor)
await go(page, '/s/Outstanding');
await page.getByText('This month', { exact: true }).click().catch(() => {});
await settle(page, 1200);
await mark(page, side('/s/Outstanding'), 1);
await mark(page, page.getByText('Outstanding now', { exact: false }).first().locator('xpath=ancestor::div[1]'), 2);
await mark(page, page.getByText('Collected in period', { exact: false }).first().locator('xpath=ancestor::div[1]'), 3, '', { badge: 'right' });
await mark(page, page.getByText('This month', { exact: true }), 4, '', { badge: 'right' });
await mark(page, page.locator('tbody').first(), 5);
await mark(page, page.getByRole('button', { name: 'Export CSV' }), 6, '', { badge: 'right' });
await shot(page, 'R2-outstanding');

// R3 Reports -> Fund Report
await go(page, '/s/Fund/Report');
await mark(page, side('/s/Fund/Report'), 1);
await mark(page, page.getByText('From date', { exact: true }).locator('xpath=ancestor::div[1]'), 2, '', { badge: 'right' });
await mark(page, page.getByText('To date', { exact: true }).locator('xpath=ancestor::div[1]'), 3, '', { badge: 'right' });
await mark(page, page.getByRole('button', { name: 'Search' }).first(), 4, '', { badge: 'right' });
await mark(page, page.locator('tbody').first(), 5);
await mark(page, page.getByRole('button', { name: /Export/ }).first(), 6, '', { badge: 'right' });
await shot(page, 'R3-fund-report');

// R4 Raise Fund Request (raw first)
await go(page, '/s/Fund/Request');
const field = t => page.locator('main label', { hasText: t }).first().locator('xpath=following::*[self::input or self::button or self::textarea][1]');
await mark(page, side('/s/Fund/Request'), 1);
await mark(page, field('Wallet'), 2, '', { badge: 'right' });
await mark(page, field('Request to'), 3, '', { badge: 'right' });
await mark(page, field('Mode'), 4, '', { badge: 'right' });
await mark(page, field('Amount'), 5, '', { badge: 'right' });
await mark(page, field('UTR'), 6, '', { badge: 'right' });
await mark(page, field('Remark'), 7, '', { badge: 'right' });
await mark(page, page.locator('main button[type=submit]').first(), 8, '', { badge: 'right' });
await shot(page, 'R4-fund-request', { full: true });console.log(JSON.stringify(await page.evaluate(() => [...document.querySelectorAll('main label')].map(l => l.textContent.trim()))));
await browser.close();

