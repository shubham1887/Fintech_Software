/*
    The provider side of commission tax.

    A provider such as Pay1 pays us a commission on every bill (₹92.40 on ₹13,200) and deducts
    TDS from it under 194H (₹1.85 at 2%). That commission is our supply to the provider, so each
    month we owe it a GST invoice. Until now neither half existed: the TDS was not recorded
    anywhere, and invoices were only raised to our own users.

      ProviderTaxProfiles     - per provider (optionally per service): billing name, GSTIN,
                                state, GST mode/rate/SAC, and the TDS section/rate it deducts.
      TransactionMasters.ProviderTDS - the TDS on that bill's ProviderCommission, stamped on
                                settlement.
      TaxInvoiceHeaders.TDS*  - the TDS the counterparty deducts from what it pays on a document.
      ProviderInvoiceLines    - the bills behind a provider invoice. Its own table, because the
                                same bill is also on the retailer's commission invoice and the
                                annexure allows a transaction only once.
*/
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
GO

IF OBJECT_ID('dbo.ProviderTaxProfiles') IS NULL
CREATE TABLE dbo.ProviderTaxProfiles
(
    ProviderTaxProfileID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ProviderTaxProfiles PRIMARY KEY,
    ProviderID      INT            NOT NULL,
    ServiceID       INT            NOT NULL CONSTRAINT DF_ProviderTaxProfiles_ServiceID DEFAULT(0),
    LegalName       NVARCHAR(200)  NOT NULL CONSTRAINT DF_ProviderTaxProfiles_LegalName DEFAULT(''),
    GSTIN           VARCHAR(15)    NOT NULL CONSTRAINT DF_ProviderTaxProfiles_GSTIN DEFAULT(''),
    StateCode       VARCHAR(2)     NOT NULL CONSTRAINT DF_ProviderTaxProfiles_StateCode DEFAULT(''),
    Address         NVARCHAR(500)  NOT NULL CONSTRAINT DF_ProviderTaxProfiles_Address DEFAULT(''),
    GSTMode         VARCHAR(20)    NOT NULL CONSTRAINT DF_ProviderTaxProfiles_GSTMode DEFAULT('EXCLUSIVE'),
    GSTRatePercent  DECIMAL(9,4)   NOT NULL CONSTRAINT DF_ProviderTaxProfiles_GSTRate DEFAULT(18),
    SACCode         VARCHAR(10)    NOT NULL CONSTRAINT DF_ProviderTaxProfiles_SAC DEFAULT('998599'),
    TDSEnabled      BIT            NOT NULL CONSTRAINT DF_ProviderTaxProfiles_TDSEnabled DEFAULT(1),
    TDSSectionCode  VARCHAR(20)    NOT NULL CONSTRAINT DF_ProviderTaxProfiles_TDSSection DEFAULT('194H'),
    TDSRatePercent  DECIMAL(9,4)   NOT NULL CONSTRAINT DF_ProviderTaxProfiles_TDSRate DEFAULT(2),
    IsActive        BIT            NOT NULL CONSTRAINT DF_ProviderTaxProfiles_IsActive DEFAULT(1),
    Remark          VARCHAR(300)   NOT NULL CONSTRAINT DF_ProviderTaxProfiles_Remark DEFAULT(''),
    DateTime        DATETIME2      NOT NULL CONSTRAINT DF_ProviderTaxProfiles_DateTime DEFAULT(SYSDATETIME()),
    UpdatedateTime  DATETIME2      NOT NULL CONSTRAINT DF_ProviderTaxProfiles_Updated DEFAULT(SYSDATETIME()),
    IsDeleted       BIT            NOT NULL CONSTRAINT DF_ProviderTaxProfiles_IsDeleted DEFAULT(0)
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_ProviderTaxProfiles_ProviderID_ServiceID' AND object_id = OBJECT_ID('dbo.ProviderTaxProfiles'))
    CREATE INDEX IX_ProviderTaxProfiles_ProviderID_ServiceID ON dbo.ProviderTaxProfiles (ProviderID, ServiceID);
GO

IF OBJECT_ID('dbo.ProviderInvoiceLines') IS NULL
CREATE TABLE dbo.ProviderInvoiceLines
(
    ProviderInvoiceLineID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ProviderInvoiceLines PRIMARY KEY,
    TaxInvoiceHeaderID  INT           NOT NULL,
    TransactionMasterID INT           NOT NULL,
    ProviderID          INT           NOT NULL,
    TransactionDate     DATETIME2     NOT NULL,
    ReferenceNo         VARCHAR(100)  NOT NULL CONSTRAINT DF_ProviderInvoiceLines_Ref DEFAULT(''),
    BillAmount          DECIMAL(18,2) NOT NULL,
    Commission          DECIMAL(18,2) NOT NULL,
    TaxableValue        DECIMAL(18,2) NOT NULL,
    GSTAmount           DECIMAL(18,2) NOT NULL,
    TDSAmount           DECIMAL(18,2) NOT NULL,
    DateTime            DATETIME2     NOT NULL CONSTRAINT DF_ProviderInvoiceLines_DateTime DEFAULT(SYSDATETIME()),
    UpdatedateTime      DATETIME2     NOT NULL CONSTRAINT DF_ProviderInvoiceLines_Updated DEFAULT(SYSDATETIME()),
    IsDeleted           BIT           NOT NULL CONSTRAINT DF_ProviderInvoiceLines_IsDeleted DEFAULT(0)
);
GO

-- A bill is on ONE live provider invoice; cancelling the invoice (soft-delete) releases it.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_ProviderInvoiceLines_TransactionMasterID' AND object_id = OBJECT_ID('dbo.ProviderInvoiceLines'))
    CREATE UNIQUE INDEX IX_ProviderInvoiceLines_TransactionMasterID
        ON dbo.ProviderInvoiceLines (TransactionMasterID) WHERE [IsDeleted] = 0;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_ProviderInvoiceLines_TaxInvoiceHeaderID' AND object_id = OBJECT_ID('dbo.ProviderInvoiceLines'))
    CREATE INDEX IX_ProviderInvoiceLines_TaxInvoiceHeaderID ON dbo.ProviderInvoiceLines (TaxInvoiceHeaderID);
GO

IF COL_LENGTH('dbo.TransactionMasters', 'ProviderTDS') IS NULL
    ALTER TABLE dbo.TransactionMasters ADD ProviderTDS DECIMAL(18,2) NOT NULL CONSTRAINT DF_TxnMaster_ProviderTDS DEFAULT(0);
GO

IF COL_LENGTH('dbo.TaxInvoiceHeaders', 'TDSSectionCode') IS NULL
    ALTER TABLE dbo.TaxInvoiceHeaders ADD TDSSectionCode VARCHAR(20) NOT NULL CONSTRAINT DF_TaxInvoiceHeaders_TDSSection DEFAULT('');
GO
IF COL_LENGTH('dbo.TaxInvoiceHeaders', 'TDSRatePercent') IS NULL
    ALTER TABLE dbo.TaxInvoiceHeaders ADD TDSRatePercent DECIMAL(9,4) NOT NULL CONSTRAINT DF_TaxInvoiceHeaders_TDSRate DEFAULT(0);
GO
IF COL_LENGTH('dbo.TaxInvoiceHeaders', 'TDSAmount') IS NULL
    ALTER TABLE dbo.TaxInvoiceHeaders ADD TDSAmount DECIMAL(18,2) NOT NULL CONSTRAINT DF_TaxInvoiceHeaders_TDSAmount DEFAULT(0);
GO
