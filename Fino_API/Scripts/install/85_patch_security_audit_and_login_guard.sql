/*
    Security audit trail and the sign-in guard.

    Three things, all additive:

    1. SecurityAuditLogs - one row per security event: a sign-in that was accepted, refused,
       locked out or blocked (no location / VPN / Tor), a sign-out, a password change, a role,
       permission or settings change, a fund approval. Each row carries who, from which address,
       on which device, where (latitude / longitude when the client supplied them) and when.
       The failed-sign-in lockout is counted from this table, so it survives a restart and is the
       same on every node. Append-only: nothing in the application updates or deletes a row.

    2. SecurityIpRules - the admin's own list of addresses. ALLOW lets an address through the
       VPN / Tor check and the per-IP lockout (an office that works through a corporate VPN);
       BLOCK refuses every sign-in from it. A single address or a CIDR block. Ships empty.

    3. LoginHistories.UserAgent / DeviceID - what signed in, beside where it signed in from.
       Existing rows read as blank, which is the truth: nothing recorded them.

    WrongPasswordLogs.WrongPassword held the password that was tried, in clear. A wrong password
    is very often one character away from the right one, or is the right one for a different
    site. The application now stores "*** (n chars)" there; the rows already written are scrubbed
    the same way below.

    Nothing here switches a check on or off - that is configuration ("Security" in appsettings),
    and every value has a default in code.

    Idempotent - safe to re-run.
*/

IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name = 'SecurityAuditLogs')
BEGIN
    CREATE TABLE [SecurityAuditLogs] (
        [SecurityAuditLogID] bigint NOT NULL IDENTITY,
        [EventType]      varchar(50)    NOT NULL,
        [Outcome]        varchar(20)    NOT NULL CONSTRAINT [DF_SecurityAuditLogs_Outcome] DEFAULT (''),
        [UserID]         int            NOT NULL CONSTRAINT [DF_SecurityAuditLogs_UserID] DEFAULT (0),
        [LoginName]      varchar(50)    NOT NULL CONSTRAINT [DF_SecurityAuditLogs_LoginName] DEFAULT (''),
        [IPAddress]      varchar(64)    NOT NULL CONSTRAINT [DF_SecurityAuditLogs_IPAddress] DEFAULT (''),
        [UserAgent]      varchar(500)   NOT NULL CONSTRAINT [DF_SecurityAuditLogs_UserAgent] DEFAULT (''),
        [DeviceID]       varchar(150)   NOT NULL CONSTRAINT [DF_SecurityAuditLogs_DeviceID] DEFAULT (''),
        [DeviceType]     varchar(30)    NOT NULL CONSTRAINT [DF_SecurityAuditLogs_DeviceType] DEFAULT (''),
        [Latitude]       varchar(32)    NOT NULL CONSTRAINT [DF_SecurityAuditLogs_Latitude] DEFAULT (''),
        [Longitude]      varchar(32)    NOT NULL CONSTRAINT [DF_SecurityAuditLogs_Longitude] DEFAULT (''),
        [Module]         varchar(150)   NOT NULL CONSTRAINT [DF_SecurityAuditLogs_Module] DEFAULT (''),
        [Detail]         nvarchar(1000) NOT NULL CONSTRAINT [DF_SecurityAuditLogs_Detail] DEFAULT (N''),
        [DateTime]       datetime2      NOT NULL CONSTRAINT [DF_SecurityAuditLogs_DateTime] DEFAULT (GETDATE()),
        [UpdatedateTime] datetime2      NOT NULL CONSTRAINT [DF_SecurityAuditLogs_UpdatedateTime] DEFAULT (GETDATE()),
        [IsDeleted]      bit            NOT NULL CONSTRAINT [DF_SecurityAuditLogs_IsDeleted] DEFAULT (0),
        CONSTRAINT [PK_SecurityAuditLogs] PRIMARY KEY ([SecurityAuditLogID])
    );
END;
GO

-- The lockout asks two questions on every sign-in: recent failures for this login, and recent
-- failures from this address. The report screen reads newest-first.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_SecurityAuditLogs_LoginName_DateTime')
    CREATE INDEX [IX_SecurityAuditLogs_LoginName_DateTime] ON [SecurityAuditLogs] ([LoginName], [DateTime]) INCLUDE ([EventType]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_SecurityAuditLogs_IPAddress_DateTime')
    CREATE INDEX [IX_SecurityAuditLogs_IPAddress_DateTime] ON [SecurityAuditLogs] ([IPAddress], [DateTime]) INCLUDE ([EventType]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_SecurityAuditLogs_DateTime')
    CREATE INDEX [IX_SecurityAuditLogs_DateTime] ON [SecurityAuditLogs] ([DateTime] DESC) INCLUDE ([EventType], [UserID]);
GO

IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name = 'SecurityIpRules')
BEGIN
    CREATE TABLE [SecurityIpRules] (
        [SecurityIpRuleID] int NOT NULL IDENTITY,
        [IPAddress]      varchar(64)   NOT NULL,
        [RuleType]       varchar(10)   NOT NULL CONSTRAINT [DF_SecurityIpRules_RuleType] DEFAULT ('ALLOW'),
        [Note]           nvarchar(250) NOT NULL CONSTRAINT [DF_SecurityIpRules_Note] DEFAULT (N''),
        [IsActive]       bit           NOT NULL CONSTRAINT [DF_SecurityIpRules_IsActive] DEFAULT (1),
        [CreatedBy]      int           NOT NULL CONSTRAINT [DF_SecurityIpRules_CreatedBy] DEFAULT (0),
        [DateTime]       datetime2     NOT NULL CONSTRAINT [DF_SecurityIpRules_DateTime] DEFAULT (GETDATE()),
        [UpdatedateTime] datetime2     NOT NULL CONSTRAINT [DF_SecurityIpRules_UpdatedateTime] DEFAULT (GETDATE()),
        [IsDeleted]      bit           NOT NULL CONSTRAINT [DF_SecurityIpRules_IsDeleted] DEFAULT (0),
        CONSTRAINT [PK_SecurityIpRules] PRIMARY KEY ([SecurityIpRuleID])
    );
END;
GO

IF COL_LENGTH(N'dbo.LoginHistories', N'UserAgent') IS NULL
BEGIN
    ALTER TABLE dbo.LoginHistories ADD
        [UserAgent] VARCHAR(500) NOT NULL CONSTRAINT DF_LoginHistories_UserAgent DEFAULT (''),
        [DeviceID]  VARCHAR(150) NOT NULL CONSTRAINT DF_LoginHistories_DeviceID DEFAULT ('');
END
GO

-- Passwords that were typed wrong, kept in clear until now. Keep the fact and the length only.
IF OBJECT_ID(N'dbo.WrongPasswordLogs', N'U') IS NOT NULL
BEGIN
    UPDATE dbo.WrongPasswordLogs
       SET [WrongPassword] = '*** (' + CAST(LEN([WrongPassword]) AS varchar(10)) + ' chars)'
     WHERE [WrongPassword] <> '' AND [WrongPassword] NOT LIKE '*** (%';
END
GO
