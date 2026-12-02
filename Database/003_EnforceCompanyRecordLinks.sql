-- Run in the existing CRM database after reviewing and correcting legacy ownership.
-- WITH CHECK validates existing links. A conflicting link rolls back the whole script.
SET XACT_ABORT ON;

BEGIN TRY
    BEGIN TRANSACTION;

    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Leads') AND name = N'UX_Leads_CompanyId_Id')
        CREATE UNIQUE INDEX UX_Leads_CompanyId_Id ON dbo.Leads(CompanyId, Id);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Opportunities') AND name = N'UX_Opportunities_CompanyId_Id')
        CREATE UNIQUE INDEX UX_Opportunities_CompanyId_Id ON dbo.Opportunities(CompanyId, Id);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Users') AND name = N'UX_Users_CompanyId_Id')
        CREATE UNIQUE INDEX UX_Users_CompanyId_Id ON dbo.Users(CompanyId, Id);

    IF OBJECT_ID(N'dbo.FK_Customers_CompanyLead', N'F') IS NULL
        ALTER TABLE dbo.Customers WITH CHECK ADD CONSTRAINT FK_Customers_CompanyLead
            FOREIGN KEY (CompanyId, LeadId) REFERENCES dbo.Leads(CompanyId, Id);
    IF OBJECT_ID(N'dbo.FK_Opportunities_CompanyLead', N'F') IS NULL
        ALTER TABLE dbo.Opportunities WITH CHECK ADD CONSTRAINT FK_Opportunities_CompanyLead
            FOREIGN KEY (CompanyId, LeadId) REFERENCES dbo.Leads(CompanyId, Id);
    IF OBJECT_ID(N'dbo.FK_Tasks_CompanyLead', N'F') IS NULL
        ALTER TABLE dbo.Tasks WITH CHECK ADD CONSTRAINT FK_Tasks_CompanyLead
            FOREIGN KEY (CompanyId, LeadId) REFERENCES dbo.Leads(CompanyId, Id);
    IF OBJECT_ID(N'dbo.FK_Events_CompanyLead', N'F') IS NULL
        ALTER TABLE dbo.Events WITH CHECK ADD CONSTRAINT FK_Events_CompanyLead
            FOREIGN KEY (CompanyId, LeadId) REFERENCES dbo.Leads(CompanyId, Id);
    IF OBJECT_ID(N'dbo.FK_Tasks_CompanyOpportunity', N'F') IS NULL
        ALTER TABLE dbo.Tasks WITH CHECK ADD CONSTRAINT FK_Tasks_CompanyOpportunity
            FOREIGN KEY (CompanyId, OpportunityId) REFERENCES dbo.Opportunities(CompanyId, Id);
    IF OBJECT_ID(N'dbo.FK_Events_CompanyOpportunity', N'F') IS NULL
        ALTER TABLE dbo.Events WITH CHECK ADD CONSTRAINT FK_Events_CompanyOpportunity
            FOREIGN KEY (CompanyId, OpportunityId) REFERENCES dbo.Opportunities(CompanyId, Id);
    IF OBJECT_ID(N'dbo.FK_Tasks_CompanyAssignee', N'F') IS NULL
        ALTER TABLE dbo.Tasks WITH CHECK ADD CONSTRAINT FK_Tasks_CompanyAssignee
            FOREIGN KEY (CompanyId, AssignedTo) REFERENCES dbo.Users(CompanyId, Id);
    IF OBJECT_ID(N'dbo.FK_Events_CompanyAssignee', N'F') IS NULL
        ALTER TABLE dbo.Events WITH CHECK ADD CONSTRAINT FK_Events_CompanyAssignee
            FOREIGN KEY (CompanyId, AssignedTo) REFERENCES dbo.Users(CompanyId, Id);

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
