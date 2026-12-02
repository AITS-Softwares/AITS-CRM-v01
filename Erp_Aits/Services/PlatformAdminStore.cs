using System.Data;
using System.Text.Json;
using System.ComponentModel.DataAnnotations;
using System.Net.Mail;
using Erp_Aits.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;

namespace Erp_Aits.Services;

public sealed class PlatformAdminStore(IConfiguration configuration, IDataProtectionProvider protection)
{
    public const string Scheme = "PlatformAdmin";
    public const string Role = "PlatformSuperAdmin";
    private readonly PasswordHasher<string> hasher = new();

    public SqlConnection Open()
    {
        var connection = new SqlConnection(configuration.GetConnectionString("DefaultConnection"));
        connection.Open();
        return connection;
    }

    public static void EnsureSchema(string connectionString)
    {
        using var connection = new SqlConnection(connectionString);
        connection.Open();
        using var stream = typeof(PlatformAdminStore).Assembly.GetManifestResourceStream("Erp_Aits.Database.PlatformAdministration.sql")!;
        using var reader = new StreamReader(stream);
        using var command = new SqlCommand(reader.ReadToEnd(), connection);
        command.ExecuteNonQuery();
        using var detailsStream = typeof(PlatformAdminStore).Assembly.GetManifestResourceStream("Erp_Aits.Database.PaidPlanDetails.sql")!;
        using var detailsReader = new StreamReader(detailsStream);
        using var detailsCommand = new SqlCommand(detailsReader.ReadToEnd(), connection);
        detailsCommand.ExecuteNonQuery();
    }

    public bool HasAdmin()
    {
        using var connection = Open();
        using var cmd = new SqlCommand("SELECT COUNT(*) FROM dbo.PlatformAdmins WHERE IsActive=1", connection);
        return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
    }

    public sealed record AdminIdentity(int Id, string Email, Guid Stamp);

    public AdminIdentity? Authenticate(string email, string password)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var find = new SqlCommand("SELECT Id,Email,PasswordHash,SecurityStamp FROM dbo.PlatformAdmins WITH (UPDLOCK,ROWLOCK) WHERE Email=@Email AND IsActive=1", connection, transaction);
        find.Parameters.AddWithValue("@Email", email.Trim().ToLowerInvariant());
        int id;
        string canonicalEmail, hash;
        Guid stamp;
        using (var reader = find.ExecuteReader())
        {
            if (!reader.Read()) return null;
            id = reader.GetInt32(0); canonicalEmail = reader.GetString(1); hash = reader.GetString(2);
            stamp = reader.GetGuid(3);
        }
        var verified = hasher.VerifyHashedPassword(canonicalEmail, hash, password);
        if (verified == PasswordVerificationResult.Failed)
            return null;
        using var reset = new SqlCommand("UPDATE dbo.PlatformAdmins SET FailedAttempts=0,LockedUntilUtc=NULL,PasswordHash=@Hash WHERE Id=@Id", connection, transaction);
        reset.Parameters.AddWithValue("@Id", id);
        reset.Parameters.AddWithValue("@Hash", verified == PasswordVerificationResult.SuccessRehashNeeded ? hasher.HashPassword(canonicalEmail, password) : hash);
        reset.ExecuteNonQuery(); transaction.Commit();
        return new(id, canonicalEmail, stamp);
    }

    public bool ValidSession(string? id, string? stamp)
    {
        if (!int.TryParse(id, out var adminId) || !Guid.TryParse(stamp, out var securityStamp)) return false;
        using var connection = Open();
        using var cmd = new SqlCommand("SELECT COUNT(*) FROM dbo.PlatformAdmins WHERE Id=@Id AND SecurityStamp=@Stamp AND IsActive=1", connection);
        cmd.Parameters.AddWithValue("@Id", adminId); cmd.Parameters.AddWithValue("@Stamp", securityStamp);
        return Convert.ToInt32(cmd.ExecuteScalar()) == 1;
    }

    public void ChangePassword(int id, string currentPassword, string newPassword)
    {
        if (newPassword.Length is < 8 or > 100) throw new InvalidOperationException("Use a password between 8 and 100 characters.");
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        using var find = new SqlCommand("SELECT Email,PasswordHash FROM dbo.PlatformAdmins WITH (UPDLOCK) WHERE Id=@Id AND IsActive=1", connection, tx);
        find.Parameters.AddWithValue("@Id", id);
        string email, hash;
        using (var reader = find.ExecuteReader())
        {
            if (!reader.Read()) throw new InvalidOperationException("Account unavailable.");
            email = reader.GetString(0); hash = reader.GetString(1);
        }
        if (hasher.VerifyHashedPassword(email, hash, currentPassword) == PasswordVerificationResult.Failed)
            throw new InvalidOperationException("The current password is incorrect.");
        using var update = new SqlCommand("UPDATE dbo.PlatformAdmins SET PasswordHash=@Hash,SecurityStamp=NEWID(),FailedAttempts=0,LockedUntilUtc=NULL WHERE Id=@Id", connection, tx);
        update.Parameters.AddWithValue("@Hash", hasher.HashPassword(email, newPassword)); update.Parameters.AddWithValue("@Id", id);
        update.ExecuteNonQuery();
        Audit(connection, tx, null, email, "Password changed", "", "All existing admin sessions revoked", "Admin password change");
        tx.Commit();
    }

    public PlatformSettingsModel Settings()
    {
        using var connection = Open();
        using var cmd = new SqlCommand("SELECT TrialDays,TrialUserLimit,PaidPlans,UpgradeEmails,Revision,SenderEmail,SmtpHost,SmtpPort,SmtpEnableSsl,CASE WHEN SmtpPasswordProtected=N'' THEN 0 ELSE 1 END,PaidPlanDetailsJson FROM dbo.PlatformSettings WHERE Id=1", connection);
        using var reader = cmd.ExecuteReader(); reader.Read();
        var model = new PlatformSettingsModel() { TrialDays=reader.GetInt32(0), TrialUserLimit=reader.GetInt32(1), PaidPlans=reader.GetString(2), UpgradeEmails=reader.GetString(3), Revision=reader.GetInt32(4),
            SenderEmail=reader.GetString(5) is {Length:>0} sender?sender:null, SmtpHost=reader.GetString(6), SmtpPort=reader.GetInt32(7), SmtpEnableSsl=reader.GetBoolean(8), HasSmtpPassword=reader.GetInt32(9)==1 };
        var details=JsonSerializer.Deserialize<List<PaidPlanDetails>>(reader.GetString(10)) ?? [];
        model.PlanDetails=model.Plans.Select(name=>details.FirstOrDefault(p=>string.Equals(p.Name,name,StringComparison.OrdinalIgnoreCase)) ?? new PaidPlanDetails { Name=name }).ToList();
        return model;
    }

    public void SaveSettings(PlatformSettingsModel model, string actor, string reason)
    {
        RequireReason(reason);
        if(model.PlanDetails.Count>0)
        {
            if(model.PlanDetails.Count>20)throw new InvalidOperationException("Keep between 1 and 20 plans.");
            foreach(var plan in model.PlanDetails)
            {
                plan.Name=plan.Name.Trim();
                if(!Validator.TryValidateObject(plan,new ValidationContext(plan),[],true))
                    throw new InvalidOperationException("Check each plan name and user allowance.");
            }
            if(model.PlanDetails.Select(p=>p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=model.PlanDetails.Count)
                throw new InvalidOperationException("Each plan needs a different name.");
            model.PaidPlans=string.Join("\n",model.PlanDetails.Select(p=>p.Name));
        }
        var sender = model.SenderEmail?.Trim() ?? "";
        if (sender.Length>320 || (sender.Length>0 && (!MailAddress.TryCreate(sender,out var senderAddress)||senderAddress.Address!=sender)) ||
            string.IsNullOrWhiteSpace(model.SmtpHost) || model.SmtpHost.Length>255 || Uri.CheckHostName(model.SmtpHost.Trim())==UriHostNameType.Unknown || model.SmtpPort is <1 or >65535)
            throw new InvalidOperationException("Enter a valid sender email, SMTP host, and port.");
        if (model.SmtpPassword is {Length:>256} || (model.ClearSmtpPassword&&!string.IsNullOrEmpty(model.SmtpPassword)))
            throw new InvalidOperationException("Enter a new app password or choose to remove the saved password.");
        if (!string.IsNullOrEmpty(model.SmtpPassword)&&sender.Length==0)
            throw new InvalidOperationException("Enter the sender email for this app password.");
        if (model.TrialDays is < 1 or > 365 || model.TrialUserLimit is < 1 or > 1000 ||
            model.Plans.Length is < 1 or > 20 || model.Plans.Any(p => p.Length > 100) || model.PaidPlans.Length > 2000)
            throw new InvalidOperationException("Enter a valid trial duration, user limit, and up to 20 plan names (100 characters each).");
        var emails = (model.UpgradeEmails ?? "").Split([',',';','\r','\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (emails.Any(e => !MailAddress.TryCreate(e, out var parsed) || parsed.Address != e) || string.Join(";", emails).Length > 2000)
            throw new InvalidOperationException("Enter valid notification email addresses, separated by commas or semicolons.");
        using var connection = Open(); using var tx = connection.BeginTransaction();
        using (var previous = new SqlCommand("SELECT SenderEmail,SmtpPasswordProtected FROM dbo.PlatformSettings WITH(UPDLOCK) WHERE Id=1", connection, tx))
        {
            using var previousReader=previous.ExecuteReader(); previousReader.Read();
            if (!string.Equals(previousReader.GetString(0),sender,StringComparison.OrdinalIgnoreCase)&&sender.Length>0&&previousReader.GetString(1).Length>0&&string.IsNullOrEmpty(model.SmtpPassword)&&!model.ClearSmtpPassword)
                throw new InvalidOperationException("Enter the app password for the new sender email.");
        }
        using var cmd = new SqlCommand("""
            UPDATE dbo.PlatformSettings SET TrialDays=@Days,TrialUserLimit=@Limit,PaidPlans=@Plans,
                PaidPlanDetailsJson=@Details,UpgradeEmails=@Emails,SenderEmail=@Sender,SmtpHost=@Host,SmtpPort=@Port,SmtpEnableSsl=@Ssl,EmailConfigured=1,
                SmtpPasswordProtected=CASE WHEN @Clear=1 THEN N'' WHEN @Password<>N'' THEN @Password ELSE SmtpPasswordProtected END,
                Revision=Revision+1 WHERE Id=1 AND Revision=@Revision;
            """, connection, tx);
        cmd.Parameters.AddWithValue("@Details", JsonSerializer.Serialize(model.PlanDetails));
        cmd.Parameters.AddWithValue("@Days", model.TrialDays); cmd.Parameters.AddWithValue("@Limit", model.TrialUserLimit);
        cmd.Parameters.AddWithValue("@Plans", string.Join("\n", model.Plans)); cmd.Parameters.AddWithValue("@Emails", string.Join(";", emails.Distinct(StringComparer.OrdinalIgnoreCase)));
        cmd.Parameters.AddWithValue("@Revision", model.Revision);
        cmd.Parameters.AddWithValue("@Sender",sender); cmd.Parameters.AddWithValue("@Host",model.SmtpHost.Trim());
        cmd.Parameters.AddWithValue("@Port",model.SmtpPort); cmd.Parameters.AddWithValue("@Ssl",model.SmtpEnableSsl);
        cmd.Parameters.AddWithValue("@Clear",model.ClearSmtpPassword);
        cmd.Parameters.AddWithValue("@Password",string.IsNullOrEmpty(model.SmtpPassword)?"":PlatformEmailSettings.Protector(protection).Protect(model.SmtpPassword));
        if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("Settings changed in another session. Reload before saving.");
        Audit(connection, tx, null, actor, "Configuration changed", $"Revision {model.Revision}",
            $"Trial: {model.TrialDays} days; users: {model.TrialUserLimit}; plans: {string.Join(", ", model.Plans)}; details: {JsonSerializer.Serialize(model.PlanDetails)}; notification emails: {string.Join(";", emails)}; sender: {sender}; SMTP: {model.SmtpHost}:{model.SmtpPort}; TLS: {model.SmtpEnableSsl}; app password: {(model.ClearSmtpPassword?"removed":string.IsNullOrEmpty(model.SmtpPassword)?"retained":"changed")}", reason);
        tx.Commit();
    }

    private const string CompanySql = """
        SELECT c.Id,c.CompanyName,c.OfficialEmail,c.IsActive,
            (SELECT COUNT(*) FROM dbo.Users u WHERE u.CompanyId=c.Id AND u.IsDeleted=0),
            t.StartedAtUtc,t.ExpiresAtUtc,t.ActivatedAtUtc,t.PaidPlanName,t.PaidExpiresAtUtc,c.PlatformRevision,t.TrialUserLimit,t.PaidUserLimit
        FROM dbo.Companies c LEFT JOIN dbo.CompanyTrials t ON t.CompanyId=c.Id
        """;

    private static PlatformCompany ReadCompany(SqlDataReader r) => new(r.GetInt32(0),r.GetString(1),r.GetString(2),r.GetBoolean(3),r.GetInt32(4),
        r.IsDBNull(5)?null:r.GetDateTime(5),r.IsDBNull(6)?null:r.GetDateTime(6),r.IsDBNull(7)?null:r.GetDateTime(7),
        r.IsDBNull(8)?null:r.GetString(8),r.IsDBNull(9)?null:r.GetDateTime(9),r.GetInt32(10),r.IsDBNull(11)?null:r.GetInt32(11),r.IsDBNull(12)?null:r.GetInt32(12));

    public PlatformDashboard Dashboard(string? search)
    {
        using var connection = Open();
        using var count = new SqlCommand("""
            SELECT COUNT(*),
                SUM(CASE WHEN c.IsActive=1 AND t.ActivatedAtUtc IS NULL AND t.ExpiresAtUtc>SYSUTCDATETIME() THEN 1 ELSE 0 END),
                SUM(CASE WHEN c.IsActive=1 AND ((t.ActivatedAtUtc IS NULL AND t.ExpiresAtUtc<=SYSUTCDATETIME()) OR (t.ActivatedAtUtc IS NOT NULL AND t.PaidExpiresAtUtc<=SYSUTCDATETIME())) THEN 1 ELSE 0 END),
                SUM(CASE WHEN c.IsActive=1 AND t.ActivatedAtUtc IS NOT NULL AND (t.PaidExpiresAtUtc IS NULL OR t.PaidExpiresAtUtc>SYSUTCDATETIME()) THEN 1 ELSE 0 END),
                SUM(CASE WHEN c.IsActive=0 THEN 1 ELSE 0 END)
            FROM dbo.Companies c LEFT JOIN dbo.CompanyTrials t ON t.CompanyId=c.Id;
            """, connection);
        int[] stats;
        using (var r = count.ExecuteReader()) { r.Read(); stats=Enumerable.Range(0,5).Select(i=>r.IsDBNull(i)?0:r.GetInt32(i)).ToArray(); }
        using var cmd = new SqlCommand(CompanySql.Replace("SELECT c.Id", "SELECT TOP (200) c.Id") + " WHERE (@Search='' OR CHARINDEX(@Search,c.CompanyName)>0 OR CHARINDEX(@Search,c.OfficialEmail)>0) ORDER BY c.Id DESC", connection);
        cmd.Parameters.AddWithValue("@Search", (search ?? "").Trim());
        using var reader=cmd.ExecuteReader(); var companies=new List<PlatformCompany>();
        while(reader.Read()) companies.Add(ReadCompany(reader));
        return new(companies,stats[0],stats[1],stats[2],stats[3],stats[4]);
    }

    private static PlatformCompany? Company(SqlConnection connection, int id, SqlTransaction? tx=null)
    {
        using var cmd=new SqlCommand(CompanySql+" WHERE c.Id=@Id",connection,tx);cmd.Parameters.AddWithValue("@Id",id);
        using var r=cmd.ExecuteReader(); return r.Read()?ReadCompany(r):null;
    }

    public PlatformCompanyDetail? Detail(int id)
    {
        using var connection=Open(); var company=Company(connection,id); if(company is null)return null;
        return new(company,Settings(),History(id),Requests(id));
    }

    public List<PlatformAudit> History(int? companyId=null)
    {
        using var connection=Open();
        using var cmd=new SqlCommand("SELECT TOP(100) Id,Actor,Action,BeforeValue,AfterValue,Reason,ChangedAtUtc FROM dbo.PlatformAudit WHERE (@Id IS NULL OR CompanyId=@Id) ORDER BY Id DESC",connection);
        cmd.Parameters.AddWithValue("@Id",(object?)companyId??DBNull.Value);
        using var r=cmd.ExecuteReader();var result=new List<PlatformAudit>();
        while(r.Read()) result.Add(new(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),r.GetString(5),r.GetDateTime(6)));
        return result;
    }

    public void SetTrial(CompanyTrialEdit edit,string actor)
    {
        if(edit.ExpiresAtUtc is not DateTime expiry)throw new InvalidOperationException("Select the trial expiry date and time.");
        if(expiry<=DateTime.UtcNow&&!edit.ConfirmImmediateExpiry)throw new InvalidOperationException("Confirm that this trial will expire immediately.");
        ChangeCompany(edit.CompanyId,edit.Revision,actor,edit.Reason,"Trial expiry changed",(c,tx,company)=>
        {
            if(company.TrialStarted is DateTime started && expiry<started)throw new InvalidOperationException("Trial expiry cannot be earlier than its start date.");
            using var cmd=new SqlCommand("""
                IF EXISTS(SELECT 1 FROM dbo.CompanyTrials WHERE CompanyId=@Id)
                    UPDATE dbo.CompanyTrials SET ExpiresAtUtc=@Expiry WHERE CompanyId=@Id;
                ELSE
                    INSERT dbo.CompanyTrials(CompanyId,StartedAtUtc,ExpiresAtUtc,TrialUserLimit)
                    SELECT @Id,CASE WHEN @Expiry<SYSUTCDATETIME() THEN @Expiry ELSE SYSUTCDATETIME() END,@Expiry,TrialUserLimit
                    FROM dbo.PlatformSettings WHERE Id=1;
                """,c,tx);
            cmd.Parameters.AddWithValue("@Id",edit.CompanyId);cmd.Parameters.AddWithValue("@Expiry",expiry);cmd.ExecuteNonQuery();
        });
    }

    public void ActivatePaid(CompanyPaidEdit edit,string actor)
    {
        if(edit.ExpiresAtUtc is not DateTime expiry||expiry<=DateTime.UtcNow)throw new InvalidOperationException("Paid access must end in the future.");
        var settings=Settings();
        if(!settings.Plans.Contains(edit.PlanName,StringComparer.OrdinalIgnoreCase) && !IsCurrentPaidPlan(edit.CompanyId,edit.PlanName))throw new InvalidOperationException("Select an available paid plan.");
        var limit=edit.UserLimit ?? settings.PlanDetails.FirstOrDefault(p=>string.Equals(p.Name,edit.PlanName,StringComparison.OrdinalIgnoreCase))?.UserLimit;
        if(limit is null or <1 or >10000)throw new InvalidOperationException("Set the approved company user limit (1 to 10,000).");
        ChangeCompany(edit.CompanyId,edit.Revision,actor,edit.Reason,"Paid access activated",(c,tx,company)=>
        {
            using var cmd=new SqlCommand("""
                IF EXISTS(SELECT 1 FROM dbo.CompanyTrials WHERE CompanyId=@Id)
                    UPDATE dbo.CompanyTrials SET ActivatedAtUtc=COALESCE(ActivatedAtUtc,SYSUTCDATETIME()),PaidPlanName=@Plan,PaidExpiresAtUtc=@Expiry,PaidUserLimit=@UserLimit WHERE CompanyId=@Id;
                ELSE
                    INSERT dbo.CompanyTrials(CompanyId,StartedAtUtc,ExpiresAtUtc,ActivatedAtUtc,PaidPlanName,PaidExpiresAtUtc,TrialUserLimit,PaidUserLimit)
                    SELECT @Id,SYSUTCDATETIME(),SYSUTCDATETIME(),SYSUTCDATETIME(),@Plan,@Expiry,TrialUserLimit,@UserLimit FROM dbo.PlatformSettings WHERE Id=1;
                UPDATE dbo.UpgradeRequests SET Status=N'Activated',Revision=Revision+1,UpdatedAtUtc=SYSUTCDATETIME()
                WHERE CompanyId=@Id AND Status IN(N'New',N'Under review',N'Awaiting payment');
                """,c,tx);
            cmd.Parameters.AddWithValue("@Id",edit.CompanyId);cmd.Parameters.AddWithValue("@UserLimit",limit.Value);cmd.Parameters.AddWithValue("@Plan",edit.PlanName);cmd.Parameters.AddWithValue("@Expiry",expiry);cmd.ExecuteNonQuery();
        });
    }

    public void SetEnabled(int id,int revision,bool enabled,string reason,string actor) =>
        ChangeCompany(id,revision,actor,reason,enabled?"Company restored":"Company suspended",(c,tx,company)=>
        {
            using var cmd=new SqlCommand("UPDATE dbo.Companies SET IsActive=@Enabled WHERE Id=@Id",c,tx);
            cmd.Parameters.AddWithValue("@Enabled",enabled);cmd.Parameters.AddWithValue("@Id",id);cmd.ExecuteNonQuery();
        });

    private void ChangeCompany(int id,int revision,string actor,string reason,string action,Action<SqlConnection,SqlTransaction,PlatformCompany> change)
    {
        RequireReason(reason);
        using var connection=Open();using var tx=connection.BeginTransaction(IsolationLevel.Serializable);
        using var claim=new SqlCommand("UPDATE dbo.Companies SET PlatformRevision=PlatformRevision+1 WHERE Id=@Id AND PlatformRevision=@Revision",connection,tx);
        claim.Parameters.AddWithValue("@Id",id);claim.Parameters.AddWithValue("@Revision",revision);
        if(claim.ExecuteNonQuery()!=1)throw new InvalidOperationException("This company changed in another session or no longer exists. Reload before saving.");
        var before=Company(connection,id,tx)!;change(connection,tx,before);var after=Company(connection,id,tx)!;
        static string Summary(PlatformCompany c)=>$"{c.Status}; trial expiry: {c.TrialExpiry:yyyy-MM-dd HH:mm} UTC; plan: {c.PaidPlan??(c.IsPaid?"Legacy paid":"Trial")}; paid expiry: {c.PaidExpiry:yyyy-MM-dd HH:mm} UTC; user limit: {c.UserLimit?.ToString()??"Unlimited"}";
        Audit(connection,tx,id,actor,action,Summary(before),Summary(after),reason);tx.Commit();
    }

    private static void RequireReason(string reason)
    {
        if(string.IsNullOrWhiteSpace(reason)||reason.Length>500)throw new InvalidOperationException("Supply a reason of up to 500 characters.");
    }

    private static void Audit(SqlConnection c,SqlTransaction tx,int? companyId,string actor,string action,string before,string after,string reason)
    {
        using var cmd=new SqlCommand("INSERT dbo.PlatformAudit(CompanyId,Actor,Action,BeforeValue,AfterValue,Reason) VALUES(@Company,@Actor,@Action,@Before,@After,@Reason)",c,tx);
        cmd.Parameters.AddWithValue("@Company",(object?)companyId??DBNull.Value);cmd.Parameters.AddWithValue("@Actor",actor);
        cmd.Parameters.AddWithValue("@Action",action);cmd.Parameters.AddWithValue("@Before",before);cmd.Parameters.AddWithValue("@After",after);cmd.Parameters.AddWithValue("@Reason",reason.Trim());cmd.ExecuteNonQuery();
    }

    public List<PlatformRequest> Requests(int? companyId=null)
    {
        using var connection=Open();using var cmd=new SqlCommand("""
            SELECT TOP(100) r.Id,r.CompanyId,c.CompanyName,r.RequestedBy,r.PlanName,r.Message,r.Status,r.SubmittedAtUtc,r.Revision,r.EmailState,r.RequestedUserLimit
            FROM dbo.UpgradeRequests r JOIN dbo.Companies c ON c.Id=r.CompanyId
            WHERE (@Company IS NULL OR r.CompanyId=@Company) ORDER BY r.Id DESC;
            """,connection);
        cmd.Parameters.AddWithValue("@Company",(object?)companyId??DBNull.Value);using var r=cmd.ExecuteReader();var result=new List<PlatformRequest>();
        while(r.Read())result.Add(new(r.GetInt32(0),r.GetInt32(1),r.GetString(2),r.GetString(3),r.GetString(4),r.GetString(5),r.GetString(6),r.GetDateTime(7),r.GetInt32(8),r.GetString(9),r.IsDBNull(10)?null:r.GetInt32(10)));
        return result;
    }

    public int NewRequestCount()
    {
        using var c=Open();using var cmd=new SqlCommand("SELECT COUNT(*) FROM dbo.UpgradeRequests WHERE Status=N'New'",c);return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private bool IsCurrentPaidPlan(int companyId,string plan)
    {
        using var connection=Open();
        using var cmd=new SqlCommand("SELECT COUNT(*) FROM dbo.CompanyTrials WHERE CompanyId=@Id AND ActivatedAtUtc IS NOT NULL AND PaidPlanName=@Plan",connection);
        cmd.Parameters.AddWithValue("@Id",companyId);cmd.Parameters.AddWithValue("@Plan",plan);
        return Convert.ToInt32(cmd.ExecuteScalar())==1;
    }

    public int SubmitRequest(int companyId,string actor,UpgradeRequestInput input)
    {
        if(input.RequestedUserLimit is <1 or >10000)throw new InvalidOperationException("Requested users must be between 1 and 10,000.");
        if(string.IsNullOrWhiteSpace(input.Message)||input.Message.Length>2000||(!Settings().Plans.Contains(input.PlanName,StringComparer.OrdinalIgnoreCase)&&!IsCurrentPaidPlan(companyId,input.PlanName)))
            throw new InvalidOperationException("Select an available plan and enter a message of up to 2,000 characters.");
        using var c=Open();using var tx=c.BeginTransaction();
        using var cmd=new SqlCommand("""
            IF NOT EXISTS(SELECT 1 FROM dbo.Companies WHERE Id=@Company AND IsActive=1)
                THROW 50012,'Company access is unavailable.',1;
            INSERT dbo.UpgradeRequests(CompanyId,RequestedBy,PlanName,Message,RequestedUserLimit,EmailState)
            OUTPUT inserted.Id SELECT @Company,@Actor,@Plan,@Message,@RequestedUsers,CASE WHEN UpgradeEmails='' THEN N'Not configured' ELSE N'Pending' END FROM dbo.PlatformSettings WHERE Id=1;
            """,c,tx);
        cmd.Parameters.AddWithValue("@RequestedUsers",(object?)input.RequestedUserLimit??DBNull.Value);
        cmd.Parameters.AddWithValue("@Company",companyId);cmd.Parameters.AddWithValue("@Actor",actor);cmd.Parameters.AddWithValue("@Plan",input.PlanName);cmd.Parameters.AddWithValue("@Message",input.Message.Trim());
        try
        {
            var id=Convert.ToInt32(cmd.ExecuteScalar());
            Audit(c,tx,companyId,actor,"Upgrade requested","",$"Request #{id}: {input.PlanName}; requested users: {input.RequestedUserLimit?.ToString()??"Not specified"}","Company submitted upgrade request");tx.Commit();return id;
        }
        catch(SqlException ex) when(ex.Number is 2601 or 2627){throw new InvalidOperationException("Your company already has an open upgrade request.");}
    }

    public void UpdateRequest(int id,int revision,string status,string reason,string actor)
    {
        RequireReason(reason);
        if(status is not ("Under review" or "Awaiting payment" or "Rejected" or "Cancelled"))throw new InvalidOperationException("Select a valid request status.");
        using var c=Open();using var tx=c.BeginTransaction();
        using var cmd=new SqlCommand("""
            UPDATE dbo.UpgradeRequests SET Status=@Status,Revision=Revision+1,UpdatedAtUtc=SYSUTCDATETIME()
            OUTPUT inserted.CompanyId,deleted.Status
            WHERE Id=@Id AND Revision=@Revision AND Status IN(N'New',N'Under review',N'Awaiting payment');
            """,c,tx);
        cmd.Parameters.AddWithValue("@Id",id);cmd.Parameters.AddWithValue("@Revision",revision);cmd.Parameters.AddWithValue("@Status",status);
        int companyId;string before;
        using(var r=cmd.ExecuteReader())
        {
            if(!r.Read())throw new InvalidOperationException("This request changed or is already closed. Reload before saving.");
            companyId=r.GetInt32(0);before=r.GetString(1);
        }
        Audit(c,tx,companyId,actor,$"Request #{id} updated",before,status,reason);tx.Commit();
    }

    public void SetEmailState(int id,string state)
    {
        using var c=Open();using var cmd=new SqlCommand("UPDATE dbo.UpgradeRequests SET EmailState=@State WHERE Id=@Id",c);
        cmd.Parameters.AddWithValue("@Id",id);cmd.Parameters.AddWithValue("@State",state);cmd.ExecuteNonQuery();
    }
}
