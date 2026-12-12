/*
    Indexes for the queries that grow with transaction volume.

    Found in a capacity check for 40-50 transactions per second (11 Dec 2026): every date-range
    report and dashboard filtered TransactionMasters on DateTime with no index on it, and
    TransactionDetailss (the wallet ledger) had no index besides its primary key, so a refund's
    lookup by ReferenceID, a user's statement and a day's ledger all scanned the whole table. The
    callback and log tables are read by transaction id on every callback and re-route, also with
    no index.

    Each index matches a query in the code:
      TransactionMasters  (DateTime)                 TransactionMasterRepository.GetAll / Search, admin date ranges
      TransactionMasters  (UserID, DateTime)         the same with a user filter: statements, user reports
      TransactionDetailss (ReferenceID)              TransactionDetailsRepository.GetByReference (refund / reversal)
      TransactionDetailss (UserID, DateTime)         TransactionDetailsRepository.GetByUserID, ledger by user
      TransactionDetailss (DateTime)                 TransactionDetailsRepository.GetFromDate, day ledger
      ProviderCallBackLogs (TransactionMasterID)     ProviderCallBackLogRepository.GetByTransaction
      ProviderRequestResponseLogs (TransactionID)    ProviderRequestResponseLogRepository.GetProviderIDsForTransaction (re-route)
      APIUser*RequestResponseLogs (TransactionMasterID)  GetByTransaction

    Safe to run more than once; each index is created only if it is missing.
*/

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_TransactionMasters_DateTime' AND object_id = OBJECT_ID('dbo.TransactionMasters'))
    CREATE INDEX IX_TransactionMasters_DateTime ON dbo.TransactionMasters (DateTime);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_TransactionMasters_User_DateTime' AND object_id = OBJECT_ID('dbo.TransactionMasters'))
    CREATE INDEX IX_TransactionMasters_User_DateTime ON dbo.TransactionMasters (UserID, DateTime);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_TransactionDetailss_ReferenceID' AND object_id = OBJECT_ID('dbo.TransactionDetailss'))
    CREATE INDEX IX_TransactionDetailss_ReferenceID ON dbo.TransactionDetailss (ReferenceID);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_TransactionDetailss_User_DateTime' AND object_id = OBJECT_ID('dbo.TransactionDetailss'))
    CREATE INDEX IX_TransactionDetailss_User_DateTime ON dbo.TransactionDetailss (UserID, DateTime);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_TransactionDetailss_DateTime' AND object_id = OBJECT_ID('dbo.TransactionDetailss'))
    CREATE INDEX IX_TransactionDetailss_DateTime ON dbo.TransactionDetailss (DateTime);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_ProviderCallBackLogs_TransactionMasterID' AND object_id = OBJECT_ID('dbo.ProviderCallBackLogs'))
    CREATE INDEX IX_ProviderCallBackLogs_TransactionMasterID ON dbo.ProviderCallBackLogs (TransactionMasterID);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_ProviderRequestResponseLogs_TransactionID' AND object_id = OBJECT_ID('dbo.ProviderRequestResponseLogs'))
    CREATE INDEX IX_ProviderRequestResponseLogs_TransactionID ON dbo.ProviderRequestResponseLogs (TransactionID) INCLUDE (ProviderID);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_APIUserInitialRequestResponseLogs_TransactionMasterID' AND object_id = OBJECT_ID('dbo.APIUserInitialRequestResponseLogs'))
    CREATE INDEX IX_APIUserInitialRequestResponseLogs_TransactionMasterID ON dbo.APIUserInitialRequestResponseLogs (TransactionMasterID);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_APIUserCallbackRequestResponseLogs_TransactionMasterID' AND object_id = OBJECT_ID('dbo.APIUserCallbackRequestResponseLogs'))
    CREATE INDEX IX_APIUserCallbackRequestResponseLogs_TransactionMasterID ON dbo.APIUserCallbackRequestResponseLogs (TransactionMasterID);
GO
