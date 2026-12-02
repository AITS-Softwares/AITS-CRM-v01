-- Existing paid companies retain their allowance until an admin assigns a limit.
IF COL_LENGTH('dbo.PlatformSettings','PaidPlanDetailsJson') IS NULL
    ALTER TABLE dbo.PlatformSettings ADD PaidPlanDetailsJson nvarchar(max) NOT NULL CONSTRAINT DF_PlatformSettings_PlanDetails DEFAULT N'[]';
IF COL_LENGTH('dbo.CompanyTrials','PaidUserLimit') IS NULL
    ALTER TABLE dbo.CompanyTrials ADD PaidUserLimit int NULL CONSTRAINT CK_CompanyTrials_PaidUserLimit CHECK(PaidUserLimit BETWEEN 1 AND 10000);
IF COL_LENGTH('dbo.UpgradeRequests','RequestedUserLimit') IS NULL
    ALTER TABLE dbo.UpgradeRequests ADD RequestedUserLimit int NULL CONSTRAINT CK_UpgradeRequests_UserLimit CHECK(RequestedUserLimit BETWEEN 1 AND 10000);
