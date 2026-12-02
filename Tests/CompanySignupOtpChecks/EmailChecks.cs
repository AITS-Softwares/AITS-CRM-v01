using System.Text;
using Erp_Aits.Models;
using Erp_Aits.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

static class EmailChecks
{
    public static void Run(IConfiguration configuration,IDataProtectionProvider protection,PlatformAdminStore store,int companyId,Action<bool,string> check)
    {
        const string initialPassword="InitialFixture123!";
        configuration["EmailSettings:User"]="sender@example.test";
        configuration["EmailSettings:Password"]=initialPassword;
        var provider=new PlatformEmailSettings(configuration,protection);
        check(provider.ImportLegacy()&&provider.Get().Password==initialPassword,"existing email credentials migrate to encrypted database settings");
        using(var c=new SqlConnection(configuration.GetConnectionString("DefaultConnection")))
        {
            c.Open();using var cmd=new SqlCommand("SELECT SmtpPasswordProtected FROM PlatformSettings WHERE Id=1",c);
            var saved=(string)cmd.ExecuteScalar()!;check(!saved.Contains(initialPassword)&&saved.Length>initialPassword.Length,"SMTP password is not stored as plaintext");
        }
        configuration["EmailSettings:Password"]="DoNotOverwriteFixture123!";
        check(!provider.ImportLegacy()&&provider.Get().Password==initialPassword,"migration never overwrites saved email settings");
        var settings=store.Settings();check(settings.HasSmtpPassword&&settings.SmtpPassword is null,"configuration never returns the saved app password");
        store.SaveSettings(settings,"fixture@example.test","Keep existing SMTP password");
        check(provider.Get().Password==initialPassword,"blank app password retains the saved secret");
        settings=store.Settings();settings.SmtpPassword="RotatedFixture123!";
        store.SaveSettings(settings,"fixture@example.test","Rotate SMTP password");
        check(provider.Get().Password=="RotatedFixture123!"&&!store.History().Any(a=>a.After.Contains("RotatedFixture123!")),"SMTP password rotation works without leaking the secret into audit history");
        settings=store.Settings();settings.SenderEmail="changed@example.test";
        try { store.SaveSettings(settings,"fixture@example.test","Change sender without password");throw new Exception("Sender password was not required"); }
        catch(InvalidOperationException){check(true,"changing the sender requires its app password");}
        configuration["AppSettings:PublicUrl"]="https://crm.example.test";
        var request=new PlatformRequest(123,companyId,"Company A","a@example.test","Business","<script>alert('x')</script>\nPlease upgrade 25 users.","New",new DateTime(2026,12,1,7,39,0),0,"Pending",25);
        using var email=new UpgradeRequestNotifier(configuration,provider).CreateMessage(request,"sender@example.test");
        check(email.Subject.Contains("Company A")&&email.Subject.Contains("Business")&&email.Body.Contains("Contact person:")&&email.Body.Contains("Trial expiry:")&&email.Body.Contains("13:09 IST")&&email.Body.Contains("Requested total users: 25"),"detailed upgrade email includes company, plan, trial, contact and local-time details");
        using var htmlReader=new StreamReader(email.AlternateViews[0].ContentStream,Encoding.UTF8,true,1024,true);
        var html=htmlReader.ReadToEnd();
        check(html.Contains("&lt;script&gt;")&&!html.Contains("<script>")&&html.Contains($"https://crm.example.test/SuperAdmin/Company/{companyId}"),"HTML upgrade email escapes company messages and includes a safe portal link");
        check(email.ReplyToList.Single().Address==request.RequestedBy,"reply-to directs administrators to the company requester");
        configuration["AppSettings:PublicUrl"]=null;
        configuration["EmailSettings:User"]=null;configuration["EmailSettings:Password"]=null;
    }
}
