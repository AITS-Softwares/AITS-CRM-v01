-- One-time ownership consolidation, NOT an application startup migration.
-- Take an Erp_CRM backup and stop the CRM app/background jobs before running.
-- Includes unassigned (NULL CompanyId) CRM records and all CRM user accounts.
-- Preserves company accounts, subscriptions, upgrade requests and platform history.
USE [Erp_CRM];
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @TargetCompanyId int = 3;
IF NOT EXISTS(SELECT 1 FROM dbo.Companies WHERE Id=@TargetCompanyId AND IsActive=1)
    THROW 50100,'Company 3 must exist and be active before transferring data.',1;

DROP TABLE IF EXISTS #MoveConstraints;
DROP TABLE IF EXISTS #MoveTables;
DROP TABLE IF EXISTS #MoveResults;
CREATE TABLE #MoveTables(ObjectId int PRIMARY KEY, TableName nvarchar(517) NOT NULL);
INSERT #MoveTables(ObjectId,TableName)
SELECT t.object_id,QUOTENAME(s.name)+N'.'+QUOTENAME(t.name)
FROM sys.tables t
JOIN sys.schemas s ON s.schema_id=t.schema_id
JOIN sys.columns c ON c.object_id=t.object_id AND c.name=N'CompanyId'
WHERE s.name=N'dbo' AND t.is_ms_shipped=0 AND c.is_computed=0
  AND t.temporal_type<>1
  AND t.name NOT IN(N'Companies',N'CompanyTrials',N'CompanyTrialAudit',N'UpgradeRequests',N'PlatformAudit');

CREATE TABLE #MoveConstraints(ObjectId int PRIMARY KEY, TableName nvarchar(517), ConstraintName sysname);
INSERT #MoveConstraints
SELECT DISTINCT fk.object_id,QUOTENAME(s.name)+N'.'+QUOTENAME(t.name),fk.name
FROM sys.foreign_keys fk
JOIN sys.tables t ON t.object_id=fk.parent_object_id
JOIN sys.schemas s ON s.schema_id=t.schema_id
JOIN sys.foreign_key_columns fc ON fc.constraint_object_id=fk.object_id
JOIN sys.columns pc ON pc.object_id=fc.parent_object_id AND pc.column_id=fc.parent_column_id
JOIN sys.columns rc ON rc.object_id=fc.referenced_object_id AND rc.column_id=fc.referenced_column_id
WHERE fk.is_disabled=0 AND (pc.name=N'CompanyId' OR rc.name=N'CompanyId')
  AND (EXISTS(SELECT 1 FROM #MoveTables WHERE ObjectId=fk.parent_object_id)
       OR EXISTS(SELECT 1 FROM #MoveTables WHERE ObjectId=fk.referenced_object_id));

CREATE TABLE #MoveResults(TableName nvarchar(517),RecordsMoved bigint);
DECLARE @Sql nvarchar(max), @Table nvarchar(517), @Constraint sysname, @Moved bigint;
BEGIN TRY
    BEGIN TRANSACTION;

    -- Composite ownership FKs cannot remain enabled while parent and child
    -- CompanyId values are changed in separate SQL statements. All affected
    -- enabled FKs are fully revalidated BEFORE commit; any failure rolls back.
    DECLARE DisableLinks CURSOR LOCAL FAST_FORWARD FOR
        SELECT TableName,ConstraintName FROM #MoveConstraints ORDER BY ObjectId;
    OPEN DisableLinks;
    FETCH NEXT FROM DisableLinks INTO @Table,@Constraint;
    WHILE @@FETCH_STATUS=0
    BEGIN
        SET @Sql=N'ALTER TABLE '+@Table+N' NOCHECK CONSTRAINT '+QUOTENAME(@Constraint)+N';';
        EXEC sys.sp_executesql @Sql;
        FETCH NEXT FROM DisableLinks INTO @Table,@Constraint;
    END;
    CLOSE DisableLinks; DEALLOCATE DisableLinks;

    DECLARE MoveRecords CURSOR LOCAL FAST_FORWARD FOR SELECT TableName FROM #MoveTables ORDER BY TableName;
    OPEN MoveRecords;
    FETCH NEXT FROM MoveRecords INTO @Table;
    WHILE @@FETCH_STATUS=0
    BEGIN
        SET @Sql=N'UPDATE '+@Table+N' SET CompanyId=@Target WHERE CompanyId IS NULL OR CompanyId<>@Target; SET @Count=@@ROWCOUNT;';
        EXEC sys.sp_executesql @Sql,N'@Target int,@Count bigint OUTPUT',@Target=@TargetCompanyId,@Count=@Moved OUTPUT;
        INSERT #MoveResults VALUES(@Table,@Moved);
        FETCH NEXT FROM MoveRecords INTO @Table;
    END;
    CLOSE MoveRecords; DEALLOCATE MoveRecords;

    DECLARE ValidateLinks CURSOR LOCAL FAST_FORWARD FOR
        SELECT TableName,ConstraintName FROM #MoveConstraints ORDER BY ObjectId;
    OPEN ValidateLinks;
    FETCH NEXT FROM ValidateLinks INTO @Table,@Constraint;
    WHILE @@FETCH_STATUS=0
    BEGIN
        SET @Sql=N'ALTER TABLE '+@Table+N' WITH CHECK CHECK CONSTRAINT '+QUOTENAME(@Constraint)+N';';
        EXEC sys.sp_executesql @Sql;
        FETCH NEXT FROM ValidateLinks INTO @Table,@Constraint;
    END;
    CLOSE ValidateLinks; DEALLOCATE ValidateLinks;

    COMMIT TRANSACTION;
    SELECT TableName,RecordsMoved FROM #MoveResults ORDER BY TableName;
END TRY
BEGIN CATCH
    IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
DROP TABLE #MoveConstraints;
DROP TABLE #MoveTables;
DROP TABLE #MoveResults;
