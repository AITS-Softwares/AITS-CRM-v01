using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;

namespace Erp_Aits.Services;

public static class PlatformAdminAuthentication
{
    public static IServiceCollection AddPlatformAdministration(this IServiceCollection services)
    {
        services.AddScoped<PlatformAdminStore>();
        services.AddScoped<ErpNextGstSettingsStore>();
        services.AddMemoryCache();
        services.AddHttpClient<ErpNextGstLookup>(client=>client.Timeout=TimeSpan.FromSeconds(20))
            .ConfigurePrimaryHttpMessageHandler(()=>new HttpClientHandler { AllowAutoRedirect=false });
        services.AddScoped<PlatformEmailSettings>();
        services.AddScoped<IPlatformEmailSettings>(sp => sp.GetRequiredService<PlatformEmailSettings>());
        services.AddScoped<IUpgradeRequestNotifier, UpgradeRequestNotifier>();
        services.AddAuthentication().AddCookie(PlatformAdminStore.Scheme, options =>
        {
            options.Cookie.Name = "ConversIQ.PlatformAdmin";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            options.LoginPath = "/SuperAdmin/Login";
            options.AccessDeniedPath = "/SuperAdmin/Login";
            options.ExpireTimeSpan = TimeSpan.FromMinutes(30);
            options.SlidingExpiration = false;
            options.Events.OnValidatePrincipal = async context =>
            {
                var store = context.HttpContext.RequestServices.GetRequiredService<PlatformAdminStore>();
                if (!store.ValidSession(context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), context.Principal?.FindFirstValue("stamp")))
                {
                    context.RejectPrincipal();
                    await context.HttpContext.SignOutAsync(PlatformAdminStore.Scheme);
                }
            };
        });
        return services;
    }
}
