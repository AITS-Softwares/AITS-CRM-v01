using Microsoft.AspNetCore.Mvc;
using Npgsql;
using Erp_Aits.Models;
using Erp_Aits.Services;

namespace Erp_Aits.Controllers
{
    public class CallLogsController : Controller
    {
        private readonly IConfiguration _configuration;
        public CallLogsController(IConfiguration configuration) => _configuration = configuration;
        private string GetConnectionString() => _configuration.GetConnectionString("CallingAgentDb")!;

        public async Task<IActionResult> Index(Guid? campaignId, string? status, string? search)
        {
            var logs = new List<(CallLog Log, string CampaignName, string? ContactName)>();
            var scope = RecordScope.From(HttpContext);
            var allowedCampaignIds = CallingAgentRecordScope.GetCampaignIds(_configuration, scope);

            await using var conn = new NpgsqlConnection(GetConnectionString());
            await conn.OpenAsync();

            const string sql = @"
SELECT cl.""Id"", cl.""CampaignId"", cl.""ContactId"", cl.""PhoneNumber"", cl.""Direction"", cl.""Status"",
       cl.""DurationSeconds"", cl.""AttemptNumber"", cl.""CalledAt"", cl.""EndedAt"", cl.""Mood"", cl.""Notes"",
       c.""Name"" AS ""CampaignName"", ct.""Name"" AS ""ContactName""
FROM ""CallLogs"" cl
JOIN ""Campaigns"" c ON c.""Id"" = cl.""CampaignId""
LEFT JOIN ""Contacts"" ct ON ct.""Id"" = cl.""ContactId""
WHERE (@CampaignId::uuid IS NULL OR cl.""CampaignId"" = @CampaignId::uuid)
  AND (@IsAdmin OR cl.""CampaignId"" = ANY(@AllowedCampaignIds))
  AND (@Status::text IS NULL OR cl.""Status"" = @Status::text)
  AND (@Search::text IS NULL
       OR cl.""PhoneNumber"" ILIKE '%' || @Search::text || '%'
       OR ct.""Name"" ILIKE '%' || @Search::text || '%')
ORDER BY cl.""CalledAt"" DESC";

            await using (var cmd = new NpgsqlCommand(sql, conn))
            {
                cmd.Parameters.AddWithValue("@CampaignId", (object?)campaignId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@Status", (object?)status ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@Search", (object?)search ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@IsAdmin", scope.IsAdmin);
                cmd.Parameters.AddWithValue("@AllowedCampaignIds", allowedCampaignIds);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var log = CallCampaignsController.MapCallLog(reader);
                    var campaignName = reader.GetString(reader.GetOrdinal("CampaignName"));
                    var contactName = reader.IsDBNull(reader.GetOrdinal("ContactName")) ? null : reader.GetString(reader.GetOrdinal("ContactName"));
                    logs.Add((log, campaignName, contactName));
                }
            }

            var campaigns = new List<(Guid Id, string Name)>();
            await using (var cmd2 = new NpgsqlCommand(@"SELECT ""Id"", ""Name"" FROM ""Campaigns"" WHERE (@IsAdmin OR ""Id"" = ANY(@AllowedCampaignIds)) ORDER BY ""Name""", conn))
            {
                cmd2.Parameters.AddWithValue("@IsAdmin", scope.IsAdmin);
                cmd2.Parameters.AddWithValue("@AllowedCampaignIds", allowedCampaignIds);
            await using (var r2 = await cmd2.ExecuteReaderAsync())
                while (await r2.ReadAsync())
                    campaigns.Add((r2.GetGuid(0), r2.GetString(1)));
            }

            ViewBag.Campaigns = campaigns;
            ViewBag.SelectedCampaignId = campaignId;
            ViewBag.SelectedStatus = status;
            ViewBag.Search = search;
            return View(logs);
        }
    }
}
