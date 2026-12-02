SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRANSACTION;
    DECLARE @LockResult int;
    EXEC @LockResult = sys.sp_getapplock @Resource='PlatformEmailSettingsSchema',
        @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=10000;
    IF @LockResult < 0 THROW 50020, 'Could not lock platform email settings schema.', 1;
    IF OBJECT_ID(N'dbo.PlatformSettings',N'U') IS NULL
        THROW 50021, 'Apply 006_AddPlatformAdministration.sql first.', 1;
    IF COL_LENGTH(N'dbo.PlatformSettings',N'SenderEmail') IS NULL
        ALTER TABLE dbo.PlatformSettings ADD SenderEmail nvarchar(320) NOT NULL DEFAULT N'';
    IF COL_LENGTH(N'dbo.PlatformSettings',N'SmtpPasswordProtected') IS NULL
        ALTER TABLE dbo.PlatformSettings ADD SmtpPasswordProtected nvarchar(max) NOT NULL DEFAULT N'';
    IF COL_LENGTH(N'dbo.PlatformSettings',N'SmtpHost') IS NULL
        ALTER TABLE dbo.PlatformSettings ADD SmtpHost nvarchar(255) NOT NULL DEFAULT N'smtp.gmail.com';
    IF COL_LENGTH(N'dbo.PlatformSettings',N'SmtpPort') IS NULL
        ALTER TABLE dbo.PlatformSettings ADD SmtpPort int NOT NULL DEFAULT 587;
    IF COL_LENGTH(N'dbo.PlatformSettings',N'SmtpEnableSsl') IS NULL
        ALTER TABLE dbo.PlatformSettings ADD SmtpEnableSsl bit NOT NULL DEFAULT 1;
    IF COL_LENGTH(N'dbo.PlatformSettings',N'EmailConfigured') IS NULL
        ALTER TABLE dbo.PlatformSettings ADD EmailConfigured bit NOT NULL DEFAULT 0;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
