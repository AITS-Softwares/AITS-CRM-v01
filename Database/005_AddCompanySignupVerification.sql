-- Pending registrations do not grant CRM access or start a trial.
SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRANSACTION;
    DECLARE @LockResult int;
    EXEC @LockResult = sys.sp_getapplock @Resource = 'CompanySignupVerificationSchema',
        @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 10000;
    IF @LockResult < 0 THROW 50006, 'Could not lock company signup schema.', 1;

    IF OBJECT_ID(N'dbo.PendingCompanySignups', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.PendingCompanySignups (
            Id uniqueidentifier NOT NULL CONSTRAINT PK_PendingCompanySignups PRIMARY KEY,
            Email nvarchar(320) NOT NULL,
            ProtectedPayload nvarchar(max) NOT NULL,
            ProtectedCodeHash nvarchar(max) NOT NULL,
            ExpiresAtUtc datetime2 NOT NULL,
            LastSentAtUtc datetime2 NOT NULL,
            Attempts int NOT NULL CONSTRAINT DF_PendingCompanySignups_Attempts DEFAULT 0,
            VerifiedAtUtc datetime2 NULL,
            CONSTRAINT UQ_PendingCompanySignups_Email UNIQUE (Email),
            CONSTRAINT CK_PendingCompanySignups_Attempts CHECK (Attempts BETWEEN 0 AND 5)
        );
    END;
    IF COL_LENGTH(N'dbo.PendingCompanySignups', N'VerifiedAtUtc') IS NULL
        ALTER TABLE dbo.PendingCompanySignups ADD VerifiedAtUtc datetime2 NULL;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
