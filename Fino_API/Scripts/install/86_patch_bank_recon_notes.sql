/*
    Bank reconciliation: the reason behind a decision a person made.

    A pairing made by hand, a pairing broken, and a line somebody explained ("opening capital from
    the director", "duplicate of the 14th, bank reversed it") all changed what the reconciliation
    says - and none of them recorded WHY. Months later the only evidence was a "by hand" badge.

    1. BankReconMatches.Note        - why two lines were paired by hand, or why the pair was broken.
    2. BankStatementLines.UserNote  - what a person wrote when they said what a line is.

    Both are plain text, empty by default, and nothing reads them to decide anything: they are for
    the next person who opens the register. Safe to run any number of times.
*/

IF COL_LENGTH('dbo.BankReconMatches', 'Note') IS NULL
    ALTER TABLE dbo.BankReconMatches
        ADD Note NVARCHAR(300) NOT NULL CONSTRAINT DF_BankReconMatches_Note DEFAULT('');
GO

IF COL_LENGTH('dbo.BankStatementLines', 'UserNote') IS NULL
    ALTER TABLE dbo.BankStatementLines
        ADD UserNote NVARCHAR(300) NOT NULL CONSTRAINT DF_BankStatementLines_UserNote DEFAULT('');
GO
