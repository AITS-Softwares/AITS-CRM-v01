using Microsoft.AspNetCore.Mvc;
using Npgsql;
using Erp_Aits.Models;
using Erp_Aits.Services;

namespace Erp_Aits.Controllers
{
    public class CallLeadsController : Controller
    {
        private readonly IConfiguration _configuration;
        public CallLeadsController(IConfiguration configuration) => _configuration = configuration;
        private string GetConnectionString() => _configuration.GetConnectionString("CallingAgentDb")!;

        public async Task<IActionResult> Index(string? status, string? source, string? search)
        {
            var leads = new List<(CallLead Lead, string? CampaignName)>();
            var scope = RecordScope.From(HttpContext);
            var allowedCampaignIds = CallingAgentRecordScope.GetCampaignIds(_configuration, scope);

            await using var conn = new NpgsqlConnection(GetConnectionString());
            await conn.OpenAsync();

            const string sql = @"
SELECT l.""Id"", l.""FirstName"", l.""LastName"", l.""PhoneNumber"", l.""Email"",
       l.""OrganizationName"", l.""JobTitle"", l.""Status"", l.""Source"", l.""Notes"",
       l.""CreatedAt"", l.""ContactedAt"", l.""QualifiedAt"", l.""ConvertedAt"",
       c.""Name"" AS ""CampaignName""
FROM ""Leads"" l
LEFT JOIN ""Campaigns"" c ON c.""Id"" = l.""CampaignId""
WHERE (@Status::text IS NULL OR l.""Status"" = @Status::text)
  AND (@IsAdmin OR l.""CampaignId"" = ANY(@AllowedCampaignIds))
  AND (@Source::text IS NULL OR l.""Source"" = @Source::text)
  AND (@Search::text IS NULL
       OR l.""PhoneNumber"" ILIKE '%' || @Search::text || '%'
       OR l.""FirstName"" ILIKE '%' || @Search::text || '%'
       OR l.""LastName"" ILIKE '%' || @Search::text || '%'
       OR l.""OrganizationName"" ILIKE '%' || @Search::text || '%')
ORDER BY l.""CreatedAt"" DESC";

            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("@Status", (object?)status ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Source", (object?)source ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Search", (object?)search ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@IsAdmin", scope.IsAdmin);
            cmd.Parameters.AddWithValue("@AllowedCampaignIds", allowedCampaignIds);

            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var lead = new CallLead
                {
                    Id = reader.GetGuid(reader.GetOrdinal("Id")),
                    FirstName = reader.GetString(reader.GetOrdinal("FirstName")),
                    LastName = reader.IsDBNull(reader.GetOrdinal("LastName")) ? null : reader.GetString(reader.GetOrdinal("LastName")),
                    PhoneNumber = reader.GetString(reader.GetOrdinal("PhoneNumber")),
                    Email = reader.IsDBNull(reader.GetOrdinal("Email")) ? null : reader.GetString(reader.GetOrdinal("Email")),
                    OrganizationName = reader.IsDBNull(reader.GetOrdinal("OrganizationName")) ? null : reader.GetString(reader.GetOrdinal("OrganizationName")),
                    JobTitle = reader.IsDBNull(reader.GetOrdinal("JobTitle")) ? null : reader.GetString(reader.GetOrdinal("JobTitle")),
                    Status = reader.GetString(reader.GetOrdinal("Status")),
                    Source = reader.GetString(reader.GetOrdinal("Source")),
                    Notes = reader.IsDBNull(reader.GetOrdinal("Notes")) ? null : reader.GetString(reader.GetOrdinal("Notes")),
                    CreatedAt = reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("CreatedAt")),
                    ContactedAt = reader.IsDBNull(reader.GetOrdinal("ContactedAt")) ? null : reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("ContactedAt")),
                    QualifiedAt = reader.IsDBNull(reader.GetOrdinal("QualifiedAt")) ? null : reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("QualifiedAt")),
                    ConvertedAt = reader.IsDBNull(reader.GetOrdinal("ConvertedAt")) ? null : reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("ConvertedAt"))
                };
                var campaignName = reader.IsDBNull(reader.GetOrdinal("CampaignName")) ? null : reader.GetString(reader.GetOrdinal("CampaignName"));
                leads.Add((lead, campaignName));
            }

            ViewBag.SelectedStatus = status;
            ViewBag.SelectedSource = source;
            ViewBag.Search = search;
            return View(leads);
        }
    }
}
