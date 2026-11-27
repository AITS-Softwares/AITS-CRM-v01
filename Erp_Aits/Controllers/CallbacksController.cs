using Microsoft.AspNetCore.Mvc;
using Npgsql;
using Erp_Aits.Models;
using Erp_Aits.Services;

namespace Erp_Aits.Controllers
{
    public class CallbacksController : Controller
    {
        private readonly IConfiguration _configuration;
        public CallbacksController(IConfiguration configuration) => _configuration = configuration;
        private string GetConnectionString() => _configuration.GetConnectionString("CallingAgentDb")!;

        public async Task<IActionResult> Index(string? status)
        {
            var callbacks = new List<(Callback Cb, string CampaignName)>();
            var scope = RecordScope.From(HttpContext);
            var allowedCampaignIds = CallingAgentRecordScope.GetCampaignIds(_configuration, scope);

            await using var conn = new NpgsqlConnection(GetConnectionString());
            await conn.OpenAsync();

            const string sql = @"
SELECT cb.""Id"", cb.""CampaignId"", cb.""ContactId"", cb.""PhoneNumber"", cb.""ContactName"", cb.""Status"",
       cb.""RequestedAt"", cb.""CompletedAt"", cb.""PreferredCallbackAt"", cb.""Notes"",
       c.""Name"" AS ""CampaignName""
FROM ""Callbacks"" cb
JOIN ""Campaigns"" c ON c.""Id"" = cb.""CampaignId""
WHERE (@Status::text IS NULL OR cb.""Status"" = @Status::text)
  AND (@IsAdmin OR cb.""CampaignId"" = ANY(@AllowedCampaignIds))
ORDER BY cb.""RequestedAt"" DESC";

            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("@Status", (object?)status ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@IsAdmin", scope.IsAdmin);
            cmd.Parameters.AddWithValue("@AllowedCampaignIds", allowedCampaignIds);

            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var cb = new Callback
                {
                    Id = reader.GetGuid(reader.GetOrdinal("Id")),
                    CampaignId = reader.GetGuid(reader.GetOrdinal("CampaignId")),
                    ContactId = reader.GetGuid(reader.GetOrdinal("ContactId")),
                    PhoneNumber = reader.GetString(reader.GetOrdinal("PhoneNumber")),
                    ContactName = reader.IsDBNull(reader.GetOrdinal("ContactName")) ? null : reader.GetString(reader.GetOrdinal("ContactName")),
                    Status = reader.GetString(reader.GetOrdinal("Status")),
                    RequestedAt = reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("RequestedAt")),
                    CompletedAt = reader.IsDBNull(reader.GetOrdinal("CompletedAt")) ? null : reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("CompletedAt")),
                    PreferredCallbackAt = reader.IsDBNull(reader.GetOrdinal("PreferredCallbackAt")) ? null : reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("PreferredCallbackAt")),
                    Notes = reader.IsDBNull(reader.GetOrdinal("Notes")) ? null : reader.GetString(reader.GetOrdinal("Notes"))
                };
                callbacks.Add((cb, reader.GetString(reader.GetOrdinal("CampaignName"))));
            }

            ViewBag.SelectedStatus = status;
            return View(callbacks);
        }
    }
}
