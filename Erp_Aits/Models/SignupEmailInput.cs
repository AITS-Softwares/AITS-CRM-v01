using System.ComponentModel.DataAnnotations;

namespace Erp_Aits.Models;

public class SignupEmailInput
{
    [Required, EmailAddress, StringLength(320)]
    public string Email { get; set; } = "";
}

public sealed class SignupEmailCodeInput : SignupEmailInput
{
    [Required, RegularExpression(@"^[0-9]{6}$")]
    public string Code { get; set; } = "";
}

public sealed record SignupEmailResponse(bool Success, string Message, string Email = "",
    int ResendAfterSeconds = 0, bool Verified = false, DateTime? VerifiedUntilUtc = null);
