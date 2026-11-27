using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace Erp_Aits.Controllers
{
    public class NotificationsController : Controller
    {
        private readonly IConfiguration _configuration;
        public NotificationsController(IConfiguration configuration) => _configuration = configuration;

        [HttpGet]
        public IActionResult GetMine()
        {
            var userIdText = HttpContext.Session.GetString("UserId");
            if (!int.TryParse(userIdText, out var userId)) return Json(Array.Empty<object>());

            var notifications = new List<object>();
            using var conn = new SqlConnection(_configuration.GetConnectionString("DefaultConnection"));
            const string query = @"
                SELECT TOP 30 ItemType, Id, Title, DateValue, Status FROM (
                    SELECT 'Task' AS ItemType, t.Id, t.Summary AS Title, t.TaskDate AS DateValue, t.Status
                    FROM Tasks t
                    WHERE t.IsDeleted = 0 AND t.AssignedTo = @UserId
                      AND ISNULL(t.Status, 'Pending') NOT IN ('Completed', 'Cancelled')
                    UNION ALL
                    SELECT 'Event' AS ItemType, e.Id, e.Summary AS Title, e.EventDate AS DateValue, e.Status
                    FROM Events e
                    WHERE e.IsDeleted = 0 AND e.AssignedTo = @UserId
                      AND ISNULL(e.Status, 'Scheduled') NOT IN ('Completed', 'Cancelled')
                ) personal
                ORDER BY DateValue DESC";
            using var cmd = new SqlCommand(query, conn);
            cmd.Parameters.AddWithValue("@UserId", userId);
            conn.Open();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var type = reader["ItemType"]?.ToString() ?? "Task";
                var id = Convert.ToInt32(reader["Id"]);
                notifications.Add(new
                {
                    type,
                    id,
                    title = reader["Title"]?.ToString() ?? type,
                    date = Convert.ToDateTime(reader["DateValue"]).ToString("dd MMM yyyy, hh:mm tt"),
                    status = reader["Status"]?.ToString() ?? string.Empty,
                    url = Url.Action("Details", type == "Task" ? "Tasks" : "Events", new { id })
                });
            }
            return Json(notifications);
        }
    }
}
