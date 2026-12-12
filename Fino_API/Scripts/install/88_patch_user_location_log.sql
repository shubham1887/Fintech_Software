/*
    Where signed-in users are - not only where they signed in.

    LoginHistories records a position once per sign-in. A session kept alive by refresh tokens never
    signs in again, so for the people who stay logged in for days the only position on file was days
    old. The clients (Android app and browser) now report a fix every few minutes while they are open,
    plus one at every sign-in, into this table; "last known location" is the newest row per user.

    Rows with Status <> 'ok' and blank coordinates are deliberate: they record that the device
    refused or could not give a position, which is itself something the admin needs to see.

    Text coordinates for the same reason as LoginHistories (script 75): blank must mean "not
    supplied", and 0,0 is a real place.

    Idempotent - safe to re-run.
*/

IF OBJECT_ID(N'dbo.UserLocationLogs', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.UserLocationLogs
    (
        UserLocationLogID BIGINT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_UserLocationLogs PRIMARY KEY,
        UserID            INT            NOT NULL,
        Latitude          VARCHAR(32)    NOT NULL CONSTRAINT DF_UserLocationLogs_Latitude DEFAULT (''),
        Longitude         VARCHAR(32)    NOT NULL CONSTRAINT DF_UserLocationLogs_Longitude DEFAULT (''),
        AccuracyMeters    FLOAT          NULL,
        Source            VARCHAR(20)    NOT NULL CONSTRAINT DF_UserLocationLogs_Source DEFAULT (''),
        Status            VARCHAR(20)    NOT NULL CONSTRAINT DF_UserLocationLogs_Status DEFAULT (''),
        Channel           VARCHAR(20)    NOT NULL CONSTRAINT DF_UserLocationLogs_Channel DEFAULT (''),
        IsMock            BIT            NOT NULL CONSTRAINT DF_UserLocationLogs_IsMock DEFAULT (0),
        DeviceID          VARCHAR(150)   NOT NULL CONSTRAINT DF_UserLocationLogs_DeviceID DEFAULT (''),
        AppVersion        VARCHAR(30)    NOT NULL CONSTRAINT DF_UserLocationLogs_AppVersion DEFAULT (''),
        IPAddress         VARCHAR(150)   NOT NULL CONSTRAINT DF_UserLocationLogs_IPAddress DEFAULT (''),
        UserAgent         VARCHAR(500)   NOT NULL CONSTRAINT DF_UserLocationLogs_UserAgent DEFAULT (''),
        FixTime           DATETIME2(7)   NULL,
        [DateTime]        DATETIME2(7)   NOT NULL CONSTRAINT DF_UserLocationLogs_DateTime DEFAULT (SYSDATETIME()),
        UpdatedateTime    DATETIME2(7)   NOT NULL CONSTRAINT DF_UserLocationLogs_Updated DEFAULT (SYSDATETIME()),
        IsDeleted         BIT            NOT NULL CONSTRAINT DF_UserLocationLogs_IsDeleted DEFAULT (0)
    );
    PRINT 'Created dbo.UserLocationLogs.';
END
GO

/* "Newest row per user" and "this user's trail for a date range" are the only two reads. */
IF OBJECT_ID(N'dbo.UserLocationLogs', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes
                   WHERE name = 'IX_UserLocationLogs_User_Id'
                     AND object_id = OBJECT_ID(N'dbo.UserLocationLogs'))
BEGIN
    CREATE INDEX IX_UserLocationLogs_User_Id
        ON dbo.UserLocationLogs (UserID, UserLocationLogID DESC)
        INCLUDE (Latitude, Longitude, Status, [DateTime]);
END
GO

IF OBJECT_ID(N'dbo.UserLocationLogs', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes
                   WHERE name = 'IX_UserLocationLogs_DateTime'
                     AND object_id = OBJECT_ID(N'dbo.UserLocationLogs'))
BEGIN
    CREATE INDEX IX_UserLocationLogs_DateTime ON dbo.UserLocationLogs ([DateTime]);
END
GO
