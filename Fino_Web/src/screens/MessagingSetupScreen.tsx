import { useMemo, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  ArrowLeft, KeyRound, Mail, MessageCircle, MessageSquare, Pencil, Plus, Save, Server, Smartphone, Trash2, X,
} from 'lucide-react';
import { apiPost } from '@/lib/apiClient';
import { fetchList } from '@/api/list.api';
import { getField } from '@/lib/row';
import { cn } from '@/lib/cn';
import { useToast } from '@/components/ui/Toast';
import { PageHeader } from '@/components/ui/PageHeader';
import { Card } from '@/components/ui/Card';
import { Button } from '@/components/ui/Button';
import { Input } from '@/components/ui/Input';
import { EmptyState } from '@/components/ui/EmptyState';
import { Skeleton } from '@/components/ui/Skeleton';
import { pickIcon } from '@/components/layout/iconMap';
import type { CustomScreenProps } from './registry';

type Row = Record<string, unknown>;
type Channel = 'sms' | 'whatsapp' | 'email';
type Method = 'GET' | 'POST';
type AuthKind = 'none' | 'bearer' | 'apikey' | 'basic';

/**
 * The tokens the sender fills in at send time (MessageService.BuildUrl): replaced
 * case-insensitively and URL-encoded. Shown as chips above every URL box so nobody has to guess
 * what a gateway URL may contain; a click puts the token where the cursor is.
 */
const TOKENS: { token: string; hint: string }[] = [
  { token: '[MOBILE]', hint: 'Recipient mobile number' },
  { token: '[MESSAGE]', hint: 'The message text (from Message Templates)' },
  { token: '[TEMPLATE_ID]', hint: 'DLT template id of the event (also [DLT_TE_ID], [TID])' },
];

const SMS_LIST = 'SmsMaster/GetAll';
const EMAIL_LIST = 'EmailSetting/GetAll';

/**
 * Communication Setup — SMS, WhatsApp and Email gateways, one section each.
 *
 * SMS and WhatsApp are stored on the same gateway record (SmsMaster): the SMS section edits its
 * SMS / OTP / balance URLs, the WhatsApp section its WhatsApp URL, and each keeps the other's
 * fields untouched on save. Email is the SMTP account (EmailSettingMaster).
 *
 * Adding or editing opens a full page with Request, Authentication and Headers sections instead
 * of a popup: a gateway is a URL, a method, credentials and headers, and a dialog squeezed all of
 * that into one scrolling column with the URL cut off.
 */
export function MessagingSetupScreen({ def }: CustomScreenProps) {
  const [channel, setChannel] = useState<Channel>('sms');
  const [editing, setEditing] = useState<{ channel: Channel; row: Row | null } | null>(null);

  const gatewaysQ = useQuery({ queryKey: ['crud', SMS_LIST], queryFn: () => fetchList(SMS_LIST, { PageNumber: 1, PageSize: 200 }) });
  const emailQ = useQuery({ queryKey: ['crud', EMAIL_LIST], queryFn: () => fetchList(EMAIL_LIST, { PageNumber: 1, PageSize: 200 }) });

  const gateways = gatewaysQ.data ?? [];
  const smsRows = gateways.filter((r) => str(r, 'SMSString') || str(r, 'SMSOTPURL'));
  const waRows = gateways.filter((r) => str(r, 'WhatsAppURL'));
  const emailRows = emailQ.data ?? [];

  if (editing) {
    return editing.channel === 'email'
      ? <EmailEditor row={editing.row} onClose={() => setEditing(null)} />
      : <GatewayEditor channel={editing.channel} row={editing.row} onClose={() => setEditing(null)} />;
  }

  const tabs: { key: Channel; label: string; icon: typeof Smartphone; count: number }[] = [
    { key: 'sms', label: 'SMS Gateway', icon: Smartphone, count: smsRows.length },
    { key: 'whatsapp', label: 'WhatsApp Gateway', icon: MessageCircle, count: waRows.length },
    { key: 'email', label: 'Email Gateway', icon: Mail, count: emailRows.length },
  ];

  return (
    <>
      <PageHeader
        title={def.title}
        subtitle={def.subtitle}
        icon={pickIcon(def.title)}
        actions={
          <Button size="sm" onClick={() => setEditing({ channel, row: null })}>
            <Plus className="size-4" />
            {channel === 'sms' ? 'Add SMS gateway' : channel === 'whatsapp' ? 'Add WhatsApp gateway' : 'Add email account'}
          </Button>
        }
      />

      <div className="mb-4 flex flex-wrap items-center justify-between gap-3">
        <div className="inline-flex rounded-xl border border-slate-200 bg-slate-50 p-1">
          {tabs.map((t) => (
            <button
              key={t.key}
              type="button"
              onClick={() => setChannel(t.key)}
              className={cn(
                'flex items-center gap-2 rounded-lg px-3.5 py-2 text-sm font-medium transition-colors',
                channel === t.key ? 'bg-white text-slate-900 shadow-sm' : 'text-slate-500 hover:text-slate-700',
              )}
            >
              <t.icon className="size-4" />
              {t.label}
              <span className="rounded-full bg-slate-100 px-1.5 text-[11px] tabular-nums text-slate-500">{t.count}</span>
            </button>
          ))}
        </div>
        <Link to="/s/MessageSetting" className="inline-flex items-center gap-1.5 text-sm font-medium text-brand-600 hover:underline">
          <MessageSquare className="size-4" /> Edit message wording (Message Templates)
        </Link>
      </div>

      {channel !== 'email' && <TokenLegend />}

      {channel === 'email'
        ? <EmailTable rows={emailRows} loading={emailQ.isLoading} onEdit={(row) => setEditing({ channel: 'email', row })} />
        : (
          <GatewayTable
            channel={channel}
            rows={channel === 'sms' ? smsRows : waRows}
            loading={gatewaysQ.isLoading}
            onEdit={(row) => setEditing({ channel, row })}
          />
        )}
    </>
  );
}

// ── Lists ─────────────────────────────────────────────────────────────────────────────

function TokenLegend() {
  return (
    <div className="mb-4 flex flex-wrap items-center gap-2 rounded-card border border-slate-200/70 bg-white px-4 py-3 shadow-card">
      <span className="mr-1 text-xs font-semibold uppercase tracking-wide text-slate-400">URL tags</span>
      {TOKENS.map((t) => (
        <span key={t.token} title={t.hint} className="inline-flex items-center gap-1.5 rounded-md bg-brand-50 px-2 py-1 font-mono text-[11px] font-semibold text-brand-700">
          {t.token}
          <span className="font-sans font-normal text-slate-500">{t.hint}</span>
        </span>
      ))}
    </div>
  );
}

function GatewayTable({ channel, rows, loading, onEdit }: {
  channel: 'sms' | 'whatsapp'; rows: Row[]; loading: boolean; onEdit: (row: Row) => void;
}) {
  const toast = useToast();
  const qc = useQueryClient();

  const save = useMutation({
    mutationFn: (row: Row) => apiPost('SmsMaster/Update', gatewayPayload(row)),
    onSuccess: (res) => {
      if (!res.ok) return toast.error(res.message || 'Could not update the gateway.');
      toast.success('Gateway updated.');
      qc.invalidateQueries({ queryKey: ['crud', SMS_LIST] });
    },
    onError: (e: Error) => toast.error(e.message),
  });
  const remove = useMutation({
    mutationFn: (id: number) => apiPost('SmsMaster/Delete', { SMSMasterID: id }),
    onSuccess: (res) => {
      if (!res.ok) return toast.error(res.message || 'Could not delete the gateway.');
      toast.success('Gateway deleted.');
      qc.invalidateQueries({ queryKey: ['crud', SMS_LIST] });
    },
    onError: (e: Error) => toast.error(e.message),
  });

  const urlKey = channel === 'sms' ? 'SMSString' : 'WhatsAppURL';
  const methodKey = channel === 'sms' ? 'MethodType' : 'MethodTypeWhatsApp';

  return (
    <TableShell
      head={['#', 'Provider', channel === 'sms' ? 'SMS / OTP URL' : 'WhatsApp URL', 'Method', 'Active', 'Actions']}
      loading={loading}
      empty={rows.length === 0}
      emptyText={channel === 'sms' ? 'No SMS gateway yet. Add your provider (MSG91, TextLocal, Fast2SMS…).' : 'No WhatsApp gateway yet.'}
    >
      {rows.map((r, i) => {
        const id = Number(getField(r, 'SMSMasterID') ?? 0);
        const active = getField(r, 'IsActive') === true;
        const url = str(r, urlKey) || str(r, 'SMSOTPURL');
        return (
          <tr key={id || i} className="border-b border-slate-100 align-top last:border-0 hover:bg-slate-50/60">
            <td className="px-4 py-3 tabular-nums text-slate-400">{i + 1}</td>
            <td className="px-4 py-3">
              <div className="font-semibold text-slate-800">{str(r, 'APIName') || '—'}</div>
              {channel === 'sms' && getField(r, 'IsOTP') === true && (
                <span className="mt-1 inline-block rounded bg-sky-50 px-1.5 py-0.5 text-[10px] font-semibold text-sky-700">OTP</span>
              )}
            </td>
            <td className="max-w-[560px] px-4 py-3">
              <code className="block whitespace-pre-wrap break-all font-mono text-[11px] leading-relaxed text-slate-600">{url || '—'}</code>
            </td>
            <td className="px-4 py-3"><MethodBadge method={(str(r, methodKey) || 'GET').toUpperCase()} /></td>
            <td className="px-4 py-3">
              <Toggle on={active} busy={save.isPending && save.variables === r} onChange={() => save.mutate({ ...r, IsActive: !active })} />
            </td>
            <td className="whitespace-nowrap px-4 py-3">
              <RowActions
                onEdit={() => onEdit(r)}
                onDelete={() => {
                  if (window.confirm(`Delete the gateway "${str(r, 'APIName')}"? SMS and WhatsApp on this record both stop.`)) remove.mutate(id);
                }}
              />
            </td>
          </tr>
        );
      })}
    </TableShell>
  );
}

function EmailTable({ rows, loading, onEdit }: { rows: Row[]; loading: boolean; onEdit: (row: Row) => void }) {
  const toast = useToast();
  const qc = useQueryClient();
  const save = useMutation({
    // Password is blank on purpose: the server keeps the stored one when none is sent.
    mutationFn: (row: Row) => apiPost('EmailSetting/Update', { ...emailPayload(row), Password: '' }),
    onSuccess: (res) => {
      if (!res.ok) return toast.error(res.message || 'Could not update the email account.');
      toast.success('Email account updated.');
      qc.invalidateQueries({ queryKey: ['crud', EMAIL_LIST] });
    },
    onError: (e: Error) => toast.error(e.message),
  });
  const remove = useMutation({
    mutationFn: (id: number) => apiPost('EmailSetting/Delete', { EmailSettingMasterID: id }),
    onSuccess: (res) => {
      if (!res.ok) return toast.error(res.message || 'Could not delete the email account.');
      toast.success('Email account deleted.');
      qc.invalidateQueries({ queryKey: ['crud', EMAIL_LIST] });
    },
    onError: (e: Error) => toast.error(e.message),
  });

  return (
    <TableShell head={['#', 'Sender email', 'SMTP server', 'Security', 'Active', 'Actions']} loading={loading}
      empty={rows.length === 0} emptyText="No email account yet. Add the SMTP account mail is sent from.">
      {rows.map((r, i) => {
        const id = Number(getField(r, 'EmailSettingMasterID') ?? 0);
        const active = getField(r, 'IsActive') === true;
        return (
          <tr key={id || i} className="border-b border-slate-100 last:border-0 hover:bg-slate-50/60">
            <td className="px-4 py-3 tabular-nums text-slate-400">{i + 1}</td>
            <td className="px-4 py-3 font-semibold text-slate-800">{str(r, 'Email') || '—'}</td>
            <td className="px-4 py-3 font-mono text-xs text-slate-600">{str(r, 'HostName')}:{String(getField(r, 'Port') ?? '')}</td>
            <td className="px-4 py-3">
              <span className={cn('rounded px-1.5 py-0.5 text-[11px] font-semibold', getField(r, 'IsSSL') === true ? 'bg-success-50 text-success-700' : 'bg-slate-100 text-slate-500')}>
                {getField(r, 'IsSSL') === true ? 'SSL / TLS' : 'Plain'}
              </span>
            </td>
            <td className="px-4 py-3">
              <Toggle on={active} busy={save.isPending && save.variables === r} onChange={() => save.mutate({ ...r, IsActive: !active })} />
            </td>
            <td className="whitespace-nowrap px-4 py-3">
              <RowActions onEdit={() => onEdit(r)} onDelete={() => { if (window.confirm(`Delete ${str(r, 'Email')}?`)) remove.mutate(id); }} />
            </td>
          </tr>
        );
      })}
    </TableShell>
  );
}

// ── Editors (full page) ───────────────────────────────────────────────────────────────

function GatewayEditor({ channel, row, onClose }: { channel: 'sms' | 'whatsapp'; row: Row | null; onClose: () => void }) {
  const toast = useToast();
  const qc = useQueryClient();
  const isSms = channel === 'sms';
  const headerKey = isSms ? 'HeaderJson' : 'HeaderJsonWhatsApp';
  const parsed = useMemo(() => splitHeaders(str(row ?? {}, headerKey)), [row, headerKey]);

  const [name, setName] = useState(str(row ?? {}, 'APIName'));
  const [active, setActive] = useState(row ? getField(row, 'IsActive') === true : true);
  const [method, setMethod] = useState<Method>(((str(row ?? {}, isSms ? 'MethodType' : 'MethodTypeWhatsApp') || 'GET').toUpperCase() as Method));
  const [url, setUrl] = useState(str(row ?? {}, isSms ? 'SMSString' : 'WhatsAppURL'));
  const [otpUrl, setOtpUrl] = useState(str(row ?? {}, 'SMSOTPURL'));
  const [balanceUrl, setBalanceUrl] = useState(str(row ?? {}, 'BalanceURL'));
  const [prefix91, setPrefix91] = useState(str(row ?? {}, 'MobileWithOrWithout91') === 'Yes');
  const [isOtp, setIsOtp] = useState(row ? getField(row, 'IsOTP') === true : false);
  const [auth, setAuth] = useState(parsed.auth);
  const [headers, setHeaders] = useState(parsed.rows);

  const save = useMutation({
    mutationFn: async () => {
      const headerJson = joinHeaders(auth, headers);
      const base = row ? gatewayPayload(row) : gatewayPayload({});
      const payload: Row = { ...base, APIName: name.trim(), IsActive: active };
      if (isSms) Object.assign(payload, { SMSString: url.trim(), SMSOTPURL: otpUrl.trim(), BalanceURL: balanceUrl.trim(), MethodType: method, HeaderJson: headerJson, MobileWithOrWithout91: prefix91 ? 'Yes' : 'No', IsOTP: isOtp });
      else Object.assign(payload, { WhatsAppURL: url.trim(), MethodTypeWhatsApp: method, HeaderJsonWhatsApp: headerJson });
      return apiPost(row ? 'SmsMaster/Update' : 'SmsMaster/Create', payload);
    },
    onSuccess: (res) => {
      if (!res.ok) return toast.error(res.message || 'Could not save the gateway.');
      toast.success(row ? 'Gateway updated.' : 'Gateway added.');
      qc.invalidateQueries({ queryKey: ['crud', SMS_LIST] });
      onClose();
    },
    onError: (e: Error) => toast.error(e.message),
  });

  const submit = () => {
    if (!name.trim()) return toast.error('Enter the provider name.');
    if (!url.trim() && !(isSms && otpUrl.trim())) return toast.error(isSms ? 'Enter the SMS send URL.' : 'Enter the WhatsApp send URL.');
    save.mutate();
  };

  return (
    <EditorShell
      title={`${row ? 'Edit' : 'Add'} ${isSms ? 'SMS' : 'WhatsApp'} gateway`}
      subtitle={isSms ? 'Where SMS and OTP messages are sent' : 'Where WhatsApp messages are sent'}
      onClose={onClose}
      onSave={submit}
      saving={save.isPending}
    >
      <Section icon={Server} title="Gateway">
        <div className="grid gap-4 md:grid-cols-[1fr_auto]">
          <Input label="Provider name *" value={name} onChange={(e) => setName(e.target.value)} placeholder="e.g. MSG91, TextLocal, Fast2SMS, Interakt" />
          <div className="flex items-end pb-2"><Toggle on={active} onChange={() => setActive((v) => !v)} label={active ? 'Active' : 'Inactive'} /></div>
        </div>
      </Section>

      <Section icon={Smartphone} title="Request">
        <MethodPicker value={method} onChange={setMethod} />
        <UrlField label={isSms ? 'SMS send URL *' : 'WhatsApp send URL *'} value={url} onChange={setUrl}
          placeholder={isSms ? 'https://api.provider.com/send?to=[MOBILE]&text=[MESSAGE]&dlt=[TEMPLATE_ID]' : 'https://api.provider.com/whatsapp?to=[MOBILE]&text=[MESSAGE]'} />
        {isSms && (
          <>
            <UrlField label="OTP send URL" value={otpUrl} onChange={setOtpUrl} placeholder="Leave blank to send OTPs through the SMS URL" />
            <Input label="Balance check URL" value={balanceUrl} onChange={(e) => setBalanceUrl(e.target.value)} placeholder="Optional — shows the gateway's SMS credit" />
            <div className="flex flex-wrap gap-6">
              <Toggle on={prefix91} onChange={() => setPrefix91((v) => !v)} label="Send mobile with 91 prefix" />
              <Toggle on={isOtp} onChange={() => setIsOtp((v) => !v)} label="Use this gateway for OTPs" />
            </div>
          </>
        )}
      </Section>

      <AuthSection auth={auth} onChange={setAuth} />
      <HeadersSection rows={headers} onChange={setHeaders} />
    </EditorShell>
  );
}

function EmailEditor({ row, onClose }: { row: Row | null; onClose: () => void }) {
  const toast = useToast();
  const qc = useQueryClient();
  const [email, setEmail] = useState(str(row ?? {}, 'Email'));
  const [password, setPassword] = useState('');
  const [host, setHost] = useState(str(row ?? {}, 'HostName'));
  const [port, setPort] = useState(String(getField(row ?? {}, 'Port') ?? 587));
  const [ssl, setSsl] = useState(row ? getField(row, 'IsSSL') === true : true);
  const [active, setActive] = useState(row ? getField(row, 'IsActive') === true : true);

  const save = useMutation({
    mutationFn: () => apiPost(row ? 'EmailSetting/Update' : 'EmailSetting/Create', {
      ...(row ? { EmailSettingMasterID: getField(row, 'EmailSettingMasterID') } : {}),
      Email: email.trim(), Password: password, HostName: host.trim(), Port: Number(port) || 0, IsSSL: ssl, IsActive: active,
    }),
    onSuccess: (res) => {
      if (!res.ok) return toast.error(res.message || 'Could not save the email account.');
      toast.success(row ? 'Email account updated.' : 'Email account added.');
      qc.invalidateQueries({ queryKey: ['crud', EMAIL_LIST] });
      onClose();
    },
    onError: (e: Error) => toast.error(e.message),
  });

  const submit = () => {
    if (!email.trim() || !host.trim()) return toast.error('Enter the sender email and the SMTP host.');
    if (!row && !password) return toast.error('Enter the password (or app password).');
    if (!(Number(port) > 0)) return toast.error('Enter a valid port.');
    save.mutate();
  };

  return (
    <EditorShell title={`${row ? 'Edit' : 'Add'} email account`} subtitle="The SMTP account transactional mail is sent from" onClose={onClose} onSave={submit} saving={save.isPending}>
      <Section icon={Mail} title="Sender">
        <div className="grid gap-4 md:grid-cols-[1fr_auto]">
          <Input label="Sender email *" value={email} onChange={(e) => setEmail(e.target.value)} placeholder="noreply@yourcompany.com" />
          <div className="flex items-end pb-2"><Toggle on={active} onChange={() => setActive((v) => !v)} label={active ? 'Active' : 'Inactive'} /></div>
        </div>
      </Section>
      <Section icon={Server} title="SMTP server">
        <div className="grid gap-4 md:grid-cols-[1fr_160px]">
          <Input label="SMTP host *" value={host} onChange={(e) => setHost(e.target.value)} placeholder="smtp.gmail.com" />
          <Input label="Port *" type="number" min={1} value={port} onChange={(e) => setPort(e.target.value)} placeholder="587" hint="587 (TLS), 465 (SSL), 25" />
        </div>
        <Toggle on={ssl} onChange={() => setSsl((v) => !v)} label="Use SSL / TLS" />
      </Section>
      <Section icon={KeyRound} title="Authentication">
        <Input
          label={row ? 'Password' : 'Password *'}
          type="password"
          autoComplete="new-password"
          value={password}
          onChange={(e) => setPassword(e.target.value)}
          placeholder={row ? 'Leave blank to keep the saved password' : 'Password or app password'}
          hint="Gmail / Outlook need an app-specific password, not the account password."
        />
      </Section>
    </EditorShell>
  );
}

// ── Sections & small pieces ─────────────────────────────────────────────────────────────

interface AuthState { kind: AuthKind; token: string; headerName: string; user: string; pass: string }
interface HeaderRow { key: string; value: string }

function AuthSection({ auth, onChange }: { auth: AuthState; onChange: (a: AuthState) => void }) {
  const kinds: { key: AuthKind; label: string }[] = [
    { key: 'none', label: 'None' }, { key: 'bearer', label: 'Bearer token' },
    { key: 'apikey', label: 'API key header' }, { key: 'basic', label: 'Basic auth' },
  ];
  return (
    <Section icon={KeyRound} title="Authentication" note="Sent as a request header. Keys that go in the URL itself (e.g. authkey=…) can stay in the URL.">
      <Segmented options={kinds} value={auth.kind} onChange={(k) => onChange({ ...auth, kind: k })} />
      {auth.kind === 'bearer' && <Input label="Token" value={auth.token} onChange={(e) => onChange({ ...auth, token: e.target.value })} placeholder="Paste the bearer token" />}
      {auth.kind === 'apikey' && (
        <div className="grid gap-4 md:grid-cols-2">
          <Input label="Header name" value={auth.headerName} onChange={(e) => onChange({ ...auth, headerName: e.target.value })} placeholder="authkey / x-api-key" />
          <Input label="Key" value={auth.token} onChange={(e) => onChange({ ...auth, token: e.target.value })} placeholder="Paste the API key" />
        </div>
      )}
      {auth.kind === 'basic' && (
        <div className="grid gap-4 md:grid-cols-2">
          <Input label="Username" value={auth.user} onChange={(e) => onChange({ ...auth, user: e.target.value })} />
          <Input label="Password" type="password" value={auth.pass} onChange={(e) => onChange({ ...auth, pass: e.target.value })} />
        </div>
      )}
    </Section>
  );
}

function HeadersSection({ rows, onChange }: { rows: HeaderRow[]; onChange: (r: HeaderRow[]) => void }) {
  const set = (i: number, patch: Partial<HeaderRow>) => onChange(rows.map((r, j) => (j === i ? { ...r, ...patch } : r)));
  return (
    <Section icon={Server} title="Headers" note="Extra request headers, e.g. Content-Type: application/json.">
      <div className="space-y-2">
        {rows.map((r, i) => (
          <div key={i} className="grid grid-cols-[1fr_1.5fr_auto] gap-2">
            <Input value={r.key} onChange={(e) => set(i, { key: e.target.value })} placeholder="Header name" aria-label="Header name" />
            <Input value={r.value} onChange={(e) => set(i, { value: e.target.value })} placeholder="Value" aria-label="Header value" />
            <Button variant="ghost" size="sm" onClick={() => onChange(rows.filter((_, j) => j !== i))} title="Remove header"><X className="size-4" /></Button>
          </div>
        ))}
        <Button variant="outline" size="sm" onClick={() => onChange([...rows, { key: '', value: '' }])}><Plus className="size-4" /> Add header</Button>
      </div>
    </Section>
  );
}

function UrlField({ label, value, onChange, placeholder }: { label: string; value: string; onChange: (v: string) => void; placeholder?: string }) {
  const ref = useRef<HTMLTextAreaElement>(null);
  const insert = (token: string) => {
    const el = ref.current;
    if (!el) return onChange(value + token);
    const start = el.selectionStart ?? value.length;
    const end = el.selectionEnd ?? value.length;
    onChange(value.slice(0, start) + token + value.slice(end));
    requestAnimationFrame(() => { el.focus(); el.setSelectionRange(start + token.length, start + token.length); });
  };
  return (
    <div>
      <div className="mb-1.5 flex flex-wrap items-center justify-between gap-2">
        <span className="text-sm font-medium text-slate-700">{label}</span>
        <div className="flex flex-wrap gap-1">
          {TOKENS.map((t) => (
            <button key={t.token} type="button" title={`Insert ${t.token} — ${t.hint}`} onClick={() => insert(t.token)}
              className="rounded bg-brand-50 px-1.5 py-0.5 font-mono text-[10px] font-semibold text-brand-700 hover:bg-brand-100">
              {t.token}
            </button>
          ))}
        </div>
      </div>
      <textarea
        ref={ref}
        rows={2}
        value={value}
        onChange={(e) => onChange(e.target.value)}
        placeholder={placeholder}
        spellCheck={false}
        className="w-full resize-y rounded-lg border border-slate-200 bg-white px-3 py-2 font-mono text-xs leading-relaxed text-slate-700 placeholder:text-slate-400 focus:border-brand-500 focus:outline-none focus:ring-2 focus:ring-brand-500/20"
      />
    </div>
  );
}

function MethodPicker({ value, onChange }: { value: Method; onChange: (m: Method) => void }) {
  return (
    <div>
      <span className="mb-1.5 block text-sm font-medium text-slate-700">HTTP method</span>
      <Segmented options={[{ key: 'GET', label: 'GET' }, { key: 'POST', label: 'POST' }]} value={value} onChange={onChange} />
    </div>
  );
}

function Segmented<T extends string>({ options, value, onChange }: { options: { key: T; label: string }[]; value: T; onChange: (v: T) => void }) {
  return (
    <div className="inline-flex flex-wrap rounded-lg border border-slate-200 bg-slate-50 p-0.5">
      {options.map((o) => (
        <button key={o.key} type="button" onClick={() => onChange(o.key)}
          className={cn('rounded-md px-3 py-1.5 text-xs font-semibold transition-colors', value === o.key ? 'bg-white text-slate-900 shadow-sm' : 'text-slate-500 hover:text-slate-700')}>
          {o.label}
        </button>
      ))}
    </div>
  );
}

function EditorShell({ title, subtitle, onClose, onSave, saving, children }: {
  title: string; subtitle: string; onClose: () => void; onSave: () => void; saving: boolean; children: React.ReactNode;
}) {
  return (
    <>
      <PageHeader
        title={title}
        subtitle={subtitle}
        icon={pickIcon('SMS')}
        actions={
          <div className="flex items-center gap-2">
            <Button variant="outline" size="sm" onClick={onClose}><ArrowLeft className="size-4" /> Back</Button>
            <Button size="sm" onClick={onSave} loading={saving}><Save className="size-4" /> Save</Button>
          </div>
        }
      />
      <div className="mx-auto max-w-4xl space-y-4">{children}</div>
      <div className="mx-auto mt-4 flex max-w-4xl justify-end gap-2">
        <Button variant="outline" onClick={onClose}>Cancel</Button>
        <Button onClick={onSave} loading={saving}><Save className="size-4" /> Save</Button>
      </div>
    </>
  );
}

function Section({ icon: Icon, title, note, children }: { icon: typeof Server; title: string; note?: string; children: React.ReactNode }) {
  return (
    <Card className="p-5">
      <div className="mb-4 flex items-start gap-2.5">
        <span className="grid size-8 shrink-0 place-items-center rounded-lg bg-brand-50 text-brand-600"><Icon className="size-4" /></span>
        <div>
          <h3 className="font-display text-sm font-bold text-slate-900">{title}</h3>
          {note && <p className="mt-0.5 text-xs text-slate-500">{note}</p>}
        </div>
      </div>
      <div className="space-y-4">{children}</div>
    </Card>
  );
}

function TableShell({ head, loading, empty, emptyText, children }: {
  head: string[]; loading: boolean; empty: boolean; emptyText: string; children: React.ReactNode;
}) {
  return (
    <Card className="overflow-hidden">
      <div className="overflow-x-auto">
        <table className="w-full min-w-[760px] border-collapse text-sm">
          <thead>
            <tr className="border-b border-slate-200 bg-slate-50/80 text-left text-xs font-semibold uppercase tracking-wide text-slate-500">
              {head.map((h) => <th key={h} className={cn('px-4 py-3', h === '#' && 'w-12')}>{h}</th>)}
            </tr>
          </thead>
          <tbody>
            {loading ? (
              Array.from({ length: 3 }).map((_, r) => (
                <tr key={r} className="border-b border-slate-100">
                  {head.map((h) => <td key={h} className="px-4 py-3"><Skeleton className="h-4 w-full max-w-[140px]" /></td>)}
                </tr>
              ))
            ) : empty ? (
              <tr><td colSpan={head.length}><EmptyState title="Nothing configured" description={emptyText} /></td></tr>
            ) : children}
          </tbody>
        </table>
      </div>
    </Card>
  );
}

function RowActions({ onEdit, onDelete }: { onEdit: () => void; onDelete: () => void }) {
  return (
    <div className="flex items-center gap-1.5">
      <button type="button" onClick={onEdit} title="Edit"
        className="grid size-8 place-items-center rounded-lg border border-slate-200 text-slate-500 hover:border-brand-300 hover:bg-brand-50 hover:text-brand-600">
        <Pencil className="size-3.5" />
      </button>
      <button type="button" onClick={onDelete} title="Delete"
        className="grid size-8 place-items-center rounded-lg border border-slate-200 text-slate-500 hover:border-danger-300 hover:bg-danger-50 hover:text-danger-600">
        <Trash2 className="size-3.5" />
      </button>
    </div>
  );
}

function Toggle({ on, onChange, busy, label }: { on: boolean; onChange: () => void; busy?: boolean; label?: string }) {
  return (
    <button type="button" role="switch" aria-checked={on} disabled={busy} onClick={onChange}
      className="inline-flex items-center gap-2 text-xs font-medium disabled:opacity-60">
      <span className={cn('relative inline-flex h-5 w-9 items-center rounded-full transition-colors', on ? 'bg-success-500' : 'bg-slate-300')}>
        <span className={cn('inline-block size-4 rounded-full bg-white shadow transition-transform', on ? 'translate-x-4' : 'translate-x-0.5')} />
      </span>
      <span className={on ? 'text-success-700' : 'text-slate-500'}>{label ?? (on ? 'Active' : 'Inactive')}</span>
    </button>
  );
}

function MethodBadge({ method }: { method: string }) {
  return (
    <span className={cn('rounded px-1.5 py-0.5 font-mono text-[11px] font-bold', method === 'POST' ? 'bg-amber-50 text-amber-700' : 'bg-sky-50 text-sky-700')}>
      {method}
    </span>
  );
}

// ── Helpers ────────────────────────────────────────────────────────────────────────────

function str(r: Row, k: string): string {
  const v = getField(r, k);
  return v == null ? '' : String(v);
}

/** Every SmsMaster field, so an update never blanks the half (SMS or WhatsApp) it did not edit. */
function gatewayPayload(r: Row): Row {
  return {
    SMSMasterID: getField(r, 'SMSMasterID') ?? 0,
    APIName: str(r, 'APIName'),
    SMSString: str(r, 'SMSString'),
    SMSOTPURL: str(r, 'SMSOTPURL'),
    BalanceURL: str(r, 'BalanceURL'),
    WhatsAppURL: str(r, 'WhatsAppURL'),
    MethodType: str(r, 'MethodType') || 'GET',
    MethodTypeWhatsApp: str(r, 'MethodTypeWhatsApp') || 'GET',
    HeaderJson: str(r, 'HeaderJson'),
    HeaderJsonWhatsApp: str(r, 'HeaderJsonWhatsApp'),
    MobileWithOrWithout91: str(r, 'MobileWithOrWithout91') || 'No',
    IsOTP: getField(r, 'IsOTP') === true,
    IsActive: getField(r, 'IsActive') === true,
  };
}

function emailPayload(r: Row): Row {
  return {
    EmailSettingMasterID: getField(r, 'EmailSettingMasterID') ?? 0,
    Email: str(r, 'Email'),
    HostName: str(r, 'HostName'),
    Port: Number(getField(r, 'Port') ?? 0),
    IsSSL: getField(r, 'IsSSL') === true,
    IsActive: getField(r, 'IsActive') === true,
  };
}

/** Header JSON → the Authentication section + the remaining header rows. */
function splitHeaders(json: string): { auth: AuthState; rows: HeaderRow[] } {
  const auth: AuthState = { kind: 'none', token: '', headerName: '', user: '', pass: '' };
  let obj: Record<string, unknown> = {};
  try { obj = json.trim() ? (JSON.parse(json) as Record<string, unknown>) : {}; } catch { obj = {}; }
  const rows: HeaderRow[] = [];
  for (const [k, raw] of Object.entries(obj)) {
    const v = String(raw ?? '');
    if (auth.kind === 'none' && k.toLowerCase() === 'authorization' && /^bearer\s+/i.test(v)) {
      Object.assign(auth, { kind: 'bearer', token: v.replace(/^bearer\s+/i, '') });
    } else if (auth.kind === 'none' && k.toLowerCase() === 'authorization' && /^basic\s+/i.test(v)) {
      let user = '', pass = '';
      try { [user, pass] = atob(v.replace(/^basic\s+/i, '')).split(':'); } catch { /* keep blank */ }
      Object.assign(auth, { kind: 'basic', user: user ?? '', pass: pass ?? '' });
    } else if (auth.kind === 'none' && /^(authkey|x-api-key|api-key|apikey)$/i.test(k)) {
      Object.assign(auth, { kind: 'apikey', headerName: k, token: v });
    } else {
      rows.push({ key: k, value: v });
    }
  }
  return { auth, rows };
}

/** The Authentication section + header rows → the JSON the sender reads. */
function joinHeaders(auth: AuthState, rows: HeaderRow[]): string {
  const obj: Record<string, string> = {};
  for (const r of rows) if (r.key.trim()) obj[r.key.trim()] = r.value;
  if (auth.kind === 'bearer' && auth.token.trim()) obj.Authorization = `Bearer ${auth.token.trim()}`;
  if (auth.kind === 'apikey' && auth.headerName.trim() && auth.token.trim()) obj[auth.headerName.trim()] = auth.token.trim();
  if (auth.kind === 'basic' && auth.user) obj.Authorization = `Basic ${btoa(`${auth.user}:${auth.pass}`)}`;
  return Object.keys(obj).length ? JSON.stringify(obj) : '';
}
