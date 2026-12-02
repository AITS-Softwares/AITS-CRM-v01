using ClosedXML.Excel;
using Erp_Aits.Models;
using Erp_Aits.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using System.Data;

namespace Erp_Aits.Controllers
{
    public class ReportsController : Controller
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<ReportsController> _logger;

        private static readonly Dictionary<string, string> SortColumns = new(StringComparer.OrdinalIgnoreCase)
        {
            ["leadName"] = "LeadName",
            ["organization"] = "l.OrganizationName",
            ["source"] = "l.Source",
            ["leadCreated"] = "l.CreatedDate",
            ["event"] = "e.Summary",
            ["eventType"] = "e.EventType",
            ["assignedTo"] = "u.Name",
            ["eventDate"] = "e.EventDate",
            ["status"] = "e.Status"
        };

        public ReportsController(IConfiguration configuration, ILogger<ReportsController> logger)
        {
            _configuration = configuration;
            _logger = logger;
        }

        [HttpGet]
        public IActionResult LeadEvents([FromQuery] LeadEventsReportFilter filter)
        {
            var scope = GetScope();
            if (!scope.IsAuthenticated)
            {
                return RedirectToAction("Login", "Account");
            }

            NormalizeFilter(filter);

            try
            {
                var model = LoadReport(filter, scope, includePaging: true);
                model.Sources = LoadDistinctValues("l.Source", scope);
                model.EventTypes = LoadDistinctValues("e.EventType", scope);
                model.Users = scope.CanFilterByUser ? LoadUsers(scope) : new List<LeadEventsReportUserOption>();
                ViewData["Title"] = "Lead-Events Report";
                ViewData["Module"] = "Reports";
                ViewData["Icon"] = "file-lines";
                return View(model);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unable to load the lead-events report for user {UserId}", scope.UserId);
                TempData["Error"] = "The report could not be loaded. Please try again.";
                return View(new LeadEventsReportViewModel
                {
                    Filter = filter,
                    CanFilterByUser = scope.CanFilterByUser,
                    CurrentUserName = scope.UserName
                });
            }
        }

        [HttpGet]
        public IActionResult ExportLeadEventsExcel([FromQuery] LeadEventsReportFilter filter)
        {
            var scope = GetScope();
            if (!scope.IsAuthenticated)
            {
                return RedirectToAction("Login", "Account");
            }

            NormalizeFilter(filter);

            try
            {
                var report = LoadReport(filter, scope, includePaging: false);
                using var workbook = new XLWorkbook();
                var sheet = workbook.Worksheets.Add("Lead-Events Report");
                var headers = new[]
                {
                    "Lead Name", "Organization", "Source", "Lead Created", "Event",
                    "Event Type", "Assigned To", "Event Date", "Status"
                };

                for (var index = 0; index < headers.Length; index++)
                {
                    sheet.Cell(1, index + 1).Value = headers[index];
                }

                sheet.Range(1, 1, 1, headers.Length).Style
                    .Font.SetBold()
                    .Font.SetFontColor(XLColor.White)
                    .Fill.SetBackgroundColor(XLColor.FromHtml("#5B4CF0"));

                for (var rowIndex = 0; rowIndex < report.Rows.Count; rowIndex++)
                {
                    var item = report.Rows[rowIndex];
                    var excelRow = rowIndex + 2;
                    sheet.Cell(excelRow, 1).Value = item.LeadName;
                    sheet.Cell(excelRow, 2).Value = item.Organization;
                    sheet.Cell(excelRow, 3).Value = item.Source;
                    sheet.Cell(excelRow, 4).Value = item.LeadCreatedDate;
                    sheet.Cell(excelRow, 5).Value = item.EventSummary;
                    sheet.Cell(excelRow, 6).Value = item.EventType;
                    sheet.Cell(excelRow, 7).Value = item.AssignedToName;
                    sheet.Cell(excelRow, 8).Value = item.EventDate;
                    sheet.Cell(excelRow, 9).Value = item.EventStatus;
                }

                sheet.Column(4).Style.DateFormat.Format = "dd MMM yyyy";
                sheet.Column(8).Style.DateFormat.Format = "dd MMM yyyy hh:mm AM/PM";
                sheet.SheetView.FreezeRows(1);
                sheet.RangeUsed()?.SetAutoFilter();
                sheet.Columns().AdjustToContents(10, 45);

                using var stream = new MemoryStream();
                workbook.SaveAs(stream);
                var fileName = $"Lead-Events-Report-{DateTime.Now:yyyyMMdd-HHmm}.xlsx";
                return File(stream.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unable to export the lead-events report for user {UserId}", scope.UserId);
                TempData["Error"] = "The Excel export could not be created.";
                return RedirectToAction(nameof(LeadEvents), filter);
            }
        }

        private LeadEventsReportViewModel LoadReport(LeadEventsReportFilter filter, ReportScope scope, bool includePaging)
        {
            var model = new LeadEventsReportViewModel
            {
                Filter = filter,
                CanFilterByUser = scope.CanFilterByUser,
                CurrentUserName = scope.UserName
            };

            using var connection = new SqlConnection(GetConnectionString());
            connection.Open();

            var whereClause = BuildWhereClause(filter, scope);
            var countSql = $@"
                SELECT
                    COUNT(*) AS TotalRows,
                    COUNT(DISTINCT l.Id) AS UniqueLeads,
                    SUM(CASE WHEN e.Status = 'Scheduled' THEN 1 ELSE 0 END) AS ScheduledEvents,
                    SUM(CASE WHEN e.Status = 'Completed' THEN 1 ELSE 0 END) AS CompletedEvents
                FROM Events e
                INNER JOIN Leads l ON l.Id = e.LeadId
                LEFT JOIN Users u ON u.Id = e.AssignedTo
                {whereClause};";

            using (var countCommand = new SqlCommand(countSql, connection))
            {
                AddFilterParameters(countCommand, filter, scope);
                using var reader = countCommand.ExecuteReader();
                if (reader.Read())
                {
                    model.TotalRows = Convert.ToInt32(reader["TotalRows"]);
                    model.UniqueLeads = Convert.ToInt32(reader["UniqueLeads"]);
                    model.ScheduledEvents = reader["ScheduledEvents"] == DBNull.Value ? 0 : Convert.ToInt32(reader["ScheduledEvents"]);
                    model.CompletedEvents = reader["CompletedEvents"] == DBNull.Value ? 0 : Convert.ToInt32(reader["CompletedEvents"]);
                }
            }

            filter.Page = Math.Min(filter.Page, Math.Max(1, (int)Math.Ceiling(model.TotalRows / (double)filter.PageSize)));
            var sortColumn = SortColumns.TryGetValue(filter.SortBy, out var selectedSort) ? selectedSort : "e.EventDate";
            var sortDirection = filter.SortDirection.Equals("asc", StringComparison.OrdinalIgnoreCase) ? "ASC" : "DESC";
            var pagingSql = includePaging ? " OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY" : string.Empty;
            var dataSql = $@"
                SELECT
                    l.Id AS LeadId,
                    e.Id AS EventId,
                    LTRIM(RTRIM(CONCAT(l.FirstName, ' ', l.MiddleName, ' ', l.LastName))) AS LeadName,
                    l.OrganizationName,
                    l.Source,
                    l.CreatedDate AS LeadCreatedDate,
                    e.Summary AS EventSummary,
                    e.EventType,
                    COALESCE(u.Name, 'Unassigned') AS AssignedToName,
                    e.EventDate,
                    e.Status AS EventStatus
                FROM Events e
                INNER JOIN Leads l ON l.Id = e.LeadId
                LEFT JOIN Users u ON u.Id = e.AssignedTo
                {whereClause}
                ORDER BY {sortColumn} {sortDirection}, e.Id DESC{pagingSql};";

            using var dataCommand = new SqlCommand(dataSql, connection);
            AddFilterParameters(dataCommand, filter, scope);
            if (includePaging)
            {
                dataCommand.Parameters.Add("@Offset", SqlDbType.Int).Value = (filter.Page - 1) * filter.PageSize;
                dataCommand.Parameters.Add("@PageSize", SqlDbType.Int).Value = filter.PageSize;
            }

            using var dataReader = dataCommand.ExecuteReader();
            while (dataReader.Read())
            {
                model.Rows.Add(MapRow(dataReader));
            }

            return model;
        }

        private List<string> LoadDistinctValues(string column, ReportScope scope)
        {
            var values = new List<string>();
            using var connection = new SqlConnection(GetConnectionString());
            var sql = $@"
                SELECT DISTINCT {column} AS FilterValue
                FROM Events e
                INNER JOIN Leads l ON l.Id = e.LeadId
                WHERE ISNULL(e.IsDeleted, 0) = 0
                  AND ISNULL(l.IsDeleted, 0) = 0
                  AND NULLIF(LTRIM(RTRIM({column})), '') IS NOT NULL
                  {BuildSecurityClause(scope)}
                ORDER BY FilterValue;";
            using var command = new SqlCommand(sql, connection);
            AddSecurityParameters(command, scope);
            connection.Open();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                values.Add(reader["FilterValue"].ToString() ?? string.Empty);
            }
            return values;
        }

        private List<LeadEventsReportUserOption> LoadUsers(ReportScope scope)
        {
            var users = new List<LeadEventsReportUserOption>();
            using var connection = new SqlConnection(GetConnectionString());
            var companyClause = scope.IsCompanyScoped ? "AND u.CompanyId = @CompanyId"
                : scope.CompanyId.HasValue ? "AND (u.CompanyId = @CompanyId OR u.CompanyId IS NULL)" : string.Empty;
            var sql = $@"
                SELECT DISTINCT u.Id, u.Name
                FROM Users u
                INNER JOIN Events e ON e.AssignedTo = u.Id AND ISNULL(e.IsDeleted, 0) = 0
                INNER JOIN Leads l ON l.Id = e.LeadId AND ISNULL(l.IsDeleted, 0) = 0
                WHERE ISNULL(u.IsDeleted, 0) = 0 {companyClause}
                ORDER BY u.Name;";
            using var command = new SqlCommand(sql, connection);
            if (scope.CompanyId.HasValue)
            {
                command.Parameters.Add("@CompanyId", SqlDbType.Int).Value = scope.CompanyId.Value;
            }
            connection.Open();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                users.Add(new LeadEventsReportUserOption
                {
                    Id = Convert.ToInt32(reader["Id"]),
                    Name = reader["Name"].ToString() ?? string.Empty
                });
            }
            return users;
        }

        private static LeadEventsReportRow MapRow(SqlDataReader reader)
        {
            return new LeadEventsReportRow
            {
                LeadId = Convert.ToInt32(reader["LeadId"]),
                EventId = Convert.ToInt32(reader["EventId"]),
                LeadName = reader["LeadName"]?.ToString() ?? "—",
                Organization = reader["OrganizationName"] == DBNull.Value ? "—" : reader["OrganizationName"].ToString() ?? "—",
                Source = reader["Source"] == DBNull.Value ? "Not specified" : reader["Source"].ToString() ?? "Not specified",
                LeadCreatedDate = Convert.ToDateTime(reader["LeadCreatedDate"]),
                EventSummary = reader["EventSummary"]?.ToString() ?? "—",
                EventType = reader["EventType"]?.ToString() ?? "—",
                AssignedToName = reader["AssignedToName"]?.ToString() ?? "Unassigned",
                EventDate = Convert.ToDateTime(reader["EventDate"]),
                EventStatus = reader["EventStatus"]?.ToString() ?? "—"
            };
        }

        private static string BuildWhereClause(LeadEventsReportFilter filter, ReportScope scope)
        {
            var conditions = new List<string>
            {
                "ISNULL(e.IsDeleted, 0) = 0",
                "ISNULL(l.IsDeleted, 0) = 0",
                "e.LeadId IS NOT NULL"
            };

            var securityClause = BuildSecurityClause(scope);
            if (!string.IsNullOrWhiteSpace(securityClause)) conditions.Add(securityClause[4..]);
            if (!string.IsNullOrWhiteSpace(filter.SearchTerm))
            {
                conditions.Add(@"(LTRIM(RTRIM(CONCAT(l.FirstName, ' ', l.MiddleName, ' ', l.LastName))) LIKE @SearchTerm
                    OR l.OrganizationName LIKE @SearchTerm OR l.Source LIKE @SearchTerm OR e.Summary LIKE @SearchTerm
                    OR e.EventType LIKE @SearchTerm OR u.Name LIKE @SearchTerm OR e.Status LIKE @SearchTerm)");
            }
            if (!string.IsNullOrWhiteSpace(filter.Source)) conditions.Add("l.Source = @Source");
            if (!string.IsNullOrWhiteSpace(filter.EventType)) conditions.Add("e.EventType = @EventType");
            if (scope.CanFilterByUser && filter.AssignedTo.HasValue) conditions.Add("e.AssignedTo = @AssignedTo");
            if (filter.FromDate.HasValue) conditions.Add("e.EventDate >= @FromDate");
            if (filter.ToDate.HasValue) conditions.Add("e.EventDate < DATEADD(DAY, 1, @ToDate)");
            return "WHERE " + string.Join(" AND ", conditions);
        }

        private static string BuildSecurityClause(ReportScope scope)
        {
            var clauses = new List<string>();
            if (scope.IsCompanyScoped) clauses.Add("l.CompanyId = @CompanyId AND e.CompanyId = @CompanyId");
            else if (scope.CompanyId.HasValue) clauses.Add("(l.CompanyId = @CompanyId OR l.CompanyId IS NULL)");
            if (!scope.CanFilterByUser && scope.UserId.HasValue) clauses.Add("dbo.fn_UserCanAccessEvent(@CurrentUserId,e.Id)=1");
            return clauses.Count == 0 ? string.Empty : "AND " + string.Join(" AND ", clauses);
        }

        private static void AddFilterParameters(SqlCommand command, LeadEventsReportFilter filter, ReportScope scope)
        {
            AddSecurityParameters(command, scope);
            if (!string.IsNullOrWhiteSpace(filter.SearchTerm)) command.Parameters.Add("@SearchTerm", SqlDbType.NVarChar, 300).Value = $"%{filter.SearchTerm.Trim()}%";
            if (!string.IsNullOrWhiteSpace(filter.Source)) command.Parameters.Add("@Source", SqlDbType.NVarChar, 200).Value = filter.Source;
            if (!string.IsNullOrWhiteSpace(filter.EventType)) command.Parameters.Add("@EventType", SqlDbType.NVarChar, 100).Value = filter.EventType;
            if (scope.CanFilterByUser && filter.AssignedTo.HasValue) command.Parameters.Add("@AssignedTo", SqlDbType.Int).Value = filter.AssignedTo.Value;
            if (filter.FromDate.HasValue) command.Parameters.Add("@FromDate", SqlDbType.DateTime).Value = filter.FromDate.Value.Date;
            if (filter.ToDate.HasValue) command.Parameters.Add("@ToDate", SqlDbType.DateTime).Value = filter.ToDate.Value.Date;
        }

        private static void AddSecurityParameters(SqlCommand command, ReportScope scope)
        {
            if (scope.CompanyId.HasValue) command.Parameters.Add("@CompanyId", SqlDbType.Int).Value = scope.CompanyId.Value;
            if (!scope.CanFilterByUser && scope.UserId.HasValue) command.Parameters.Add("@CurrentUserId", SqlDbType.Int).Value = scope.UserId.Value;
        }

        private static void NormalizeFilter(LeadEventsReportFilter filter)
        {
            filter.SearchTerm = filter.SearchTerm?.Trim();
            filter.Source = filter.Source?.Trim();
            filter.EventType = filter.EventType?.Trim();
            filter.SortBy = SortColumns.ContainsKey(filter.SortBy ?? string.Empty) ? filter.SortBy : "eventDate";
            filter.SortDirection = filter.SortDirection.Equals("asc", StringComparison.OrdinalIgnoreCase) ? "asc" : "desc";
            filter.Page = Math.Max(1, filter.Page);
            filter.PageSize = new[] { 10, 25, 50, 100 }.Contains(filter.PageSize) ? filter.PageSize : 25;
            if (filter.FromDate.HasValue && filter.ToDate.HasValue && filter.FromDate > filter.ToDate)
            {
                (filter.FromDate, filter.ToDate) = (filter.ToDate, filter.FromDate);
            }
        }

        private ReportScope GetScope()
        {
            var loginType = HttpContext.Session.GetString("LoginType") ?? string.Empty;
            var userRole = HttpContext.Session.GetString("UserRole") ?? string.Empty;
            var userName = HttpContext.Session.GetString("UserName")
                ?? HttpContext.Session.GetString("CompanyName")
                ?? "User";
            var userId = ParseNullableInt(HttpContext.Session.GetString("UserId"));
            var companyId = ParseNullableInt(HttpContext.Session.GetString("CompanyId"));
            return new ReportScope
            {
                UserId = userId,
                CompanyId = companyId,
                IsCompanyScoped = HttpContext.Items.ContainsKey(CompanyTrialAccess.ViewItem),
                UserName = userName,
                IsAuthenticated = userId.HasValue || loginType.Equals("Company", StringComparison.OrdinalIgnoreCase),
                CanFilterByUser = loginType.Equals("Company", StringComparison.OrdinalIgnoreCase)
                    || userRole.Equals("Admin", StringComparison.OrdinalIgnoreCase)
            };
        }

        private static int? ParseNullableInt(string? value) => int.TryParse(value, out var parsed) ? parsed : null;

        private string GetConnectionString() => _configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("DefaultConnection is not configured.");

        private sealed class ReportScope
        {
            public int? UserId { get; init; }
            public int? CompanyId { get; init; }
            public bool IsCompanyScoped { get; init; }
            public string UserName { get; init; } = string.Empty;
            public bool IsAuthenticated { get; init; }
            public bool CanFilterByUser { get; init; }
        }
    }
}
