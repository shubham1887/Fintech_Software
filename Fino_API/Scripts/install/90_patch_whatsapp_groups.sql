-- ============================================================================
-- WhatsApp inbox: groups.
--
--  [WhatsAppChats].[IsGroup]        the chat is a WhatsApp group (Jid ends @g.us);
--                                   its Name is the group's subject, Phone is blank.
--  [WhatsAppMessages].[SenderJid]   who wrote an incoming group message (phone JID
--                                   when known, else WhatsApp's "@lid" alias).
--  [WhatsAppMessages].[SenderRaw]   the address WhatsApp delivered it under - read
--                                   receipts and quoted replies in a group must name it.
--  [WhatsAppMessages].[SenderName]  the name shown above the bubble.
--
-- Idempotent: every statement is guarded, so a re-run is a no-op.
-- ============================================================================
SET NOCOUNT ON;
GO

IF COL_LENGTH(N'WhatsAppChats', N'IsGroup') IS NULL
    ALTER TABLE [WhatsAppChats] ADD [IsGroup] bit NOT NULL CONSTRAINT [DF_WhatsAppChats_IsGroup] DEFAULT (0);
GO

IF COL_LENGTH(N'WhatsAppMessages', N'SenderJid') IS NULL
    ALTER TABLE [WhatsAppMessages] ADD [SenderJid] varchar(100) NOT NULL CONSTRAINT [DF_WhatsAppMessages_SenderJid] DEFAULT ('');
GO

IF COL_LENGTH(N'WhatsAppMessages', N'SenderRaw') IS NULL
    ALTER TABLE [WhatsAppMessages] ADD [SenderRaw] varchar(100) NOT NULL CONSTRAINT [DF_WhatsAppMessages_SenderRaw] DEFAULT ('');
GO

IF COL_LENGTH(N'WhatsAppMessages', N'SenderName') IS NULL
    ALTER TABLE [WhatsAppMessages] ADD [SenderName] nvarchar(200) NOT NULL CONSTRAINT [DF_WhatsAppMessages_SenderName] DEFAULT (N'');
GO

-- Group chats stored before this patch (none on a normal install: groups were skipped).
UPDATE [WhatsAppChats] SET [IsGroup] = 1 WHERE [Jid] LIKE '%@g.us' AND [IsGroup] = 0;
GO
