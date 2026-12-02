using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Net.Mail;
using System.Security.Cryptography;
using Erp_Aits.Models;
using Erp_Aits.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace Erp_Aits.Controllers;

public partial class AccountController
{
    private const string PendingSignupSession = "PendingCompanySignup";
    private IDataProtector SignupProtector => CompanySignupOtp.Protector(
        HttpContext.RequestServices.GetRequiredService<IDataProtectionProvider>());

    [HttpGet]
    public IActionResult TrialLanding() => View();

    [HttpGet]
    public IActionResult Register() => RegisterView();

    private ViewResult RegisterView(Company? model = null)
    {
        if (Guid.TryParse(HttpContext.Session.GetString(PendingSignupSession), out _))
        {
            using var connection = new SqlConnection(GetConnectionString());
            connection.Open();
            var pending = ReadPendingSignup(connection);
            if (pending?.VerifiedAtUtc is DateTime verified && verified.AddMinutes(CompanySignupOtp.VerificationMinutes) > DateTime.UtcNow)
            {
                ViewData["VerifiedSignupEmail"] = pending.Email;
                ViewData["SignupVerifiedUntilUtc"] = verified.AddMinutes(CompanySignupOtp.VerificationMinutes);
                model ??= new Company { OfficialEmail = pending.Email };
            }
        }
        return View("Register", model);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult SendSignupEmailOtp(SignupEmailInput input)
    {
        if (!TrialSignupEnabled()) return NotFound();
        var email = input.Email?.Trim().ToLowerInvariant() ?? "";
        if (!ModelState.IsValid || email.Length > 320 || !new EmailAddressAttribute().IsValid(email) || email.Length == 0)
            return Json(new SignupEmailResponse(false, "Enter a valid official email address."));
        try
        {
            using var connection = new SqlConnection(GetConnectionString());
            connection.Open();
            CompanySignupOtp.EnsureSchema(connection);
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            using (var cleanup = new SqlCommand("DELETE FROM dbo.PendingCompanySignups WHERE LastSentAtUtc < DATEADD(day,-1,SYSUTCDATETIME())", connection, transaction))
                cleanup.ExecuteNonQuery();
            using (var pending = new SqlCommand("SELECT LastSentAtUtc FROM dbo.PendingCompanySignups WITH (UPDLOCK,HOLDLOCK) WHERE Email=@Email", connection, transaction))
            {
                pending.Parameters.AddWithValue("@Email", email);
                if (pending.ExecuteScalar() is DateTime sent && sent.AddSeconds(CompanySignupOtp.ResendSeconds) > DateTime.UtcNow)
                    return Json(new SignupEmailResponse(false, "Please wait before requesting another code.", email,
                        (int)Math.Ceiling((sent.AddSeconds(CompanySignupOtp.ResendSeconds) - DateTime.UtcNow).TotalSeconds)));
            }
            using (var exists = new SqlCommand("SELECT COUNT(*) FROM dbo.Companies WITH (UPDLOCK,HOLDLOCK) WHERE LOWER(LTRIM(RTRIM(OfficialEmail)))=@Email", connection, transaction))
            {
                exists.Parameters.AddWithValue("@Email", email);
                if (Convert.ToInt32(exists.ExecuteScalar()) > 0)
                    return Json(new SignupEmailResponse(false, "This email is already registered. Sign in or use another address."));
            }
            var id = Guid.NewGuid();
            var code = CompanySignupOtp.Generate();
            // A resend must not reuse the previous code, even when the generated digits collide.
            using (var previous = new SqlCommand("SELECT Id,ProtectedCodeHash FROM dbo.PendingCompanySignups WHERE Email=@Email", connection, transaction))
            {
                previous.Parameters.AddWithValue("@Email", email);
                using var reader = previous.ExecuteReader();
                if (reader.Read())
                {
                    try { while (CompanySignupOtp.Matches(SignupProtector, reader.GetGuid(0), code, reader.GetString(1))) code = CompanySignupOtp.Generate(); }
                    catch (CryptographicException) { /* A fresh code also recovers from retired protection keys. */ }
                }
            }
            using var save = new SqlCommand("""
                DELETE FROM dbo.PendingCompanySignups WHERE Email=@Email;
                INSERT dbo.PendingCompanySignups(Id,Email,ProtectedPayload,ProtectedCodeHash,ExpiresAtUtc,LastSentAtUtc,Attempts,VerifiedAtUtc)
                VALUES(@Id,@Email,N'',@Hash,DATEADD(minute,10,SYSUTCDATETIME()),SYSUTCDATETIME(),0,NULL);
                """, connection, transaction);
            save.Parameters.AddWithValue("@Id", id); save.Parameters.AddWithValue("@Email", email);
            save.Parameters.AddWithValue("@Hash", CompanySignupOtp.ProtectHash(SignupProtector, id, code));
            save.ExecuteNonQuery();
            _signupEmailSender.Send(email, code);
            transaction.Commit();
            HttpContext.Session.SetString(PendingSignupSession, id.ToString());
            return Json(new SignupEmailResponse(true, "Code sent. Check your inbox; it expires in 10 minutes.", email, CompanySignupOtp.ResendSeconds));
        }
        catch (Exception ex) when (ex is SqlException or SmtpException or InvalidOperationException or FormatException)
        {
            _logger.LogError(ex, "Could not send signup email verification");
            return Json(new SignupEmailResponse(false, "We could not send the code. Try again or contact support."));
        }
    }

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult VerifySignupEmailOtp(SignupEmailCodeInput input)
    {
        if (!TrialSignupEnabled()) return NotFound();
        var email = input.Email?.Trim().ToLowerInvariant() ?? "";
        try
        {
            using var connection = new SqlConnection(GetConnectionString()); connection.Open();
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            var pending = ReadPendingSignup(connection, transaction);
            if (pending is null || !string.Equals(email, pending.Email, StringComparison.OrdinalIgnoreCase))
                return Json(new SignupEmailResponse(false, "Request a code for this email address first."));
            if (pending.VerifiedAtUtc is DateTime alreadyVerified && alreadyVerified.AddMinutes(CompanySignupOtp.VerificationMinutes) > DateTime.UtcNow)
                return Json(new SignupEmailResponse(true, "Email verified. Complete your details and create your company.", email,
                    Verified:true, VerifiedUntilUtc:alreadyVerified.AddMinutes(CompanySignupOtp.VerificationMinutes)));
            if (pending.Attempts >= CompanySignupOtp.MaxAttempts)
                return Json(new SignupEmailResponse(false, "You have used all 5 attempts. Request a new code."));
            if (pending.ExpiresAtUtc <= DateTime.UtcNow)
                return Json(new SignupEmailResponse(false, "This code has expired. Request a new code."));
            if (!ModelState.IsValid || !CompanySignupOtp.Matches(SignupProtector, pending.Id, input.Code, pending.ProtectedCodeHash))
            {
                using var attempt = new SqlCommand("UPDATE dbo.PendingCompanySignups SET Attempts=Attempts+1 WHERE Id=@Id", connection, transaction);
                attempt.Parameters.AddWithValue("@Id", pending.Id); attempt.ExecuteNonQuery(); transaction.Commit();
                return Json(new SignupEmailResponse(false, pending.Attempts+1 >= CompanySignupOtp.MaxAttempts
                    ? "You have used all 5 attempts. Request a new code."
                    : $"Incorrect code. {CompanySignupOtp.MaxAttempts-pending.Attempts-1} attempts remaining."));
            }
            using var verified = new SqlCommand("UPDATE dbo.PendingCompanySignups SET VerifiedAtUtc=SYSUTCDATETIME() OUTPUT inserted.VerifiedAtUtc WHERE Id=@Id", connection, transaction);
            verified.Parameters.AddWithValue("@Id", pending.Id);
            var verifiedAt = (DateTime)verified.ExecuteScalar()!;
            transaction.Commit();
            return Json(new SignupEmailResponse(true, "Email verified. Complete your details and create your company.", email,
                Verified:true, VerifiedUntilUtc:verifiedAt.AddMinutes(CompanySignupOtp.VerificationMinutes)));
        }
        catch (Exception ex) when (ex is SqlException or CryptographicException or FormatException)
        {
            _logger.LogError(ex, "Could not verify signup email");
            return Json(new SignupEmailResponse(false, "We could not verify the code. Please request a new code."));
        }
    }

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult Register(Company model)
    {
        if (!TrialSignupEnabled()) return NotFound();
        if (!ModelState.IsValid) return RegisterView(model);
        model.OfficialEmail = model.OfficialEmail.Trim();
        if (model.OfficialEmail.Length > 320)
        {
            ModelState.AddModelError(nameof(Company.OfficialEmail), "Email cannot exceed 320 characters.");
            return RegisterView(model);
        }
        try
        {
            using var connection = new SqlConnection(GetConnectionString()); connection.Open();
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            var pending = ReadPendingSignup(connection, transaction);
            if (pending?.VerifiedAtUtc is not DateTime verified || verified.AddMinutes(CompanySignupOtp.VerificationMinutes) <= DateTime.UtcNow ||
                !string.Equals(pending.Email, model.OfficialEmail, StringComparison.OrdinalIgnoreCase))
            {
                transaction.Rollback();
                ModelState.AddModelError(nameof(Company.OfficialEmail), "Verify your official email before creating the company. Verification is valid for 30 minutes.");
                return RegisterView(model);
            }
            using var command = new SqlCommand("""
                IF EXISTS(SELECT 1 FROM dbo.Companies WITH (UPDLOCK,HOLDLOCK) WHERE LOWER(LTRIM(RTRIM(OfficialEmail)))=LOWER(@Email))
                BEGIN SELECT CAST(0 AS bit); RETURN; END;
                INSERT dbo.Companies(CompanyName,ContactPersonName,OfficialEmail,PhoneNumber,CompanyAddress,GSTNumber,CompanyType,PANNumber,PasswordHash)
                VALUES(@Name,@Contact,@Email,@Phone,@Address,@Gst,@Type,@Pan,@Hash);
                DECLARE @CompanyId int=CONVERT(int,SCOPE_IDENTITY());
                DECLARE @StartedAt datetime2=SYSUTCDATETIME();
                INSERT dbo.CompanyTrials(CompanyId,StartedAtUtc,ExpiresAtUtc,TrialUserLimit)
                SELECT @CompanyId,@StartedAt,DATEADD(day,TrialDays,@StartedAt),TrialUserLimit FROM dbo.PlatformSettings WHERE Id=1;
                IF @@ROWCOUNT<>1 THROW 50013,'Trial configuration is missing.',1;
                SELECT CAST(1 AS bit);
                """, connection, transaction);
            command.Parameters.AddWithValue("@Name", model.CompanyName); command.Parameters.AddWithValue("@Contact", model.ContactPersonName);
            command.Parameters.AddWithValue("@Email", model.OfficialEmail); command.Parameters.AddWithValue("@Phone", model.PhoneNumber);
            command.Parameters.AddWithValue("@Address", model.CompanyAddress); command.Parameters.AddWithValue("@Gst", string.IsNullOrWhiteSpace(model.GSTNumber)?DBNull.Value:(object)model.GSTNumber.ToUpperInvariant());
            command.Parameters.AddWithValue("@Type", model.CompanyType); command.Parameters.AddWithValue("@Pan", model.PANNumber.ToUpperInvariant());
            command.Parameters.AddWithValue("@Hash", HashPassword(model.Password));
            if (command.ExecuteScalar() is not true)
            {
                transaction.Rollback(); ModelState.AddModelError(nameof(Company.OfficialEmail), "This email is already registered.");
                return RegisterView(model);
            }
            using var consume = new SqlCommand("DELETE FROM dbo.PendingCompanySignups WHERE Id=@Id", connection, transaction);
            consume.Parameters.AddWithValue("@Id", pending.Id); consume.ExecuteNonQuery(); transaction.Commit();
            HttpContext.Session.Remove(PendingSignupSession);
            TempData["Success"] = "Company created. Your free trial has started. Sign in to continue.";
            return RedirectToAction(nameof(Login));
        }
        catch (SqlException ex)
        {
            _logger.LogError(ex, "Could not create company after email verification");
            ModelState.AddModelError("", "We could not create your company. Please try again.");
            return RegisterView(model);
        }
    }

    // Old verification links cannot create accounts or bypass the new final submission.
    [HttpGet]
    public IActionResult VerifyTrialSignup() => RedirectToAction(nameof(Register));

    private sealed record PendingSignup(Guid Id, string Email, string ProtectedCodeHash,
        DateTime ExpiresAtUtc, int Attempts, DateTime? VerifiedAtUtc);

    private PendingSignup? ReadPendingSignup(SqlConnection connection, SqlTransaction? transaction = null)
    {
        if (!Guid.TryParse(HttpContext.Session.GetString(PendingSignupSession), out var id)) return null;
        using var command = new SqlCommand("""
            SELECT Id,Email,ProtectedCodeHash,ExpiresAtUtc,Attempts,VerifiedAtUtc
            FROM dbo.PendingCompanySignups WITH (UPDLOCK,HOLDLOCK)
            WHERE Id=@Id AND LastSentAtUtc>=DATEADD(day,-1,SYSUTCDATETIME());
            """, connection, transaction);
        command.Parameters.AddWithValue("@Id", id);
        using var reader = command.ExecuteReader();
        return reader.Read()?new(reader.GetGuid(0),reader.GetString(1),reader.GetString(2),reader.GetDateTime(3),reader.GetInt32(4),reader.IsDBNull(5)?null:reader.GetDateTime(5)):null;
    }

    [HttpGet]
    public async Task<IActionResult> TrialStatus()
    {
        if (!_configuration.GetValue<bool>("CompanyTrials:Enabled")) return NotFound();
        var access = await CompanyTrialAccess.VerifyAsync(HttpContext, _configuration);
        if (access is null) { HttpContext.Session.Clear(); return RedirectToAction(nameof(Login)); }
        HttpContext.Items[CompanyTrialAccess.ViewItem] = access;
        return View(access);
    }

    private bool TrialSignupEnabled() => _configuration.GetValue<bool>("CompanyTrials:Enabled") &&
        _configuration.GetValue<bool>("CompanyTrials:PublicSignupEnabled");
}
