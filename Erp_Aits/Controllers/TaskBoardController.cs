using Erp_Aits.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Erp_Aits.Services;

namespace Erp_Aits.Controllers
{
    public class TaskBoardController : Controller
    {
        private readonly IConfiguration _configuration;

        public TaskBoardController(IConfiguration configuration) => _configuration = configuration;

        private string GetConnectionString() => _configuration.GetConnectionString("DefaultConnection")!;

        private static bool HasTaskboardAccess(SqlConnection connection, int userId)
        {
            using var command = new SqlCommand(@"SELECT COUNT(*) FROM UserPermissions up
                INNER JOIN Permissions p ON p.Id=up.PermissionId
                WHERE up.UserId=@UserId AND up.CanView=1 AND p.IsActive=1
                  AND p.ControllerName='TaskBoard' AND p.ActionName='Index'", connection);
            command.Parameters.AddWithValue("@UserId", userId);
            return Convert.ToInt32(command.ExecuteScalar()) > 0;
        }

        public IActionResult Index()
        {
            var userIdText = HttpContext.Session.GetString("UserId");
            var loginType = HttpContext.Session.GetString("LoginType") ?? "User";
            var role = HttpContext.Session.GetString("UserRole") ?? "User";
            var isFullAccess = loginType == "Company" || role == "Admin";
            int? userId = int.TryParse(userIdText, out var parsedUserId) ? parsedUserId : null;

            var model = new TaskBoardViewModel { IsPersonalView = !isFullAccess };
            using var conn = new SqlConnection(GetConnectionString());
            conn.Open();
            if (!isFullAccess && (!userId.HasValue || !HasTaskboardAccess(conn, userId.Value)))
            {
                TempData["Error"] = "You do not have access to Taskboard.";
                return RedirectToAction("Index", "Home");
            }
            TaskDelegationSchema.Ensure(conn);
            var query = @"
                SELECT t.Id, t.Summary, t.TaskDate, t.Status, t.Priority, t.CreatedBy,
                       COALESCE(u.Name, 'Unassigned') AS AssignedToName,
                       COALESCE(NULLIF(LTRIM(RTRIM(CONCAT(l.FirstName, ' ', l.LastName))), ''), o.Company, '') AS RelatedTo
                FROM Tasks t
                LEFT JOIN Users u ON t.AssignedTo = u.Id
                LEFT JOIN Leads l ON t.LeadId = l.Id
                LEFT JOIN Opportunities o ON t.OpportunityId = o.Id
                WHERE t.IsDeleted = 0";

            if (!isFullAccess)
            {
                if (!userId.HasValue) return View(model);
                query += @" AND (
                    t.AssignedTo = @UserId OR EXISTS (
                        SELECT 1 FROM TaskDelegations d
                        WHERE d.TaskId = t.Id AND (d.FromUserId = @UserId OR d.ToUserId = @UserId)
                    )
                )";
            }
            query += " ORDER BY t.TaskDate ASC";

            using var cmd = new SqlCommand(query, conn);
            if (!isFullAccess) cmd.Parameters.AddWithValue("@UserId", userId!.Value);
            using var reader = cmd.ExecuteReader();
            var allItems = new List<TaskBoardItem>();
            while (reader.Read())
            {
                var item = new TaskBoardItem
                {
                    Id = Convert.ToInt32(reader["Id"]),
                    Summary = reader["Summary"]?.ToString() ?? "Untitled Task",
                    AssignedTo = reader["AssignedToName"]?.ToString() ?? "Unassigned",
                    TaskDate = Convert.ToDateTime(reader["TaskDate"]),
                    Status = reader["Status"]?.ToString() ?? "Pending",
                    Priority = reader["Priority"]?.ToString() ?? "Medium",
                    RelatedTo = reader["RelatedTo"]?.ToString() ?? string.Empty,
                    CreatedBy = reader["CreatedBy"]?.ToString() ?? "System"
                };
                allItems.Add(item);
            }
            reader.Close();
            foreach (var item in allItems)
            {
                var chain = TaskDelegationSchema.GetChain(conn, item.Id, item.CreatedBy, item.AssignedTo);
                var names = new List<string>();
                foreach (var step in chain) { if (names.Count == 0 && !string.IsNullOrWhiteSpace(step.FromName)) names.Add(step.FromName); if (!string.IsNullOrWhiteSpace(step.ToName) && (names.Count == 0 || names[^1] != step.ToName)) names.Add(step.ToName); }
                item.DelegationChain = string.Join(" → ", names);
                if (item.Status.Equals("In Progress", StringComparison.OrdinalIgnoreCase)) model.InProgress.Add(item);
                else if (item.Status.Equals("Completed", StringComparison.OrdinalIgnoreCase) || item.Status.Equals("Cancelled", StringComparison.OrdinalIgnoreCase)) model.Done.Add(item);
                else model.Todo.Add(item);
            }
            return View(model);
        }

        [HttpPost]
        public IActionResult UpdateStatus(int id, string status)
        {
            var allowed = new[] { "Pending", "In Progress", "Completed" };
            if (!allowed.Contains(status)) return Json(new { success = false, message = "Invalid status." });

            var userIdText = HttpContext.Session.GetString("UserId");
            var loginType = HttpContext.Session.GetString("LoginType") ?? "User";
            var role = HttpContext.Session.GetString("UserRole") ?? "User";
            var isFullAccess = loginType == "Company" || role == "Admin";
            int? userId = int.TryParse(userIdText, out var parsedUserId) ? parsedUserId : null;
            if (!isFullAccess && !userId.HasValue) return Json(new { success = false, message = "Please log in again." });

            using var conn = new SqlConnection(GetConnectionString());
            conn.Open();
            if (!isFullAccess && !HasTaskboardAccess(conn, userId!.Value))
                return Json(new { success = false, message = "You do not have access to Taskboard." });
            var query = @"UPDATE Tasks SET Status = @Status, ModifiedDate = @Now
                          WHERE Id = @Id AND IsDeleted = 0";
            if (!isFullAccess) query += " AND AssignedTo = @UserId";
            using var cmd = new SqlCommand(query, conn);
            cmd.Parameters.AddWithValue("@Id", id);
            cmd.Parameters.AddWithValue("@Status", status);
            cmd.Parameters.AddWithValue("@Now", DateTime.Now);
            if (!isFullAccess) cmd.Parameters.AddWithValue("@UserId", userId!.Value);
            var updated = cmd.ExecuteNonQuery();
            return Json(new { success = updated > 0, message = updated > 0 ? "Task status updated." : "Task not found or not assigned to you." });
        }
    }
}
