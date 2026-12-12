-- ============================================================================
-- WhatsApp inbox: full sync and system messages.
--
--  [WhatsAppMessages].[MediaCanDownload]  the attachment was not downloaded when it arrived
--                                         (older history, or a failed download) but can still
--                                         be fetched when somebody opens it.
--  [WhatsAppMessages].[Source]            who sent an outgoing message: 'panel' (the inbox),
--                                         'system' (an automatic notification), '' (the phone).
--
-- Idempotent: every statement is guarded, so a re-run is a no-op.
-- ============================================================================
SET NOCOUNT ON;
GO

IF COL_LENGTH(N'WhatsAppMessages', N'MediaCanDownload') IS NULL
    ALTER TABLE [WhatsAppMessages] ADD [MediaCanDownload] bit NOT NULL CONSTRAINT [DF_WhatsAppMessages_MediaCanDownload] DEFAULT (0);
GO

IF COL_LENGTH(N'WhatsAppMessages', N'Source') IS NULL
    ALTER TABLE [WhatsAppMessages] ADD [Source] varchar(20) NOT NULL CONSTRAINT [DF_WhatsAppMessages_Source] DEFAULT ('');
GO

-- Messages typed in the panel before this patch carry the admin's id.
UPDATE [WhatsAppMessages] SET [Source] = 'panel' WHERE [SentByUserID] IS NOT NULL AND [Source] = '';
GO

-- The settings behind "Send system WhatsApp messages from the linked number". Off by default:
-- an install keeps using its WhatsApp gateway until the admin switches this on.
IF NOT EXISTS (SELECT 1 FROM [SettingMasters] WHERE [Key] = 'WhatsAppSendVia')
    INSERT INTO [SettingMasters] ([Key], [Value], [IsOn], [IsSecure], [Description], [IsPassword], [DateTime], [UpdatedateTime], [IsDeleted])
    VALUES ('WhatsAppSendVia', 'Gateway', 1, 0, 'Where automatic WhatsApp messages (OTP, receipts, alerts) are sent from: Gateway (the WhatsApp API in Communication Setup) or Linked (the number linked in WhatsApp Inbox).', 0, GETDATE(), GETDATE(), 0);
GO
IF NOT EXISTS (SELECT 1 FROM [SettingMasters] WHERE [Key] = 'WhatsAppFallbackToGateway')
    INSERT INTO [SettingMasters] ([Key], [Value], [IsOn], [IsSecure], [Description], [IsPassword], [DateTime], [UpdatedateTime], [IsDeleted])
    VALUES ('WhatsAppFallbackToGateway', 'Yes', 1, 0, 'When automatic WhatsApp messages go from the linked number and it is offline: Yes = send through the gateway instead, No = skip.', 0, GETDATE(), GETDATE(), 0);
GO
IF NOT EXISTS (SELECT 1 FROM [SettingMasters] WHERE [Key] = 'WhatsAppSendGapSeconds')
    INSERT INTO [SettingMasters] ([Key], [Value], [IsOn], [IsSecure], [Description], [IsPassword], [DateTime], [UpdatedateTime], [IsDeleted])
    VALUES ('WhatsAppSendGapSeconds', '3', 1, 0, 'Seconds to wait between automatic WhatsApp messages from the linked number, so WhatsApp does not see a burst and block it.', 0, GETDATE(), GETDATE(), 0);
GO
