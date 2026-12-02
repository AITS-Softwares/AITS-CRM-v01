using Microsoft.Data.SqlClient;

namespace Erp_Aits.Services;

public sealed class PageAccessMiddleware
{
    private const string DeniedMessage = "You do not have permission to access this page. Please check the Page Access configuration.";
    private readonly RequestDelegate _next;

    public PageAccessMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context, IConfiguration configuration)
    {
        var controller = context.Request.RouteValues["controller"]?.ToString();
        var action = context.Request.RouteValues["action"]?.ToString() ?? "Index";
        if (string.IsNullOrWhiteSpace(controller) || controller.Equals("Account", StringComparison.OrdinalIgnoreCase) ||
            controller.Equals("SuperAdmin", StringComparison.OrdinalIgnoreCase))
        {
            await _next(context);
            return;
        }

        var loginType = context.Session.GetString("LoginType") ?? string.Empty;
        if (configuration.GetValue<bool>("CompanyTrials:Enabled") &&
            !await CheckTrialAccessAsync(context, configuration))
            return;

        var role = context.Session.GetString("UserRole") ?? string.Empty;
        if (loginType.Equals("Company", StringComparison.OrdinalIgnoreCase) ||
            role.Equals("Admin", StringComparison.OrdinalIgnoreCase))
        {
            await _next(context);
            return;
        }

        if (!int.TryParse(context.Session.GetString("UserId"), out var userId))
        {
            await DenyAsync(context, true);
            return;
        }

        var connectionString = configuration.GetConnectionString("DefaultConnection");
        var allowed = !string.IsNullOrWhiteSpace(connectionString) &&
                      await HasAccessAsync(connectionString, userId, controller, action);
        if (!allowed)
        {
            await DenyAsync(context, false);
            return;
        }

        await _next(context);
    }

    private static async Task<bool> CheckTrialAccessAsync(HttpContext context, IConfiguration configuration)
    {
        var trialAccess = await CompanyTrialAccess.VerifyAsync(context, configuration);
        if (trialAccess is null)
        {
            context.Session.Clear();
            await DenyAsync(context, true);
            return false;
        }

        if (trialAccess.IsExpired)
        {
            if (IsApiRequest(context))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new { success = false, message = "Your company's access has expired. Visit the plan status page to request renewal." });
            }
            else
            {
                context.Response.Redirect("/Account/TrialStatus");
            }

            return false;
        }

        context.Items[CompanyTrialAccess.ViewItem] = trialAccess;
        return true;
    }

    private static async Task<bool> HasAccessAsync(string connectionString, int userId, string controller, string action)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();

        if (controller.Equals("Notifications", StringComparison.OrdinalIgnoreCase)) return true;

        if (controller.Equals("TaskBoard", StringComparison.OrdinalIgnoreCase))
            return await HasPermissionAsync(connection, userId, "TaskBoard", "Index");

        // Lead and opportunity task pages are two modes of the same Task component.
        // The single OpportunityTasks.Index permission controls both modes and their read endpoints.
        if ((controller.Equals("LeadTasks", StringComparison.OrdinalIgnoreCase) ||
             controller.Equals("OpportunityTasks", StringComparison.OrdinalIgnoreCase)) &&
            (action.Equals("Index", StringComparison.OrdinalIgnoreCase) ||
             action.StartsWith("Get", StringComparison.OrdinalIgnoreCase)))
            return await HasPermissionAsync(connection, userId, "OpportunityTasks", "Index");

        if (controller.Equals("Tasks", StringComparison.OrdinalIgnoreCase))
        {
            if (action.StartsWith("Create", StringComparison.OrdinalIgnoreCase))
                return await HasAnyActionAccessAsync(connection, userId, "Create", "LeadTasks", "OpportunityTasks");
            if (action.StartsWith("Delete", StringComparison.OrdinalIgnoreCase))
                return await HasAnyActionAccessAsync(connection, userId, "Delete", "LeadTasks", "OpportunityTasks");
            if (action.StartsWith("Edit", StringComparison.OrdinalIgnoreCase) || action.StartsWith("Update", StringComparison.OrdinalIgnoreCase))
                return await HasAnyActionAccessAsync(connection, userId, "Edit", "LeadTasks", "OpportunityTasks") ||
                       await HasPermissionAsync(connection, userId, "TaskBoard", "Index");
            return await HasPermissionAsync(connection, userId, "TaskBoard", "Index") ||
                   await HasAnyActionAccessAsync(connection, userId, "Details", "LeadTasks", "OpportunityTasks");
        }

        if (controller.Equals("Events", StringComparison.OrdinalIgnoreCase))
        {
            if (action.StartsWith("Create", StringComparison.OrdinalIgnoreCase))
                return await HasAnyActionAccessAsync(connection, userId, "Create", "LeadEvents", "OpportunityEvents");
            if (action.Equals("Details", StringComparison.OrdinalIgnoreCase) || action.StartsWith("Get", StringComparison.OrdinalIgnoreCase))
                return await HasAnyActionAccessAsync(connection, userId, "Details", "LeadEvents", "OpportunityEvents");
            return await HasAnyActionAccessAsync(connection, userId, "Edit", "LeadEvents", "OpportunityEvents");
        }

        if (controller.Equals("Location", StringComparison.OrdinalIgnoreCase))
            return await HasAnyControllerAccessAsync(connection, userId, "LeadEvents", "OpportunityEvents");

        if (controller.Equals("Reports", StringComparison.OrdinalIgnoreCase))
            return await HasPermissionAsync(connection, userId, "Reports", "LeadEvents");

        // Administration/configuration controllers remain company-admin only.
        if (controller.Equals("Permissions", StringComparison.OrdinalIgnoreCase) ||
            controller.Equals("CommunicationSettings", StringComparison.OrdinalIgnoreCase) ||
            controller.Equals("WhatsAppSettings", StringComparison.OrdinalIgnoreCase))
            return false;

        var permissionAction = await ResolvePermissionActionAsync(connection, controller, action);
        return permissionAction != null && await HasPermissionAsync(connection, userId, controller, permissionAction);
    }

    private static async Task<string?> ResolvePermissionActionAsync(SqlConnection connection, string controller, string action)
    {
        var normalized = action;
        if (action.StartsWith("Create", StringComparison.OrdinalIgnoreCase)) normalized = "Create";
        else if (action.StartsWith("Edit", StringComparison.OrdinalIgnoreCase) || action.StartsWith("Update", StringComparison.OrdinalIgnoreCase)) normalized = "Edit";
        else if (action.StartsWith("Delete", StringComparison.OrdinalIgnoreCase)) normalized = "Delete";
        else if (action.Equals("Details", StringComparison.OrdinalIgnoreCase)) normalized = "Details";

        if (await PermissionExistsAsync(connection, controller, normalized)) return normalized;
        if (!normalized.Equals(action, StringComparison.OrdinalIgnoreCase)) return null;
        if (await PermissionExistsAsync(connection, controller, action)) return action;
        return await PermissionExistsAsync(connection, controller, "Index") ? "Index" : null;
    }

    private static async Task<bool> PermissionExistsAsync(SqlConnection connection, string controller, string action)
    {
        await using var command = new SqlCommand(@"SELECT COUNT(*) FROM Permissions
            WHERE ControllerName=@Controller AND ActionName=@Action AND IsActive=1", connection);
        command.Parameters.AddWithValue("@Controller", controller);
        command.Parameters.AddWithValue("@Action", action);
        return Convert.ToInt32(await command.ExecuteScalarAsync()) > 0;
    }

    private static async Task<bool> HasPermissionAsync(SqlConnection connection, int userId, string controller, string action)
    {
        await using var command = new SqlCommand(@"SELECT COUNT(*) FROM UserPermissions up
            INNER JOIN Permissions p ON p.Id=up.PermissionId
            WHERE up.UserId=@UserId AND up.CanView=1 AND p.IsActive=1
              AND p.ControllerName=@Controller AND p.ActionName=@Action", connection);
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.AddWithValue("@Controller", controller);
        command.Parameters.AddWithValue("@Action", action);
        return Convert.ToInt32(await command.ExecuteScalarAsync()) > 0;
    }

    private static async Task<bool> HasAnyControllerAccessAsync(SqlConnection connection, int userId, params string[] controllers)
    {
        var names = string.Join(",", controllers.Select((_, i) => $"@Controller{i}"));
        await using var command = new SqlCommand($@"SELECT COUNT(*) FROM UserPermissions up
            INNER JOIN Permissions p ON p.Id=up.PermissionId
            WHERE up.UserId=@UserId AND up.CanView=1 AND p.IsActive=1
              AND p.ControllerName IN ({names})", connection);
        command.Parameters.AddWithValue("@UserId", userId);
        for (var i = 0; i < controllers.Length; i++) command.Parameters.AddWithValue($"@Controller{i}", controllers[i]);
        return Convert.ToInt32(await command.ExecuteScalarAsync()) > 0;
    }

    private static async Task<bool> HasAnyActionAccessAsync(SqlConnection connection, int userId, string action, params string[] controllers)
    {
        var names = string.Join(",", controllers.Select((_, i) => $"@Controller{i}"));
        await using var command = new SqlCommand($@"SELECT COUNT(*) FROM UserPermissions up
            INNER JOIN Permissions p ON p.Id=up.PermissionId
            WHERE up.UserId=@UserId AND up.CanView=1 AND p.IsActive=1 AND p.ActionName=@Action
              AND p.ControllerName IN ({names})", connection);
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.AddWithValue("@Action", action);
        for (var i = 0; i < controllers.Length; i++) command.Parameters.AddWithValue($"@Controller{i}", controllers[i]);
        return Convert.ToInt32(await command.ExecuteScalarAsync()) > 0;
    }

    private static bool IsApiRequest(HttpContext context)
    {
        var action = context.Request.RouteValues["action"]?.ToString() ?? string.Empty;
        return !HttpMethods.IsGet(context.Request.Method) ||
               action.StartsWith("Get", StringComparison.OrdinalIgnoreCase) ||
               context.Request.Headers.XRequestedWith == "XMLHttpRequest" ||
               context.Request.Headers.Accept.Any(v => v?.Contains("application/json", StringComparison.OrdinalIgnoreCase) == true);
    }

    private static async Task DenyAsync(HttpContext context, bool unauthenticated)
    {
        if (IsApiRequest(context))
        {
            context.Response.StatusCode = unauthenticated ? StatusCodes.Status401Unauthorized : StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { success = false, message = unauthenticated ? "Your session has expired. Please log in again." : DeniedMessage });
            return;
        }

        var destination = unauthenticated
            ? "/Account/Login"
            : "/Account/AccessDenied?returnUrl=" + Uri.EscapeDataString(context.Request.Path + context.Request.QueryString);
        context.Response.Redirect(destination);
    }
}
