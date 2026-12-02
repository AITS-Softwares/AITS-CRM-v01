-- Run after 002_AddCompanyTrials.sql. Execute dbo.UpdateCompanyTrial as an authorized DBA.
SET XACT_ABORT ON;

IF OBJECT_ID(N'dbo.CompanyTrials', N'U') IS NULL
    THROW 50003, 'Apply 002_AddCompanyTrials.sql first.', 1;

IF OBJECT_ID(N'dbo.CompanyTrialAudit', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CompanyTrialAudit (
        Id bigint IDENTITY(1,1) CONSTRAINT PK_CompanyTrialAudit PRIMARY KEY,
        CompanyId int NOT NULL,
        ChangedAtUtc datetime2 NOT NULL,
        ChangedBy sysname NOT NULL,
        PreviousExpiresAtUtc datetime2 NOT NULL,
        ExpiresAtUtc datetime2 NOT NULL,
        PreviousActivatedAtUtc datetime2 NULL,
        ActivatedAtUtc datetime2 NULL,
        Reason nvarchar(500) NOT NULL
    );
END;
GO

CREATE OR ALTER PROCEDURE dbo.UpdateCompanyTrial
    @CompanyId int,
    @Activate bit = 0,
    @ExtendUntilUtc datetime2 = NULL,
    @Reason nvarchar(500)
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    IF @Activate IS NULL OR (@Activate = 0 AND @ExtendUntilUtc IS NULL)
        OR (@Activate = 1 AND @ExtendUntilUtc IS NOT NULL)
        OR NULLIF(LTRIM(RTRIM(@Reason)), N'') IS NULL
        THROW 50004, 'Choose activation or a UTC extension and supply a reason.', 1;

    DECLARE @NowUtc datetime2 = SYSUTCDATETIME();

    UPDATE dbo.CompanyTrials
    SET ActivatedAtUtc = CASE WHEN @Activate = 1 THEN @NowUtc ELSE ActivatedAtUtc END,
        ExpiresAtUtc = COALESCE(@ExtendUntilUtc, ExpiresAtUtc)
    OUTPUT inserted.CompanyId, @NowUtc, ORIGINAL_LOGIN(), deleted.ExpiresAtUtc,
        inserted.ExpiresAtUtc, deleted.ActivatedAtUtc, inserted.ActivatedAtUtc, @Reason
    INTO dbo.CompanyTrialAudit (CompanyId, ChangedAtUtc, ChangedBy, PreviousExpiresAtUtc,
        ExpiresAtUtc, PreviousActivatedAtUtc, ActivatedAtUtc, Reason)
    WHERE CompanyId = @CompanyId
      AND ActivatedAtUtc IS NULL
      AND (@Activate = 1 OR (@ExtendUntilUtc > @NowUtc AND @ExtendUntilUtc > ExpiresAtUtc));

    IF @@ROWCOUNT = 0
        THROW 50005, 'No eligible trial was found for this activation or extension.', 1;
END;
GO
