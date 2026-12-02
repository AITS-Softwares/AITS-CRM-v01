using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Text;
using System.Text.RegularExpressions;
using Erp_Aits.Models;
using Microsoft.Data.SqlClient;

namespace Erp_Aits.Services;

public interface IUpgradeRequestNotifier
{
    string Send(PlatformRequest request, PlatformSettingsModel settings);
}

public sealed class UpgradeRequestNotifier(IConfiguration configuration, IPlatformEmailSettings emailSettings) : IUpgradeRequestNotifier
{
    public string Send(PlatformRequest request, PlatformSettingsModel settings)
    {
        var recipients=(settings.UpgradeEmails??"").Split([',',';','\r','\n'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        if(recipients.Length==0)return "Not configured";
        var smtpSettings=emailSettings.Get();
        using var message=CreateMessage(request,smtpSettings.User);
        foreach(var recipient in recipients.Distinct(StringComparer.OrdinalIgnoreCase))message.To.Add(recipient);
        using var smtp=PlatformEmailSettings.CreateClient(smtpSettings);
        smtp.Send(message);return "Sent";
    }

    // Also usable for an offline preview: this method never sends email.
    public MailMessage CreateMessage(PlatformRequest request,string sender)
    {
        using var connection=new SqlConnection(configuration.GetConnectionString("DefaultConnection"));connection.Open();
        using var command=new SqlCommand("""
            SELECT c.ContactPersonName,c.OfficialEmail,c.PhoneNumber,c.CompanyAddress,c.IsActive,
                t.StartedAtUtc,t.ExpiresAtUtc,t.ActivatedAtUtc,t.PaidPlanName,t.PaidExpiresAtUtc,
                (SELECT COUNT(*) FROM dbo.Users u WHERE u.CompanyId=c.Id AND u.IsDeleted=0),t.TrialUserLimit,t.PaidUserLimit
            FROM dbo.Companies c LEFT JOIN dbo.CompanyTrials t ON t.CompanyId=c.Id WHERE c.Id=@Id;
            """,connection);
        command.Parameters.AddWithValue("@Id",request.CompanyId);
        using var reader=command.ExecuteReader();
        if(!reader.Read())throw new InvalidOperationException("The company for this upgrade request no longer exists.");
        string Text(int i)=>reader.IsDBNull(i)?"Not provided":reader.GetString(i);
        DateTime? Date(int i)=>reader.IsDBNull(i)?null:reader.GetDateTime(i);
        static string Format(DateTime? value)=>value.HasValue?value.Value.ToString("dd MMM yyyy, HH:mm",CultureInfo.InvariantCulture)+" UTC":"Not applicable";
        var paidStart=Date(7);var trialEnd=Date(6);var paidEnd=Date(9);
        var currentPlan=paidStart.HasValue?(reader.IsDBNull(8)?"Paid plan":reader.GetString(8)):trialEnd.HasValue?"Free trial":"Legacy access";
        var now=DateTime.UtcNow;
        var accountStatus=!reader.GetBoolean(4)?"Suspended":paidStart.HasValue?(paidEnd<=now?"Paid access expired":"Paid access active"):(trialEnd<=now?"Trial expired":"Active");
        var rows=new List<(string Label,string Value)>
        {
            ("Company",request.CompanyName),("Company ID",request.CompanyId.ToString()),
            ("Contact person",Text(0)),("Official company email",Text(1)),("Phone number",Text(2)),("Company address",Text(3)),
            ("Current plan",currentPlan),("Account status",accountStatus),("CRM users",reader.GetInt32(10).ToString()+" (company login excluded)"),
            ("Trial started",Format(Date(5))),("Trial expiry",Format(trialEnd))
        };
        if(!paidStart.HasValue&&trialEnd.HasValue)
        {
            rows.Add(("Trial time remaining",Math.Max(0,(int)Math.Ceiling((trialEnd.Value-now).TotalDays))+" days"));
            if(!reader.IsDBNull(11))rows.Add(("Trial user limit",reader.GetInt32(11).ToString()));
        }
        if(paidStart.HasValue)rows.Add(("Paid access expiry",paidEnd.HasValue?Format(paidEnd):"No expiry"));
        if(paidStart.HasValue)rows.Add(("Paid user limit",reader.IsDBNull(12)?"Unlimited":reader.GetInt32(12).ToString()));
        rows.Add(("Requested total users",request.RequestedUserLimit?.ToString()??"Not specified"));
        rows.Add(("Requested plan",request.Plan));rows.Add(("Requested by",request.RequestedBy));rows.Add(("Request status",request.Status));
        var submittedUtc=DateTime.SpecifyKind(request.SubmittedAtUtc,DateTimeKind.Utc);
        rows.Add(("Submitted (India time)",submittedUtc.AddMinutes(330).ToString("dd MMM yyyy, HH:mm",CultureInfo.InvariantCulture)+" IST (UTC+05:30)"));
        rows.Add(("Submitted (UTC)",Format(submittedUtc)));

        var portalUrl=PortalUrl(request.CompanyId);
        var plain=new StringBuilder($"CRM UPGRADE REQUEST #{request.Id}\n\n{request.CompanyName} has requested an upgrade to {request.Plan}.\n\n");
        foreach(var row in rows)plain.AppendLine($"{row.Label}: {row.Value}");
        plain.AppendLine($"\nCOMPANY MESSAGE\n{request.Message}\n\nNEXT STEPS\n1. Review the company and requested plan.\n2. Contact the requester to confirm requirements and payment.\n3. Activate paid access from the company page after approval.\n");
        plain.AppendLine(portalUrl is null?"Open CRM > Super admin > Upgrade requests to review this request.":$"Review company and activate plan: {portalUrl}");
        static string E(string? value)=>WebUtility.HtmlEncode(value??"");
        static string Lines(string value)=>E(value).Replace("\r\n","\n").Replace("\r","\n").Replace("\n","<br />");
        var table=string.Join("",rows.Select(row=>$"<tr><td style='padding:10px 14px;border-bottom:1px solid #edf0f7;color:#78849e;font-size:12px;width:38%;vertical-align:top'>{E(row.Label)}</td><td style='padding:10px 14px;border-bottom:1px solid #edf0f7;color:#263653;font-size:12px;vertical-align:top;word-break:break-word'>{Lines(row.Value)}</td></tr>"));
        var action=portalUrl is null
            ? "<p style='font-size:13px;color:#697792'>Open CRM → Super admin → Upgrade requests to review this request.</p>"
            : $"<p style='margin:24px 0'><a href='{E(portalUrl)}' style='display:inline-block;padding:13px 22px;border-radius:9px;background:#5865f2;color:white;text-decoration:none;font-size:13px;font-weight:700'>Review company &amp; activate plan →</a></p>";
        var html=$"""
            <!doctype html><html lang="en"><body style="margin:0;background:#f3f5fb;font-family:Segoe UI,Arial,sans-serif;color:#25345f">
            <table role="presentation" style="width:100%;border-collapse:collapse"><tr><td style="padding:28px 14px">
            <table role="presentation" style="width:100%;max-width:680px;margin:auto;border:1px solid #e3e7f2;border-radius:16px;background:white;border-spacing:0;overflow:hidden">
            <tr><td style="padding:23px 28px;background:#5865f2;color:white"><strong style="font-size:23px">CRM</strong><span style="float:right;font-size:12px;padding-top:7px">Upgrade request #{request.Id}</span></td></tr>
            <tr><td style="padding:28px"><span style="font-size:10px;letter-spacing:1.5px;color:#7b83ae">COMPANY UPGRADE REQUEST</span>
            <h1 style="font-size:24px;line-height:1.3;margin:12px 0">{E(request.CompanyName)} wants to upgrade</h1>
            <p style="font-size:14px;color:#6f7b94;line-height:1.7">A request for the <strong>{E(request.Plan)}</strong> plan is ready for review.</p>
            <h2 style="font-size:15px;margin-top:26px">Company and request details</h2><table style="width:100%;border-collapse:collapse;border:1px solid #edf0f7">{table}</table>
            <h2 style="font-size:15px;margin-top:26px">Message from the company</h2><div style="padding:18px;border-left:3px solid #8992f4;border-radius:8px;background:#f6f7fe;font-size:13px;color:#4b5876;line-height:1.8">{Lines(request.Message)}</div>
            <h2 style="font-size:15px;margin-top:26px">What to do next</h2><ol style="padding-left:20px;font-size:13px;color:#6f7b94;line-height:1.9"><li>Review the company's current access and requested plan.</li><li>Reply to the requester to confirm requirements and payment.</li><li>Activate paid access from the company page after approval.</li></ol>
            {action}<p style="font-size:11px;color:#929cb1;line-height:1.7;border-top:1px solid #edf0f7;padding-top:18px">The company's current access remains in place until you activate the new plan. This notification was generated by CRM.</p>
            </td></tr></table></td></tr></table></body></html>
            """;
        var subject=$"CRM upgrade request #{request.Id} | {request.CompanyName} | {request.Plan}";
        var message=new MailMessage
        {
            From=new MailAddress(sender),Subject=Regex.Replace(subject,@"\s+"," ").Trim(),SubjectEncoding=Encoding.UTF8,
            Body=plain.ToString(),BodyEncoding=Encoding.UTF8,IsBodyHtml=false
        };
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(html,Encoding.UTF8,MediaTypeNames.Text.Html));
        if(MailAddress.TryCreate(request.RequestedBy,out var replyTo)&&replyTo.Address==request.RequestedBy.Trim())message.ReplyToList.Add(replyTo);
        return message;
    }

    private string? PortalUrl(int companyId)
    {
        var configured=configuration["AppSettings:PublicUrl"]??configuration["BaseUrl"];
        if(!Uri.TryCreate(configured,UriKind.Absolute,out var root)||root.IsLoopback||root.Scheme is not ("http" or "https")||root.UserInfo.Length>0)return null;
        return new Uri(new Uri(root.GetLeftPart(UriPartial.Path).TrimEnd('/')+"/"),$"SuperAdmin/Company/{companyId}").AbsoluteUri;
    }
}
