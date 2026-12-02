using Microsoft.Data.SqlClient;
using Microsoft.Net.Http.Headers;

namespace Erp_Aits.Services;

public sealed class CompanyAttachmentMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IConfiguration configuration, IWebHostEnvironment environment)
    {
        if (!configuration.GetValue<bool>("CompanyTrials:Enabled") ||
            !context.Request.Path.StartsWithSegments("/uploads", out var remainder))
        {
            await next(context);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status404NotFound;
        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
            return;

        var parts = remainder.Value?.Split('/');
        if (parts is not { Length: 3 } || parts[0].Length != 0 ||
            string.IsNullOrWhiteSpace(parts[2]) || parts[2] is "." or ".." ||
            parts[2].IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return;

        var area = parts[1].ToLowerInvariant();
        var query = area switch
        {
            "events" => AttachmentQuery("Events", "fn_UserCanAccessEvent"),
            "tasks" => AttachmentQuery("Tasks", "fn_UserCanAccessTask"),
            "campaigns" => """
                SELECT TOP 1 c.Id FROM dbo.Campaigns c
                CROSS APPLY OPENJSON(CASE WHEN ISJSON(c.Attachments)=1 THEN c.Attachments ELSE N'[]' END) a
                WHERE c.IsDeleted = 0 AND a.[value] = @Path AND
                """ + " " + RecordScope.CanAccess("fn_UserCanAccessCampaign", "c.Id"),
            _ => null
        };
        if (query is null) return;

        var access = await CompanyTrialAccess.VerifyAsync(context, configuration);
        if (access is null || access.IsExpired) return;

        context.Items[CompanyTrialAccess.ViewItem] = access;
        var scope = RecordScope.From(context);
        await using var connection = new SqlConnection(configuration.GetConnectionString("DefaultConnection"));
        await connection.OpenAsync(context.RequestAborted);
        await using var command = new SqlCommand(query, connection);
        scope.AddParameters(command);
        command.Parameters.AddWithValue("@Path", $"/uploads/{area}/{parts[2]}");
        if (await command.ExecuteScalarAsync(context.RequestAborted) is null) return;

        var file = environment.WebRootFileProvider.GetFileInfo($"uploads/{area}/{parts[2]}");
        if (!file.Exists || file.IsDirectory || file.PhysicalPath is null) return;

        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "application/octet-stream";
        context.Response.ContentLength = file.Length;
        context.Response.Headers.CacheControl = "private, no-store";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        var disposition = new ContentDispositionHeaderValue("attachment");
        disposition.SetHttpFileName(parts[2]);
        context.Response.Headers.ContentDisposition = disposition.ToString();
        if (HttpMethods.IsGet(context.Request.Method))
            await context.Response.SendFileAsync(file.PhysicalPath, context.RequestAborted);
    }

    private static string AttachmentQuery(string table, string function) =>
        $"SELECT TOP 1 r.Id FROM dbo.{table} r WHERE r.IsDeleted=0 AND r.AttachmentPath=@Path AND " +
        RecordScope.CanAccess(function, "r.Id");
}
