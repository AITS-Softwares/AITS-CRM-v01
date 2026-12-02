SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRANSACTION;
    DECLARE @LockResult int;
    EXEC @LockResult = sys.sp_getapplock @Resource='ErpNextGstSettingsSchema', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=10000;
    IF @LockResult < 0 THROW 50030, 'Could not lock ERPNext settings schema.', 1;
    IF OBJECT_ID(N'dbo.PlatformErpNextSettings',N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.PlatformErpNextSettings (
            Id int NOT NULL PRIMARY KEY CHECK(Id=1), Url nvarchar(500) NOT NULL DEFAULT N'',
            GstMethod nvarchar(255) NOT NULL,
            ApiKeyProtected nvarchar(max) NOT NULL DEFAULT N'', ApiSecretProtected nvarchar(max) NOT NULL DEFAULT N'',
            Revision int NOT NULL DEFAULT 0, UpdatedAtUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
        INSERT dbo.PlatformErpNextSettings(Id,GstMethod)
        VALUES(1,N'/api/method/india_compliance.gst_india.utils.gstin_info.get_gstin_info');
    END;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
