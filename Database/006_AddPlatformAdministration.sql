SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRANSACTION;
    DECLARE @LockResult int;
    EXEC @LockResult = sys.sp_getapplock @Resource = 'PlatformAdministrationSchema',
        @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 10000;
    IF @LockResult < 0 THROW 50010, 'Could not lock platform administration schema.', 1;
    IF OBJECT_ID(N'dbo.Companies', N'U') IS NULL
        THROW 50011, 'Select an existing CRM database.', 1;
    IF COL_LENGTH(N'dbo.Companies', N'PlatformRevision') IS NULL
        ALTER TABLE dbo.Companies ADD PlatformRevision int NOT NULL CONSTRAINT DF_Companies_PlatformRevision DEFAULT 0;
    IF OBJECT_ID(N'dbo.CompanyTrials', N'U') IS NULL
        CREATE TABLE dbo.CompanyTrials (
            CompanyId int NOT NULL PRIMARY KEY REFERENCES dbo.Companies(Id),
            StartedAtUtc datetime2 NOT NULL, ExpiresAtUtc datetime2 NOT NULL, ActivatedAtUtc datetime2 NULL);
    IF COL_LENGTH(N'dbo.CompanyTrials', N'PaidPlanName') IS NULL
        ALTER TABLE dbo.CompanyTrials ADD PaidPlanName nvarchar(100) NULL;
    IF COL_LENGTH(N'dbo.CompanyTrials', N'PaidExpiresAtUtc') IS NULL
        ALTER TABLE dbo.CompanyTrials ADD PaidExpiresAtUtc datetime2 NULL;
    IF COL_LENGTH(N'dbo.CompanyTrials', N'TrialUserLimit') IS NULL
        ALTER TABLE dbo.CompanyTrials ADD TrialUserLimit int NOT NULL CONSTRAINT DF_CompanyTrials_UserLimit DEFAULT 3;
    IF OBJECT_ID(N'dbo.PlatformAdmins', N'U') IS NULL
        CREATE TABLE dbo.PlatformAdmins (
            Id int IDENTITY PRIMARY KEY, Email nvarchar(320) NOT NULL UNIQUE,
            PasswordHash nvarchar(1000) NOT NULL, SecurityStamp uniqueidentifier NOT NULL,
            IsActive bit NOT NULL DEFAULT 1, FailedAttempts int NOT NULL DEFAULT 0,
            LockedUntilUtc datetime2 NULL);
    IF OBJECT_ID(N'dbo.PlatformSettings', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.PlatformSettings (
            Id int PRIMARY KEY CHECK (Id=1), TrialDays int NOT NULL CHECK (TrialDays BETWEEN 1 AND 365),
            TrialUserLimit int NOT NULL CHECK (TrialUserLimit BETWEEN 1 AND 1000),
            PaidPlans nvarchar(2000) NOT NULL, UpgradeEmails nvarchar(2000) NOT NULL,
            Revision int NOT NULL DEFAULT 0);
        INSERT INTO dbo.PlatformSettings(Id,TrialDays,TrialUserLimit,PaidPlans,UpgradeEmails)
        VALUES(1,14,3,N'Standard',N'');
    END;
    IF OBJECT_ID(N'dbo.PlatformAudit', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.PlatformAudit (
            Id bigint IDENTITY PRIMARY KEY, CompanyId int NULL,
            Actor nvarchar(320) NOT NULL, Action nvarchar(100) NOT NULL,
            BeforeValue nvarchar(max) NOT NULL, AfterValue nvarchar(max) NOT NULL,
            Reason nvarchar(500) NOT NULL, ChangedAtUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
        CREATE INDEX IX_PlatformAudit_Company ON dbo.PlatformAudit(CompanyId, Id DESC);
    END;
    IF OBJECT_ID(N'dbo.UpgradeRequests', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.UpgradeRequests (
            Id int IDENTITY PRIMARY KEY, CompanyId int NOT NULL REFERENCES dbo.Companies(Id),
            RequestedBy nvarchar(320) NOT NULL, PlanName nvarchar(100) NOT NULL,
            Message nvarchar(2000) NOT NULL, Status nvarchar(30) NOT NULL DEFAULT N'New',
            SubmittedAtUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
            UpdatedAtUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(), Revision int NOT NULL DEFAULT 0,
            EmailState nvarchar(30) NOT NULL DEFAULT N'Not configured',
            CONSTRAINT CK_UpgradeRequests_Status CHECK (Status IN
                (N'New',N'Under review',N'Awaiting payment',N'Activated',N'Rejected',N'Cancelled')));
        CREATE UNIQUE INDEX UX_UpgradeRequests_OpenCompany ON dbo.UpgradeRequests(CompanyId)
            WHERE Status IN (N'New',N'Under review',N'Awaiting payment');
    END;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
