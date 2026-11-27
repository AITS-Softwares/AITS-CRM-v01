using Microsoft.Data.SqlClient;

namespace Erp_Aits.Services;

public static class CallingAgentRecordScope
{
    public static Guid[] GetCampaignIds(IConfiguration configuration, RecordScope scope)
    {
        if (scope.IsAdmin) return Array.Empty<Guid>();
        var ids = new List<Guid>();
        using var connection = new SqlConnection(configuration.GetConnectionString("DefaultConnection"));
        connection.Open();
        using var command = new SqlCommand(@"SELECT ExternalCampaignId FROM CallCampaigns
            WHERE IsDeleted=0 AND CreatedByUserId=@UserId AND ExternalCampaignId IS NOT NULL", connection);
        command.Parameters.AddWithValue("@UserId", scope.UserId);
        using var reader = command.ExecuteReader();
        while (reader.Read()) ids.Add(reader.GetGuid(0));
        return ids.ToArray();
    }
}
