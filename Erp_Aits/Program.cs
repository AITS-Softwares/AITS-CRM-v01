using Erp_Aits.Services;
using Microsoft.Data.SqlClient;
using System.Data;

var builder = WebApplication.CreateBuilder(args);

// Add services
builder.Services.AddControllersWithViews();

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

// Non-destructive, idempotent record-ownership schema and access functions.
RecordScopeSchema.Ensure(builder.Configuration.GetConnectionString("DefaultConnection")!);

// Keep task pages and reports independently assignable from Page Access Management.
using (var permissionConnection = new SqlConnection(builder.Configuration.GetConnectionString("DefaultConnection")))
{
    permissionConnection.Open();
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
app.UseStaticFiles();
app.UseRouting();
app.UseSession();
app.UseMiddleware<PageAccessMiddleware>();
app.Use(async (context, next) =>
{
    context.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate, max-age=0";
    context.Response.Headers.Pragma = "no-cache";
    context.Response.Headers.Expires = "0";
    await next();
});
app.UseAuthorization();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Account}/{action=Login}/{id?}");

app.Run();
