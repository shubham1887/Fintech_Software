/*
    27 Nov 2026 - MPIN: undo the accidental per-user opt-ins.

    Setting an MPIN on Account security used to switch the user's own IsMpinEnabled flag on as a
    side effect (there was no on/off switch, and no way back). Those users were then asked for an
    MPIN on cash collection although the admin's Key Setting was off - and the check compared the
    wrong column, so even the right MPIN failed with "Invalid PIN".

    Rule from now on: Key Setting off  -> nobody is asked unless they deliberately turn MPIN on
    from Account security. So every flag set by the old side effect is cleared here. The MPIN
    hashes are KEPT: a user who wants it simply presses "Turn on MPIN" with the PIN they set.

    Idempotent: a second run changes 0 rows.
*/
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;

UPDATE dbo.UserMasters SET IsMpinEnabled = 0 WHERE IsMpinEnabled = 1;
PRINT CONCAT('Per-user MPIN opt-ins cleared: ', @@ROWCOUNT);

SELECT [Key], Value, IsOn FROM dbo.SettingMasters WHERE [Key] = 'IsMpinEnabled';
