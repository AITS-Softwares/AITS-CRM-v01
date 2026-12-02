using Erp_Aits.Services;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Threading.RateLimiting;

var migrateEmailSettings = args.Contains("--migrate-email-settings", StringComparer.OrdinalIgnoreCase);
var configureErpNext = args.Contains("--configure-erpnext", StringComparer.OrdinalIgnoreCase);
var builder = WebApplication.CreateBuilder(args.Where(arg => !arg.Equals("--migrate-email-settings", StringComparison.OrdinalIgnoreCase) && !arg.Equals("--configure-erpnext",StringComparison.OrdinalIgnoreCase)).ToArray());

// Add services
builder.Services.AddControllersWithViews();
builder.Services.AddDataProtection();
builder.Services.AddPlatformAdministration();
builder.Services.AddScoped<ICompanySignupEmailSender, CompanySignupEmailSender>();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("account", context => HttpMethods.IsPost(context.Request.Method)
        ? RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 15, Window = TimeSpan.FromMinutes(1) })
        : RateLimitPartition.GetNoLimiter("account-read"));
});

// Database connection
builder.Services.AddScoped<IDbConnection>(sp =>
{
    var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
    return new SqlConnection(connectionString);
});

// ============================================
// REGISTER PAGE ACCESS SERVICE - ADD THIS
// ============================================
builder.Services.AddScoped<IPageAccessService, PageAccessService>();

// Add HttpContextAccessor
builder.Services.AddHttpContextAccessor();

// Session support
builder.Services.AddDistributedMemoryCache();
builder.Services.AddSession(options =>
{
    options.IdleTimeout = TimeSpan.FromMinutes(30);
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
});

// WhatsApp Service
builder.Services.AddHttpClient<WhatsAppService>()
    .ConfigureHttpClient(client =>
    {
        client.Timeout = TimeSpan.FromSeconds(30);
        client.DefaultRequestHeaders.Add("Accept", "application/json");
    });

builder.Services.AddScoped<WhatsAppService>();

// Campaign Scheduler
builder.Services.AddScoped<Erp_Aits.Controllers.CampaignsController>();
builder.Services.AddHostedService<CampaignSchedulerService>();

builder.Services.Configure<HostOptions>(options =>
{
    options.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.Ignore;
});

var app = builder.Build();

if(configureErpNext)
{
    PlatformAdminStore.EnsureSchema(builder.Configuration.GetConnectionString("DefaultConnection")!);
    ErpNextGstSettingsStore.EnsureSchema(builder.Configuration.GetConnectionString("DefaultConnection")!);
    using var scope=app.Services.CreateScope();
    var store=scope.ServiceProvider.GetRequiredService<ErpNextGstSettingsStore>();
    var settings=store.Settings();
    settings.Url=Environment.GetEnvironmentVariable("CRM_ERPNEXT_URL")??throw new InvalidOperationException("ERPNext URL required.");
    settings.ApiKey=Environment.GetEnvironmentVariable("CRM_ERPNEXT_KEY")??throw new InvalidOperationException("API key required.");
    settings.ApiSecret=Environment.GetEnvironmentVariable("CRM_ERPNEXT_SECRET")??throw new InvalidOperationException("API secret required.");
    settings.GstMethod=Environment.GetEnvironmentVariable("CRM_ERPNEXT_METHOD")??settings.GstMethod;
    store.Save(settings,"System setup","Configure ERPNext GST lookup");
    var saved=store.GetCredentials();
    if(saved.Key!=settings.ApiKey||saved.Secret!=settings.ApiSecret)throw new InvalidOperationException("ERPNext credential verification failed.");
    Console.WriteLine("ERPNext settings saved, encrypted, and verified. No GST lookup was made.");
    return;
}

// A one-off migration/check does not start the web server or hosted campaign jobs.
if (migrateEmailSettings)
{
    PlatformAdminStore.EnsureSchema(builder.Configuration.GetConnectionString("DefaultConnection")!);
    PlatformEmailSettings.EnsureSchema(builder.Configuration.GetConnectionString("DefaultConnection")!);
    using var scope = app.Services.CreateScope();
    var emailSettings = scope.ServiceProvider.GetRequiredService<PlatformEmailSettings>();
    var imported = emailSettings.ImportLegacy();
    var saved = emailSettings.Get();
    var previousPassword = builder.Configuration["EmailSettings:Password"];
    var previousSender = builder.Configuration["EmailSettings:User"];
    if (imported && (saved.Password != previousPassword || !string.Equals(saved.User, previousSender?.Trim(), StringComparison.OrdinalIgnoreCase)))
        throw new InvalidOperationException("Email configuration migration verification failed.");
    Console.WriteLine(imported ? "Email settings migrated, encrypted, and verified. No email was sent." : "Saved database email settings decrypted successfully. No email was sent.");
    return;
}

// Non-destructive, idempotent record-ownership schema and access functions.
RecordScopeSchema.Ensure(builder.Configuration.GetConnectionString("DefaultConnection")!);
PlatformAdminStore.EnsureSchema(builder.Configuration.GetConnectionString("DefaultConnection")!);
ErpNextGstSettingsStore.EnsureSchema(builder.Configuration.GetConnectionString("DefaultConnection")!);
PlatformEmailSettings.EnsureSchema(builder.Configuration.GetConnectionString("DefaultConnection")!);
using (var emailScope = app.Services.CreateScope())
    emailScope.ServiceProvider.GetRequiredService<PlatformEmailSettings>().ImportLegacy();

// Keep task pages and reports independently assignable from Page Access Management.
using (var permissionConnection = new SqlConnection(builder.Configuration.GetConnectionString("DefaultConnection")))
{
    permissionConnection.Open();
    CompanySignupOtp.EnsureSchema(permissionConnection);
    using var permissionCommand = new SqlCommand(@"
        UPDATE Permissions SET IsActive=0
        WHERE ControllerName='LeadTasks' AND ActionName='Index';

        IF EXISTS (SELECT 1 FROM Permissions WHERE ControllerName='OpportunityTasks' AND ActionName='Index')
            UPDATE Permissions SET DisplayName='Task', Icon='tasks', MenuOrder=9,
                ParentMenu='Tasks & Events', IsActive=1
            WHERE ControllerName='OpportunityTasks' AND ActionName='Index';
        ELSE
            INSERT INTO Permissions(ControllerName,ActionName,DisplayName,Icon,MenuOrder,ParentMenu,IsActive,CreatedDate,CreatedBy)
            VALUES('OpportunityTasks','Index','Task','tasks',9,'Tasks & Events',1,GETDATE(),'System');

        IF EXISTS (SELECT 1 FROM Permissions WHERE ControllerName='TaskBoard' AND ActionName='Index')
            UPDATE Permissions SET DisplayName='Taskboard', Icon='table-columns', MenuOrder=8,
                ParentMenu='Tasks & Events', IsActive=1
            WHERE ControllerName='TaskBoard' AND ActionName='Index';
        ELSE
            INSERT INTO Permissions(ControllerName,ActionName,DisplayName,Icon,MenuOrder,ParentMenu,IsActive,CreatedDate,CreatedBy)
            VALUES('TaskBoard','Index','Taskboard','table-columns',8,'Tasks & Events',1,GETDATE(),'System');

        IF EXISTS (SELECT 1 FROM Permissions WHERE ControllerName='Reports' AND ActionName='LeadEvents')
            UPDATE Permissions SET DisplayName='Lead-Events Report', Icon='file-lines', MenuOrder=20,
                ParentMenu='Reports', IsActive=1
            WHERE ControllerName='Reports' AND ActionName='LeadEvents';
        ELSE
            INSERT INTO Permissions(ControllerName,ActionName,DisplayName,Icon,MenuOrder,ParentMenu,IsActive,CreatedDate,CreatedBy)
            VALUES('Reports','LeadEvents','Lead-Events Report','file-lines',20,'Reports',1,GETDATE(),'System');", permissionConnection);
    permissionCommand.ExecuteNonQuery();
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

// Visual Studio runs this local CRM on HTTP. Avoid redirecting the development
// browser to an HTTPS endpoint that is not configured.
if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}
app.UseRouting();
app.UseRateLimiter();
app.UseSession();
app.UseAuthentication();
app.UseMiddleware<CompanyAttachmentMiddleware>();
app.UseStaticFiles();
app.Use(async (context, next) =>
{
    context.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate, max-age=0";
    context.Response.Headers.Pragma = "no-cache";
    context.Response.Headers.Expires = "0";
    await next();
});
app.UseMiddleware<PageAccessMiddleware>();
app.UseAuthorization();

app.MapControllerRoute(
    name: "trial-landing",
    pattern: "",
    defaults: new { controller = "Account", action = "TrialLanding" });

app.MapControllerRoute(
    name: "crm-login",
    pattern: "Account/Login",
    defaults: new { controller = "Account", action = "Login" });

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Account}/{action=Login}/{id?}");

app.Run();
