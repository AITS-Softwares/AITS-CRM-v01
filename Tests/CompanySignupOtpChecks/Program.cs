using System.Net.Mail;
using System.ComponentModel.DataAnnotations;
using Erp_Aits.Controllers;
using Erp_Aits.Models;
using Erp_Aits.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

// Never uses the configured CRM database or a real email sender.
var database="CrmOtpChecks_"+Guid.NewGuid().ToString("N");
var masterString=Environment.GetEnvironmentVariable("OTP_TEST_SQL")??"Server=(localdb)\\MSSQLLocalDB;Database=master;Integrated Security=true;TrustServerCertificate=true;Connect Timeout=5";
var builder=new SqlConnectionStringBuilder(masterString){InitialCatalog=database};
using var master=new SqlConnection(masterString);master.Open();
using(var create=new SqlCommand($"CREATE DATABASE [{database}]",master))create.ExecuteNonQuery();
try
{
    using var connection=new SqlConnection(builder.ConnectionString);connection.Open();
    void Sql(string sql){using var cmd=new SqlCommand(sql,connection);cmd.ExecuteNonQuery();}
    object? Scalar(string sql){using var cmd=new SqlCommand(sql,connection);return cmd.ExecuteScalar();}
    int Count(string table)=>Convert.ToInt32(Scalar($"SELECT COUNT(*) FROM {table}"));
    void Check(bool condition,string description){if(!condition)throw new Exception("FAIL: "+description);Console.WriteLine("PASS: "+description);}
    Sql("""
        CREATE TABLE Companies(Id int IDENTITY PRIMARY KEY,CompanyName nvarchar(200),ContactPersonName nvarchar(100),
            OfficialEmail nvarchar(320),PhoneNumber nvarchar(100),CompanyAddress nvarchar(500),GSTNumber nvarchar(50),
            CompanyType nvarchar(100),PANNumber nvarchar(50),PasswordHash nvarchar(500),IsActive bit NOT NULL DEFAULT 1,LastLoginDate datetime2 NULL);
        """);
    PlatformAdminStore.EnsureSchema(builder.ConnectionString);
    PlatformEmailSettings.EnsureSchema(builder.ConnectionString);
    ErpNextGstSettingsStore.EnsureSchema(builder.ConnectionString);
    CompanySignupOtp.EnsureSchema(connection);CompanySignupOtp.EnsureSchema(connection);
    var configuration=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
    {
        ["ConnectionStrings:DefaultConnection"]=builder.ConnectionString,["CompanyTrials:Enabled"]="true",
        ["CompanyTrials:PublicSignupEnabled"]="true",["AppSettings:Salt"]="TestSalt"
    }).Build();
    var protection=new EphemeralDataProtectionProvider();
    using var services=new ServiceCollection().AddSingleton<IDataProtectionProvider>(protection).BuildServiceProvider();
    var mail=new RecordingSender();
    AccountController Controller(ISession? session=null)
    {
        var context=new DefaultHttpContext{RequestServices=services,Session=session??new MemorySession()};
        return new(configuration,NullLogger<AccountController>.Instance,null!,mail)
        {
            ControllerContext=new ControllerContext{HttpContext=context},
            Url=new Microsoft.AspNetCore.Mvc.Routing.UrlHelper(new ActionContext{HttpContext=context,RouteData=new(),ActionDescriptor=new()}),
            TempData=new TempDataDictionary(context,new EmptyTempDataProvider())
        };
    }
    Company Registration(string email="admin@example.test")=>new()
    {
        CompanyName="OTP Test",ContactPersonName="Test Admin",OfficialEmail=email,PhoneNumber="9999999999",
        CompanyAddress="Test address",CompanyType="Private Limited",PANNumber="ABCDE1234F",
        Password="TestPassword123!",ConfirmPassword="TestPassword123!",PasswordHash="attacker-hash"
    };
    SignupEmailResponse Response(IActionResult result)=>(SignupEmailResponse)((JsonResult)result).Value!;
    SignupEmailResponse Send(AccountController c,string email="admin@example.test")
    {c.ModelState.Clear();return Response(c.SendSignupEmailOtp(new(){Email=email}));}
    SignupEmailResponse Verify(AccountController c,string code,string email="admin@example.test")
    {c.ModelState.Clear();return Response(c.VerifySignupEmailOtp(new(){Email=email,Code=code}));}
    void AllowResend()=>Sql("UPDATE PendingCompanySignups SET LastSentAtUtc=DATEADD(second,-61,SYSUTCDATETIME())");
    bool ValidPassword(string value)
    {
        var model=Registration();model.Password=model.ConfirmPassword=value;
        return Validator.TryValidateObject(model,new ValidationContext(model),new List<ValidationResult>(),true);
    }
    Check(!ValidPassword("Ab1!")&&!ValidPassword("Password123")&&!ValidPassword("Password!!!")&&ValidPassword("Password123!"),
        "signup password policy enforces eight characters, a number, and a symbol");
    var controller=Controller();
    Check(controller.Register(Registration()) is ViewResult&&Count("Companies")==0,"company creation blocked before email verification");
    Check(Send(controller).Success&&mail.Codes.Count==1,"email-only request sends OTP without other company fields");
    Check(Count("Companies")==0&&Count("CompanyTrials")==0,"sending OTP creates no company or trial");
    Check((string)Scalar("SELECT ProtectedPayload FROM PendingCompanySignups")! == "","email verification stores no company details or password");
    Check(!Send(Controller()).Success&&mail.Codes.Count==1,"resend cooldown enforced across browser sessions");
    Check(!Verify(Controller(),mail.Codes[^1]).Success,"code cannot be verified from another session");
    var firstCode=mail.Codes[^1];var wrongCode=firstCode=="000000"?"999999":"000000";
    for(var i=0;i<5;i++)Verify(controller,wrongCode);
    Check(!Verify(controller,firstCode).Success&&Convert.ToInt32(Scalar("SELECT Attempts FROM PendingCompanySignups"))==5,"five failed attempts lock even correct code");
    AllowResend();Check(Send(controller).Success,"resend permitted after cooldown");
    Check(mail.Codes[^1]!=firstCode&&!Verify(controller,firstCode).Success,"resending invalidates old code");
    var currentCode=mail.Codes[^1];
    Sql("UPDATE PendingCompanySignups SET ExpiresAtUtc=DATEADD(second,-1,SYSUTCDATETIME())");
    Check(!Verify(controller,currentCode).Success,"expired correct code rejected");
    AllowResend();var previousHash=(string)Scalar("SELECT ProtectedCodeHash FROM PendingCompanySignups")!;
    mail.Fail=true;
    Check(!Send(controller).Success&&(string)Scalar("SELECT ProtectedCodeHash FROM PendingCompanySignups")! ==previousHash,"failed resend preserves previous verification record");
    mail.Fail=false;Check(Send(controller).Success,"resend recovers after email failure");
    Check(Verify(controller,mail.Codes[^1]).Verified&&Count("Companies")==0&&Count("CompanyTrials")==0,"successful OTP verifies email without creating company or trial");
    Check(controller.Register() is ViewResult{Model:Company{OfficialEmail:"admin@example.test"}},"refresh preserves verified email");
    controller.ModelState.Clear();
    Check(controller.Register(Registration("different@example.test")) is ViewResult&&Count("Companies")==0,"changed email cannot use previous verification");
    Sql("UPDATE PendingCompanySignups SET VerifiedAtUtc=DATEADD(minute,-31,SYSUTCDATETIME())");
    controller.ModelState.Clear();
    Check(controller.Register(Registration()) is ViewResult&&Count("Companies")==0,"stale verification cannot create company");
    AllowResend();Send(controller);Verify(controller,mail.Codes[^1]);
    var sessionCopy=new MemorySession();sessionCopy.Set("PendingCompanySignup",controller.HttpContext.Session.Get("PendingCompanySignup")!);
    Sql("UPDATE PlatformSettings SET TrialDays=21,TrialUserLimit=5 WHERE Id=1");
    controller.ModelState.Clear();
    Check(controller.Register(Registration()) is RedirectToActionResult{ActionName:"Login"},"separate Create company submission completes signup");
    Check(Count("Companies")==1&&Count("CompanyTrials")==1&&Count("PendingCompanySignups")==0,"creation atomically consumes verification and starts trial");
    Check(Convert.ToInt32(Scalar("SELECT DATEDIFF(day,StartedAtUtc,ExpiresAtUtc) FROM CompanyTrials"))==21&&Convert.ToInt32(Scalar("SELECT TrialUserLimit FROM CompanyTrials"))==5,"creation applies configured trial duration and user limit");
    Check(Controller(sessionCopy).Register(Registration()) is ViewResult&&Count("Companies")==1,"verification cannot be replayed to create a second account");
    Check(!Send(Controller()).Success,"registered company email cannot request signup OTP");
    var login=Controller();
    Check(login.CompanyLogin(new LoginModel{Email="admin@example.test",Password="TestPassword123!"}) is RedirectToActionResult{ControllerName:"Home"},"created company signs in with submitted password rather than posted hash");
    Check(controller.VerifyTrialSignup() is RedirectToActionResult{ActionName:"Register"},"old verification page cannot create accounts");
    Sql("DELETE FROM CompanyTrials;DELETE FROM Companies;");
    mail.Fail=true;
    Check(!Send(Controller()).Success&&Count("PendingCompanySignups")==0,"first email failure leaves no pending verification");mail.Fail=false;
    configuration["CompanyTrials:PublicSignupEnabled"]="false";
    Check(Controller().Register(Registration()) is NotFoundResult&&Controller().SendSignupEmailOtp(new(){Email="admin@example.test"}) is NotFoundResult&&Controller().VerifySignupEmailOtp(new(){Email="admin@example.test",Code="123456"}) is NotFoundResult,"closed signup disables email verification and creation");
    configuration["CompanyTrials:PublicSignupEnabled"]="true";
    await PlatformChecks.Run(builder.ConnectionString,configuration,protection);
    Console.WriteLine("All signup and platform checks passed. No real email was sent.");
}
finally
{
    SqlConnection.ClearAllPools();
    using var drop=new SqlCommand($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;DROP DATABASE [{database}];",master);drop.ExecuteNonQuery();
}

sealed class RecordingSender:ICompanySignupEmailSender
{
    public List<string> Codes{get;}=[];
    public bool Fail{get;set;}
    public void Send(string email,string code){if(Fail)throw new SmtpException("Simulated delivery failure");Codes.Add(code);}
}
sealed class EmptyTempDataProvider:ITempDataProvider
{
    public IDictionary<string,object> LoadTempData(HttpContext context)=>new Dictionary<string,object>();
    public void SaveTempData(HttpContext context,IDictionary<string,object> values){}
}
sealed class MemorySession:ISession
{
    private readonly Dictionary<string,byte[]> values=[];
    public string Id{get;}=Guid.NewGuid().ToString();public bool IsAvailable=>true;public IEnumerable<string> Keys=>values.Keys;
    public void Clear()=>values.Clear();public void Remove(string key)=>values.Remove(key);public void Set(string key,byte[] value)=>values[key]=value;
    public bool TryGetValue(string key,out byte[] value)=>values.TryGetValue(key,out value!);
    public Task CommitAsync(CancellationToken cancellationToken=default)=>Task.CompletedTask;
    public Task LoadAsync(CancellationToken cancellationToken=default)=>Task.CompletedTask;
}
