using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
using Erp_Aits.Controllers;
using Erp_Aits.Models;
using Erp_Aits.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

static class PlatformChecks
{
    public static async Task Run(string connectionString,IConfiguration configuration,IDataProtectionProvider protection)
    {
        using var c=new SqlConnection(connectionString);c.Open();
        void Sql(string sql){using var cmd=new SqlCommand(sql,c);cmd.ExecuteNonQuery();}
        void Check(bool condition,string label){if(!condition)throw new Exception("FAIL: "+label);Console.WriteLine("PASS: "+label);}
        void Reject(Action action,string label){try{action();}catch(InvalidOperationException){Check(true,label);return;}throw new Exception("FAIL: "+label);}
        Sql("CREATE TABLE Users(Id int IDENTITY PRIMARY KEY,CompanyId int,IsDeleted bit DEFAULT 0,IsActive bit DEFAULT 1,Role nvarchar(30));");
        PlatformAdminStore.EnsureSchema(connectionString);
        var store=new PlatformAdminStore(configuration,protection);
        Check(!store.HasAdmin(),"no automatic super admin account creation");
        // Use the same provisioning script a DBA uses; only a test password is supplied here.
        var script=Path.GetFullPath("Tools/New-SuperAdminSql.ps1").Replace("'","''");
        var processInfo=new ProcessStartInfo("pwsh") { RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false };
        foreach(var arg in new[]{"-NoProfile","-NonInteractive","-Command",$"& '{script}' -Email 'owner@example.test' -Password (ConvertTo-SecureString 'FixturePassword123!' -AsPlainText -Force)"})processInfo.ArgumentList.Add(arg);
        using(var process=Process.Start(processInfo)!)
        {
            var sql=await process.StandardOutput.ReadToEndAsync();var error=await process.StandardError.ReadToEndAsync();await process.WaitForExitAsync();
            if(process.ExitCode!=0)throw new Exception(error);Sql(sql);
        }
        var admin=store.Authenticate("owner@example.test","FixturePassword123!");
        Check(admin is not null,"database-provisioned password hash authenticates");
        Check(Enumerable.Range(0,20).All(_=>store.Authenticate("owner@example.test","incorrect") is null),"repeated incorrect admin passwords rejected without locking account");
        Check(store.Authenticate("owner@example.test","FixturePassword123!") is not null,"admin can sign in immediately after repeated failed attempts");
        Sql("UPDATE PlatformAdmins SET FailedAttempts=5,LockedUntilUtc=DATEADD(minute,15,SYSUTCDATETIME())");
        Check(store.Authenticate("OWNER@example.test","FixturePassword123!") is not null,"legacy admin lockouts no longer block login");
        var settings=store.Settings();settings.TrialDays=21;settings.TrialUserLimit=5;settings.PaidPlans="Standard\nBusiness";settings.PlanDetails=[new(){Name="Standard",UserLimit=10},new(){Name="Business",UserLimit=25}];
        store.SaveSettings(settings,admin!.Email,"Configure trial defaults");
        Reject(()=>store.SaveSettings(settings,admin.Email,"Stale settings"),"stale configuration changes rejected");
        var bad=store.Settings();bad.UpgradeEmails="invalid address";
        Reject(()=>store.SaveSettings(bad,admin.Email,"Invalid email"),"invalid notification emails rejected");
        Sql("""
            INSERT Companies(CompanyName,ContactPersonName,OfficialEmail,PasswordHash) VALUES('Company A','A','a@example.test','unused'),('Company B','B','b@example.test','unused');
            INSERT CompanyTrials(CompanyId,StartedAtUtc,ExpiresAtUtc,TrialUserLimit)
            SELECT Id,DATEADD(day,-7,SYSUTCDATETIME()),DATEADD(day,7,SYSUTCDATETIME()),3 FROM Companies;
            """);
        var companies=store.Dashboard(null).Companies;var a=companies.Single(x=>x.Email=="a@example.test");var b=companies.Single(x=>x.Email=="b@example.test");
        // Restore the import marker to exercise the one-time legacy migration on temporary data.
        Sql("UPDATE PlatformSettings SET EmailConfigured=0");
        EmailChecks.Run(configuration,protection,store,a.Id,Check);
        await GstChecks.Run(configuration,protection,Check);
        var newExpiry=DateTime.UtcNow.AddDays(30);
        store.SetTrial(new(){CompanyId=a.Id,Revision=a.Revision,ExpiresAtUtc=newExpiry,Reason="Extend Company A only"},admin.Email);
        Check(Math.Abs((store.Detail(a.Id)!.Company.TrialExpiry!.Value-newExpiry).TotalSeconds)<1&&store.Detail(b.Id)!.Company.TrialExpiry==b.TrialExpiry,"trial extension affects only selected company");
        Reject(()=>store.SetTrial(new(){CompanyId=a.Id,Revision=a.Revision,ExpiresAtUtc=newExpiry,Reason="Stale edit"},admin.Email),"stale company edits rejected");
        a=store.Detail(a.Id)!.Company;
        Reject(()=>store.SetTrial(new(){CompanyId=a.Id,Revision=a.Revision,ExpiresAtUtc=DateTime.UtcNow.AddDays(-1),Reason="Immediate expiry"},admin.Email),"immediate trial expiry requires confirmation");
        store.SetTrial(new(){CompanyId=a.Id,Revision=a.Revision,ExpiresAtUtc=DateTime.UtcNow.AddDays(-1),Reason="Reduce Company A trial",ConfirmImmediateExpiry=true},admin.Email);
        var context=new DefaultHttpContext { Session=new TestSession() };context.Session.SetString("LoginType","Company");context.Session.SetString("CompanyId",a.Id.ToString());
        Check((await CompanyTrialAccess.VerifyAsync(context,configuration))!.IsExpired,"reduced trial blocks CRM access");
        var requestId=store.SubmitRequest(a.Id,"a@example.test",new(){PlanName="Business",Message="Please upgrade our team."});
        Check(store.NewRequestCount()==1&&store.Requests(a.Id).Single().Message=="Please upgrade our team.","company upgrade message appears as new notification");
        Reject(()=>store.SubmitRequest(a.Id,"a@example.test",new(){PlanName="Business",Message="Duplicate"}),"duplicate open upgrade requests rejected");
        var request=store.Requests(a.Id).Single();store.UpdateRequest(requestId,request.Revision,"Under review","Review started",admin.Email);
        Check(store.NewRequestCount()==0,"reviewing request clears new notification");
        a=store.Detail(a.Id)!.Company;
        store.ActivatePaid(new(){CompanyId=a.Id,Revision=a.Revision,PlanName="Business",UserLimit=10,ExpiresAtUtc=DateTime.UtcNow.AddDays(365),Reason="Payment confirmed"},admin.Email);
        Check(store.Requests(a.Id).Single().Status=="Activated"&&!(await CompanyTrialAccess.VerifyAsync(context,configuration))!.IsExpired,"paid activation restores expired trial and closes upgrade request");
        Check(store.Settings().PlanDetails.Single(p=>p.Name=="Standard") is {UserLimit:10},"plan name and user allowance persist");
        Sql($"INSERT Users(CompanyId) SELECT TOP(10) {a.Id} FROM sys.all_objects");
        var usersController=new UsersController(configuration,Microsoft.Extensions.Logging.Abstractions.NullLogger<UsersController>.Instance)
        {
            ControllerContext=new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext=context },
            TempData=new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(context,new FixtureTempData())
        };
        Check(usersController.Create() is Microsoft.AspNetCore.Mvc.RedirectToActionResult && usersController.TempData.ContainsKey("TrialUserLimit"),"paid company at its user cap cannot open add-user form");
        var moreUsers=store.SubmitRequest(a.Id,"a@example.test",new(){PlanName="Business",RequestedUserLimit=20,Message="Increase our existing paid plan to 20 users"});
        Check(store.Requests(a.Id).Single(r=>r.Id==moreUsers).RequestedUserLimit==20&&store.Detail(a.Id)!.Company.PaidUserLimit==10,"paid company can request more users without changing its existing allowance");
        a=store.Detail(a.Id)!.Company;
        store.ActivatePaid(new(){CompanyId=a.Id,Revision=a.Revision,PlanName="Business",UserLimit=20,ExpiresAtUtc=DateTime.UtcNow.AddDays(365),Reason="Approve more users"},admin.Email);
        Check(store.Detail(a.Id)!.Company.PaidUserLimit==20&&store.Detail(b.Id)!.Company.PaidUserLimit is null&&store.Requests(a.Id).Single(r=>r.Id==moreUsers).Status=="Activated","approved paid limit is company-specific and closes the request");
        Check(usersController.Create() is Microsoft.AspNetCore.Mvc.ViewResult,"approved higher paid allowance permits adding users");
        Check((await CompanyTrialAccess.VerifyAsync(context,configuration))!.PaidUserLimit==20,"company access exposes its paid allowance");
        Reject(()=>store.SubmitRequest(a.Id,"a@example.test",new(){PlanName="Business",RequestedUserLimit=0,Message="Invalid limit"}),"invalid requested user allowance is rejected");
        Sql($"UPDATE CompanyTrials SET PaidExpiresAtUtc=DATEADD(second,-1,SYSUTCDATETIME()) WHERE CompanyId={a.Id}");
        Check((await CompanyTrialAccess.VerifyAsync(context,configuration))!.IsExpired,"expired paid access is blocked");
        a=store.Detail(a.Id)!.Company;store.SetEnabled(a.Id,a.Revision,false,"Suspend company",admin.Email);
        Check(await CompanyTrialAccess.VerifyAsync(context,configuration) is null,"suspension invalidates company access");
        a=store.Detail(a.Id)!.Company;store.SetEnabled(a.Id,a.Revision,true,"Restore company",admin.Email);
        Check((await CompanyTrialAccess.VerifyAsync(context,configuration))!.IsExpired,"restoring company does not bypass expired subscription");
        Check(store.History(a.Id).Any(x=>x.Action=="Trial expiry changed"&&x.Before!=x.After),"audit retains before and after trial values");
        await HttpChecks(connectionString,configuration,protection,a.Id,Check,store);
        Check(store.ValidSession(admin.Id.ToString(),admin.Stamp.ToString()),"valid admin cookie stamp accepted");
        store.ChangePassword(admin.Id,"FixturePassword123!","ChangedFixturePassword123!");
        Check(!store.ValidSession(admin.Id.ToString(),admin.Stamp.ToString())&&store.Authenticate(admin.Email,"ChangedFixturePassword123!") is not null,"password change revokes old admin sessions");
    }

    private sealed class FixtureTempData : Microsoft.AspNetCore.Mvc.ViewFeatures.ITempDataProvider
    {
        public IDictionary<string,object> LoadTempData(HttpContext context)=>new Dictionary<string,object>();
        public void SaveTempData(HttpContext context,IDictionary<string,object> values) { }
    }

    private static async Task HttpChecks(string connectionString,IConfiguration config,IDataProtectionProvider protection,int companyId,Action<bool,string> check,PlatformAdminStore store)
    {
        var builder=WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName=typeof(SuperAdminController).Assembly.GetName().Name,
            ContentRootPath=Path.GetFullPath("Erp_Aits"),EnvironmentName="Development"
        });
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string,string?>
        {
            ["ConnectionStrings:DefaultConnection"]=connectionString,["CompanyTrials:Enabled"]="true",["CompanyTrials:PublicSignupEnabled"]="true"
        });
        builder.Services.AddSingleton(protection);builder.Services.AddControllersWithViews();builder.Services.AddPlatformAdministration();
        builder.Services.AddDistributedMemoryCache();builder.Services.AddSession();builder.Services.AddRateLimiter(o=>o.AddFixedWindowLimiter("account",x=>{x.PermitLimit=100;x.Window=TimeSpan.FromMinutes(1);}));
        builder.Services.AddSingleton<IUpgradeRequestNotifier,FailingNotifier>();
        builder.Services.AddSingleton<ICompanySignupEmailSender,UnusedSignupSender>();
        await using var app=builder.Build();app.Urls.Add("http://127.0.0.1:0");app.UseRouting();app.UseRateLimiter();app.UseSession();app.UseAuthentication();app.UseMiddleware<PageAccessMiddleware>();app.UseAuthorization();
        app.MapGet("/checks/company-session",(HttpContext context)=>
        {
            context.Session.SetString("CompanyId",companyId.ToString());context.Session.SetString("LoginType","Company");context.Session.SetString("UserRole","Admin");context.Session.SetString("Email","a@example.test");return "Session created";
        });
        app.MapControllerRoute("default","{controller=Account}/{action=Login}/{id?}");await app.StartAsync();
        var url=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        using var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=true}){BaseAddress=new Uri(url)};
        async Task<string> Token(string path)
        {
            var response=await client.GetAsync(path);var html=await response.Content.ReadAsStringAsync();
            check(response.StatusCode==HttpStatusCode.OK,"page renders: "+path);
            var match=Regex.Match(html,"name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
            if(!match.Success)throw new Exception("Antiforgery token not rendered: "+path);return WebUtility.HtmlDecode(match.Groups[1].Value);
        }
        check((await client.GetAsync("/SuperAdmin/Configuration")).StatusCode==HttpStatusCode.Redirect,"anonymous users cannot open super admin configuration");
        await Token("/Account/Login");
        var gstToken=await Token("/Account/Register");
        var invalidGstResponse=await client.PostAsync("/Account/FetchGstDetails",new FormUrlEncodedContent(new Dictionary<string,string>{{"Gstin","invalid"},{"__RequestVerificationToken",gstToken}}));
        var invalidGstHtml=await invalidGstResponse.Content.ReadAsStringAsync();
        check(invalidGstResponse.StatusCode==HttpStatusCode.OK&&invalidGstHtml.Contains("valid 15-character GST")&&!invalidGstHtml.Contains("fixture-secret"),"public GST lookup validates input without exposing API credentials");
        check((await client.PostAsync("/Account/FetchGstDetails",new FormUrlEncodedContent(new Dictionary<string,string>{{"Gstin","27ABCDE1234F1Z5"}}))).StatusCode==HttpStatusCode.BadRequest,"GST lookup requires antiforgery token");
        await client.GetAsync("/checks/company-session");
        check((await client.GetAsync("/SuperAdmin/Configuration")).StatusCode==HttpStatusCode.Redirect,"company admin session cannot access platform configuration");
        var response=await client.PostAsync("/SuperAdmin/Login",new FormUrlEncodedContent(new Dictionary<string,string>{{"Email","owner@example.test"},{"Password","FixturePassword123!"}}));
        check(response.StatusCode==HttpStatusCode.BadRequest,"login requires antiforgery token");
        var token=await Token("/SuperAdmin/Login");
        response=await client.PostAsync("/SuperAdmin/Login",new FormUrlEncodedContent(new Dictionary<string,string>{{"Email","owner@example.test"},{"Password","incorrect"},{"__RequestVerificationToken",token}}));
        var failedLoginHtml=await response.Content.ReadAsStringAsync();
        check(response.StatusCode==HttpStatusCode.OK&&failedLoginHtml.Contains("Invalid credentials.")&&!failedLoginHtml.Contains("temporarily locked"),"invalid admin sign-in shows only invalid credentials message");
        response=await client.PostAsync("/SuperAdmin/Login",new FormUrlEncodedContent(new Dictionary<string,string>{{"Email","owner@example.test"},{"Password","FixturePassword123!"},{"__RequestVerificationToken",token}}));
        check(response.StatusCode==HttpStatusCode.Redirect,"super admin HTTP sign in succeeds");
        await Token("/SuperAdmin/Configuration");await Token("/SuperAdmin/Company/"+companyId);await Token("/SuperAdmin/Requests");await Token("/SuperAdmin/Security");
        check((await client.GetAsync("/SuperAdmin/Register")).StatusCode==HttpStatusCode.NotFound,"no public super admin registration endpoint");
        var contactSettings=store.Settings();
        contactSettings.UpgradeEmails="billing@example.test;support@example.test";
        store.SaveSettings(contactSettings,"owner@example.test","Set upgrade contact emails");
        var upgradeHtml=await client.GetStringAsync("/Account/Upgrade");
        check(upgradeHtml.Contains(">Sign out</a>")&&!upgradeHtml.Contains(">Sign in</a>"),"signed-in company upgrade page shows sign out instead of sign in");
        check(upgradeHtml.Contains("mailto:billing@example.test")&&upgradeHtml.Contains("mailto:support@example.test"),"upgrade page lists configured manual email contacts");
        token=await Token("/Account/Upgrade");
        response=await client.PostAsync("/Account/Upgrade",new FormUrlEncodedContent(new Dictionary<string,string>{{"PlanName","Standard"},{"Message","HTTP upgrade request"},{"CompanyId","99999"},{"__RequestVerificationToken",token}}));
        check(response.StatusCode==HttpStatusCode.Redirect&&store.Requests(companyId).Any(r=>r.Message=="HTTP upgrade request"&&r.EmailState=="Failed"),"request remains in company inbox when email fails; posted company ID ignored");
        var submittedUpgradeHtml=await client.GetStringAsync("/Account/Upgrade");
        check(submittedUpgradeHtml.Contains("Your upgrade request has been sent")&&submittedUpgradeHtml.Contains("Your request is in progress"),"upgrade submission shows its own success message and pending request state");
        check((await client.PostAsync("/SuperAdmin/SetEnabled",new FormUrlEncodedContent(new Dictionary<string,string>{{"companyId",companyId.ToString()},{"enabled","false"}}))).StatusCode==HttpStatusCode.BadRequest,"admin mutations require antiforgery token");
        await app.StopAsync();
    }

    private sealed class FailingNotifier:IUpgradeRequestNotifier
    {
        public string Send(PlatformRequest request,PlatformSettingsModel settings)=>throw new InvalidOperationException("Simulated notification failure");
    }
    private sealed class UnusedSignupSender:ICompanySignupEmailSender
    {
        public void Send(string email,string code)=>throw new InvalidOperationException("Not used in platform HTTP checks");
    }
    private sealed class TestSession:ISession
    {
        private readonly Dictionary<string,byte[]> data=[];
        public string Id=>"test";public bool IsAvailable=>true;public IEnumerable<string> Keys=>data.Keys;
        public void Clear()=>data.Clear();public void Remove(string key)=>data.Remove(key);public void Set(string key,byte[] value)=>data[key]=value;
        public bool TryGetValue(string key,out byte[] value)=>data.TryGetValue(key,out value!);
        public Task LoadAsync(CancellationToken cancellationToken=default)=>Task.CompletedTask;
        public Task CommitAsync(CancellationToken cancellationToken=default)=>Task.CompletedTask;
    }
}
