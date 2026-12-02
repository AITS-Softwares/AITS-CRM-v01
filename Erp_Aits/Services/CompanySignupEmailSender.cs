using System.Net;
using System.Net.Mail;

namespace Erp_Aits.Services;

public interface ICompanySignupEmailSender
{
    void Send(string email, string code);
}

public sealed class CompanySignupEmailSender(IPlatformEmailSettings emailSettings) : ICompanySignupEmailSender
{
    public void Send(string email, string code)
    {
        var settings = emailSettings.Get();
        using var message = new MailMessage(settings.User, email)
        {
            Subject = "Verify your CRM company email",
            Body = $"Your company signup verification code is: {code}\n\nThis code expires in 10 minutes. Your free trial starts only after verification.\n\nIf you did not request this, ignore this email."
        };
        using var smtp = PlatformEmailSettings.CreateClient(settings);
        smtp.Send(message);
    }
}
