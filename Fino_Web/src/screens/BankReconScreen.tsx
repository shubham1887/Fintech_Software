import { Fragment, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertTriangle, ArrowDown, ArrowDownLeft, ArrowUp, ArrowUpDown, ArrowUpRight, CheckCircle2, ChevronDown,
  ChevronLeft, ChevronRight, ChevronUp, CircleAlert, Download, FileText, Landmark, Link2, Link2Off, Search, Tag,
  Upload, Wallet, X,
} from 'lucide-react';
import { Link } from 'react-router-dom';
import { apiPost } from '@/lib/apiClient';
import { inr, dateOnly, apiDate } from '@/lib/format';
import { useCsvDownload } from '@/lib/exportAll';
import { cn } from '@/lib/cn';
import { bankMethodLabel } from '@/lib/gstDocs';
import { useToast } from '@/components/ui/Toast';
import { PageHeader } from '@/components/ui/PageHeader';
import { Card, CardBody } from '@/components/ui/Card';
import { Input } from '@/components/ui/Input';
import { Button } from '@/components/ui/Button';
import { Badge } from '@/components/ui/Badge';
import { EmptyState } from '@/components/ui/EmptyState';
import { Skeleton } from '@/components/ui/Skeleton';
import { Spinner } from '@/components/ui/Spinner';
import { StatTile, STAT_STRIP } from '@/components/ui/StatTile';
import { Autocomplete, type AutocompleteOption } from '@/components/ui/Autocomplete';
import { pickIcon } from '@/components/layout/iconMap';
import type { CustomScreenProps } from './registry';

interface BankAccountRow {
  BankAccountID: number;
  AccountName: string;
  BankName: string;
  AccountNumber: string;
  IsActive: boolean;
}

interface ImportRow {
  BankStatementImportID: number;
  BankAccountID: number;
  PeriodFrom: string;
  PeriodTo: string;
  FileName: string;
  Source: string;
  LineCount: number;
  TotalDebit: number;
  TotalCredit: number;
  ClosingBalance: number | null;
  Status: string;
  ImportedOn: string;
  UnmatchedLines: number;
}

interface ImportResult {
  BankStatementImportID: number;
  PeriodFrom: string;
  PeriodTo: string;
  LinesImported: number;
  SupersededPrevious: boolean;
  DetectedColumns: string;
  Warnings: string[];
}

interface ReconRow {
  Bucket: string;
  IsSaved?: boolean;
  BankStatementLineID: number | null;
  BankDate: string | null;
  Description: string;
  ReferenceNo: string;
  BankDebit: number;
  BankCredit: number;
  Category: string;
  Counterparty: string;
  DuplicateReason: string;
  AcctVoucherLineID: number | null;
  VoucherNo: string;
  VoucherDate: string | null;
  Narration: string;
  LedgerDebit: number;
  LedgerCredit: number;
  Variance: number;
  Method: string;
  DateGapDays: number;
  Resolution: string;
  ResolutionNote: string;
  Note: string;
  MatchedBy: string;
  MatchedOn: string | null;
}

interface ReconStatement {
  OpeningBalance: number | null;
  ClosingBalance: number | null;
  TotalCredit: number;
  TotalDebit: number;
  CreditCount: number;
  DebitCount: number;
  BalanceTies: boolean;
  BankNetMovement: number;
  NotInBooksIn: number;
  NotInBooksOut: number;
  NotInBankIn: number;
  NotInBankOut: number;
  AmountDifferences: number;
  MatchedOutsidePeriod: number;
  BooksNetMovementComputed: number;
  BooksNetMovement: number;
  Unexplained: number;
  SettledCount: number;
  SettledIn: number;
  SettledOut: number;
  PendingCount: number;
  PendingIn: number;
  PendingOut: number;
  AccountsOnLedger: number;
}

interface ReconResult {
  BankAccountName: string;
  PeriodFrom: string;
  PeriodTo: string;
  Tolerance: number;
  DateWindowDays: number;
  NoStatementImported: boolean;
  LedgerClosingBalance: number;
  CanWrite: boolean;
  Statement: ReconStatement;
  Rows: ReconRow[];
}

interface Parties {
  Providers: { ProviderID: number; ProviderName: string }[];
  Users: { UserID: number; Name: string; Code: string }[];
}

/** What a statement line can be, by the side of the statement it sits on. */
const CATEGORIES = [
  { value: 'PURCHASE', label: 'Provider purchase — stock / float bought', side: 'DEBIT' },
  { value: 'EXPENSE', label: 'Expense — rent, salary, bills', side: 'DEBIT' },
  { value: 'BANK_CHARGES', label: 'Bank charges', side: 'DEBIT' },
  { value: 'USER_FUND', label: "User fund — a retailer's deposit", side: 'CREDIT' },
  { value: 'SETTLEMENT', label: 'Settlement from a gateway', side: 'CREDIT' },
  { value: 'INTEREST', label: 'Interest credited', side: 'CREDIT' },
  { value: 'REFUND', label: 'Refund / reversal in', side: 'CREDIT' },
  { value: 'TRANSFER', label: 'Transfer between our own accounts', side: 'ANY' },
] as const;
const categoryLabel = (c: string) =>
  CATEGORIES.find((x) => x.value === c)?.label.split(' — ')[0] ?? c.replace(/_/g, ' ').toLowerCase();

/**
 * The five things a row can be, in the words an accountant uses. The API's four buckets do not
 * line up with them: "in bank, not in books" is two different states — explained by our own
 * records (a fund request, a purchase entry, a category) or still open — and only the second
 * needs anybody's attention.
 */
type Status = 'matched' | 'explained' | 'notInBooks' | 'notInBank' | 'differs';
const STATUS_META: Record<Status, { label: string; tone: 'success' | 'info' | 'danger' | 'warning'; help: string }> = {
  matched: { label: 'Matched', tone: 'success', help: 'On the statement and in the books, agreeing to the paisa.' },
  explained: { label: 'Explained', tone: 'info', help: 'Not posted to the bank ledger, but accounted for: an approved fund request, a provider purchase entry, or a category somebody chose.' },
  notInBooks: { label: 'Not in books', tone: 'danger', help: 'The bank shows it and nothing in our records explains it yet.' },
  notInBank: { label: 'Not in bank', tone: 'warning', help: 'Recorded in the books; the bank has not shown it. In transit if recent, a mistake if old.' },
  differs: { label: 'Amount differs', tone: 'danger', help: 'Paired, but the two amounts disagree.' },
};
const statusOf = (r: ReconRow): Status =>
  r.Bucket === 'Matched' ? 'matched'
    : r.Bucket === 'Mismatch' ? 'differs'
      : r.Bucket === 'MissingInBank' ? 'notInBank'
        : r.Resolution === 'Resolved' ? 'explained' : 'notInBooks';
const needsAttention = (s: Status) => s === 'notInBooks' || s === 'notInBank' || s === 'differs';

type Tab = 'all' | 'attention' | Status;
const TABS: [Tab, string][] = [
  ['all', 'All'], ['attention', 'Needs attention'], ['matched', 'Matched'], ['explained', 'Explained'],
  ['notInBooks', 'Not in books'], ['notInBank', 'Not in bank'], ['differs', 'Amount differs'],
];

type SortKey = 'date' | 'in' | 'out' | 'status';
const PAGE_SIZES = [25, 50, 100, 250];

const moneyIn = (r: ReconRow) => (r.BankStatementLineID ? r.BankCredit : r.LedgerDebit);
const moneyOut = (r: ReconRow) => (r.BankStatementLineID ? r.BankDebit : r.LedgerCredit);
const rowKey = (r: ReconRow) => `${r.BankStatementLineID ?? 'x'}-${r.AcctVoucherLineID ?? 'y'}`;
const accountLabel = (a: BankAccountRow) =>
  `${a.BankName && a.BankName !== a.AccountName ? `${a.BankName} — ` : ''}${a.AccountName}${a.AccountNumber ? ` (A/C …${a.AccountNumber.slice(-4)})` : ''}`;
const isActive = (im: ImportRow) => im.Status?.toLowerCase() === 'active';
const thisMonth = () => {
  const n = new Date();
  return { from: apiDate(new Date(n.getFullYear(), n.getMonth(), 1)), to: apiDate(n) };
};

const SELECT_CLS =
  'h-10 w-full rounded-lg border border-slate-300 bg-white px-3 text-sm text-slate-700 focus:border-brand-400 focus:outline-none';
const TH = 'px-3 py-2 text-left text-[11px] font-semibold uppercase tracking-wide text-slate-500';
const WRAP = '[overflow-wrap:anywhere]';

/**
 * Bank Reconciliation — one bank account, one period: the statement beside the books.
 *
 * The page opens on the account and the period of the latest statement uploaded, because that is
 * the reconciliation in progress; opening on "today" for the first account in the list showed an
 * empty table to everybody whose statement was for last month.
 *
 * Matches the engine can make on its own (the bank's reference found on a voucher, or the same
 * amount on the same day) are saved as soon as the period loads. Everything left is worked in the
 * table: open a line and either pair it with a book entry or say what it is, with a note.
 */
export function BankReconScreen({ def }: CustomScreenProps) {
  const downloadCsv = useCsvDownload();
  const toast = useToast();
  const qc = useQueryClient();

  const [accountId, setAccountId] = useState(0);
  const [draft, setDraft] = useState(thisMonth);
  const [applied, setApplied] = useState(thisMonth);
  const [tab, setTab] = useState<Tab>('all');
  const [direction, setDirection] = useState<'all' | 'in' | 'out'>('all');
  const [search, setSearch] = useState('');
  const [sort, setSort] = useState<{ key: SortKey; dir: 'asc' | 'desc' }>({ key: 'date', dir: 'asc' });
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(50);
  const [open, setOpen] = useState<{ key: string; mode: 'resolve' | 'unmatch' } | null>(null);
  const [uploadOpen, setUploadOpen] = useState(false);

  const accounts = useQuery({
    queryKey: ['bank-accounts'],
    queryFn: async (): Promise<BankAccountRow[]> => {
      const res = await apiPost<BankAccountRow[]>('BankAccount/Select', {});
      if (!res.ok) throw new Error(res.message || 'Could not load the bank accounts.');
      return res.data ?? [];
    },
  });

  // Every account's uploads in one read: it decides where the page opens, and feeds the
  // statement picker and the list at the bottom.
  const imports = useQuery({
    queryKey: ['bank-imports'],
    queryFn: async (): Promise<ImportRow[]> => {
      const res = await apiPost<ImportRow[]>('BankStatement/Select', { BankAccountID: 0 });
      if (!res.ok) throw new Error(res.message || 'Could not load the statement uploads.');
      return res.data ?? [];
    },
  });

  const setRange = (from: string, to: string) => {
    setDraft({ from, to });
    setApplied({ from, to });
    setPage(1);
    setOpen(null);
  };

  /** The period of an account's newest live statement, or this month when it has none. */
  const openOn = (id: number, list: ImportRow[]) => {
    const latest = list.find((im) => im.BankAccountID === id && isActive(im));
    if (latest) setRange(latest.PeriodFrom.slice(0, 10), latest.PeriodTo.slice(0, 10));
    else { const m = thisMonth(); setRange(m.from, m.to); }
  };

  useEffect(() => {
    if (accountId !== 0 || !accounts.data?.length || imports.isPending) return;
    const list = imports.data ?? [];
    // Newest upload first, so the first live one is the reconciliation in progress.
    const latest = list.find((im) => isActive(im) && accounts.data!.some((a) => a.BankAccountID === im.BankAccountID));
    const id = latest?.BankAccountID ?? accounts.data[0].BankAccountID;
    setAccountId(id);
    openOn(id, list);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [accounts.data, imports.data, imports.isPending, accountId]);

  const recon = useQuery({
    queryKey: ['bank-recon', accountId, applied.from, applied.to],
    enabled: accountId > 0,
    queryFn: async (): Promise<ReconResult> => {
      const res = await apiPost<ReconResult>('BankRecon/Preview', {
        BankAccountID: accountId, PeriodFrom: applied.from, PeriodTo: applied.to,
      });
      if (!res.ok || !res.data) throw new Error(res.message || 'The reconciliation could not be run.');
      return res.data;
    },
  });

  const result = recon.data;
  const st = result?.Statement;
  const mayWrite = result?.CanWrite === true;
  const rows = useMemo(() => result?.Rows ?? [], [result]);
  const loading = recon.isFetching && !result;

  const invalidate = () => {
    qc.invalidateQueries({ queryKey: ['bank-recon'] });
    qc.invalidateQueries({ queryKey: ['bank-imports'] });
  };

  // ── Matches the engine found are saved without anybody pressing a button ──────────────
  const commit = useMutation({
    mutationFn: async (found: number) => {
      const res = await apiPost<ReconResult>('BankRecon/Commit', {
        BankAccountID: accountId, PeriodFrom: applied.from, PeriodTo: applied.to,
      });
      if (!res.ok || !res.data) throw new Error(res.message || 'The matches could not be saved.');
      return found;
    },
    onSuccess: (found) => {
      toast.success(`${found} new match${found === 1 ? '' : 'es'} found and saved.`);
      invalidate();
    },
    onError: (e: Error) => toast.error(e.message),
  });

  const unsaved = rows.filter((r) => r.BankStatementLineID && r.AcctVoucherLineID && r.IsSaved === false).length;
  const autoDone = useRef('');
  useEffect(() => {
    const key = `${accountId}|${applied.from}|${applied.to}`;
    if (!mayWrite || !result || result.NoStatementImported || recon.isFetching) return;
    if (unsaved === 0 || autoDone.current === key || commit.isPending) return;
    autoDone.current = key;
    commit.mutate(unsaved);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [result, unsaved, mayWrite, recon.isFetching]);

  const unmatch = useMutation({
    mutationFn: async (v: { lineId: number; note: string }) => {
      const res = await apiPost('BankRecon/Unmatch', { BankStatementLineID: v.lineId, Note: v.note });
      if (!res.ok) throw new Error(res.message || 'The pairing could not be removed.');
    },
    onSuccess: () => {
      // The engine would otherwise pair the same two straight back on the next load.
      autoDone.current = `${accountId}|${applied.from}|${applied.to}`;
      toast.success('Unmatched — both sides are open again.');
      setOpen(null);
      invalidate();
    },
    onError: (e: Error) => toast.error(e.message),
  });

  const pair = useMutation({
    mutationFn: async (v: { lineId: number; ledgerId: number; note: string }) => {
      const res = await apiPost('BankRecon/Match', {
        BankStatementLineID: v.lineId, AcctVoucherLineID: v.ledgerId, Note: v.note,
      });
      if (!res.ok) throw new Error(res.message || 'The two lines could not be matched.');
    },
    onSuccess: () => { toast.success('Matched.'); setOpen(null); invalidate(); },
    onError: (e: Error) => toast.error(e.message),
  });

  // ── Filtering, sorting, paging ───────────────────────────────────────────────────────
  const counts = useMemo(() => {
    const c: Record<string, number> = { all: rows.length, attention: 0 };
    for (const r of rows) {
      const s = statusOf(r);
      c[s] = (c[s] ?? 0) + 1;
      if (needsAttention(s)) c.attention++;
    }
    return c;
  }, [rows]);

  const filtered = useMemo(() => {
    const q = search.trim().toLowerCase();
    const list = rows.filter((r) => {
      const s = statusOf(r);
      if (tab === 'attention' ? !needsAttention(s) : tab !== 'all' && s !== tab) return false;
      if (direction === 'in' && moneyIn(r) <= 0) return false;
      if (direction === 'out' && moneyOut(r) <= 0) return false;
      if (!q) return true;
      return [r.Description, r.ReferenceNo, r.Counterparty, categoryLabel(r.Category ?? ''), r.VoucherNo, r.Narration,
        r.ResolutionNote, r.Note, moneyIn(r) || '', moneyOut(r) || '']
        .some((v) => String(v ?? '').toLowerCase().includes(q));
    });
    const dir = sort.dir === 'asc' ? 1 : -1;
    const dateOf = (r: ReconRow) => new Date(r.BankDate ?? r.VoucherDate ?? 0).getTime();
    const order: Status[] = ['notInBooks', 'differs', 'notInBank', 'explained', 'matched'];
    return [...list].sort((a, b) => {
      switch (sort.key) {
        case 'in': return (moneyIn(a) - moneyIn(b)) * dir;
        case 'out': return (moneyOut(a) - moneyOut(b)) * dir;
        case 'status': return (order.indexOf(statusOf(a)) - order.indexOf(statusOf(b))) * dir || dateOf(a) - dateOf(b);
        default: return (dateOf(a) - dateOf(b)) * dir;
      }
    });
  }, [rows, tab, direction, search, sort]);

  useEffect(() => { setPage(1); }, [tab, direction, search, pageSize]);
  const pages = Math.max(1, Math.ceil(filtered.length / pageSize));
  const current = Math.min(page, pages);
  const visible = useMemo(() => filtered.slice((current - 1) * pageSize, current * pageSize), [filtered, current, pageSize]);
  const shownIn = useMemo(() => filtered.reduce((s, r) => s + moneyIn(r), 0), [filtered]);
  const shownOut = useMemo(() => filtered.reduce((s, r) => s + moneyOut(r), 0), [filtered]);

  // Book entries nothing has claimed yet — what an open statement line can be matched to.
  const openLedger = useMemo(() => rows.filter((r) => r.Bucket === 'MissingInBank' && r.AcctVoucherLineID), [rows]);

  /** Every row the filters match — not the page on screen. Names and words only, no record ids. */
  const download = () =>
    downloadCsv(
      filtered.map((r) => ({
        'Date': dateOnly(r.BankDate ?? r.VoucherDate),
        'Status': STATUS_META[statusOf(r)].label,
        'Bank Description': r.Description,
        'Bank Reference': r.ReferenceNo,
        'Money In': moneyIn(r) || '',
        'Money Out': moneyOut(r) || '',
        'Category': r.Category && r.Category !== 'UNCATEGORISED' ? categoryLabel(r.Category) : '',
        'Party': r.Counterparty,
        'Book Entry': r.VoucherNo,
        'Book Entry Date': r.VoucherDate ? dateOnly(r.VoucherDate) : '',
        'Book Narration': r.Narration,
        'Difference': r.Bucket === 'Mismatch' ? r.Variance : '',
        'Matched On': r.BankStatementLineID && r.AcctVoucherLineID ? bankMethodLabel(r.Method) : '',
        'Matched By': r.MatchedBy,
        'Explanation': r.ResolutionNote,
        'Note': r.Note,
        'Possible Duplicate': r.DuplicateReason,
      })),
      `bank-reconciliation-${(result?.BankAccountName ?? 'account').replace(/[^a-z0-9]+/gi, '-')}-${applied.from}-to-${applied.to}${tab !== 'all' ? `-${tab}` : ''}`,
    );

  const toggleSort = (key: SortKey) =>
    setSort((s) => (s.key === key ? { key, dir: s.dir === 'asc' ? 'desc' : 'asc' } : { key, dir: key === 'date' ? 'asc' : 'desc' }));
  const SortIcon = ({ k }: { k: SortKey }) =>
    sort.key !== k ? <ArrowUpDown className="ml-1 inline size-3 text-slate-300" />
      : sort.dir === 'asc' ? <ArrowUp className="ml-1 inline size-3 text-brand-600" /> : <ArrowDown className="ml-1 inline size-3 text-brand-600" />;

  if (accounts.isPending) {
    return <div className="flex min-h-[40vh] items-center justify-center"><Spinner className="size-6 text-brand-500" /></div>;
  }

  const noAccounts = (accounts.data?.length ?? 0) === 0;
  const accountImports = (imports.data ?? []).filter((im) => im.BankAccountID === accountId);
  const liveImports = accountImports.filter(isActive);
  const statementValue = liveImports.find(
    (im) => im.PeriodFrom.slice(0, 10) === applied.from && im.PeriodTo.slice(0, 10) === applied.to,
  )?.BankStatementImportID ?? 0;
  const pending = st?.PendingCount ?? 0;
  const colCount = mayWrite ? 7 : 6;
  const dirty = draft.from !== applied.from || draft.to !== applied.to;

  return (
    <div className="space-y-4">
      <PageHeader
        title={def.title}
        subtitle="The bank statement beside the books, for one account and one period"
        icon={pickIcon(def.title)}
        actions={!noAccounts && (
          <div className="flex flex-wrap gap-2">
            <Button variant="outline" size="sm" onClick={download} disabled={filtered.length === 0}>
              <Download className="size-4" />
              Export CSV
            </Button>
            {mayWrite && (
              <Button size="sm" onClick={() => setUploadOpen((o) => !o)}>
                <Upload className="size-4" />
                Upload statement
              </Button>
            )}
          </div>
        )}
      />

      {noAccounts ? (
        <Card>
          <CardBody>
            <EmptyState
              icon={Landmark}
              title="No bank account is set up"
              description="Bank accounts come from Payment Modes. Bring them in on Bank Setup, then upload a statement here."
              action={<Link to="/s/BankSetup" className="text-sm font-medium text-brand-600 underline">Open Bank Setup</Link>}
            />
          </CardBody>
        </Card>
      ) : (
        <>
          {uploadOpen && mayWrite && (
            <UploadPanel
              accountId={accountId}
              accountName={accountLabel(accounts.data!.find((a) => a.BankAccountID === accountId) ?? accounts.data![0])}
              onClose={() => setUploadOpen(false)}
              onImported={(r) => {
                setUploadOpen(false);
                autoDone.current = ''; // the new statement is matched as soon as it loads
                setRange(r.PeriodFrom.slice(0, 10), r.PeriodTo.slice(0, 10));
                invalidate();
              }}
            />
          )}

          {/* Filters: which account, which period */}
          <Card>
            <div className="grid gap-3 px-4 py-3 sm:grid-cols-2 lg:grid-cols-[minmax(0,1.5fr)_minmax(0,1.2fr)_150px_150px_auto] lg:items-end">
              <label className="flex min-w-0 flex-col gap-1.5">
                <span className="text-sm font-medium text-slate-700">Bank account</span>
                <select
                  className={SELECT_CLS}
                  value={String(accountId)}
                  onChange={(e) => {
                    const id = Number(e.target.value);
                    setAccountId(id);
                    openOn(id, imports.data ?? []);
                  }}
                >
                  {(accounts.data ?? []).map((a) => (
                    <option key={a.BankAccountID} value={a.BankAccountID}>{accountLabel(a)}</option>
                  ))}
                </select>
              </label>
              <label className="flex min-w-0 flex-col gap-1.5">
                <span className="text-sm font-medium text-slate-700">Statement</span>
                <select
                  className={SELECT_CLS}
                  value={String(statementValue)}
                  disabled={liveImports.length === 0}
                  onChange={(e) => {
                    const im = liveImports.find((x) => x.BankStatementImportID === Number(e.target.value));
                    if (im) setRange(im.PeriodFrom.slice(0, 10), im.PeriodTo.slice(0, 10));
                  }}
                >
                  <option value="0">{liveImports.length === 0 ? 'No statement uploaded' : 'Custom period'}</option>
                  {liveImports.map((im) => (
                    <option key={im.BankStatementImportID} value={im.BankStatementImportID}>
                      {`${dateOnly(im.PeriodFrom)} – ${dateOnly(im.PeriodTo)} · ${im.LineCount} lines`}
                    </option>
                  ))}
                </select>
              </label>
              <Input label="From" type="date" value={draft.from} max={draft.to} onChange={(e) => setDraft((d) => ({ ...d, from: e.target.value }))} />
              <Input label="To" type="date" value={draft.to} min={draft.from} onChange={(e) => setDraft((d) => ({ ...d, to: e.target.value }))} />
              <Button
                variant={dirty ? 'primary' : 'outline'}
                onClick={() => setRange(draft.from, draft.to)}
                loading={recon.isFetching}
                disabled={!draft.from || !draft.to || draft.to < draft.from}
              >
                Apply
              </Button>
            </div>
          </Card>

          {/* The period in six figures */}
          <div className={cn(STAT_STRIP, 'grid-cols-2 sm:grid-cols-3 lg:grid-cols-6')}>
            <StatTile label="Opening balance" value={st?.OpeningBalance == null ? '—' : inr(st.OpeningBalance)} icon={Landmark} tone="text-slate-500" loading={loading} />
            <StatTile label={`Money in · ${st?.CreditCount ?? 0}`} value={inr(st?.TotalCredit ?? 0)} icon={ArrowDownLeft} tone="text-success-600" loading={loading} />
            <StatTile label={`Money out · ${st?.DebitCount ?? 0}`} value={inr(st?.TotalDebit ?? 0)} icon={ArrowUpRight} tone="text-danger-600" loading={loading} />
            <StatTile label="Closing balance" value={st?.ClosingBalance == null ? '—' : inr(st.ClosingBalance)} icon={Wallet} tone="text-brand-600" loading={loading} />
            <StatTile label={`Reconciled · ${st?.SettledCount ?? 0} of ${rows.length}`} value={inr((st?.SettledIn ?? 0) + (st?.SettledOut ?? 0))} icon={CheckCircle2} tone="text-success-600" loading={loading} />
            <StatTile
              label={`Needs attention · ${pending}`}
              value={inr((st?.PendingIn ?? 0) + (st?.PendingOut ?? 0))}
              icon={CircleAlert}
              tone={pending === 0 ? 'text-success-600' : 'text-warning-600'}
              loading={loading}
            />
          </div>

          {/* One line saying where the period stands */}
          {result && !recon.isError && (
            result.NoStatementImported ? (
              <Notice tone="warning">
                <strong>No statement covers this period.</strong>{' '}
                {mayWrite ? 'Upload the bank statement' : 'Ask an admin to upload the bank statement'} for {dateOnly(applied.from)} – {dateOnly(applied.to)};
                until then the book entries below cannot be checked against the bank.
              </Notice>
            ) : !st?.BalanceTies ? (
              <Notice tone="warning">
                <strong>The statement does not add up for this period.</strong> Opening balance plus money in, less money out, does not reach the closing balance —
                the period cuts through a day, or lines are missing from the upload.
              </Notice>
            ) : pending === 0 ? (
              <Notice tone="success"><strong>Fully reconciled.</strong> Every statement line and every book entry in this period is matched or explained.</Notice>
            ) : (
              <Notice tone="info">
                <strong>{pending} of {rows.length} line{rows.length === 1 ? '' : 's'} still need attention.</strong>{' '}
                {mayWrite ? 'Open a line with Resolve to match it to a book entry or say what it is.' : 'You have read-only access to this page.'}
              </Notice>
            )
          )}

          <Card className="overflow-hidden">
            {/* Status tabs */}
            <div className="flex gap-1 overflow-x-auto border-b border-slate-100 px-3 py-2">
              {TABS.map(([key, label]) => (
                <button
                  key={key}
                  type="button"
                  onClick={() => setTab(key)}
                  title={key in STATUS_META ? STATUS_META[key as Status].help : undefined}
                  className={cn('inline-flex shrink-0 items-center gap-1.5 rounded-lg px-2.5 py-1.5 text-sm font-medium transition-colors',
                    tab === key ? 'bg-brand-50 text-brand-700' : 'text-slate-500 hover:bg-slate-50 hover:text-slate-700')}
                >
                  {label}
                  <span className={cn('rounded-full px-1.5 text-[11px] tabular-nums',
                    tab === key ? 'bg-brand-100 text-brand-700' : 'bg-slate-100 text-slate-500')}>{counts[key] ?? 0}</span>
                </button>
              ))}
            </div>

            {/* Search + direction */}
            <div className="flex flex-wrap items-center gap-2 border-b border-slate-100 px-3 py-2">
              <div className="min-w-0 flex-1 sm:max-w-sm">
                <Input
                  placeholder="Search description, reference, party, amount…"
                  leftIcon={<Search className="size-4" />}
                  value={search}
                  onChange={(e) => setSearch(e.target.value)}
                />
              </div>
              <select className={cn(SELECT_CLS, 'w-auto')} value={direction} onChange={(e) => setDirection(e.target.value as typeof direction)} aria-label="Direction">
                <option value="all">Money in and out</option>
                <option value="in">Money in only</option>
                <option value="out">Money out only</option>
              </select>
              {(tab !== 'all' || direction !== 'all' || search) && (
                <button type="button" onClick={() => { setTab('all'); setDirection('all'); setSearch(''); }}
                  className="inline-flex items-center gap-1 rounded-md px-2 py-1 text-xs font-medium text-slate-500 hover:bg-slate-100 hover:text-slate-700">
                  <X className="size-3.5" /> Clear filters
                </button>
              )}
              <span className="ml-auto text-xs tabular-nums text-slate-500">
                {filtered.length} line{filtered.length === 1 ? '' : 's'} · in {inr(shownIn)} · out {inr(shownOut)}
              </span>
            </div>

            {loading ? (
              <div className="space-y-2 p-4">{Array.from({ length: 8 }, (_, i) => <Skeleton key={i} className="h-9 w-full" />)}</div>
            ) : recon.isError ? (
              <CardBody>
                <EmptyState
                  icon={AlertTriangle}
                  title="The reconciliation could not be loaded"
                  description={(recon.error as Error).message}
                  action={<Button variant="outline" size="sm" onClick={() => recon.refetch()}>Try again</Button>}
                />
              </CardBody>
            ) : filtered.length === 0 ? (
              <CardBody>
                <EmptyState
                  icon={FileText}
                  title={rows.length > 0 ? 'Nothing matches these filters' : 'No movements in this period'}
                  description={rows.length > 0
                    ? 'Clear the filters to see every line of the period.'
                    : liveImports.length > 0
                      ? 'Neither the statement nor the books has a movement in this range. Pick the statement from the list above.'
                      : 'No statement has been uploaded for this account yet, and the books have no bank entry in this range.'}
                />
              </CardBody>
            ) : (
              <div className={cn('overflow-x-auto', recon.isFetching && 'opacity-60')}>
                <table className="w-full min-w-[1000px] table-fixed text-sm">
                  <colgroup>
                    <col className="w-[96px]" />
                    <col />
                    <col className="w-[112px]" />
                    <col className="w-[112px]" />
                    <col className="w-[21%]" />
                    <col className="w-[16%]" />
                    {mayWrite && <col className="w-[90px]" />}
                  </colgroup>
                  <thead>
                    <tr className="border-b border-slate-200 bg-slate-50/80">
                      <th className={cn(TH, 'cursor-pointer whitespace-nowrap pl-4')} onClick={() => toggleSort('date')}>Date<SortIcon k="date" /></th>
                      <th className={TH}>Bank statement</th>
                      <th className={cn(TH, 'cursor-pointer whitespace-nowrap text-right')} onClick={() => toggleSort('in')}>Money in<SortIcon k="in" /></th>
                      <th className={cn(TH, 'cursor-pointer whitespace-nowrap text-right')} onClick={() => toggleSort('out')}>Money out<SortIcon k="out" /></th>
                      <th className={TH}>Books</th>
                      <th className={cn(TH, 'cursor-pointer whitespace-nowrap')} onClick={() => toggleSort('status')}>Status<SortIcon k="status" /></th>
                      {mayWrite && <th className={cn(TH, 'pr-4 text-right')}>Action</th>}
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-slate-100">
                    {visible.map((r) => {
                      const key = rowKey(r);
                      const status = statusOf(r);
                      const expanded = open?.key === key;
                      const paired = !!(r.BankStatementLineID && r.AcctVoucherLineID);
                      const canResolve = mayWrite && r.Bucket === 'MissingInBooks' && !!r.BankStatementLineID;
                      const onBank = !!r.BankStatementLineID;
                      return (
                        <Fragment key={key}>
                          <tr className={cn('align-top transition-colors', expanded ? 'bg-brand-50/40' : 'hover:bg-slate-50/70')}>
                            <td className="whitespace-nowrap py-2.5 pl-4 pr-3 tabular-nums text-slate-700">
                              {dateOnly(r.BankDate ?? r.VoucherDate) || '—'}
                            </td>
                            <td className="px-3 py-2.5">
                              {onBank ? (
                                <>
                                  <div className={cn('text-slate-800', WRAP)}>{r.Description || '—'}</div>
                                  {r.Counterparty && <div className={cn('text-xs font-medium text-slate-600', WRAP)}>{r.Counterparty}</div>}
                                  <div className="mt-0.5 flex flex-wrap items-center gap-1.5 text-xs text-slate-500">
                                    {r.ReferenceNo && <span className={cn('font-mono', WRAP)}>Ref {r.ReferenceNo}</span>}
                                    {r.Category && r.Category !== 'UNCATEGORISED' && (
                                      <span className="rounded bg-slate-100 px-1.5 py-0.5 text-[11px] text-slate-600">{categoryLabel(r.Category)}</span>
                                    )}
                                    {r.DuplicateReason && (
                                      <span title={r.DuplicateReason} className="cursor-help"><Badge tone="warning">Possible duplicate</Badge></span>
                                    )}
                                  </div>
                                </>
                              ) : (
                                <span className="text-xs italic text-slate-400">Not on the statement</span>
                              )}
                            </td>
                            <td className="whitespace-nowrap px-3 py-2.5 text-right font-medium tabular-nums text-success-700">
                              {moneyIn(r) > 0 ? inr(moneyIn(r)) : ''}
                            </td>
                            <td className="whitespace-nowrap px-3 py-2.5 text-right font-medium tabular-nums text-slate-800">
                              {moneyOut(r) > 0 ? inr(moneyOut(r)) : ''}
                            </td>
                            <td className="px-3 py-2.5">
                              {r.VoucherNo ? (
                                <>
                                  <div className="text-xs font-semibold text-slate-800">
                                    <span className={paired || !onBank ? 'font-mono' : undefined}>{r.VoucherNo}</span>
                                    {r.VoucherDate && <span className="font-normal text-slate-500"> · {dateOnly(r.VoucherDate)}</span>}
                                  </div>
                                  <div className={cn('text-xs text-slate-500', WRAP)}>{r.Narration || 'No narration'}</div>
                                  {status === 'differs' && (
                                    <div className="text-xs text-danger-600">Books show {inr(Math.abs(r.LedgerDebit - r.LedgerCredit))}</div>
                                  )}
                                </>
                              ) : !onBank && r.Counterparty ? (
                                <span className={cn('text-slate-700', WRAP)}>{r.Counterparty}</span>
                              ) : <span className="text-slate-300">—</span>}
                            </td>
                            <td className="px-3 py-2.5"><StatusCell r={r} status={status} /></td>
                            {mayWrite && (
                              <td className="whitespace-nowrap py-2.5 pl-2 pr-4 text-right">
                                {paired ? (
                                  <RowButton active={expanded} onClick={() => setOpen(expanded ? null : { key, mode: 'unmatch' })} muted>
                                    <Link2Off className="size-3.5" /> Unmatch
                                  </RowButton>
                                ) : canResolve ? (
                                  <RowButton active={expanded} onClick={() => setOpen(expanded ? null : { key, mode: 'resolve' })}>
                                    {status === 'explained' ? 'Change' : 'Resolve'}
                                    {expanded ? <ChevronUp className="size-3.5" /> : <ChevronDown className="size-3.5" />}
                                  </RowButton>
                                ) : null}
                              </td>
                            )}
                          </tr>
                          {expanded && open?.mode === 'resolve' && canResolve && (
                            <tr className="bg-brand-50/30">
                              <td colSpan={colCount} className="px-4 pb-4 pt-1">
                                <ResolvePanel
                                  row={r}
                                  candidates={openLedger}
                                  pairing={pair.isPending}
                                  onPair={(ledgerId, note) => pair.mutate({ lineId: r.BankStatementLineID!, ledgerId, note })}
                                  onSaved={() => { setOpen(null); invalidate(); }}
                                  onClose={() => setOpen(null)}
                                />
                              </td>
                            </tr>
                          )}
                          {expanded && open?.mode === 'unmatch' && paired && (
                            <tr className="bg-brand-50/30">
                              <td colSpan={colCount} className="px-4 pb-4 pt-1">
                                <UnmatchPanel
                                  busy={unmatch.isPending}
                                  onConfirm={(note) => unmatch.mutate({ lineId: r.BankStatementLineID!, note })}
                                  onClose={() => setOpen(null)}
                                />
                              </td>
                            </tr>
                          )}
                        </Fragment>
                      );
                    })}
                  </tbody>
                </table>
              </div>
            )}

            {filtered.length > 0 && !loading && !recon.isError && (
              <div className="flex flex-wrap items-center justify-between gap-2 border-t border-slate-100 px-4 py-2 text-xs text-slate-500">
                <span className="tabular-nums">
                  {(current - 1) * pageSize + 1}–{Math.min(current * pageSize, filtered.length)} of {filtered.length}
                </span>
                <div className="flex items-center gap-2">
                  <label className="flex items-center gap-1.5">
                    Rows
                    <select className="h-8 rounded-md border border-slate-300 bg-white px-1.5 text-xs text-slate-700" value={pageSize} onChange={(e) => setPageSize(Number(e.target.value))}>
                      {PAGE_SIZES.map((n) => <option key={n} value={n}>{n}</option>)}
                    </select>
                  </label>
                  <button type="button" aria-label="Previous page" disabled={current <= 1} onClick={() => setPage(current - 1)}
                    className="grid size-8 place-items-center rounded-md border border-slate-300 text-slate-600 hover:bg-slate-50 disabled:opacity-40">
                    <ChevronLeft className="size-4" />
                  </button>
                  <span className="tabular-nums">Page {current} of {pages}</span>
                  <button type="button" aria-label="Next page" disabled={current >= pages} onClick={() => setPage(current + 1)}
                    className="grid size-8 place-items-center rounded-md border border-slate-300 text-slate-600 hover:bg-slate-50 disabled:opacity-40">
                    <ChevronRight className="size-4" />
                  </button>
                </div>
              </div>
            )}
          </Card>

          <div className="grid gap-4 xl:grid-cols-2">
            {result && st && !result.NoStatementImported && <ClosingSummary result={result} st={st} from={applied.from} to={applied.to} />}

            <Card className="overflow-hidden">
              <div className="border-b border-slate-100 px-4 py-2.5 text-sm font-semibold text-slate-800">Statements uploaded for this account</div>
              {imports.isPending ? (
                <div className="space-y-2 p-4"><Skeleton className="h-8 w-full" /><Skeleton className="h-8 w-full" /></div>
              ) : accountImports.length === 0 ? (
                <CardBody>
                  <EmptyState
                    icon={Upload}
                    title="No statement uploaded yet"
                    description={mayWrite ? 'Use "Upload statement" above with the CSV or Excel file from the bank.' : 'An admin uploads the bank statement; it then appears here.'}
                  />
                </CardBody>
              ) : (
                <div className="overflow-x-auto">
                  <table className="w-full min-w-[520px] text-sm">
                    <thead>
                      <tr className="border-b border-slate-200 bg-slate-50/80">
                        <th className={cn(TH, 'pl-4')}>Statement</th>
                        <th className={cn(TH, 'text-right')}>Lines</th>
                        <th className={cn(TH, 'text-right')}>Money in</th>
                        <th className={cn(TH, 'text-right')}>Money out</th>
                        <th className={cn(TH, 'pr-4')}>Status</th>
                      </tr>
                    </thead>
                    <tbody className="divide-y divide-slate-100">
                      {accountImports.map((im) => {
                        const live = isActive(im);
                        return (
                          <tr key={im.BankStatementImportID}
                            className={cn(live && 'cursor-pointer hover:bg-slate-50', im.BankStatementImportID === statementValue && 'bg-brand-50/40')}
                            title={live ? 'Show this statement' : 'Replaced by a later upload'}
                            onClick={() => live && setRange(im.PeriodFrom.slice(0, 10), im.PeriodTo.slice(0, 10))}>
                            <td className="py-2 pl-4 pr-3">
                              <div className="whitespace-nowrap text-slate-700">{dateOnly(im.PeriodFrom)} – {dateOnly(im.PeriodTo)}</div>
                              <div className={cn('text-[11px] text-slate-400', WRAP)}>{im.FileName || im.Source} · uploaded {dateOnly(im.ImportedOn)}</div>
                            </td>
                            <td className="px-3 py-2 text-right tabular-nums text-slate-700">{im.LineCount}</td>
                            <td className="whitespace-nowrap px-3 py-2 text-right tabular-nums text-slate-700">{inr(im.TotalCredit)}</td>
                            <td className="whitespace-nowrap px-3 py-2 text-right tabular-nums text-slate-700">{inr(im.TotalDebit)}</td>
                            <td className="py-2 pl-3 pr-4"><Badge tone={live ? 'success' : 'neutral'}>{live ? 'In use' : 'Replaced'}</Badge></td>
                          </tr>
                        );
                      })}
                    </tbody>
                  </table>
                </div>
              )}
            </Card>
          </div>
        </>
      )}
    </div>
  );
}

function Notice({ tone, children }: { tone: 'success' | 'warning' | 'info'; children: ReactNode }) {
  const cls = {
    success: 'border-success-500/25 bg-success-50 text-success-700',
    warning: 'border-warning-500/30 bg-warning-50 text-warning-700',
    info: 'border-info-500/25 bg-info-50 text-info-700',
  }[tone];
  const Icon = tone === 'success' ? CheckCircle2 : tone === 'warning' ? AlertTriangle : CircleAlert;
  return (
    <div className={cn('flex gap-2.5 rounded-lg border px-3.5 py-2.5 text-sm', cls)}>
      <Icon className="mt-0.5 size-4 shrink-0" />
      <p>{children}</p>
    </div>
  );
}

function RowButton({ active, muted, onClick, children }: { active: boolean; muted?: boolean; onClick: () => void; children: ReactNode }) {
  return (
    <button
      type="button"
      onClick={onClick}
      className={cn('inline-flex items-center gap-1 rounded-md px-2 py-1 text-xs font-medium',
        active ? 'bg-brand-100 text-brand-700'
          : muted ? 'text-slate-500 hover:bg-slate-100 hover:text-danger-600' : 'text-brand-600 hover:bg-brand-50')}
    >
      {children}
    </button>
  );
}

/** The status, then — in small type — how it got there and anything a person wrote about it. */
function StatusCell({ r, status }: { r: ReconRow; status: Status }) {
  const meta = STATUS_META[status];
  const paired = !!(r.BankStatementLineID && r.AcctVoucherLineID);
  const how = status === 'differs' ? `Differs by ${inr(Math.abs(r.Variance))}`
    : paired ? `${r.Method.toLowerCase() === 'manual' ? 'Matched by hand' : `On ${bankMethodLabel(r.Method)}`}${r.MatchedBy && r.Method.toLowerCase() === 'manual' ? ` · ${r.MatchedBy}` : ''}${r.DateGapDays > 0 ? ` · ${r.DateGapDays}d apart` : ''}`
      // "Needs a category" on every open line is the badge said twice; only a specific reason earns the space.
      : /^Needs a category/i.test(r.ResolutionNote) ? '' : r.ResolutionNote;
  return (
    <div className="flex flex-col items-start gap-0.5">
      <span title={meta.help}><Badge tone={meta.tone}>{meta.label}</Badge></span>
      {how && (
        <span className={cn('text-[11px] leading-snug text-slate-500', WRAP)}>
          {how}
          {status === 'notInBooks' && /purchase entry/i.test(r.ResolutionNote) && (
            <> · <Link to="/s/AddPurchase" className="text-brand-600 underline">record it</Link></>
          )}
        </span>
      )}
      {r.Note && <span className={cn('text-[11px] italic leading-snug text-slate-600', WRAP)}>“{r.Note}”</span>}
    </div>
  );
}

/**
 * The closing summary: why the bank's movement for the period and the books' movement differ, one
 * reason per line, ending on the books' own figure. It is a statement of the period, not of the
 * balances — the bank ledger here has no opening balance brought forward, so comparing two
 * closing balances would report a difference nobody could act on.
 */
function ClosingSummary({ result, st, from, to }: { result: ReconResult; st: ReconStatement; from: string; to: string }) {
  const signed = (n: number) => `${n < 0 ? '−' : ''}${inr(Math.abs(n))}`;
  const lines: { label: string; hint?: string; amount: number; strong?: boolean }[] = [
    { label: 'Net movement as per bank statement', hint: `${inr(st.TotalCredit)} in, ${inr(st.TotalDebit)} out`, amount: st.BankNetMovement, strong: true },
    { label: 'Less: received in bank, not in books', amount: -st.NotInBooksIn },
    { label: 'Add: paid from bank, not in books', amount: st.NotInBooksOut },
    { label: 'Add: receipts in books, not yet in bank', amount: st.NotInBankIn },
    { label: 'Less: payments in books, not yet in bank', amount: -st.NotInBankOut },
  ];
  if (Math.abs(st.AmountDifferences) >= 0.005) lines.push({ label: 'Less: amount differences on matched pairs', amount: -st.AmountDifferences });
  if (Math.abs(st.MatchedOutsidePeriod) >= 0.005) {
    lines.push({ label: 'Book entries matched across the period edge', hint: 'Dated just outside this period, or matched to another statement', amount: st.MatchedOutsidePeriod });
  }
  lines.push({ label: 'Net movement as per books', hint: 'Bank ledger entries dated in this period', amount: st.BooksNetMovementComputed, strong: true });
  const tied = Math.abs(st.Unexplained) < 0.05;

  return (
    <Card className="overflow-hidden">
      <div className="flex flex-wrap items-center justify-between gap-2 border-b border-slate-100 px-4 py-2.5">
        <div>
          <p className="text-sm font-semibold text-slate-800">Closing summary</p>
          <p className="text-xs text-slate-500">{result.BankAccountName} · {dateOnly(from)} – {dateOnly(to)}</p>
        </div>
        <Badge tone={tied ? 'success' : 'danger'}>{tied ? 'Ties to the books' : `Unexplained ${inr(Math.abs(st.Unexplained))}`}</Badge>
      </div>
      <table className="w-full text-sm">
        <tbody className="divide-y divide-slate-100">
          {lines.map((l) => (
            <tr key={l.label} className={l.strong ? 'bg-slate-50/70' : undefined}>
              <td className={cn('py-2 pl-4 pr-3', l.strong ? 'font-semibold text-slate-800' : 'text-slate-600')}>
                {l.label}
                {l.hint && <div className="text-[11px] font-normal text-slate-400">{l.hint}</div>}
              </td>
              <td className={cn('whitespace-nowrap py-2 pl-3 pr-4 text-right align-top tabular-nums',
                l.strong ? 'font-semibold text-slate-900' : 'text-slate-700')}>{signed(l.amount)}</td>
            </tr>
          ))}
        </tbody>
      </table>
      <div className="grid grid-cols-2 gap-px border-t border-slate-100 bg-slate-100 text-xs sm:grid-cols-4">
        {[
          ['Statement opening', st.OpeningBalance == null ? '—' : inr(st.OpeningBalance)],
          ['Statement closing', st.ClosingBalance == null ? '—' : inr(st.ClosingBalance)],
          ['Books balance', inr(result.LedgerClosingBalance)],
          ['Still open', `${st.PendingCount} line${st.PendingCount === 1 ? '' : 's'}`],
        ].map(([k, v]) => (
          <div key={k} className="bg-white px-4 py-2">
            <p className="text-[10px] font-medium uppercase tracking-wide text-slate-400">{k}</p>
            <p className="font-semibold tabular-nums text-slate-800">{v}</p>
          </div>
        ))}
      </div>
      <p className="border-t border-slate-100 px-4 py-2 text-[11px] leading-relaxed text-slate-500">
        {st.AccountsOnLedger > 1
          ? `Books balance is the bank ledger's balance on ${dateOnly(to)}, shared by ${st.AccountsOnLedger} bank accounts, so it is not comparable to this one statement. `
          : `Books balance is the bank ledger's balance on ${dateOnly(to)}. `}
        Amounts match within ₹{result.Tolerance}; dates may differ by up to {result.DateWindowDays} days.
      </p>
    </Card>
  );
}

function NoteField({ value, onChange, placeholder }: { value: string; onChange: (v: string) => void; placeholder: string }) {
  return (
    <input
      type="text"
      maxLength={300}
      value={value}
      onChange={(e) => onChange(e.target.value)}
      placeholder={placeholder}
      className="h-9 w-full rounded-lg border border-slate-300 bg-white px-2.5 text-sm text-slate-700 placeholder:text-slate-400 focus:border-brand-400 focus:outline-none"
    />
  );
}

/** Breaking a pairing asks why, because the reason is the only record that it was ever wrong. */
function UnmatchPanel({ busy, onConfirm, onClose }: { busy: boolean; onConfirm: (note: string) => void; onClose: () => void }) {
  const [note, setNote] = useState('');
  return (
    <div className="flex flex-wrap items-end gap-2 rounded-xl border border-slate-200 bg-white p-3 shadow-sm">
      <label className="flex min-w-[240px] flex-1 flex-col gap-1">
        <span className="text-xs font-medium text-slate-600">Why is this pairing wrong? <span className="font-normal text-slate-400">(optional, kept on record)</span></span>
        <NoteField value={note} onChange={setNote} placeholder="e.g. belongs to the payment of the 14th" />
      </label>
      <Button size="sm" variant="ghost" onClick={onClose}>Keep matched</Button>
      <Button size="sm" variant="danger" loading={busy} onClick={() => onConfirm(note.trim())}>
        <Link2Off className="size-3.5" /> Unmatch
      </Button>
    </div>
  );
}

/**
 * Worked under the line itself: the book entries it could be (closest amount first), and — if
 * none of them — what the line is. One note serves both, and nothing opens on top of the table.
 */
function ResolvePanel({
  row, candidates, pairing, onPair, onSaved, onClose,
}: {
  row: ReconRow;
  candidates: ReconRow[];
  pairing: boolean;
  onPair: (ledgerId: number, note: string) => void;
  onSaved: () => void;
  onClose: () => void;
}) {
  const toast = useToast();
  const side = row.BankDebit > 0 ? 'DEBIT' : 'CREDIT';
  const amount = row.BankCredit - row.BankDebit;
  const bankDate = new Date(row.BankDate ?? 0).getTime();
  const signedOf = (c: ReconRow) => c.LedgerDebit - c.LedgerCredit;

  // Same direction of money only, ranked by how close the amount is, then the date.
  const ranked = useMemo(() => candidates
    .filter((c) => Math.sign(signedOf(c)) === Math.sign(amount))
    .map((c) => ({
      c,
      diff: Math.abs(signedOf(c) - amount),
      gap: Math.round(Math.abs(new Date(c.VoucherDate ?? 0).getTime() - bankDate) / 86_400_000),
    }))
    .sort((a, b) => a.diff - b.diff || a.gap - b.gap)
    .slice(0, 6), [candidates, amount, bankDate]);

  const options = CATEGORIES.filter((c) => c.side === side || c.side === 'ANY');
  const [category, setCategory] = useState<string>(row.Category && row.Category !== 'UNCATEGORISED' ? row.Category : options[0].value);
  const [providerId, setProviderId] = useState('');
  const [userId, setUserId] = useState<string | number>('');
  const [clearDup, setClearDup] = useState(false);
  const [note, setNote] = useState(row.Note ?? '');

  // Names only, from the reconciliation's own endpoint: the desk has no grant on the provider
  // master or the user list, so reading those left both pickers empty for an accountant.
  const parties = useQuery({
    queryKey: ['bank-parties'], staleTime: 300_000,
    queryFn: async (): Promise<Parties> => {
      const res = await apiPost<Parties>('BankSetup/Parties', {});
      if (!res.ok || !res.data) throw new Error(res.message || 'Could not load providers and users.');
      return res.data;
    },
  });
  const providers = parties.data?.Providers ?? [];
  const usersLoading = parties.isLoading;
  const userOptions: AutocompleteOption[] = useMemo(
    () => (parties.data?.Users ?? []).map((u) => ({ value: String(u.UserID), label: u.Name || '—', sublabel: u.Code || undefined })),
    [parties.data],
  );

  const save = useMutation({
    mutationFn: () => apiPost('BankSetup/SetLineCategory', {
      BankStatementLineID: row.BankStatementLineID,
      Category: category,
      ProviderID: category === 'PURCHASE' ? Number(providerId || 0) : 0,
      CounterpartyUserID: category === 'USER_FUND' ? Number(userId || 0) : 0,
      ClearDuplicateFlag: clearDup,
      Note: note.trim(),
    }),
    onSuccess: (res) => {
      if (!res.ok) { toast.error(res.message || 'The line could not be saved.'); return; }
      toast.success('Saved.');
      onSaved();
    },
    onError: (e: Error) => toast.error(e.message),
  });

  const head = 'text-xs font-semibold uppercase tracking-wide text-slate-500';

  return (
    <div className="rounded-xl border border-brand-100 bg-white p-3 shadow-sm">
      <div className="mb-3 flex items-end gap-2">
        <label className="flex min-w-0 flex-1 flex-col gap-1">
          <span className="text-xs font-medium text-slate-600">Note <span className="font-normal text-slate-400">(optional — saved with whichever you choose below)</span></span>
          <NoteField value={note} onChange={setNote} placeholder="e.g. confirmed with the bank on call; opening capital from the director" />
        </label>
        <button type="button" onClick={onClose} className="grid size-9 shrink-0 place-items-center rounded-lg text-slate-400 hover:bg-slate-100 hover:text-slate-600" aria-label="Close">
          <X className="size-4" />
        </button>
      </div>

      <div className="grid gap-4 lg:grid-cols-[1.4fr_1fr]">
        {/* Match to a book entry */}
        <div className="min-w-0">
          <p className={cn(head, 'mb-2')}>Match to a book entry</p>
          {ranked.length === 0 ? (
            <p className="rounded-lg border border-dashed border-slate-200 px-3 py-4 text-center text-xs text-slate-500">
              No unmatched {side === 'CREDIT' ? 'receipt' : 'payment'} in the bank ledger for this period. If the books simply do not have
              this movement, say what it is on the right.
            </p>
          ) : (
            <div className="overflow-x-auto">
              <table className="w-full min-w-[420px] text-xs">
                <thead>
                  <tr className="text-left text-[11px] uppercase tracking-wide text-slate-400">
                    <th className="py-1 pr-2 font-medium">Book entry</th>
                    <th className="py-1 pr-2 font-medium">Date</th>
                    <th className="py-1 pr-2 text-right font-medium">Amount</th>
                    <th className="py-1 pr-2 text-right font-medium">Difference</th>
                    <th className="py-1" />
                  </tr>
                </thead>
                <tbody className="divide-y divide-slate-100">
                  {ranked.map(({ c, diff, gap }) => (
                    <tr key={c.AcctVoucherLineID!} className="align-top">
                      <td className="py-1.5 pr-2">
                        <div className="font-mono font-semibold text-slate-700">{c.VoucherNo}</div>
                        <div className={cn('text-slate-500', WRAP)}>{c.Narration || '—'}</div>
                      </td>
                      <td className="whitespace-nowrap py-1.5 pr-2 text-slate-600">
                        {c.VoucherDate ? dateOnly(c.VoucherDate) : '—'}{gap > 0 && <span className="text-slate-400"> · {gap}d</span>}
                      </td>
                      <td className="whitespace-nowrap py-1.5 pr-2 text-right tabular-nums text-slate-700">{inr(Math.abs(signedOf(c)))}</td>
                      <td className={cn('whitespace-nowrap py-1.5 pr-2 text-right tabular-nums', diff < 0.05 ? 'text-success-600' : 'text-warning-600')}>
                        {diff < 0.05 ? 'Exact' : inr(diff)}
                      </td>
                      <td className="py-1.5 text-right">
                        <Button size="sm" variant={diff < 0.05 ? 'primary' : 'outline'} loading={pairing} onClick={() => onPair(c.AcctVoucherLineID!, note.trim())}>
                          <Link2 className="size-3.5" /> Match
                        </Button>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </div>

        {/* Or: say what it is */}
        <div className="min-w-0 lg:border-l lg:border-slate-100 lg:pl-4">
          <p className={cn(head, 'mb-2')}>Or say what it is</p>
          <div className="space-y-2">
            <select className={cn(SELECT_CLS, 'h-9')} value={category} onChange={(e) => setCategory(e.target.value)} aria-label="Category">
              {options.map((c) => <option key={c.value} value={c.value}>{c.label}</option>)}
            </select>
            {category === 'PURCHASE' && (
              <>
                <select className={cn(SELECT_CLS, 'h-9')} value={providerId} onChange={(e) => setProviderId(e.target.value)} aria-label="Provider">
                  <option value="">Choose the provider…</option>
                  {providers.map((p) => <option key={p.ProviderID} value={p.ProviderID}>{p.ProviderName}</option>)}
                </select>
                <p className="text-[11px] text-slate-500">
                  Stays open until a matching entry exists on <Link to="/s/AddPurchase" className="text-brand-600 underline">Provider Purchases</Link>.
                </p>
              </>
            )}
            {category === 'USER_FUND' && (
              <Autocomplete label="" placeholder="Whose deposit is this?" options={userOptions} value={userId} loading={usersLoading} onChange={(v) => setUserId(v)} />
            )}
            {row.DuplicateReason && (
              <label className="flex items-start gap-2 text-xs text-slate-600">
                <input type="checkbox" checked={clearDup} onChange={(e) => setClearDup(e.target.checked)} className="mt-0.5 size-3.5 rounded border-slate-300" />
                <span className={WRAP}>Not a duplicate — I have checked. <span className="text-slate-400">{row.DuplicateReason}</span></span>
              </label>
            )}
            <div className="flex justify-end">
              <Button size="sm" onClick={() => save.mutate()} loading={save.isPending} disabled={category === 'PURCHASE' && !providerId}>
                <Tag className="size-3.5" /> Save
              </Button>
            </div>
          </div>
        </div>
      </div>
    </div>
  );
}

/** Statement upload, opened in place above the filters. */
function UploadPanel({
  accountId, accountName, onClose, onImported,
}: { accountId: number; accountName: string; onClose: () => void; onImported: (r: ImportResult) => void }) {
  const toast = useToast();
  const [csv, setCsv] = useState('');
  const [xlsxB64, setXlsxB64] = useState('');
  const [fileName, setFileName] = useState('');
  const [paste, setPaste] = useState(false);

  const onPickFile = async (file: File | undefined) => {
    if (!file) return;
    setFileName(file.name);
    try {
      if (/\.xlsx?$/i.test(file.name)) {
        const bytes = new Uint8Array(await file.arrayBuffer());
        let binary = '';
        for (let i = 0; i < bytes.length; i += 8192) binary += String.fromCharCode(...bytes.subarray(i, i + 8192));
        setXlsxB64(btoa(binary));
        setCsv('');
      } else {
        setCsv(await file.text());
        setXlsxB64('');
      }
    } catch {
      toast.error('That file could not be read.');
    }
  };

  const upload = useMutation({
    mutationFn: async (): Promise<ImportResult> => {
      const isXlsx = xlsxB64.length > 0;
      const res = await apiPost<ImportResult>('BankStatement/Import', {
        BankAccountID: accountId, Content: isXlsx ? xlsxB64 : csv, Source: isXlsx ? 'XLSX' : 'CSV', FileName: fileName,
      });
      if (!res.ok || !res.data) throw new Error(res.message || 'The statement could not be imported.');
      return res.data;
    },
    onSuccess: (r) => {
      toast.success(`Imported ${r.LinesImported} line(s), ${dateOnly(r.PeriodFrom)} to ${dateOnly(r.PeriodTo)}.`);
      if (r.DetectedColumns) toast.info(`Columns read as: ${r.DetectedColumns}`);
      if (r.SupersededPrevious) toast.info('An earlier statement for the same dates was replaced.');
      (r.Warnings ?? []).slice(0, 4).forEach((w) => toast.info(w));
      onImported(r);
    },
    onError: (e: Error) => toast.error(e.message),
  });

  const ready = csv.trim().length > 0 || xlsxB64.length > 0;

  return (
    <Card>
      <CardBody className="space-y-3">
        <div className="flex items-start justify-between gap-3">
          <div className="min-w-0">
            <p className="text-sm font-semibold text-slate-800">Upload a bank statement</p>
            <p className={cn('text-xs text-slate-500', WRAP)}>
              For <strong className="font-medium text-slate-700">{accountName}</strong>. CSV or Excel exactly as the bank gives it — the columns are
              detected and shown back to you. Uploading the same dates again replaces the earlier statement.
            </p>
          </div>
          <button type="button" onClick={onClose} className="rounded p-1 text-slate-400 hover:bg-slate-100" aria-label="Close"><X className="size-4" /></button>
        </div>
        <input
          type="file"
          accept=".csv,.txt,.xls,.xlsx,text/csv,application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
          onChange={(e) => onPickFile(e.target.files?.[0])}
          className="block w-full rounded-lg border border-slate-200 p-2 text-sm text-slate-600 file:mr-3 file:rounded-md file:border-0 file:bg-brand-50 file:px-3 file:py-1.5 file:text-sm file:text-brand-700"
        />
        {xlsxB64.length > 0 ? (
          <p className="text-xs text-slate-600"><strong>{fileName}</strong> is ready to upload.</p>
        ) : paste || (csv.length > 0 && !fileName) ? (
          <textarea
            value={csv}
            onChange={(e) => setCsv(e.target.value)}
            rows={5}
            spellCheck={false}
            placeholder={'Date,Narration,Chq / Ref No,Withdrawal Amt,Deposit Amt,Closing Balance'}
            className="w-full rounded-lg border border-slate-200 p-3 font-mono text-xs text-slate-700 focus:border-brand-400 focus:outline-none"
          />
        ) : csv.length > 0 ? (
          <p className="text-xs text-slate-600"><strong>{fileName}</strong> is ready to upload.</p>
        ) : (
          <button type="button" onClick={() => setPaste(true)} className="text-xs font-medium text-brand-600 hover:underline">…or paste the CSV text instead</button>
        )}
        <div className="flex justify-end gap-2">
          <Button variant="ghost" size="sm" onClick={onClose}>Cancel</Button>
          <Button size="sm" onClick={() => upload.mutate()} loading={upload.isPending} disabled={!ready}>
            <Upload className="size-4" /> Import and reconcile
          </Button>
        </div>
      </CardBody>
    </Card>
  );
}
