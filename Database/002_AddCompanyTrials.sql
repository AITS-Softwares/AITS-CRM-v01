-- Run against the existing CRM database before enabling company trials.
SET XACT_ABORT ON;

BEGIN TRY
    BEGIN TRANSACTION;

    IF OBJECT_ID(N'dbo.Companies', N'U') IS NULL
        THROW 50002, 'The CRM Companies table is missing. Select an existing CRM database.', 1;

    IF OBJECT_ID(N'dbo.CompanyTrials', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.CompanyTrials (
            CompanyId int NOT NULL,
            StartedAtUtc datetime2 NOT NULL,
            ExpiresAtUtc datetime2 NOT NULL,
            ActivatedAtUtc datetime2 NULL,
            CONSTRAINT PK_CompanyTrials PRIMARY KEY (CompanyId),
            CONSTRAINT FK_CompanyTrials_Companies_CompanyId
                FOREIGN KEY (CompanyId) REFERENCES dbo.Companies(Id)
        );
    END;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
