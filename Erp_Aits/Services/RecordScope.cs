using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;

namespace Erp_Aits.Services;

public readonly record struct RecordScope(bool IsAdmin, int UserId, int? CompanyId, string UserName, bool IsCompanyScoped)
{
    public const string CompanyFilter = "(@ScopeCompanyScoped=0 OR CompanyId=@ScopeCompanyId)";

    public static RecordScope From(HttpContext context)
    {
        var loginType = context.Session.GetString("LoginType") ?? string.Empty;
        var role = context.Session.GetString("UserRole") ?? string.Empty;
        var isAdmin = loginType.Equals("Company", StringComparison.OrdinalIgnoreCase) ||
                      role.Equals("Admin", StringComparison.OrdinalIgnoreCase);
        _ = int.TryParse(context.Session.GetString("UserId"), out var userId);
        int? companyId = int.TryParse(context.Session.GetString("CompanyId"), out var parsedCompanyId) ? parsedCompanyId : null;
        var name = context.Session.GetString("UserName") ?? context.Session.GetString("CompanyName") ?? "System";
        return new RecordScope(isAdmin, userId, companyId, name,
            context.Items.ContainsKey(CompanyTrialAccess.ViewItem));
    }

    public void AddParameters(SqlCommand command)
    {
        if (!command.Parameters.Contains("@ScopeIsAdmin")) command.Parameters.AddWithValue("@ScopeIsAdmin", IsAdmin);
        if (!command.Parameters.Contains("@ScopeUserId")) command.Parameters.AddWithValue("@ScopeUserId", UserId);
        if (!command.Parameters.Contains("@ScopeCompanyId")) command.Parameters.AddWithValue("@ScopeCompanyId", (object?)CompanyId ?? DBNull.Value);
        if (!command.Parameters.Contains("@ScopeCompanyScoped")) command.Parameters.AddWithValue("@ScopeCompanyScoped", IsCompanyScoped);
    }

    public static string CanAccess(string functionName, string idExpression)
    {
        var separator = idExpression.LastIndexOf('.');
        var companyColumn = separator < 0 ? "CompanyId" : idExpression[..(separator + 1)] + "CompanyId";
        return $"((@ScopeCompanyScoped=0 OR {companyColumn}=@ScopeCompanyId) AND " +
               $"(@ScopeIsAdmin=1 OR dbo.{functionName}(@ScopeUserId,{idExpression})=1))";
    }

    public bool CanAccessRecord(SqlConnection connection, string functionName, int recordId)
    {
        if (recordId <= 0 || (!IsAdmin && UserId <= 0)) return false;
        if (IsAdmin && !IsCompanyScoped) return true;
        if (connection.State != System.Data.ConnectionState.Open) connection.Open();
        var table = functionName switch
        {
            "fn_UserCanAccessLead" => "Leads",
            "fn_UserCanAccessOpportunity" => "Opportunities",
            _ => throw new ArgumentOutOfRangeException(nameof(functionName))
        };
        using var command = new SqlCommand(
            $"SELECT COUNT(1) FROM dbo.{table} r WHERE r.Id=@RecordId AND {CanAccess(functionName, "r.Id")}",
            connection);
        AddParameters(command);
        command.Parameters.AddWithValue("@RecordId", recordId);
        return Convert.ToInt32(command.ExecuteScalar()) == 1;
    }
}
