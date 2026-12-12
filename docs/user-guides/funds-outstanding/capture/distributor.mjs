// Distributor pictures (also records one collection so the statements have something to show).
import { open, go, settle, mark, shot, pick } from './lib.mjs';
const { browser, page } = await open('9000000005');
const side = href => page.locator(`a[href="${href}"]`).first();

// D1 dashboard
await go(page, '/dashboard');
await mark(page, page.getByText('Owed to me', { exact: true }).locator('xpath=ancestor::*[self::a or self::div][2]'), 1);
await mark(page, page.getByText('Funds transferred', { exact: true }).locator('xpath=ancestor::div[2]'), 2);
await mark(page, page.getByText('I owe', { exact: true }).locator('xpath=ancestor::div[2]'), 3, '', { badge: 'right' });
await mark(page, page.locator('main').getByRole('link', { name: 'Outstanding' }).last(), 4, '', { badge: 'right' });
await shot(page, 'D1-dashboard');

// D3 Funds -> Outstanding (owed to me)
await go(page, '/s/Outstanding');
await mark(page, side('/s/Outstanding'), 1);
await mark(page, page.getByText('Owed to me', { exact: true }).last(), 2, '', { badge: 'right' });
await mark(page, page.getByText('Total outstanding', { exact: false }).first().locator('xpath=ancestor::div[2]'), 3);
const row = page.locator('tr', { hasText: 'Gupta Mobile Shop' }).first();
await mark(page, row.locator('td').nth(2), 4);
await mark(page, row.getByRole('button', { name: 'Open statement' }), 5);
await mark(page, row.getByRole('button', { name: 'Record a collection' }), 6, '', { badge: 'right' });
await mark(page, row.getByRole('button', { name: 'Send a reminder now' }), 7, '', { badge: 'right' });
await mark(page, page.locator('main').getByText('My outstanding', { exact: true }).first(), 8, '', { badge: 'right' });
await shot(page, 'D3-outstanding');

// D4 Collect dialog
await row.getByRole('button', { name: 'Record a collection' }).click();
await page.waitForTimeout(1200);
const amount = page.locator('input[type=number]').last();
await amount.fill('500');
const combos = page.locator('button[role=combobox]');
const recv = combos.nth(0), sub = combos.nth(1);
await sub.click(); await page.waitForTimeout(300);
await page.locator('[role=option]').filter({ hasText: /^\s*SBI\s*$/ }).first().click();
await page.waitForTimeout(300);
await page.getByText('Remark', { exact: true }).locator('xpath=following::input[1]').fill('Cash received at shop - demo');
await page.waitForTimeout(400);
await mark(page, amount, 1, '', { badge: 'right' });
await mark(page, recv, 2, '', { badge: 'right' });
await mark(page, sub, 3, '', { badge: 'right' });
await mark(page, page.getByText('Remark', { exact: true }).locator('xpath=following::input[1]'), 4, '', { badge: 'right' });
await mark(page, page.getByRole('button', { name: 'Record collection' }).last(), 5, '', { badge: 'right' });
await shot(page, 'D4-collect');
await page.getByRole('button', { name: 'Record collection' }).last().click();
await page.waitForTimeout(2500);
await settle(page);

// D5 statement of that retailer
await go(page, '/s/Outstanding');
await page.locator('tr', { hasText: 'Gupta Mobile Shop' }).first().getByRole('button', { name: 'Open statement' }).click();
await settle(page, 1500);
await page.getByText('This month', { exact: true }).click().catch(() => {});
await settle(page, 1200);
await mark(page, page.getByText('Outstanding now', { exact: false }).first().locator('xpath=ancestor::div[1]'), 1);
await mark(page, page.getByText('Collected in period', { exact: false }).first().locator('xpath=ancestor::div[1]'), 2, '', { badge: 'right' });
await mark(page, page.getByText('This month', { exact: true }), 3, '', { badge: 'right' });
await mark(page, page.locator('tbody tr').first(), 4);
await mark(page, page.getByRole('button', { name: 'Export CSV' }), 5, '', { badge: 'right' });
await mark(page, page.getByRole('button', { name: 'Record collection' }).first(), 6, '', { badge: 'right' });
await shot(page, 'D5-statement');

// D6 my outstanding (what I owe my upline)
await go(page, '/s/Outstanding');
await page.locator('main').getByText('My outstanding', { exact: true }).first().click();
await settle(page, 1500);
await mark(page, page.locator('main').getByText('My outstanding', { exact: true }).first(), 1, '', { badge: 'right' });
await shot(page, 'D6-my-outstanding', { full: true });

// D7 Reports -> Outstanding Report
await go(page, '/s/OutstandingReport');
await mark(page, side('/s/OutstandingReport'), 1);
await mark(page, page.getByText('My outstanding', { exact: true }).first().locator('xpath=ancestor::div[3]'), 2, '', { badge: 'right' });
await mark(page, page.getByText('Credit out', { exact: false }).first().locator('xpath=ancestor::div[3]'), 3);
await mark(page, page.locator('table').first(), 4);
await mark(page, page.getByRole('button', { name: 'Export' }).first(), 5, '', { badge: 'right' });
await shot(page, 'D7-outstanding-report', { full: true });

// D8 Reports -> Fund Report
await go(page, '/s/Fund/Report');
await mark(page, side('/s/Fund/Report'), 1);
await mark(page, page.getByText('From date', { exact: true }).locator('xpath=ancestor::div[1]'), 2, '', { badge: 'right' });
await mark(page, page.getByText('To date', { exact: true }).locator('xpath=ancestor::div[1]'), 3, '', { badge: 'right' });
await mark(page, page.getByText('Entity / user', { exact: true }).locator('xpath=ancestor::div[1]'), 4, '', { badge: 'right' });
await mark(page, page.getByRole('button', { name: 'Search' }).first(), 5, '', { badge: 'right' });
await mark(page, page.locator('tbody').first(), 6);
await mark(page, page.getByRole('button', { name: /Export/ }).first(), 7, '', { badge: 'right' });
await shot(page, 'D8-fund-report');

await browser.close();




