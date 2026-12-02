using System.ComponentModel.DataAnnotations;

namespace Erp_Aits.Models;

public sealed class PlatformLogin
{
    [Required, EmailAddress] public string Email { get; set; } = "";
    [Required, DataType(DataType.Password)] public string Password { get; set; } = "";
}

public sealed class PlatformSettingsModel
{
    [Range(1, 365)] public int TrialDays { get; set; } = 14;
    [Range(1, 1000)] public int TrialUserLimit { get; set; } = 3;
    [Required, StringLength(2000)] public string PaidPlans { get; set; } = "Standard";
    public List<PaidPlanDetails> PlanDetails { get; set; } = [];
    [StringLength(2000)] public string? UpgradeEmails { get; set; }
    [EmailAddress, StringLength(320)] public string? SenderEmail { get; set; }
    [Required, StringLength(255)] public string SmtpHost { get; set; } = "smtp.gmail.com";
    [Range(1, 65535)] public int SmtpPort { get; set; } = 587;
    public bool SmtpEnableSsl { get; set; } = true;
    [StringLength(256), DataType(DataType.Password)] public string? SmtpPassword { get; set; }
    public bool HasSmtpPassword { get; set; }
    public bool ClearSmtpPassword { get; set; }
    public int Revision { get; set; }
    public string[] Plans => PaidPlans.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
}

public sealed class PaidPlanDetails
{
    [Required, StringLength(100)] public string Name { get; set; } = "";
    [Range(1, 10000)] public int? UserLimit { get; set; }
}

public sealed record PlatformCompany(int Id, string Name, string Email, bool Enabled, int Users,
    DateTime? TrialStarted, DateTime? TrialExpiry, DateTime? PaidStarted, string? PaidPlan,
    DateTime? PaidExpiry, int Revision, int? TrialUserLimit, int? PaidUserLimit = null)
{
    public int? UserLimit => IsPaid ? PaidUserLimit : TrialUserLimit;
    public bool IsPaid => PaidStarted.HasValue;
    public string Status => !Enabled ? "Suspended" : IsPaid
        ? PaidExpiry <= DateTime.UtcNow ? "Paid expired" : "Paid"
        : TrialExpiry.HasValue ? TrialExpiry <= DateTime.UtcNow ? "Trial expired" : "Trial active" : "Legacy access";
}

public sealed record PlatformAudit(long Id, string Actor, string Action, string Before, string After, string Reason, DateTime AtUtc);
public sealed record PlatformRequest(int Id, int CompanyId, string CompanyName, string RequestedBy,
    string Plan, string Message, string Status, DateTime SubmittedAtUtc, int Revision, string EmailState, int? RequestedUserLimit = null);
public sealed record PlatformCompanyDetail(PlatformCompany Company, PlatformSettingsModel Settings,
    List<PlatformAudit> History, List<PlatformRequest> Requests);
public sealed record PlatformDashboard(List<PlatformCompany> Companies, int Total, int Trials, int Expired, int Paid, int Suspended);

public sealed class CompanyTrialEdit
{
    public int CompanyId { get; set; }
    public int Revision { get; set; }
    [Required] public DateTime? ExpiresAtUtc { get; set; }
    [Required, StringLength(500)] public string Reason { get; set; } = "";
    public bool ConfirmImmediateExpiry { get; set; }
}

public sealed class CompanyPaidEdit
{
    [Range(1, 10000)] public int? UserLimit { get; set; }
    public int CompanyId { get; set; }
    public int Revision { get; set; }
    [Required, StringLength(100)] public string PlanName { get; set; } = "";
    [Required] public DateTime? ExpiresAtUtc { get; set; }
    [Required, StringLength(500)] public string Reason { get; set; } = "";
}

public sealed class UpgradeRequestInput
{
    [Range(1, 10000)] public int? RequestedUserLimit { get; set; }
    [Required, StringLength(100)] public string PlanName { get; set; } = "";
    [Required, StringLength(2000)] public string Message { get; set; } = "";
}
public sealed record CompanyUpgradePage(PlatformSettingsModel Settings, List<PlatformRequest> Requests);

public sealed class PlatformPasswordChange
{
    [Required, DataType(DataType.Password)] public string CurrentPassword { get; set; } = "";
    [Required, StringLength(100, MinimumLength=8), DataType(DataType.Password)] public string NewPassword { get; set; } = "";
    [Compare(nameof(NewPassword)), DataType(DataType.Password)] public string ConfirmPassword { get; set; } = "";
}
