/*
    DMT Bank Settings: a NEFT switch beside IMPS.

    DMTBanks had IsIMPS only, so the settings page could not say whether a bank takes NEFT. The new
    column defaults to 1 (the same default IsIMPS shipped with), so every existing bank keeps
    behaving exactly as before until somebody switches it off.

    Idempotent - safe to re-run.
*/

IF COL_LENGTH('DMTBanks', 'IsNEFT') IS NULL
BEGIN
    ALTER TABLE [DMTBanks] ADD [IsNEFT] bit NOT NULL CONSTRAINT [DF_DMTBanks_IsNEFT] DEFAULT (1);
END
GO
