# CRM database setup

## Super admin configuration portal

Restart the application and open `/SuperAdmin/Login`. This is separate from the
company login. Company administrators cannot access platform administration.
There is no super admin registration endpoint and no automatic account creation.

The application applies `Database/006_AddPlatformAdministration.sql` at startup.
A DBA may also run it in the CRM database before deployment. It adds administration
tables and subscription columns while preserving existing companies and trials.
Existing companies without trial rows retain their legacy access; existing paid
activations without an expiry remain active.

To provision a super admin directly in the database, run this from the repository
root in Windows PowerShell 5.1 or PowerShell 7:

```powershell
./Tools/New-SuperAdminSql.ps1 -Email "your-admin@your-company.com"
```

Enter a password of 8-100 characters at the secure prompt, then execute the
generated `INSERT` in SSMS against the CRM database. The helper never connects to
the database; it generates SQL containing an ASP.NET Core Identity password hash,
not the plaintext password. Choose your own email and password; no default
credentials are supplied. To revoke access through the database, set `IsActive=0`.
When resetting a password directly in the database, replace `PasswordHash` with a
new generated hash and set `SecurityStamp=NEWID()` to revoke existing sessions.

The portal provides company search, trial extension/reduction by company, manual
paid plan activation/renewal, suspension/restoration, upgrade requests with a new
notification count, configuration, password changes, and a change history.
Dates and times in administration are UTC. Shortening a trial into the past
requires explicit confirmation. Paid access has its own expiry; changing trial
dates does not shorten paid access. Suspension does not delete company data.
Conflicting changes in another admin session require reloading before saving.

Paid plan configuration lists plan names and default user allowances. Company admins can request a different total user
allowance, including more users on their current paid plan. Requests appear in
the inbox and notification email; submitting one does not change access.
Super admins approve the company-specific allowance through the company's paid
access form. Non-deleted user accounts, including inactive accounts, count toward
the allowance; the company admin login does not. Lowering a limit preserves
existing users and blocks new additions until capacity is available.

Apply `Database/009_AddPaidPlanDetails.sql` after the earlier migrations when
updating a server database manually. Startup also applies this idempotent schema
update. Existing paid companies retain unlimited users until an administrator
assigns an allowance; plan-default changes do not rewrite company limits.

Configuration sets the duration and user limit for newly verified companies,
available paid plan names, and optional upgrade notification email recipients.
Existing trials retain their own dates and user limits. New companies default to
14 days and three users unless these settings are changed.

Company admins can open **Plan & upgrades** from the CRM navigation, then submit
a plan and message at `/Account/Upgrade`, including after their trial expires.
Only one open request is allowed per company. Requests appear in the super admin
inbox before email delivery is attempted. Recipients start blank, as agreed;
requests show `Not configured` until recipients are supplied. Future requests use
the configured recipients and the existing SMTP settings. Failed emails show
`Failed` while retaining the inbox message. Request submission never activates
paid access; the super admin must confirm payment/approval and activate it.
Configured notification recipients are also listed on the company upgrade page
as manual email contacts with links that open the user's email application.

Super admin authentication uses a separate 30-minute cookie, database-validated
security stamps and antiforgery protection. Super admin sign-in allows unlimited
attempts without an account lockout or login rate limit. Invalid sign-ins show
only `Invalid credentials.` Previous lockout timestamps do not block sign-in.
Password changes revoke existing sessions. Account recovery/provisioning
is managed through the database; no public registration or password recovery
form is provided for super admins.

The integration checks below also cover super admin database provisioning, login,
authorization, rendered pages, trial changes, subscriptions, suspension, audit
history, upgrade notifications, and email failure handling using temporary data.

## Company signup email OTP

### GST autofill through ERPNext

Manage the site URL, GST method, API key, and API secret in **Super Admin >
Configuration > ERPNext GST lookup**. Script `008_AddErpNextGstSettings.sql` is
applied at startup and stores the key and secret protected with Data Protection.
Credentials are never returned in configuration forms, browser responses, or audit
history. Blank credential fields retain existing values. Changing the site requires
re-entering both credentials. Re-enter them after deploying to a server that uses
different Data Protection keys. No ERPNext secrets belong in `appsettings.json`.

On Create company, enter a GSTIN and select **Fetch**. The server calls the
configured Frappe method using token authentication and maps the returned business
name and permanent address into the form. PAN is extracted from the GSTIN;
company type is filled only when available and recognized. Fields remain editable.
OTP email verification is still required. Lookup failure does not block manual
entry. Successful lookups are cached for ten minutes to reduce repeated calls.

The integration uses `/api/method/india_compliance.gst_india.utils.gstin_info.get_gstin_info`
with a `gstin` parameter. The ERPNext API user needs the permissions required by
India Compliance, including desk access. The optional local setup flag
`--configure-erpnext` reads `CRM_ERPNEXT_URL`, `CRM_ERPNEXT_KEY`,
`CRM_ERPNEXT_SECRET`, and `CRM_ERPNEXT_METHOD` from process environment variables
and saves them to protected database settings without making a GST query.

Company signup verifies the official email before the final company submission.
Use the small **Verify email** button below the email field, enter the six-digit
code in the same form, and then choose **Create company**. Email verification
alone creates no company and starts no trial. The final submission creates the
company and its configured trial together. Existing companies keep their login.

Successful verification is bound to the browser session and the exact email for
30 minutes. Changing the email requires verification of the new address. The
server rejects company creation without a matching, unexpired verification, even
if the client-side button is bypassed. Creating the company consumes verification.

Codes expire after 10 minutes and allow five failed attempts. Resending is limited
to once per 60 seconds per email, resets the attempt count, and invalidates the
previous code. A failed email send rolls back the replacement so the previous code
remains valid until its original expiry. Pending signups require the same browser
session; expired sessions can request a new code. Pending email verifications older
than 24 hours are removed when another code is requested.

`Database/005_AddCompanySignupVerification.sql` creates the pending signup table.
The application applies this idempotent script at startup and when sending codes;
a DBA can run it in advance if the application account cannot create tables.
It also adds `VerifiedAtUtc` to an existing pending signup table. The OTP hash is
protected with ASP.NET Core Data Protection. Persist and share Data Protection
keys across application instances. Company details and passwords are not sent
with the email verification request or stored in the pending table. The existing
`ProtectedPayload` column is retained for schema compatibility and left empty by
the new flow. Plaintext OTPs are never stored or displayed in the application.

Manage email delivery in **Super Admin > Configuration > Outgoing email account**.
Set the sender email and app password there. SMTP host, port, and STARTTLS are
available under server settings (Gmail defaults to `smtp.gmail.com`, port 587).
Leaving the app password blank retains the saved secret; changing the sender
requires its corresponding password. A separate checkbox removes a saved password.
The form never returns the existing password, and audit history never contains it.

`Database/007_AddPlatformEmailSettings.sql` adds protected SMTP storage. Startup
applies it and imports legacy `EmailSettings` once when database settings have not
been configured. After verifying migration, remove `EmailSettings` from JSON
configuration. The one-time `--migrate-email-settings` application argument imports
and verifies credentials without starting the web server or sending mail. Once
configured, email delivery reads the database rather than JSON or environment
credentials. The settings are used by OTPs, recovery emails, upgrade notifications,
and campaigns using the platform sender.

Keep the application's ASP.NET Core Data Protection keys when moving or restoring
the database, or re-enter the app password on the destination server. No email
verification bypass is provided when SMTP is unavailable.

Upgrade emails include company contact information, current plan and access state,
user counts, trial dates, requested plan, the company's message, and submission
times in UTC and India time. They provide HTML and plain text versions and use the
requester's email as Reply-To. Configure `AppSettings:PublicUrl` (or `BaseUrl`) with
the deployed CRM URL to include a direct link to company administration. Localhost
URLs are omitted from emailed links.

Run the signup integration checks with
`dotnet run --project Tests/CompanySignupOtpChecks`. They use LocalDB integrated
authentication by default, create and remove a randomly named temporary database,
and simulate email delivery. They never use the application's configured CRM
database. Set `OTP_TEST_SQL` to a SQL Server connection string with permission to
create temporary test databases when LocalDB is unavailable.

These steps prepare a restored CRM database for task delegation and company trials.
Open SQL Server Management Studio (SSMS), connect to the intended SQL Server instance,
and select the restored CRM database before running any script.

1. Restore the backup. A restore over an existing database replaces its current data.
2. Run the task delegation script.
3. Run the company trial script.
4. Run the trial administration script to enable manual activation and extensions.
5. Review legacy company ownership and links, then run the company-link constraints script.

Run each code block in its entirety in SSMS. Keep the GO batch separators in the
trial administration script. Scripts check whether their tables, indexes, or
constraints already exist. They do not reconcile an existing table with a different
schema.

Existing companies receive no trial row from script 002. Signup creates the trial
row for a new company. The per-company trial user limit is enforced by the application
code in UsersController.

## Inspect the restored companies

Check the IDs before assigning any existing records to a company.

```sql
SELECT DB_NAME() AS CurrentDatabase;

SELECT Id, CompanyName, OfficialEmail
FROM dbo.Companies
ORDER BY Id;
```

Company IDs and ownership from another database must be verified against this
restored database. Composite foreign keys allow nullable ownership values, so a
successful constraint script alone does not establish complete company isolation.
Review missing ownership and cross-company links before enabling public signup.

## Task delegation tables

```sql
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
```

## Company trial table

```sql
-- Run against the existing CRM database before enabling company trials.
SET XACT_ABORT ON;

BEGIN TRY
    BEGIN TRANSACTION;

    IF OBJECT_ID(N'dbo.Companies', N'U') IS NULL
        THROW 50002, 'The CRM Companies table is missing. Select an existing CRM database.', 1;

    IF OBJECT_ID(N'dbo.CompanyTrials', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.CompanyTrials (
            CompanyId int NOT NULL,
            StartedAtUtc datetime2 NOT NULL,
            ExpiresAtUtc datetime2 NOT NULL,
            ActivatedAtUtc datetime2 NULL,
            CONSTRAINT PK_CompanyTrials PRIMARY KEY (CompanyId),
            CONSTRAINT FK_CompanyTrials_Companies_CompanyId
                FOREIGN KEY (CompanyId) REFERENCES dbo.Companies(Id)
        );
    END;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
```

## Trial activation and extensions

```sql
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
```

## Company-link constraints

```sql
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
```

## Application startup

The application also runs RecordScopeSchema.Ensure at startup. That routine adds record-scope columns, indexes, triggers, and functions. The SQL blocks above do not replace it.

Test the upgrade and company isolation against a restored copy before using it with customer data.
