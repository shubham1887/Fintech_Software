import { useState } from 'react';
import { Lock, ShieldCheck } from 'lucide-react';
import { PageHeader } from '@/components/ui/PageHeader';
import { Card, CardBody, CardHeader, CardTitle } from '@/components/ui/Card';
import { Button } from '@/components/ui/Button';
import { Input } from '@/components/ui/Input';
import { useToast } from '@/components/ui/Toast';
import { changePassword } from '@/api/security.api';
import { MpinCard } from '@/features/security/MpinCard';
import { TwoFactorCard } from '@/features/security/TwoFactorCard';
import type { CustomScreenProps } from './registry';


/**
 * Account security — Change Password and Change / Set MPIN, on one page.
 *
 * The MPIN is the short transaction / app-open PIN. Whether it is *required* is decided by the
 * admin's Key Setting (platform-wide) or the user opting in here; either way the user sets and
 * changes it from this screen. The digits are never sent back from the server — this page only
 * ever knows whether an MPIN *is set*, not what it is.
 */
export function SecurityScreen({ def }: CustomScreenProps) {
  const toast = useToast();

  // Change password
  const [oldPw, setOldPw] = useState('');
  const [newPw, setNewPw] = useState('');
  const [confPw, setConfPw] = useState('');
  const [pwBusy, setPwBusy] = useState(false);


  async function submitPassword() {
    if (!oldPw || !newPw || !confPw) { toast.error('Fill in every password field.'); return; }
    if (newPw !== confPw) { toast.error('New password and confirm password do not match.'); return; }
    if (newPw === oldPw) { toast.error('New password must be different from the current one.'); return; }
    setPwBusy(true);
    try {
      const res = await changePassword({ OldPassword: oldPw, NewPassword: newPw, ConfirmPassword: confPw });
      if (!res.ok) { toast.error(res.message || 'Could not change the password.'); return; }
      toast.success('Password changed.');
      setOldPw(''); setNewPw(''); setConfPw('');
    } catch (e) {
      toast.error(e instanceof Error ? e.message : 'Could not change the password.');
    } finally { setPwBusy(false); }
  }


  return (
    <>
      <PageHeader title={def.title} subtitle={def.subtitle} icon={ShieldCheck} />

      <div className="grid gap-4 lg:grid-cols-2">
        {/* Change password */}
        <Card>
          <CardHeader>
            <CardTitle className="flex items-center gap-2"><Lock className="size-4 text-brand-600" /> Change password</CardTitle>
          </CardHeader>
          <CardBody className="space-y-4">
            <Input label="Current password" type="password" autoComplete="current-password" value={oldPw} onChange={(e) => setOldPw(e.target.value)} />
            <Input label="New password" type="password" autoComplete="new-password" value={newPw} onChange={(e) => setNewPw(e.target.value)} hint="At least 8 characters, with a mix of letters and numbers." />
            <Input label="Confirm new password" type="password" autoComplete="new-password" value={confPw} onChange={(e) => setConfPw(e.target.value)} />
            <div className="flex justify-end">
              <Button onClick={submitPassword} loading={pwBusy}>Update password</Button>
            </div>
          </CardBody>
        </Card>

        <MpinCard />

        {/* Authenticator app (TOTP) */}
        <div className="lg:col-span-2">
          <TwoFactorCard />
        </div>
      </div>
    </>
  );
}
