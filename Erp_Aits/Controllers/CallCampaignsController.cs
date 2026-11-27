using Microsoft.AspNetCore.Mvc;
using Npgsql;
using Erp_Aits.Models;
using Erp_Aits.Services;

namespace Erp_Aits.Controllers
{
    // Read-only. Every query here hits the Calling Agent's OWN PostgreSQL
    // database live — nothing is copied, synced, or editable from here.
    public class CallCampaignsController : Controller
    {
        private readonly IConfiguration _configuration;
        public CallCampaignsController(IConfiguration configuration) => _configuration = configuration;
        private string GetConnectionString() => _configuration.GetConnectionString("CallingAgentDb")!;

        public async Task<IActionResult> Index()
        {
            var campaigns = new List<CallCampaign>();
            var scope = RecordScope.From(HttpContext);
            var allowedCampaignIds = CallingAgentRecordScope.GetCampaignIds(_configuration, scope);

            await using var conn = new NpgsqlConnection(GetConnectionString());
            await conn.OpenAsync();

            const string sql = @"
SELECT
    c.""Id"", c.""Name"", c.""Description"", c.""AudioUrl"", c.""Status"",
    c.""MaxRetries"", c.""RetryIntervalMinutes"", c.""ScheduledAt"", c.""CreatedAt"",
    c.""StartedAt"", c.""CompletedAt"",
    COUNT(ct.""Id"") AS ""TotalContacts"",
    COUNT(*) FILTER (WHERE ct.""Status"" = 'Interested') AS ""InterestedCount"",
    COUNT(*) FILTER (WHERE ct.""Status"" = 'NotInterested') AS ""NotInterestedCount"",
    COUNT(*) FILTER (WHERE ct.""Status"" = 'Pending') AS ""PendingCount"",
    COUNT(*) FILTER (WHERE ct.""Status"" IN ('Failed','MaxRetriesReached','Blocked')) AS ""FailedCount""
FROM ""Campaigns"" c
LEFT JOIN ""Contacts"" ct ON ct.""CampaignId"" = c.""Id""
WHERE (@IsAdmin OR c.""Id"" = ANY(@AllowedCampaignIds))
GROUP BY c.""Id""
ORDER BY c.""CreatedAt"" DESC";

            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("@IsAdmin", scope.IsAdmin);
            cmd.Parameters.AddWithValue("@AllowedCampaignIds", allowedCampaignIds);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                campaigns.Add(MapCampaign(reader));

            return View(campaigns);
        }

        public async Task<IActionResult> Details(Guid id)
        {
            var scope = RecordScope.From(HttpContext);
            var allowedCampaignIds = CallingAgentRecordScope.GetCampaignIds(_configuration, scope);
            await using var conn = new NpgsqlConnection(GetConnectionString());
            await conn.OpenAsync();

            CallCampaign? campaign = null;
            const string campaignSql = @"
SELECT
    c.""Id"", c.""Name"", c.""Description"", c.""AudioUrl"", c.""Status"",
    c.""MaxRetries"", c.""RetryIntervalMinutes"", c.""ScheduledAt"", c.""CreatedAt"",
    c.""StartedAt"", c.""CompletedAt"",
    COUNT(ct.""Id"") AS ""TotalContacts"",
    COUNT(*) FILTER (WHERE ct.""Status"" = 'Interested') AS ""InterestedCount"",
    COUNT(*) FILTER (WHERE ct.""Status"" = 'NotInterested') AS ""NotInterestedCount"",
    COUNT(*) FILTER (WHERE ct.""Status"" = 'Pending') AS ""PendingCount"",
    COUNT(*) FILTER (WHERE ct.""Status"" IN ('Failed','MaxRetriesReached','Blocked')) AS ""FailedCount""
FROM ""Campaigns"" c
LEFT JOIN ""Contacts"" ct ON ct.""CampaignId"" = c.""Id""
WHERE c.""Id"" = @Id AND (@IsAdmin OR c.""Id"" = ANY(@AllowedCampaignIds))
GROUP BY c.""Id""";

            await using (var cmd = new NpgsqlCommand(campaignSql, conn))
            {
                cmd.Parameters.AddWithValue("@Id", id);
                cmd.Parameters.AddWithValue("@IsAdmin", scope.IsAdmin);
                cmd.Parameters.AddWithValue("@AllowedCampaignIds", allowedCampaignIds);
                await using var reader = await cmd.ExecuteReaderAsync();
                if (await reader.ReadAsync()) campaign = MapCampaign(reader);
            }
            if (campaign == null) return NotFound();

            var contacts = new List<CampaignContact>();
            await using (var cmd = new NpgsqlCommand(
                @"SELECT ""Id"", ""CampaignId"", ""PhoneNumber"", ""Name"", ""Email"", ""Status"",
                         ""RetryCount"", ""Notes"", ""LastCalledAt"", ""CreatedAt""
                  FROM ""Contacts"" WHERE ""CampaignId"" = @Id ORDER BY ""CreatedAt"" DESC", conn))
            {
                cmd.Parameters.AddWithValue("@Id", id);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    contacts.Add(new CampaignContact
                    {
                        Id = reader.GetGuid(reader.GetOrdinal("Id")),
                        CampaignId = reader.GetGuid(reader.GetOrdinal("CampaignId")),
                        ContactPhone = reader.GetString(reader.GetOrdinal("PhoneNumber")),
                        ContactName = reader.IsDBNull(reader.GetOrdinal("Name")) ? null : reader.GetString(reader.GetOrdinal("Name")),
                        ContactEmail = reader.IsDBNull(reader.GetOrdinal("Email")) ? null : reader.GetString(reader.GetOrdinal("Email")),
                        Status = reader.GetString(reader.GetOrdinal("Status")),
                        RetryCount = reader.GetInt32(reader.GetOrdinal("RetryCount")),
                        Notes = reader.IsDBNull(reader.GetOrdinal("Notes")) ? null : reader.GetString(reader.GetOrdinal("Notes")),
                        LastCalledAt = reader.IsDBNull(reader.GetOrdinal("LastCalledAt")) ? null : reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("LastCalledAt")),
                        CreatedDate = reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("CreatedAt"))
                    });
            }

            var callLogs = new List<CallLog>();
            await using (var cmd = new NpgsqlCommand(
                @"SELECT ""Id"", ""CampaignId"", ""ContactId"", ""PhoneNumber"", ""Direction"", ""Status"",
                         ""DurationSeconds"", ""AttemptNumber"", ""CalledAt"", ""EndedAt"", ""Mood"", ""Notes""
                  FROM ""CallLogs"" WHERE ""CampaignId"" = @Id ORDER BY ""CalledAt"" DESC", conn))
            {
                cmd.Parameters.AddWithValue("@Id", id);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    callLogs.Add(MapCallLog(reader));
            }

            ViewBag.Contacts = contacts;
            ViewBag.CallLogs = callLogs;
            return View(campaign);
        }

        private static CallCampaign MapCampaign(System.Data.Common.DbDataReader r) => new()
        {
            Id = r.GetGuid(r.GetOrdinal("Id")),
            Name = r.GetString(r.GetOrdinal("Name")),
            Description = r.IsDBNull(r.GetOrdinal("Description")) ? null : r.GetString(r.GetOrdinal("Description")),
            AudioUrl = r.IsDBNull(r.GetOrdinal("AudioUrl")) ? null : r.GetString(r.GetOrdinal("AudioUrl")),
            Status = r.IsDBNull(r.GetOrdinal("Status")) ? null : r.GetString(r.GetOrdinal("Status")),
            MaxRetries = r.GetInt32(r.GetOrdinal("MaxRetries")),
            RetryIntervalMinutes = r.GetInt32(r.GetOrdinal("RetryIntervalMinutes")),
            ScheduledAt = r.IsDBNull(r.GetOrdinal("ScheduledAt")) ? null : r.GetFieldValue<DateTimeOffset>(r.GetOrdinal("ScheduledAt")),
            CreatedAt = r.IsDBNull(r.GetOrdinal("CreatedAt")) ? null : r.GetFieldValue<DateTimeOffset>(r.GetOrdinal("CreatedAt")),
            StartedAt = r.IsDBNull(r.GetOrdinal("StartedAt")) ? null : r.GetFieldValue<DateTimeOffset>(r.GetOrdinal("StartedAt")),
            CompletedAt = r.IsDBNull(r.GetOrdinal("CompletedAt")) ? null : r.GetFieldValue<DateTimeOffset>(r.GetOrdinal("CompletedAt")),
            TotalContacts = Convert.ToInt32(r.GetInt64(r.GetOrdinal("TotalContacts"))),
            InterestedCount = Convert.ToInt32(r.GetInt64(r.GetOrdinal("InterestedCount"))),
            NotInterestedCount = Convert.ToInt32(r.GetInt64(r.GetOrdinal("NotInterestedCount"))),
            PendingCount = Convert.ToInt32(r.GetInt64(r.GetOrdinal("PendingCount"))),
            FailedCount = Convert.ToInt32(r.GetInt64(r.GetOrdinal("FailedCount")))
        };

        internal static CallLog MapCallLog(System.Data.Common.DbDataReader r) => new()
        {
            Id = r.GetGuid(r.GetOrdinal("Id")),
            CampaignId = r.GetGuid(r.GetOrdinal("CampaignId")),
            ContactId = r.GetGuid(r.GetOrdinal("ContactId")),
            PhoneNumber = r.GetString(r.GetOrdinal("PhoneNumber")),
            Direction = r.GetString(r.GetOrdinal("Direction")),
            Status = r.GetString(r.GetOrdinal("Status")),
            DurationSeconds = r.GetInt32(r.GetOrdinal("DurationSeconds")),
            AttemptNumber = r.GetInt32(r.GetOrdinal("AttemptNumber")),
            CalledAt = r.GetFieldValue<DateTimeOffset>(r.GetOrdinal("CalledAt")),
            EndedAt = r.IsDBNull(r.GetOrdinal("EndedAt")) ? null : r.GetFieldValue<DateTimeOffset>(r.GetOrdinal("EndedAt")),
            Mood = r.IsDBNull(r.GetOrdinal("Mood")) ? null : r.GetString(r.GetOrdinal("Mood")),
            Notes = r.IsDBNull(r.GetOrdinal("Notes")) ? null : r.GetString(r.GetOrdinal("Notes"))
        };
    }
}
