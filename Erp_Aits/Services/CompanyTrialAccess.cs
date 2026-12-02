using Microsoft.Data.SqlClient;

namespace Erp_Aits.Services;

public sealed record CompanyTrialAccess(DateTime? ExpiresAtUtc, bool Activated, DateTime CheckedAtUtc, string CompanyName,
    string? PaidPlanName = null, DateTime? PaidExpiresAtUtc = null, int TrialUserLimit = 3, int? PaidUserLimit = null)
{
    public const string ViewItem = "CompanyTrialAccess";
    public bool IsExpired => Activated ? PaidExpiresAtUtc <= CheckedAtUtc : ExpiresAtUtc <= CheckedAtUtc;
    public bool IsEndingSoon => !Activated && !IsExpired && ExpiresAtUtc is DateTime expiry &&
        expiry - CheckedAtUtc <= TimeSpan.FromDays(3);
    public int? DaysRemaining => !Activated && ExpiresAtUtc is DateTime expiry
        ? Math.Max(0, (int)Math.Ceiling((expiry - CheckedAtUtc).TotalDays))
        : null;

    public static async Task<CompanyTrialAccess?> VerifyAsync(
        HttpContext context, IConfiguration configuration)
    {
        var loginType = context.Session.GetString("LoginType");
        var companyLogin = loginType == "Company";
        var hasCompany = int.TryParse(context.Session.GetString("CompanyId"), out var companyId);
        var hasUser = int.TryParse(context.Session.GetString("UserId"), out var userId);
        if (!hasCompany || companyId <= 0 || (!companyLogin && (loginType != "User" || !hasUser)))
            return null;

        await using var connection = new SqlConnection(configuration.GetConnectionString("DefaultConnection"));
        await connection.OpenAsync(context.RequestAborted);
        await using var command = new SqlCommand("""
            SELECT t.ExpiresAtUtc, t.ActivatedAtUtc, SYSUTCDATETIME(), c.CompanyName,
                t.PaidPlanName,t.PaidExpiresAtUtc,t.TrialUserLimit,t.PaidUserLimit
            FROM dbo.Companies c
            LEFT JOIN dbo.CompanyTrials t ON t.CompanyId = c.Id
            WHERE c.Id = @CompanyId AND c.IsActive = 1
              AND (@CompanyLogin = 1 OR EXISTS (
                SELECT 1 FROM dbo.Users u
                WHERE u.Id = @UserId AND u.IsActive = 1 AND u.IsDeleted = 0
                  AND u.CompanyId = @CompanyId))
            """, connection);
        command.Parameters.AddWithValue("@CompanyLogin", companyLogin);
        command.Parameters.AddWithValue("@CompanyId", companyId);
        command.Parameters.AddWithValue("@UserId", userId);
        await using var reader = await command.ExecuteReaderAsync(context.RequestAborted);
        if (!await reader.ReadAsync(context.RequestAborted))
            return null;

        return new CompanyTrialAccess(
            reader.IsDBNull(0) ? null : reader.GetDateTime(0),
            !reader.IsDBNull(1),
            reader.GetDateTime(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetDateTime(5),
            reader.IsDBNull(6) ? 3 : reader.GetInt32(6),
            reader.IsDBNull(7) ? null : reader.GetInt32(7));
    }
}
