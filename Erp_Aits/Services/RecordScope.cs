using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;

namespace Erp_Aits.Services;

public readonly record struct RecordScope(bool IsAdmin, int UserId, int? CompanyId, string UserName)
{
    public static RecordScope From(HttpContext context)
    {
        var loginType = context.Session.GetString("LoginType") ?? string.Empty;
        var role = context.Session.GetString("UserRole") ?? string.Empty;
        var isAdmin = loginType.Equals("Company", StringComparison.OrdinalIgnoreCase) ||
                      role.Equals("Admin", StringComparison.OrdinalIgnoreCase);
        _ = int.TryParse(context.Session.GetString("UserId"), out var userId);
        int? companyId = int.TryParse(context.Session.GetString("CompanyId"), out var parsedCompanyId) ? parsedCompanyId : null;
        var name = context.Session.GetString("UserName") ?? context.Session.GetString("CompanyName") ?? "System";
        return new RecordScope(isAdmin, userId, companyId, name);
    }

    public void AddParameters(SqlCommand command)
    {
        if (!command.Parameters.Contains("@ScopeIsAdmin")) command.Parameters.AddWithValue("@ScopeIsAdmin", IsAdmin);
        if (!command.Parameters.Contains("@ScopeUserId")) command.Parameters.AddWithValue("@ScopeUserId", UserId);
        if (!command.Parameters.Contains("@ScopeCompanyId")) command.Parameters.AddWithValue("@ScopeCompanyId", (object?)CompanyId ?? DBNull.Value);
    }

    public static string CanAccess(string functionName, string idExpression) =>
        $"(@ScopeIsAdmin=1 OR dbo.{functionName}(@ScopeUserId,{idExpression})=1)";

    public bool CanAccessRecord(SqlConnection connection, string functionName, int recordId)
    {
        if (IsAdmin) return true;
        if (UserId <= 0 || recordId <= 0) return false;
        if (connection.State != System.Data.ConnectionState.Open) connection.Open();
        using var command = new SqlCommand($"SELECT dbo.{functionName}(@UserId,@RecordId)", connection);
        command.Parameters.AddWithValue("@UserId", UserId);
        command.Parameters.AddWithValue("@RecordId", recordId);
        return Convert.ToBoolean(command.ExecuteScalar());
    }
}
