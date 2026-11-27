using Microsoft.Data.SqlClient;

namespace Erp_Aits.Services;

public static class RecordScopeSchema
{
    public static void Ensure(string connectionString)
    {
        using var connection = new SqlConnection(connectionString);
        connection.Open();
        using var command = new SqlCommand(Sql, connection) { CommandTimeout = 120 };
        command.ExecuteNonQuery();
    }

    private const string Sql = @"
IF COL_LENGTH('Leads','OwnerUserId') IS NULL ALTER TABLE Leads ADD OwnerUserId INT NULL;
IF COL_LENGTH('Leads','CreatedByUserId') IS NULL ALTER TABLE Leads ADD CreatedByUserId INT NULL;
IF COL_LENGTH('Customers','CreatedByUserId') IS NULL ALTER TABLE Customers ADD CreatedByUserId INT NULL;
IF COL_LENGTH('Opportunities','CreatedByUserId') IS NULL ALTER TABLE Opportunities ADD CreatedByUserId INT NULL;
IF COL_LENGTH('Campaigns','CreatedByUserId') IS NULL ALTER TABLE Campaigns ADD CreatedByUserId INT NULL;
IF COL_LENGTH('Calls','AssignedToUserId') IS NULL ALTER TABLE Calls ADD AssignedToUserId INT NULL;
IF COL_LENGTH('CallCampaigns','CreatedByUserId') IS NULL ALTER TABLE CallCampaigns ADD CreatedByUserId INT NULL;
IF COL_LENGTH('Events','CreatedByUserId') IS NULL ALTER TABLE Events ADD CreatedByUserId INT NULL;
IF COL_LENGTH('Tasks','CreatedByUserId') IS NULL ALTER TABLE Tasks ADD CreatedByUserId INT NULL;

IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE name='IX_Leads_RecordScope') EXEC('CREATE INDEX IX_Leads_RecordScope ON Leads(OwnerUserId,CreatedByUserId,IsDeleted)');
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE name='IX_Customers_RecordScope') EXEC('CREATE INDEX IX_Customers_RecordScope ON Customers(CreatedByUserId,AgentId,LeadId,IsActive)');
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE name='IX_Opportunities_RecordScope') EXEC('CREATE INDEX IX_Opportunities_RecordScope ON Opportunities(CreatedByUserId,LeadId,IsDeleted)');
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE name='IX_Events_RecordScope') EXEC('CREATE INDEX IX_Events_RecordScope ON Events(AssignedTo,CreatedByUserId,LeadId,OpportunityId,IsDeleted)');
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE name='IX_Tasks_RecordScope') EXEC('CREATE INDEX IX_Tasks_RecordScope ON Tasks(AssignedTo,CreatedByUserId,LeadId,OpportunityId,IsDeleted)');
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE name='IX_TaskDelegations_RecordScope') EXEC('CREATE INDEX IX_TaskDelegations_RecordScope ON TaskDelegations(TaskId,FromUserId,ToUserId)');

EXEC('UPDATE l SET OwnerUserId=u.Id FROM Leads l JOIN Users u ON LOWER(LTRIM(RTRIM(u.Name)))=LOWER(LTRIM(RTRIM(l.LeadOwner))) WHERE l.OwnerUserId IS NULL');
EXEC('UPDATE l SET CreatedByUserId=u.Id FROM Leads l JOIN Users u ON LOWER(LTRIM(RTRIM(u.Name)))=LOWER(LTRIM(RTRIM(l.CreatedBy))) WHERE l.CreatedByUserId IS NULL');
EXEC('UPDATE c SET CreatedByUserId=u.Id FROM Customers c JOIN Users u ON LOWER(LTRIM(RTRIM(u.Name)))=LOWER(LTRIM(RTRIM(c.CreatedBy))) WHERE c.CreatedByUserId IS NULL');
EXEC('UPDATE o SET CreatedByUserId=u.Id FROM Opportunities o JOIN Users u ON LOWER(LTRIM(RTRIM(u.Name)))=LOWER(LTRIM(RTRIM(o.CreatedBy))) WHERE o.CreatedByUserId IS NULL');
EXEC('UPDATE c SET AssignedToUserId=u.Id FROM Calls c JOIN Users u ON LOWER(LTRIM(RTRIM(u.Name)))=LOWER(LTRIM(RTRIM(c.AssignedTo))) WHERE c.AssignedToUserId IS NULL');
EXEC('UPDATE c SET CreatedByUserId=u.Id FROM CallCampaigns c JOIN Users u ON LOWER(LTRIM(RTRIM(u.Name)))=LOWER(LTRIM(RTRIM(c.CreatedByName))) WHERE c.CreatedByUserId IS NULL');
EXEC('UPDATE e SET CreatedByUserId=u.Id FROM Events e JOIN Users u ON LOWER(LTRIM(RTRIM(u.Name)))=LOWER(LTRIM(RTRIM(e.CreatedBy))) WHERE e.CreatedByUserId IS NULL');
EXEC('UPDATE t SET CreatedByUserId=u.Id FROM Tasks t JOIN Users u ON LOWER(LTRIM(RTRIM(u.Name)))=LOWER(LTRIM(RTRIM(t.CreatedBy))) WHERE t.CreatedByUserId IS NULL');

EXEC('CREATE OR ALTER TRIGGER dbo.TR_Leads_RecordScope ON dbo.Leads AFTER INSERT,UPDATE AS
BEGIN SET NOCOUNT ON;
 UPDATE l SET OwnerUserId=COALESCE(l.OwnerUserId,ou.Id),CreatedByUserId=COALESCE(l.CreatedByUserId,cu.Id)
 FROM Leads l JOIN inserted i ON i.Id=l.Id
 LEFT JOIN Users ou ON LOWER(LTRIM(RTRIM(ou.Name)))=LOWER(LTRIM(RTRIM(i.LeadOwner)))
 LEFT JOIN Users cu ON LOWER(LTRIM(RTRIM(cu.Name)))=LOWER(LTRIM(RTRIM(i.CreatedBy)));
END');
EXEC('CREATE OR ALTER TRIGGER dbo.TR_Customers_RecordScope ON dbo.Customers AFTER INSERT,UPDATE AS
BEGIN SET NOCOUNT ON; UPDATE c SET CreatedByUserId=COALESCE(c.CreatedByUserId,u.Id) FROM Customers c JOIN inserted i ON i.Id=c.Id LEFT JOIN Users u ON LOWER(LTRIM(RTRIM(u.Name)))=LOWER(LTRIM(RTRIM(i.CreatedBy))); END');
EXEC('CREATE OR ALTER TRIGGER dbo.TR_Opportunities_RecordScope ON dbo.Opportunities AFTER INSERT,UPDATE AS
BEGIN SET NOCOUNT ON; UPDATE o SET CreatedByUserId=COALESCE(o.CreatedByUserId,u.Id) FROM Opportunities o JOIN inserted i ON i.Id=o.Id LEFT JOIN Users u ON LOWER(LTRIM(RTRIM(u.Name)))=LOWER(LTRIM(RTRIM(i.CreatedBy))); END');
EXEC('CREATE OR ALTER TRIGGER dbo.TR_Calls_RecordScope ON dbo.Calls AFTER INSERT,UPDATE AS
BEGIN SET NOCOUNT ON; UPDATE c SET AssignedToUserId=COALESCE(c.AssignedToUserId,u.Id) FROM Calls c JOIN inserted i ON i.Id=c.Id LEFT JOIN Users u ON LOWER(LTRIM(RTRIM(u.Name)))=LOWER(LTRIM(RTRIM(i.AssignedTo))); END');
EXEC('CREATE OR ALTER TRIGGER dbo.TR_CallCampaigns_RecordScope ON dbo.CallCampaigns AFTER INSERT,UPDATE AS
BEGIN SET NOCOUNT ON; UPDATE c SET CreatedByUserId=COALESCE(c.CreatedByUserId,u.Id) FROM CallCampaigns c JOIN inserted i ON i.Id=c.Id LEFT JOIN Users u ON LOWER(LTRIM(RTRIM(u.Name)))=LOWER(LTRIM(RTRIM(i.CreatedByName))); END');
EXEC('CREATE OR ALTER TRIGGER dbo.TR_Events_RecordScope ON dbo.Events AFTER INSERT,UPDATE AS
BEGIN SET NOCOUNT ON; UPDATE e SET CreatedByUserId=COALESCE(e.CreatedByUserId,u.Id) FROM Events e JOIN inserted i ON i.Id=e.Id LEFT JOIN Users u ON LOWER(LTRIM(RTRIM(u.Name)))=LOWER(LTRIM(RTRIM(i.CreatedBy))); END');
EXEC('CREATE OR ALTER TRIGGER dbo.TR_Tasks_RecordScope ON dbo.Tasks AFTER INSERT,UPDATE AS
BEGIN SET NOCOUNT ON; UPDATE t SET CreatedByUserId=COALESCE(t.CreatedByUserId,u.Id) FROM Tasks t JOIN inserted i ON i.Id=t.Id LEFT JOIN Users u ON LOWER(LTRIM(RTRIM(u.Name)))=LOWER(LTRIM(RTRIM(i.CreatedBy))); END');

EXEC('CREATE OR ALTER FUNCTION dbo.fn_UserCanAccessTask(@UserId INT,@TaskId INT) RETURNS BIT AS BEGIN
 DECLARE @Result BIT=0; IF EXISTS(SELECT 1 FROM Tasks t WHERE t.Id=@TaskId AND t.IsDeleted=0 AND
 (t.AssignedTo=@UserId OR t.CreatedByUserId=@UserId OR EXISTS(SELECT 1 FROM TaskDelegations d WHERE d.TaskId=t.Id AND (d.FromUserId=@UserId OR d.ToUserId=@UserId)))) SET @Result=1; RETURN @Result; END');
EXEC('CREATE OR ALTER FUNCTION dbo.fn_UserCanAccessEvent(@UserId INT,@EventId INT) RETURNS BIT AS BEGIN
 DECLARE @Result BIT=0; IF EXISTS(SELECT 1 FROM Events e WHERE e.Id=@EventId AND e.IsDeleted=0 AND (e.AssignedTo=@UserId OR e.CreatedByUserId=@UserId
 OR EXISTS(SELECT 1 FROM Users u WHERE u.Id=@UserId AND u.Name IN (e.CoPartner1,e.CoPartner2,e.CoPartner3,e.CoPartner4,e.CoPartner5)))) SET @Result=1; RETURN @Result; END');
EXEC('CREATE OR ALTER FUNCTION dbo.fn_UserCanAccessLead(@UserId INT,@LeadId INT) RETURNS BIT AS BEGIN
 DECLARE @Result BIT=0; IF EXISTS(SELECT 1 FROM Leads l WHERE l.Id=@LeadId AND l.IsDeleted=0 AND
 (l.OwnerUserId=@UserId OR l.CreatedByUserId=@UserId OR EXISTS(SELECT 1 FROM Tasks t WHERE t.LeadId=l.Id AND dbo.fn_UserCanAccessTask(@UserId,t.Id)=1)
 OR EXISTS(SELECT 1 FROM Events e WHERE e.LeadId=l.Id AND dbo.fn_UserCanAccessEvent(@UserId,e.Id)=1)
 OR EXISTS(SELECT 1 FROM Callbacks cb WHERE cb.LeadId=l.Id AND cb.AssignedToUserId=@UserId))) SET @Result=1; RETURN @Result; END');
EXEC('CREATE OR ALTER FUNCTION dbo.fn_UserCanAccessOpportunity(@UserId INT,@OpportunityId INT) RETURNS BIT AS BEGIN
 DECLARE @Result BIT=0; IF EXISTS(SELECT 1 FROM Opportunities o WHERE o.Id=@OpportunityId AND o.IsDeleted=0 AND
 (o.CreatedByUserId=@UserId OR (o.LeadId IS NOT NULL AND dbo.fn_UserCanAccessLead(@UserId,o.LeadId)=1)
 OR EXISTS(SELECT 1 FROM Tasks t WHERE t.OpportunityId=o.Id AND dbo.fn_UserCanAccessTask(@UserId,t.Id)=1)
 OR EXISTS(SELECT 1 FROM Events e WHERE e.OpportunityId=o.Id AND dbo.fn_UserCanAccessEvent(@UserId,e.Id)=1))) SET @Result=1; RETURN @Result; END');
EXEC('CREATE OR ALTER FUNCTION dbo.fn_UserCanAccessCustomer(@UserId INT,@CustomerId INT) RETURNS BIT AS BEGIN
 DECLARE @Result BIT=0; IF EXISTS(SELECT 1 FROM Customers c WHERE c.Id=@CustomerId AND c.IsActive=1 AND
 (c.CreatedByUserId=@UserId OR c.AgentId=@UserId OR (c.LeadId IS NOT NULL AND dbo.fn_UserCanAccessLead(@UserId,c.LeadId)=1))) SET @Result=1; RETURN @Result; END');
EXEC('CREATE OR ALTER FUNCTION dbo.fn_UserCanAccessCampaign(@UserId INT,@CampaignId INT) RETURNS BIT AS BEGIN
 DECLARE @Result BIT=0; IF EXISTS(SELECT 1 FROM Campaigns c WHERE c.Id=@CampaignId AND c.IsDeleted=0 AND c.CreatedByUserId=@UserId) SET @Result=1; RETURN @Result; END');
EXEC('CREATE OR ALTER FUNCTION dbo.fn_UserCanAccessCall(@UserId INT,@CallId INT) RETURNS BIT AS BEGIN
 DECLARE @Result BIT=0; IF EXISTS(SELECT 1 FROM Calls c WHERE c.Id=@CallId AND (c.AssignedToUserId=@UserId
 OR (c.LeadId IS NOT NULL AND dbo.fn_UserCanAccessLead(@UserId,c.LeadId)=1)
 OR (c.OpportunityId IS NOT NULL AND dbo.fn_UserCanAccessOpportunity(@UserId,c.OpportunityId)=1))) SET @Result=1; RETURN @Result; END');
";
}
