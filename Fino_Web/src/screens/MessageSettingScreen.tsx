import { useRef, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ArrowLeft, MessageSquare, Plus, Pencil, Search, Trash2, Save, Sparkles, Smartphone, Mail, KeyRound, X } from 'lucide-react';
import { apiPost } from '@/lib/apiClient';
import { fetchList } from '@/api/list.api';
import { getField } from '@/lib/row';
import { cn } from '@/lib/cn';
import { useToast } from '@/components/ui/Toast';
import { PageHeader } from '@/components/ui/PageHeader';
import { Button } from '@/components/ui/Button';
import { Input } from '@/components/ui/Input';
import { Card } from '@/components/ui/Card';

type Row = Record<string, unknown>;
const str = (v: unknown) => String(v ?? '');

/** Placeholders the backend swaps in at send time. Click a chip to insert it into the last-focused box. */
const PLACEHOLDERS = [
  '{AppName}', '{CustomerName}', '{FirmName}', '{Number}', '{OTP}', '{Amount}', '{Balance}',
  '{TxnID}', '{Operator}', '{Date}', '{DateTime}', '{SupportNo}', '{Remark}', '{Password}',
];

/** A message-setting row as edited on screen. */
interface Draft {
  MessageSettingID: number;
  Type: string;
  IsSMS: boolean;
  IsOTP: boolean;
  IsMail: boolean;
  IsWhatsUp: boolean;
  SmsMessage: string;
  WhatsUpMessage: string;
  EmailMessage: string;
  TemplateID: string;
}

function toDraft(r: Row): Draft {
  return {
    MessageSettingID: Number(getField(r, 'MessageSettingID') ?? 0),
    Type: str(getField(r, 'Type')),
    IsSMS: Boolean(getField(r, 'IsSMS')),
    IsOTP: Boolean(getField(r, 'IsOTP')),
    IsMail: Boolean(getField(r, 'IsMail')),
    IsWhatsUp: Boolean(getField(r, 'IsWhatsUp')),
    SmsMessage: str(getField(r, 'SmsMessage')),
    WhatsUpMessage: str(getField(r, 'WhatsUpMessage')),
    EmailMessage: str(getField(r, 'EmailMessage')),
    TemplateID: str(getField(r, 'TemplateID')),
  };
}

/**
 * The same catalogue that Scripts/install/50_seed_message_templates.sql seeds on install, kept here
 * so "Load default templates" can put back an event somebody deleted. This block is GENERATED from
 * that script -- if you change wording, change it there and regenerate, or the two drift and which
 * one a client ends up with depends on whether the admin ever pressed the button.
 *
 * Plain ASCII on purpose: SmsMessage and WhatsUpMessage are non-Unicode varchar columns, so an
 * emoji or a Rupee sign saved through this screen reaches the customer as "?".
 */
const DEFAULT_TEMPLATES: Array<Pick<Draft, 'Type' | 'IsSMS' | 'IsOTP' | 'IsWhatsUp' | 'SmsMessage' | 'WhatsUpMessage'>> = [
  { Type: 'Account Activated', IsSMS: true, IsOTP: false, IsWhatsUp: true,
    SmsMessage: 'Dear {CustomerName}, your {AppName} account has been activated. You can sign in and start transacting again.',
    WhatsUpMessage: '*Account activated*\n\nDear *{CustomerName}*, your {AppName} account was activated on {Date}.\n\nYou can sign in and start transacting again.\n\n- {AppName}' },
  { Type: 'Account Deactivated', IsSMS: true, IsOTP: false, IsWhatsUp: false,
    SmsMessage: 'Dear {CustomerName}, your {AppName} account has been deactivated. Please contact your service provider for details.',
    WhatsUpMessage: '*Account deactivated*\n\nDear *{CustomerName}*, your {AppName} account was deactivated on {Date} and you will not be able to transact.\n\nPlease contact your service provider for details.\n\n- {AppName}' },
  { Type: 'AEPS Withdrawal', IsSMS: true, IsOTP: false, IsWhatsUp: false,
    SmsMessage: 'AEPS cash withdrawal of Rs.{Amount} is successful. Txn ID {TxnID}. Wallet balance Rs.{Balance}. - {AppName}',
    WhatsUpMessage: '*AEPS withdrawal successful*\n\nAmount: *Rs.{Amount}*\nTxn ID: {TxnID}\nDate: {DateTime}\n\nWallet balance: *Rs.{Balance}*\n\n- {AppName}' },
  { Type: 'API Token', IsSMS: true, IsOTP: true, IsWhatsUp: false,
    SmsMessage: '{OTP} is your OTP to generate a new API token on {AppName}. Valid for 10 minutes. This OTP gives access to your API credentials - share it with no one.',
    WhatsUpMessage: '' },
  { Type: 'Beneficiary Registration', IsSMS: true, IsOTP: true, IsWhatsUp: false,
    SmsMessage: '{OTP} is your OTP to confirm the new beneficiary you added for money transfer on {AppName}. Valid for 10 minutes. Do not share this OTP with anyone.',
    WhatsUpMessage: '' },
  { Type: 'Bill Payment Failed', IsSMS: true, IsOTP: false, IsWhatsUp: true,
    SmsMessage: 'Bill payment failed. {Operator} bill of Rs.{Amount} for {Number} could not be completed and the amount is refunded to your wallet. Txn ID {TxnID}. - {AppName}',
    WhatsUpMessage: '*Bill payment failed*\n\nBiller: *{Operator}*\nConsumer number: *{Number}*\nAmount: *Rs.{Amount}*\nTxn ID: {TxnID}\nDate: {DateTime}\n\nThe amount has been refunded to your wallet. Wallet balance: *Rs.{Balance}*\n\n- {AppName}' },
  { Type: 'Bill Payment Success', IsSMS: true, IsOTP: false, IsWhatsUp: true,
    SmsMessage: 'Bill payment successful. {Operator} bill of Rs.{Amount} paid for {Number}. Txn ID {TxnID}. Wallet balance Rs.{Balance}. - {AppName}',
    WhatsUpMessage: '*Bill payment successful*\n\nBiller: *{Operator}*\nConsumer number: *{Number}*\nAmount: *Rs.{Amount}*\nTxn ID: {TxnID}\nDate: {DateTime}\n\nWallet balance: *Rs.{Balance}*\n\n- {AppName}' },
  { Type: 'Complaint Registered', IsSMS: true, IsOTP: false, IsWhatsUp: false,
    SmsMessage: 'Your complaint for Txn ID {TxnID} is registered. We will update you within 24 to 48 hours. - {AppName}',
    WhatsUpMessage: '*Complaint registered*\n\nTxn ID: *{TxnID}*\nRaised on: {DateTime}\n\nOur team is looking into it and you will get an update within 24 to 48 working hours.\n\n- {AppName}' },
  { Type: 'Complaint Resolved', IsSMS: true, IsOTP: false, IsWhatsUp: false,
    SmsMessage: 'Your complaint for Txn ID {TxnID} is resolved. {Remark} Thank you for your patience. - {AppName}',
    WhatsUpMessage: '*Complaint resolved*\n\nTxn ID: *{TxnID}*\nResolved on: {DateTime}\nOutcome: {Remark}\n\nThank you for your patience. Please raise a fresh ticket if anything still looks wrong.\n\n- {AppName}' },
  { Type: 'Forgot MPIN OTP', IsSMS: true, IsOTP: true, IsWhatsUp: false,
    SmsMessage: '{OTP} is your OTP to reset your {AppName} MPIN. Valid for 10 minutes. Your MPIN authorises payments, so do not share this OTP with anyone.',
    WhatsUpMessage: '' },
  { Type: 'Forgot Password OTP', IsSMS: true, IsOTP: true, IsWhatsUp: false,
    SmsMessage: '{OTP} is your OTP to reset your {AppName} password. Valid for 10 minutes. Do not share it. If you did not ask for a reset, ignore this message.',
    WhatsUpMessage: '' },
  { Type: 'Fund Request Approved', IsSMS: true, IsOTP: false, IsWhatsUp: true,
    SmsMessage: 'Your fund request of Rs.{Amount} is approved and credited to your wallet. Available balance Rs.{Balance}. - {AppName}',
    WhatsUpMessage: '*Fund request approved*\n\nAmount credited: *Rs.{Amount}*\nDate: {DateTime}\nRemark: {Remark}\n\nAvailable balance: *Rs.{Balance}*\n\n- {AppName}' },
  { Type: 'Fund Request Raised', IsSMS: true, IsOTP: false, IsWhatsUp: false,
    SmsMessage: 'Your fund request of Rs.{Amount} has been submitted to your upline. You will get a message once it is approved or rejected. - {AppName}',
    WhatsUpMessage: '*Fund request submitted*\n\nAmount: *Rs.{Amount}*\nDate: {DateTime}\nRemark: {Remark}\n\nYour request has gone to your upline for approval. You will get a message as soon as it is approved or rejected.\n\n- {AppName}' },
  { Type: 'Fund Request Rejected', IsSMS: true, IsOTP: false, IsWhatsUp: false,
    SmsMessage: 'Your fund request of Rs.{Amount} was rejected. Reason: {Remark}. Please contact your upline for details. - {AppName}',
    WhatsUpMessage: '*Fund request rejected*\n\nAmount: *Rs.{Amount}*\nDate: {DateTime}\nReason: *{Remark}*\n\nNothing has been credited to your wallet. Please contact your upline for details.\n\n- {AppName}' },
  { Type: 'Fund Reverse OTP', IsSMS: true, IsOTP: true, IsWhatsUp: false,
    SmsMessage: '{OTP} is your OTP to authorise a reversal of Rs.{Amount} from your {AppName} wallet. Valid for 10 minutes. Do not share this OTP with anyone.',
    WhatsUpMessage: '' },
  { Type: 'Fund Reverse Request Raised', IsSMS: true, IsOTP: false, IsWhatsUp: false,
    SmsMessage: 'A reversal of Rs.{Amount} from your {AppName} wallet has been requested and is awaiting approval. Remark: {Remark}',
    WhatsUpMessage: '*Wallet reversal requested*\n\nAmount: *Rs.{Amount}*\nDate: {DateTime}\nRemark: {Remark}\n\nThis reversal is waiting for approval -- nothing has left your wallet yet. If you did not expect it, contact your service provider immediately.\n\n- {AppName}' },
  { Type: 'KYC Approved', IsSMS: true, IsOTP: false, IsWhatsUp: true,
    SmsMessage: 'Congratulations {CustomerName}, your KYC is approved and all {AppName} services are now active on your account.',
    WhatsUpMessage: '*KYC approved*\n\nCongratulations *{CustomerName}*!\n\nYour KYC was approved on {Date} and every {AppName} service is now active on your account.\n\n- {AppName}' },
  { Type: 'KYC Rejected', IsSMS: true, IsOTP: false, IsWhatsUp: true,
    SmsMessage: 'Your {AppName} KYC could not be approved. Reason: {Remark}. Please check your documents and submit them again.',
    WhatsUpMessage: '*KYC not approved*\n\nDear *{CustomerName}*, your KYC submission was not approved.\n\nReason: *{Remark}*\n\nPlease check the documents against the requirements and submit them again from the app.\n\n- {AppName}' },
  { Type: 'Login OTP', IsSMS: true, IsOTP: true, IsWhatsUp: false,
    SmsMessage: '{OTP} is your login OTP for {AppName}. It is valid for 10 minutes. Never share this OTP with anyone, including {AppName} staff.',
    WhatsUpMessage: '' },
  { Type: 'Low Balance Alert', IsSMS: true, IsOTP: false, IsWhatsUp: false,
    SmsMessage: 'Low balance alert. Your {AppName} wallet balance is Rs.{Balance}. Please add funds to keep transacting.',
    WhatsUpMessage: '*Low balance*\n\nYour {AppName} wallet balance is *Rs.{Balance}*.\n\nPlease add funds to keep transacting - services start declining once the balance runs out.\n\n- {AppName}' },
  { Type: 'Money Transfer Failed', IsSMS: true, IsOTP: false, IsWhatsUp: true,
    SmsMessage: 'Money transfer of Rs.{Amount} to account {Number} failed and the amount is refunded to your wallet. Txn ID {TxnID}. - {AppName}',
    WhatsUpMessage: '*Money transfer failed*\n\nBeneficiary account: *{Number}*\nBank: {Operator}\nAmount: *Rs.{Amount}*\nTxn ID: {TxnID}\nDate: {DateTime}\n\nThe amount has been refunded to your wallet. Wallet balance: *Rs.{Balance}*\n\n- {AppName}' },
  { Type: 'Money Transfer Success', IsSMS: true, IsOTP: false, IsWhatsUp: true,
    SmsMessage: 'Rs.{Amount} sent successfully to account {Number}. UTR / Txn ID {TxnID}. Wallet balance Rs.{Balance}. - {AppName}',
    WhatsUpMessage: '*Money transfer successful*\n\nBeneficiary account: *{Number}*\nBank: {Operator}\nAmount: *Rs.{Amount}*\nUTR / Txn ID: *{TxnID}*\nDate: {DateTime}\n\nWallet balance: *Rs.{Balance}*\n\nKeep the UTR for your records - the bank needs it for any query on this transfer.\n\n- {AppName}' },
  { Type: 'MPIN Changed', IsSMS: true, IsOTP: false, IsWhatsUp: true,
    SmsMessage: 'Your {AppName} MPIN was changed on {DateTime}. Your MPIN authorises payments - if this was not you, contact support immediately.',
    WhatsUpMessage: '*MPIN changed*\n\nThe MPIN on your {AppName} account was changed on *{DateTime}*.\n\nYour MPIN authorises payments from your wallet. If you did not do this, contact support immediately.\n\n- {AppName}' },
  { Type: 'New Device OTP', IsSMS: true, IsOTP: true, IsWhatsUp: false,
    SmsMessage: '{OTP} is your OTP to approve a sign-in from a new device on {AppName}. Valid for 10 minutes. If this was not you, change your password immediately.',
    WhatsUpMessage: '' },
  { Type: 'New Login Credentials', IsSMS: true, IsOTP: false, IsWhatsUp: false,
    SmsMessage: 'Welcome to {AppName}. Login ID: {Number}. Temporary password: {Password}. Please sign in and change your password straight away.',
    WhatsUpMessage: '*Welcome to {AppName}*\n\nYour account is ready.\n\nLogin ID: *{Number}*\nTemporary password: *{Password}*\n\nFor your security, please sign in and change this password straight away. Do not forward this message to anyone.\n\n- {AppName}' },
  { Type: 'New User Added', IsSMS: true, IsOTP: false, IsWhatsUp: true,
    SmsMessage: 'A new user {CustomerName} ({Number}) has been added under your {AppName} network.',
    WhatsUpMessage: '*New user in your network*\n\nA new user has been added under you on {AppName}.\n\nName: *{CustomerName}*\nFirm: {FirmName}\nMobile: *{Number}*\nAdded on: {Date}\n\n- {AppName}' },
  { Type: 'Password Changed', IsSMS: true, IsOTP: false, IsWhatsUp: true,
    SmsMessage: 'Your {AppName} password was changed on {DateTime}. If this was not you, reset your password and contact support immediately.',
    WhatsUpMessage: '*Password changed*\n\nThe password on your {AppName} account was changed on *{DateTime}*.\n\nIf you did not do this, reset your password now and contact support immediately.\n\n- {AppName}' },
  { Type: 'PIN OTP', IsSMS: true, IsOTP: true, IsWhatsUp: false,
    SmsMessage: '{OTP} is your OTP to set your {AppName} MPIN. Valid for 10 minutes. Your MPIN authorises payments, so do not share this OTP with anyone.',
    WhatsUpMessage: '' },
  { Type: 'Recharge Failed', IsSMS: true, IsOTP: false, IsWhatsUp: true,
    SmsMessage: 'Recharge failed. Rs.{Amount} for {Operator} {Number} could not be completed and the amount is refunded to your wallet. Txn ID {TxnID}. - {AppName}',
    WhatsUpMessage: '*Recharge failed*\n\nOperator: *{Operator}*\nNumber: *{Number}*\nAmount: *Rs.{Amount}*\nTxn ID: {TxnID}\nDate: {DateTime}\n\nThe amount has been refunded to your wallet. Wallet balance: *Rs.{Balance}*\n\n- {AppName}' },
  { Type: 'Recharge Pending', IsSMS: true, IsOTP: false, IsWhatsUp: false,
    SmsMessage: 'Your recharge of Rs.{Amount} for {Operator} {Number} is pending with the operator. Txn ID {TxnID}. We will update you as soon as it settles. - {AppName}',
    WhatsUpMessage: '*Recharge pending*\n\nOperator: *{Operator}*\nNumber: *{Number}*\nAmount: *Rs.{Amount}*\nTxn ID: {TxnID}\n\nThe operator has not confirmed this recharge yet. You will get a message as soon as it settles - please do not retry it in the meantime.\n\n- {AppName}' },
  { Type: 'Recharge Success', IsSMS: true, IsOTP: false, IsWhatsUp: true,
    SmsMessage: 'Recharge successful. Rs.{Amount} for {Operator} {Number}. Txn ID {TxnID}. Wallet balance Rs.{Balance}. - {AppName}',
    WhatsUpMessage: '*Recharge successful*\n\nOperator: *{Operator}*\nNumber: *{Number}*\nAmount: *Rs.{Amount}*\nTxn ID: {TxnID}\nDate: {DateTime}\n\nWallet balance: *Rs.{Balance}*\n\n- {AppName}' },
  { Type: 'Registration OTP', IsSMS: true, IsOTP: true, IsWhatsUp: false,
    SmsMessage: '{OTP} is your OTP to verify your mobile number with {AppName}. It is valid for 10 minutes. Do not share this OTP with anyone.',
    WhatsUpMessage: '' },
  { Type: 'Secure IP', IsSMS: true, IsOTP: true, IsWhatsUp: false,
    SmsMessage: '{OTP} is your OTP to change the whitelisted IP addresses on your {AppName} API account. Valid for 10 minutes. Do not share this OTP with anyone.',
    WhatsUpMessage: '' },
  { Type: 'Sender Registration', IsSMS: true, IsOTP: true, IsWhatsUp: false,
    SmsMessage: '{OTP} is your OTP to complete money transfer registration with {AppName}. Valid for 10 minutes. Do not share this OTP with anyone.',
    WhatsUpMessage: '' },
  { Type: 'Wallet Credited', IsSMS: true, IsOTP: false, IsWhatsUp: true,
    SmsMessage: 'Rs.{Amount} credited to your {AppName} wallet on {Date}. Available balance Rs.{Balance}. {Remark}',
    WhatsUpMessage: '*Wallet credited*\n\nAmount: *Rs.{Amount}*\nDate: {DateTime}\nRemark: {Remark}\n\nAvailable balance: *Rs.{Balance}*\n\n- {AppName}' },
  { Type: 'Wallet Debited', IsSMS: true, IsOTP: false, IsWhatsUp: false,
    SmsMessage: 'Rs.{Amount} debited from your {AppName} wallet on {Date}. Available balance Rs.{Balance}. {Remark}',
    WhatsUpMessage: '*Wallet debited*\n\nAmount: *Rs.{Amount}*\nDate: {DateTime}\nRemark: {Remark}\n\nAvailable balance: *Rs.{Balance}*\n\nIf you do not recognise this debit, contact your service provider immediately.\n\n- {AppName}' },
  { Type: 'Welcome / Registration', IsSMS: true, IsOTP: false, IsWhatsUp: true,
    SmsMessage: 'Welcome to {AppName}, {CustomerName}. Your account is active - recharges, bill payments and money transfer are ready to use.',
    WhatsUpMessage: '*Welcome to {AppName}*\n\nDear *{CustomerName}*, your account is active.\n\nYou can now use:\n- Mobile and DTH recharge\n- Electricity, gas and other bill payments\n- Money transfer\n\nSign in to get started.\n\n- {AppName}' },
];

const BLANK: Draft = {
  MessageSettingID: 0, Type: '', IsSMS: true, IsOTP: false, IsMail: false, IsWhatsUp: false,
  SmsMessage: '', WhatsUpMessage: '', EmailMessage: '', TemplateID: '',
};

export function MessageSettingScreen() {
  const toast = useToast();
  const qc = useQueryClient();
  const [adding, setAdding] = useState(false);
  const [editing, setEditing] = useState<Draft | null>(null);
  const [search, setSearch] = useState('');

  const { data: rows = [], isLoading } = useQuery({
    queryKey: ['message-settings'],
    queryFn: async () => (await fetchList('MessageSetting/GetAll', { PageNumber: 1, PageSize: 500 })).map(toDraft),
  });

  const saveMut = useMutation({
    mutationFn: (d: Draft) => apiPost(d.MessageSettingID > 0 ? 'MessageSetting/Update' : 'MessageSetting/Create', { ...d }),
    onSuccess: (_r, d) => {
      toast.success(`"${d.Type}" ${d.MessageSettingID > 0 ? 'saved' : 'added'}.`);
      setEditing(null);
      setAdding(false);
      qc.invalidateQueries({ queryKey: ['message-settings'] });
    },
    onError: () => toast.error('Could not save this template.'),
  });

  const deleteMut = useMutation({
    mutationFn: (id: number) => apiPost('MessageSetting/Delete', { MessageSettingID: id }),
    onSuccess: () => { toast.success('Event removed.'); qc.invalidateQueries({ queryKey: ['message-settings'] }); },
    onError: () => toast.error('Could not remove this event.'),
  });

  /**
   * "Active" = the event sends on at least one channel. Switching it off turns every channel off
   * (the wording is kept); switching it on restores each channel that has wording, SMS first.
   */
  const activeMut = useMutation({
    mutationFn: (d: Draft) => apiPost('MessageSetting/Update', { ...d }),
    onSuccess: (_r, d) => {
      toast.success(`"${d.Type}" ${isActive(d) ? 'switched on' : 'switched off'}.`);
      qc.invalidateQueries({ queryKey: ['message-settings'] });
    },
    onError: () => toast.error('Could not change this event.'),
  });
  const toggleActive = (row: Draft) => {
    if (isActive(row)) {
      activeMut.mutate({ ...row, IsSMS: false, IsWhatsUp: false, IsMail: false, IsOTP: false });
    } else {
      const sms = row.SmsMessage.trim() !== '' || (!row.WhatsUpMessage.trim() && !row.EmailMessage.trim());
      activeMut.mutate({ ...row, IsSMS: sms, IsWhatsUp: row.WhatsUpMessage.trim() !== '', IsMail: row.EmailMessage.trim() !== '' });
    }
  };

  /**
   * One channel of one event, switched straight from the list. The row flips at once (optimistic)
   * and rolls back if the save fails, so the tag always shows what the server holds.
   */
  type ChannelKey = 'IsSMS' | 'IsOTP' | 'IsWhatsUp' | 'IsMail';
  const channelMut = useMutation({
    mutationFn: (v: { row: Draft; key: ChannelKey; label: string }) =>
      apiPost('MessageSetting/Update', { ...v.row, [v.key]: !v.row[v.key] }),
    onMutate: async (v) => {
      await qc.cancelQueries({ queryKey: ['message-settings'] });
      const prev = qc.getQueryData<Draft[]>(['message-settings']);
      qc.setQueryData<Draft[]>(['message-settings'], (list) =>
        list?.map((r) => (r.MessageSettingID === v.row.MessageSettingID ? { ...r, [v.key]: !r[v.key] } : r)));
      return { prev };
    },
    onSuccess: (_r, v) => toast.success(`"${v.row.Type}" ${v.label} ${v.row[v.key] ? 'off' : 'on'}.`),
    onError: (_e, _v, ctx) => {
      if (ctx?.prev) qc.setQueryData(['message-settings'], ctx.prev);
      toast.error('Could not change this channel.');
    },
    onSettled: () => qc.invalidateQueries({ queryKey: ['message-settings'] }),
  });
  const channelBusy = (row: Draft, key: ChannelKey) =>
    channelMut.isPending && channelMut.variables?.row.MessageSettingID === row.MessageSettingID && channelMut.variables.key === key;

  const createMut = useMutation({
    mutationFn: (d: Partial<Draft>) => apiPost('MessageSetting/Create', d),
    onSuccess: () => { qc.invalidateQueries({ queryKey: ['message-settings'] }); },
  });

  // Seed any of the default events that don't exist yet (matched by Type, case-insensitive).
  const [seeding, setSeeding] = useState(false);
  const seedDefaults = async () => {
    // Matched the way the backend matches an event to a row -- letters and digits only -- so a row
    // saved as "LoginOTP" is recognised as the "Login OTP" default and does not get a twin. Two
    // rows for one event is not cosmetic: the lookup takes the first it finds, so which wording
    // goes out becomes arbitrary.
    const key = (s: string) => s.replace(/[^a-z0-9]/gi, '').toLowerCase();
    const existing = new Set(rows.map((r) => key(r.Type)));
    const missing = DEFAULT_TEMPLATES.filter((t) => !existing.has(key(t.Type)));
    if (missing.length === 0) { toast.info('All default templates already exist.'); return; }
    setSeeding(true);
    try {
      for (const t of missing) {
        await createMut.mutateAsync({
          Type: t.Type, IsSMS: t.IsSMS, IsOTP: t.IsOTP, IsWhatsUp: t.IsWhatsUp, IsMail: false,
          // The WhatsApp body is its own text, not a copy of the SMS line: WhatsApp has no
          // 160-character segment and no DLT, so the same event is written as a multi-line receipt
          // there. Saved even when the channel is off, so switching it on later needs no retyping.
          SmsMessage: t.SmsMessage, WhatsUpMessage: t.WhatsUpMessage, EmailMessage: '', TemplateID: '',
        });
      }
      toast.success(`${missing.length} default template${missing.length > 1 ? 's' : ''} added.`);
    } catch {
      toast.error('Some templates could not be added.');
    } finally {
      setSeeding(false);
    }
  };

  if (adding || editing) {
    return (
      <EventEditor
        draft={editing ?? { ...BLANK }}
        saving={saveMut.isPending}
        onCancel={() => { setAdding(false); setEditing(null); }}
        onSave={(d) => saveMut.mutate(d)}
      />
    );
  }

  const q = search.trim().toLowerCase();
  const shown = q
    ? rows.filter((r) => `${r.Type} ${r.SmsMessage} ${r.WhatsUpMessage}`.toLowerCase().includes(q))
    : rows;

  return (
    <div className="space-y-4">
      <PageHeader
        title="Message Templates"
        subtitle="SMS, WhatsApp & email templates for every event — with on/off switches"
        icon={MessageSquare}
        actions={
          <>
            <Button variant="outline" onClick={seedDefaults} loading={seeding}>
              <Sparkles className="size-4" /> Load default templates
            </Button>
            <Button onClick={() => setAdding(true)}>
              <Plus className="size-4" /> Add event
            </Button>
          </>
        }
      />

      <div className="overflow-hidden rounded-card border border-slate-200/70 bg-white shadow-card">
        <div className="flex flex-wrap items-center justify-between gap-3 border-b border-slate-100 px-4 py-3">
          <p className="text-xs text-slate-500">
            Placeholders like <code className="rounded bg-slate-100 px-1 font-mono">{'{Amount}'}</code> are filled in when the message is sent.
          </p>
          <div className="relative w-72 max-w-full">
            <Search className="pointer-events-none absolute left-3 top-1/2 size-4 -translate-y-1/2 text-slate-400" />
            <Input className="pl-9" placeholder="Search event or message…" value={search} onChange={(e) => setSearch(e.target.value)} />
          </div>
        </div>
        <div className="overflow-x-auto">
          <table className="w-full min-w-[900px] border-collapse text-sm">
            <thead>
              <tr className="border-b border-slate-200 bg-slate-50/80 text-left text-xs font-semibold uppercase tracking-wide text-slate-500">
                <th className="w-12 px-4 py-3">#</th>
                <th className="w-52 px-4 py-3">Event name</th>
                <th className="px-4 py-3">Message</th>
                <th className="w-40 px-4 py-3">Channels</th>
                <th className="w-28 px-4 py-3">Active</th>
                <th className="w-24 px-4 py-3 text-right">Actions</th>
              </tr>
            </thead>
            <tbody>
              {isLoading ? (
                Array.from({ length: 6 }).map((_, i) => (
                  <tr key={i} className="border-b border-slate-100 last:border-0">
                    {Array.from({ length: 6 }).map((__, c) => (
                      <td key={c} className="px-4 py-3"><div className="h-4 w-24 animate-pulse rounded bg-slate-100" /></td>
                    ))}
                  </tr>
                ))
              ) : rows.length === 0 ? (
                <tr>
                  <td colSpan={6} className="px-4 py-14 text-center">
                    <MessageSquare className="mx-auto size-8 text-slate-300" />
                    <p className="mt-3 text-sm text-slate-500">No message templates yet.</p>
                    <Button className="mt-4" onClick={seedDefaults} loading={seeding}><Sparkles className="size-4" /> Load default templates</Button>
                  </td>
                </tr>
              ) : (
                shown.map((row, i) => (
                  <tr key={row.MessageSettingID} className="border-b border-slate-100 align-top transition-colors last:border-0 hover:bg-brand-50/30">
                    <td className="px-4 py-3 tabular-nums text-slate-400">{i + 1}</td>
                    <td className="px-4 py-3">
                      <div className="font-semibold text-slate-800">{row.Type}</div>
                      {row.TemplateID && <div className="mt-0.5 font-mono text-[11px] text-slate-400">DLT {row.TemplateID}</div>}
                    </td>
                    <td className="px-4 py-3 text-slate-600">
                      <p className="whitespace-pre-wrap break-words leading-relaxed">
                        {row.SmsMessage || row.WhatsUpMessage || row.EmailMessage || <span className="text-slate-300">—</span>}
                      </p>
                    </td>
                    <td className="px-4 py-3">
                      <div className="flex flex-wrap gap-1">
                        {([['SMS', 'IsSMS'], ['OTP', 'IsOTP'], ['WhatsApp', 'IsWhatsUp'], ['Email', 'IsMail']] as const).map(([label, key]) => (
                          <ChannelTag key={key} label={label} on={row[key]} busy={channelBusy(row, key)}
                            onClick={() => channelMut.mutate({ row, key, label })} />
                        ))}
                      </div>
                    </td>
                    <td className="px-4 py-3">
                      <ActiveSwitch on={isActive(row)} busy={activeMut.isPending && activeMut.variables?.MessageSettingID === row.MessageSettingID} onClick={() => toggleActive(row)} />
                    </td>
                    <td className="px-4 py-3">
                      <div className="flex items-center justify-end gap-1.5">
                        <button title="Edit" onClick={() => setEditing(row)} className="grid size-8 place-items-center rounded-lg border border-slate-200 text-slate-500 hover:border-brand-300 hover:text-brand-600"><Pencil className="size-4" /></button>
                        <button title="Remove" onClick={() => { if (confirm(`Remove "${row.Type}"?`)) deleteMut.mutate(row.MessageSettingID); }} className="grid size-8 place-items-center rounded-lg border border-slate-200 text-slate-400 hover:border-danger-300 hover:text-danger-600"><Trash2 className="size-4" /></button>
                      </div>
                    </td>
                  </tr>
                ))
              )}
            </tbody>
          </table>
        </div>
        {!isLoading && rows.length > 0 && (
          <div className="flex items-center justify-between border-t border-slate-100 bg-slate-50/40 px-4 py-2.5 text-xs text-slate-500">
            <span>Showing <span className="font-semibold text-slate-700 tabular-nums">{shown.length}</span> of {rows.length} {rows.length === 1 ? 'event' : 'events'}</span>
          </div>
        )}
      </div>
    </div>
  );
}

const isActive = (d: Draft) => d.IsSMS || d.IsWhatsUp || d.IsMail;

function ActiveSwitch({ on, busy, onClick }: { on: boolean; busy: boolean; onClick: () => void }) {
  return (
    <button type="button" role="switch" aria-checked={on} disabled={busy} onClick={onClick}
      className="inline-flex items-center gap-2 text-xs font-medium disabled:opacity-60">
      <span className={cn('relative inline-flex h-5 w-9 items-center rounded-full transition-colors', on ? 'bg-success-500' : 'bg-slate-300')}>
        <span className={cn('inline-block size-4 rounded-full bg-white shadow transition-transform', on ? 'translate-x-4' : 'translate-x-0.5')} />
      </span>
      <span className={on ? 'text-success-700' : 'text-slate-500'}>{on ? 'On' : 'Off'}</span>
    </button>
  );
}

/** Sample values for the live preview, so the admin reads the message the way a customer will. */
const SAMPLE: Record<string, string> = {
  AppName: 'YourBrand', CustomerName: 'Ravi Kumar', FirmName: 'Ravi Telecom', Number: '9876543210', OTP: '482913',
  Amount: '199.00', Balance: '4,820.50', TxnID: 'TX2611170042', Operator: 'Airtel', Date: '17-11-2026',
  DateTime: '17-11-2026 10:42', SupportNo: '1800-000-000', Remark: 'Fund transfer', Password: '••••••',
};
const fill = (t: string) => t.replace(/\{(\w+)\}/g, (m, k: string) => SAMPLE[k] ?? m);

/** A channel on one event: the same tag as before, now a switch — click to turn it on or off. */
function ChannelTag({ label, on, busy, onClick }: { label: string; on: boolean; busy: boolean; onClick: () => void }) {
  return (
    <button type="button" role="switch" aria-checked={on} disabled={busy} onClick={onClick}
      title={`${label} is ${on ? 'on' : 'off'} — click to turn ${on ? 'off' : 'on'}`}
      className={cn('inline-flex cursor-pointer items-center gap-1 rounded-md border px-1.5 py-0.5 text-[11px] font-medium transition-colors disabled:cursor-wait disabled:opacity-60',
        on ? 'border-brand-200 bg-brand-50 text-brand-700 hover:border-brand-400'
           : 'border-slate-200 bg-white text-slate-400 hover:border-slate-400 hover:text-slate-600')}>
      <span className={cn('size-1.5 rounded-full', on ? 'bg-success-500' : 'bg-slate-300')} /> {label}
    </button>
  );
}

function Toggle({ icon: Icon, label, on, onClick }: { icon: typeof Smartphone; label: string; on: boolean; onClick: () => void }) {
  return (
    <button type="button" onClick={onClick}
      className={cn('inline-flex items-center gap-1.5 rounded-lg border px-2.5 py-1.5 text-xs font-medium transition-colors',
        on ? 'border-brand-300 bg-brand-50 text-brand-700' : 'border-slate-200 bg-white text-slate-400 hover:border-slate-300')}>
      <Icon className="size-3.5" /> {label}
      <span className={cn('ml-0.5 size-1.5 rounded-full', on ? 'bg-success-500' : 'bg-slate-300')} />
    </button>
  );
}

function TemplateBox({ label, value, rowId, field, focusedRef, onChange }: {
  label: string; value: string; rowId: number; field: string;
  focusedRef: React.MutableRefObject<HTMLTextAreaElement | null>; onChange: (v: string) => void;
}) {
  return (
    <div>
      <div className="mb-1 flex items-center justify-between">
        <label className="text-xs font-medium text-slate-500">{label}</label>
        <span className={cn('text-[11px]', value.length > 160 ? 'text-amber-600' : 'text-slate-300')}>{value.length} chars · {Math.max(1, Math.ceil(value.length / 160))} SMS</span>
      </div>
      <textarea
        value={value}
        data-id={rowId}
        data-field={field}
        onFocus={(e) => { focusedRef.current = e.currentTarget; }}
        onChange={(e) => onChange(e.target.value)}
        rows={3}
        className="w-full resize-y rounded-lg border border-slate-200 bg-white px-3 py-2 text-sm text-slate-700 outline-none focus:border-brand-400 focus:ring-2 focus:ring-brand-500/15"
      />
    </div>
  );
}

/** Add / edit one message event — all channels, all templates, placeholder inserts. */
function EventEditor({ draft, saving, onCancel, onSave }: { draft: Draft; saving: boolean; onCancel: () => void; onSave: (d: Draft) => void }) {
  const [d, setD] = useState<Draft>(draft);
  const [err, setErr] = useState('');
  const focused = useRef<HTMLTextAreaElement | null>(null);
  const set = (p: Partial<Draft>) => setD((s) => ({ ...s, ...p }));

  const insertPlaceholder = (ph: string) => {
    const el = focused.current;
    const field = (el?.dataset.field as 'SmsMessage' | 'WhatsUpMessage' | 'EmailMessage') ?? 'SmsMessage';
    const cur = d[field];
    const pos = el ? (el.selectionStart ?? cur.length) : cur.length;
    set({ [field]: cur.slice(0, pos) + ph + cur.slice(pos) } as Partial<Draft>);
  };

  const submit = () => {
    if (!d.Type.trim()) { setErr('Event name is required'); return; }
    onSave({ ...d, Type: d.Type.trim() });
  };

  return (
    <>
      <PageHeader
        title={d.MessageSettingID > 0 ? `Edit template — ${draft.Type}` : 'Add message event'}
        subtitle="Wording for each channel, with placeholders filled in when the message is sent"
        icon={MessageSquare}
        actions={
          <div className="flex items-center gap-2">
            <Button variant="outline" size="sm" onClick={onCancel}><ArrowLeft className="size-4" /> Back</Button>
            <Button size="sm" onClick={submit} loading={saving}><Save className="size-4" /> {d.MessageSettingID > 0 ? 'Save changes' : 'Add event'}</Button>
          </div>
        }
      />
      <div className="grid gap-4 lg:grid-cols-[minmax(0,1fr)_360px]">
      <Card className="space-y-4 p-5">
        <div className="grid gap-3 sm:grid-cols-2">
          <Input label={<>Event name <span className="text-danger-500">*</span></>} value={d.Type} error={err}
            placeholder="e.g. DTH Recharge Success" onChange={(e) => { set({ Type: e.target.value }); setErr(''); }} />
          <div className="flex flex-wrap items-end gap-1.5">
            <Toggle icon={Smartphone} label="SMS" on={d.IsSMS} onClick={() => set({ IsSMS: !d.IsSMS })} />
            <Toggle icon={KeyRound} label="OTP" on={d.IsOTP} onClick={() => set({ IsOTP: !d.IsOTP })} />
            <Toggle icon={MessageSquare} label="WhatsApp" on={d.IsWhatsUp} onClick={() => set({ IsWhatsUp: !d.IsWhatsUp })} />
            <Toggle icon={Mail} label="Email" on={d.IsMail} onClick={() => set({ IsMail: !d.IsMail })} />
          </div>
        </div>

        <TemplateBox label="SMS message" value={d.SmsMessage} rowId={d.MessageSettingID} field="SmsMessage" focusedRef={focused} onChange={(v) => set({ SmsMessage: v })} />
        <TemplateBox label="WhatsApp message" value={d.WhatsUpMessage} rowId={d.MessageSettingID} field="WhatsUpMessage" focusedRef={focused} onChange={(v) => set({ WhatsUpMessage: v })} />
        <TemplateBox label="Email message" value={d.EmailMessage} rowId={d.MessageSettingID} field="EmailMessage" focusedRef={focused} onChange={(v) => set({ EmailMessage: v })} />

        <div>
          <p className="mb-1.5 text-xs font-medium text-slate-500">Insert placeholder into the last-focused box</p>
          <div className="flex flex-wrap gap-1">
            {PLACEHOLDERS.map((p) => (
              <button key={p} type="button" onClick={() => insertPlaceholder(p)}
                className="rounded border border-slate-200 bg-white px-1.5 py-0.5 font-mono text-[11px] text-slate-500 hover:border-brand-300 hover:text-brand-600">{p}</button>
            ))}
          </div>
        </div>

        <Input label="DLT template ID" value={d.TemplateID} placeholder="Registered DLT template id (optional)" onChange={(e) => set({ TemplateID: e.target.value })} />

        <div className="flex justify-end gap-2 border-t border-slate-100 pt-4">
          <Button variant="outline" onClick={onCancel} disabled={saving}><X className="size-4" /> Cancel</Button>
          <Button onClick={submit} loading={saving}><Save className="size-4" /> {d.MessageSettingID > 0 ? 'Save changes' : 'Add event'}</Button>
        </div>
      </Card>

      <div className="space-y-4">
        <Preview title="SMS" icon={Smartphone} on={d.IsSMS} text={d.SmsMessage} />
        <Preview title="WhatsApp" icon={MessageSquare} on={d.IsWhatsUp} text={d.WhatsUpMessage} />
        <Preview title="Email" icon={Mail} on={d.IsMail} text={d.EmailMessage} />
      </div>
      </div>
    </>
  );
}

function Preview({ title, icon: Icon, on, text }: { title: string; icon: typeof Smartphone; on: boolean; text: string }) {
  return (
    <Card className={cn('p-4', !on && 'opacity-60')}>
      <div className="mb-2 flex items-center justify-between">
        <span className="inline-flex items-center gap-1.5 text-xs font-semibold uppercase tracking-wide text-slate-500"><Icon className="size-3.5" /> {title} preview</span>
        <span className={cn('rounded-full px-2 py-0.5 text-[10px] font-semibold', on ? 'bg-success-50 text-success-700' : 'bg-slate-100 text-slate-500')}>{on ? 'Sends' : 'Off'}</span>
      </div>
      <div className="rounded-xl bg-slate-50 px-3 py-2.5 text-sm leading-relaxed text-slate-700">
        <p className="whitespace-pre-wrap break-words">{text.trim() ? fill(text) : <span className="text-slate-400">No wording yet.</span>}</p>
      </div>
    </Card>
  );
}
