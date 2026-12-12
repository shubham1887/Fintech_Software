-- ============================================================================
-- Admin WhatsApp inbox.
--
--  [WhatsAppChats]     one row per person the linked WhatsApp number talks to,
--                      with the last message and the unread count the badge reads.
--  [WhatsAppMessages]  every message in either direction, unique per chat on
--                      WhatsApp's own message id (writes are upserts).
--
-- The WhatsApp session itself is NOT in the database: the linked-device keys live
-- in the bridge's data folder (App_Data\whatsapp\auth), like WhatsApp Web keeps
-- them in the browser. Logging out deletes that folder, not these rows.
--
-- Idempotent: every statement is guarded, so a re-run is a no-op.
-- ============================================================================
SET NOCOUNT ON;
GO

IF OBJECT_ID(N'[WhatsAppChats]') IS NULL
BEGIN
    CREATE TABLE [WhatsAppChats] (
        [WhatsAppChatID]   int IDENTITY(1,1) NOT NULL,
        [Jid]              varchar(100)   NOT NULL,
        [Phone]            varchar(30)    NOT NULL CONSTRAINT [DF_WhatsAppChats_Phone] DEFAULT (''),
        [Name]             nvarchar(200)  NOT NULL CONSTRAINT [DF_WhatsAppChats_Name] DEFAULT (N''),
        [LinkedUserID]     int            NULL,
        [UnreadCount]      int            NOT NULL CONSTRAINT [DF_WhatsAppChats_Unread] DEFAULT (0),
        [LastMessageText]  nvarchar(300)  NOT NULL CONSTRAINT [DF_WhatsAppChats_LastText] DEFAULT (N''),
        [LastMessageAt]    datetime2      NULL,
        [LastFromMe]       bit            NOT NULL CONSTRAINT [DF_WhatsAppChats_LastFromMe] DEFAULT (0),
        [LastStatus]       varchar(20)    NOT NULL CONSTRAINT [DF_WhatsAppChats_LastStatus] DEFAULT (''),
        [IsArchived]       bit            NOT NULL CONSTRAINT [DF_WhatsAppChats_IsArchived] DEFAULT (0),
        [IsPinned]         bit            NOT NULL CONSTRAINT [DF_WhatsAppChats_IsPinned] DEFAULT (0),
        [DateTime]         datetime2      NOT NULL CONSTRAINT [DF_WhatsAppChats_DateTime] DEFAULT (SYSUTCDATETIME()),
        [UpdatedateTime]   datetime2      NOT NULL CONSTRAINT [DF_WhatsAppChats_Updated] DEFAULT (SYSUTCDATETIME()),
        [IsDeleted]        bit            NOT NULL CONSTRAINT [DF_WhatsAppChats_IsDeleted] DEFAULT (0),
        CONSTRAINT [PK_WhatsAppChats] PRIMARY KEY CLUSTERED ([WhatsAppChatID] ASC)
    );
END;
GO

IF OBJECT_ID(N'[WhatsAppChats]') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_WhatsAppChats_Jid' AND object_id = OBJECT_ID(N'[WhatsAppChats]'))
    CREATE UNIQUE INDEX [IX_WhatsAppChats_Jid] ON [WhatsAppChats] ([Jid] ASC);
GO

IF OBJECT_ID(N'[WhatsAppChats]') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_WhatsAppChats_LastMessageAt' AND object_id = OBJECT_ID(N'[WhatsAppChats]'))
    CREATE INDEX [IX_WhatsAppChats_LastMessageAt] ON [WhatsAppChats] ([LastMessageAt] ASC);
GO

IF OBJECT_ID(N'[WhatsAppMessages]') IS NULL
BEGIN
    CREATE TABLE [WhatsAppMessages] (
        [WhatsAppMessageID]  bigint IDENTITY(1,1) NOT NULL,
        [WhatsAppChatID]     int            NOT NULL,
        [WaMessageID]        varchar(100)   NOT NULL,
        [RemoteJid]          varchar(100)   NOT NULL CONSTRAINT [DF_WhatsAppMessages_RemoteJid] DEFAULT (''),
        [FromMe]             bit            NOT NULL CONSTRAINT [DF_WhatsAppMessages_FromMe] DEFAULT (0),
        [MessageType]        varchar(20)    NOT NULL CONSTRAINT [DF_WhatsAppMessages_Type] DEFAULT ('text'),
        [Body]               nvarchar(max)  NOT NULL CONSTRAINT [DF_WhatsAppMessages_Body] DEFAULT (N''),
        [MediaFile]          varchar(120)   NOT NULL CONSTRAINT [DF_WhatsAppMessages_MediaFile] DEFAULT (''),
        [MediaMime]          varchar(100)   NOT NULL CONSTRAINT [DF_WhatsAppMessages_MediaMime] DEFAULT (''),
        [MediaFileName]      nvarchar(255)  NOT NULL CONSTRAINT [DF_WhatsAppMessages_MediaName] DEFAULT (N''),
        [MediaSize]          bigint         NOT NULL CONSTRAINT [DF_WhatsAppMessages_MediaSize] DEFAULT (0),
        [QuotedWaMessageID]  varchar(100)   NOT NULL CONSTRAINT [DF_WhatsAppMessages_Quoted] DEFAULT (''),
        [Status]             varchar(20)    NOT NULL CONSTRAINT [DF_WhatsAppMessages_Status] DEFAULT (''),
        [SentByUserID]       int            NULL,
        [IsHistorical]       bit            NOT NULL CONSTRAINT [DF_WhatsAppMessages_IsHistorical] DEFAULT (0),
        [IsRevoked]          bit            NOT NULL CONSTRAINT [DF_WhatsAppMessages_IsRevoked] DEFAULT (0),
        [IsEdited]           bit            NOT NULL CONSTRAINT [DF_WhatsAppMessages_IsEdited] DEFAULT (0),
        [MessageAt]          datetime2      NOT NULL,
        [DateTime]           datetime2      NOT NULL CONSTRAINT [DF_WhatsAppMessages_DateTime] DEFAULT (SYSUTCDATETIME()),
        [UpdatedateTime]     datetime2      NOT NULL CONSTRAINT [DF_WhatsAppMessages_Updated] DEFAULT (SYSUTCDATETIME()),
        [IsDeleted]          bit            NOT NULL CONSTRAINT [DF_WhatsAppMessages_IsDeleted] DEFAULT (0),
        CONSTRAINT [PK_WhatsAppMessages] PRIMARY KEY CLUSTERED ([WhatsAppMessageID] ASC)
    );
END;
GO

IF OBJECT_ID(N'[WhatsAppMessages]') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_WhatsAppMessages_WhatsAppChatID_WaMessageID' AND object_id = OBJECT_ID(N'[WhatsAppMessages]'))
    CREATE UNIQUE INDEX [IX_WhatsAppMessages_WhatsAppChatID_WaMessageID] ON [WhatsAppMessages] ([WhatsAppChatID] ASC, [WaMessageID] ASC);
GO

IF OBJECT_ID(N'[WhatsAppMessages]') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_WhatsAppMessages_WhatsAppChatID_MessageAt' AND object_id = OBJECT_ID(N'[WhatsAppMessages]'))
    CREATE INDEX [IX_WhatsAppMessages_WhatsAppChatID_MessageAt] ON [WhatsAppMessages] ([WhatsAppChatID] ASC, [MessageAt] ASC);
GO
