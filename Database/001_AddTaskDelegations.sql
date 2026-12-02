-- Run against the existing CRM database before starting the application.
SET XACT_ABORT ON;

BEGIN TRY
    BEGIN TRANSACTION;

    IF OBJECT_ID(N'dbo.Tasks', N'U') IS NULL
        THROW 50001, 'The CRM Tasks table is missing. Select an existing CRM database.', 1;

    IF COL_LENGTH(N'dbo.Tasks', N'CompanyId') IS NULL
        ALTER TABLE dbo.Tasks ADD CompanyId int NULL;

    IF OBJECT_ID(N'dbo.TaskDelegations', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.TaskDelegations (
            Id int IDENTITY(1,1) PRIMARY KEY,
            TaskId int NOT NULL,
            FromUserId int NULL,
            FromName nvarchar(200) NOT NULL,
            ToUserId int NOT NULL,
            Remark nvarchar(1000) NULL,
            SequenceNumber int NOT NULL,
            DelegatedDate datetime2 NOT NULL DEFAULT GETDATE(),
            ActionType nvarchar(30) NOT NULL DEFAULT 'Assigned'
        );
        CREATE INDEX IX_TaskDelegations_TaskId ON dbo.TaskDelegations(TaskId, SequenceNumber);
    END;

    IF OBJECT_ID(N'dbo.TaskAssignmentCorrections', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.TaskAssignmentCorrections (
            Id int IDENTITY(1,1) PRIMARY KEY,
            TaskId int NOT NULL,
            OldAssigneeId int NOT NULL,
            NewAssigneeId int NOT NULL,
            CorrectedByUserId int NULL,
            CorrectedByName nvarchar(200) NOT NULL,
            Reason nvarchar(500) NULL,
            CorrectedDate datetime2 NOT NULL DEFAULT GETDATE()
        );
        CREATE INDEX IX_TaskAssignmentCorrections_TaskId
            ON dbo.TaskAssignmentCorrections(TaskId, CorrectedDate);
    END;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
