using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using System.Data;
using Erp_Aits.Models;
using Erp_Aits.Services;

namespace Erp_Aits.Controllers
{
    public class OpportunityTasksController : Controller
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<OpportunityTasksController> _logger;
        private readonly IWebHostEnvironment _webHostEnvironment;

        public OpportunityTasksController(IConfiguration configuration, ILogger<OpportunityTasksController> logger, IWebHostEnvironment webHostEnvironment)
        {
            _configuration = configuration;
            _logger = logger;
            _webHostEnvironment = webHostEnvironment;
        }

        private string GetConnectionString()
        {
            return _configuration.GetConnectionString("DefaultConnection");
        }

        private string GetCurrentUser()
        {
            return HttpContext.Session.GetString("UserName") ?? HttpContext.Session.GetString("CompanyName") ?? "System";
        }

        private int? GetCompanyId()
        {
            var companyId = HttpContext.Session.GetString("CompanyId");
            if (!string.IsNullOrEmpty(companyId))
            {
                return Convert.ToInt32(companyId);
            }
            return null;
        }

        // ============================================================
        // INDEX - Show all opportunities or tasks for a specific opportunity
        // ============================================================
        public IActionResult Index(int? opportunityId)
        {
            // Get all opportunities with task count
            var opportunities = GetOpportunitiesWithTaskCount();
            ViewBag.Opportunities = opportunities;

            // Add UserList for dropdowns
            ViewBag.UserList = GetUsers();

            if (opportunityId.HasValue && opportunityId.Value > 0)
            {
                ViewBag.OpportunityId = opportunityId.Value;

                using (SqlConnection conn = new SqlConnection(GetConnectionString()))
                {
                    string query = "SELECT Company FROM Opportunities o WHERE Id = @Id AND IsDeleted = 0 AND " + RecordScope.CanAccess("fn_UserCanAccessOpportunity", "o.Id");
                    using (SqlCommand cmd = new SqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@Id", opportunityId.Value);
                        RecordScope.From(HttpContext).AddParameters(cmd);
                        conn.Open();
                        var name = cmd.ExecuteScalar();
                        ViewBag.OpportunityName = name?.ToString() ?? "Opportunity";
                    }
                }
            }
            else
            {
                ViewBag.OpportunityId = 0;
                ViewBag.OpportunityName = "Select an Opportunity";
            }

            return View();
        }

        // ============================================================
        // GET OPPORTUNITY TASKS - AJAX
        // ============================================================
        [HttpGet]
        public IActionResult GetOpportunityTasks(int opportunityId, string status = null, string priority = null, string search = null, string sortDirection = "desc")
        {
            try
            {
                var tasks = new List<object>();
                var currentUserId = int.TryParse(HttpContext.Session.GetString("UserId"), out var parsedUserId) ? parsedUserId : (int?)null;
                var isAdmin = (HttpContext.Session.GetString("LoginType") ?? "") == "Company" ||
                              (HttpContext.Session.GetString("UserRole") ?? "") == "Admin";

                using (SqlConnection conn = new SqlConnection(GetConnectionString()))
                {
                    TaskDelegationSchema.Ensure(conn);
                    string query = @"
                        SELECT t.*, u.Name as AssignedToName, latest.FromUserId AS LatestAssignedByUserId
                        FROM Tasks t
                        LEFT JOIN Users u ON t.AssignedTo = u.Id
                        OUTER APPLY (SELECT TOP 1 d.FromUserId FROM TaskDelegations d
                            WHERE d.TaskId=t.Id ORDER BY d.SequenceNumber DESC,d.Id DESC) latest
                        WHERE t.IsDeleted = 0 AND t.OpportunityId = @OpportunityId";

                    if (!isAdmin)
                    {
                        if (!currentUserId.HasValue)
                            return StatusCode(StatusCodes.Status401Unauthorized, new { success = false, message = "Your session has expired." });
                        query += @" AND (t.AssignedTo=@CurrentUserId OR EXISTS (
                            SELECT 1 FROM TaskDelegations member
                            WHERE member.TaskId=t.Id AND (member.FromUserId=@CurrentUserId OR member.ToUserId=@CurrentUserId)
                        ))";
                    }

                    if (!string.IsNullOrEmpty(status))
                    {
                        query += " AND t.Status = @Status";
                    }
                    if (!string.IsNullOrEmpty(priority))
                    {
                        query += " AND t.Priority = @Priority";
                    }
                    if (!string.IsNullOrEmpty(search))
                    {
                        query += " AND t.Summary LIKE @Search";
                    }

                    query += string.Equals(sortDirection, "asc", StringComparison.OrdinalIgnoreCase)
                        ? " ORDER BY COALESCE(t.CreatedDate, t.TaskDate) ASC, t.Id ASC"
                        : " ORDER BY COALESCE(t.CreatedDate, t.TaskDate) DESC, t.Id DESC";

                    using (SqlCommand cmd = new SqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@OpportunityId", opportunityId);
                        if (!isAdmin) cmd.Parameters.AddWithValue("@CurrentUserId", currentUserId!.Value);
                        if (!string.IsNullOrEmpty(status))
                        {
                            cmd.Parameters.AddWithValue("@Status", status);
                        }
                        if (!string.IsNullOrEmpty(priority))
                        {
                            cmd.Parameters.AddWithValue("@Priority", priority);
                        }
                        if (!string.IsNullOrEmpty(search))
                        {
                            cmd.Parameters.AddWithValue("@Search", $"%{search}%");
                        }

                        using (SqlDataReader reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                tasks.Add(new
                                {
                                    Id = Convert.ToInt32(reader["Id"]),
                                    AssignedTo = reader["AssignedToName"]?.ToString() ?? "Unassigned",
                                    TaskDate = Convert.ToDateTime(reader["TaskDate"]).ToString("dd MMM yyyy HH:mm"),
                                    Summary = reader["Summary"]?.ToString(),
                                    Status = reader["Status"]?.ToString(),
                                    Priority = reader["Priority"]?.ToString(),
                                    AttachmentPath = reader["AttachmentPath"]?.ToString(),
                                    CanCorrectAssignment = string.Equals(reader["Status"]?.ToString(), "Pending", StringComparison.OrdinalIgnoreCase) &&
                                        (isAdmin || (currentUserId.HasValue && reader["LatestAssignedByUserId"] != DBNull.Value &&
                                            Convert.ToInt32(reader["LatestAssignedByUserId"]) == currentUserId.Value))
                                });
                            }
                        }
                    }
                }

                return Json(tasks);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting opportunity tasks");
                return Json(new List<object>());
            }
        }

        // ============================================================
        // GET TASK BY ID - API
        // ============================================================
        [HttpGet]
        public IActionResult GetTask(int id)
        {
            try
            {
                var task = GetTaskById(id);
                if (task == null)
                {
                    return Json(new { success = false, message = "Task not found." });
                }

                return Json(new
                {
                    success = true,
                    task = new
                    {
                        task.Id,
                        task.LeadId,
                        task.OpportunityId,
                        task.AssignedTo,
                        TaskDate = task.TaskDate.ToString("yyyy-MM-ddTHH:mm"),
                        task.Summary,
                        task.Status,
                        task.Priority,
                        task.AttachmentPath
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error getting task ID: {id}");
                return Json(new { success = false, message = "Error loading task." });
            }
        }

        // ============================================================
        // CREATE TASK - API
        // ============================================================
        [HttpPost]
        public IActionResult Create([FromForm] UserTask task, IFormFile? attachmentFile)
        {
            try
            {
                if (string.IsNullOrEmpty(task.Summary))
                {
                    return Json(new { success = false, message = "Summary is required." });
                }

                using (SqlConnection conn = new SqlConnection(GetConnectionString()))
                {
                    TaskDelegationSchema.Ensure(conn);
                    var scope = RecordScope.From(HttpContext);
                    if (!task.OpportunityId.HasValue || !scope.CanAccessRecord(conn, "fn_UserCanAccessOpportunity", task.OpportunityId.Value))
                        return StatusCode(StatusCodes.Status403Forbidden, new { success = false, message = "You cannot create a task for this opportunity." });
                    string query = @"
                        INSERT INTO Tasks (
                            LeadId, OpportunityId, AssignedTo, TaskDate, Summary, 
                            Status, Priority, AttachmentPath,
                            CreatedBy, CreatedDate, CompanyId
                        ) VALUES (
                            @LeadId, @OpportunityId, @AssignedTo, @TaskDate, @Summary,
                            @Status, @Priority, @AttachmentPath,
                            @CreatedBy, @CreatedDate, @CompanyId
                        );
                        SELECT SCOPE_IDENTITY();";

                    using (SqlCommand cmd = new SqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@LeadId", task.LeadId ?? (object)DBNull.Value);
                        cmd.Parameters.AddWithValue("@OpportunityId", task.OpportunityId ?? (object)DBNull.Value);
                        cmd.Parameters.AddWithValue("@AssignedTo", task.AssignedTo ?? (object)DBNull.Value);
                        cmd.Parameters.AddWithValue("@TaskDate", task.TaskDate);
                        cmd.Parameters.AddWithValue("@Summary", task.Summary);
                        cmd.Parameters.AddWithValue("@Status", task.Status ?? "Pending");
                        cmd.Parameters.AddWithValue("@Priority", task.Priority ?? "Medium");
                        task.AttachmentPath = SaveTaskAttachment(attachmentFile) ?? task.AttachmentPath;
                        cmd.Parameters.AddWithValue("@AttachmentPath", task.AttachmentPath ?? (object)DBNull.Value);
                        cmd.Parameters.AddWithValue("@CreatedBy", GetCurrentUser());
                        cmd.Parameters.AddWithValue("@CreatedDate", DateTime.Now);
                        cmd.Parameters.AddWithValue("@CompanyId", GetCompanyId() ?? (object)DBNull.Value);

                        var newId = Convert.ToInt32(cmd.ExecuteScalar());

                        if (task.AssignedTo.HasValue)
                        {
                            int? creatorId = int.TryParse(HttpContext.Session.GetString("UserId"), out var parsedId) ? parsedId : null;
                            TaskDelegationSchema.AddInitial(conn, newId, creatorId, GetCurrentUser(), task.AssignedTo.Value);
                        }

                        return Json(new { success = true, message = "Task created successfully!", id = newId });
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error creating task");
                return Json(new { success = false, message = "Error creating task: " + ex.Message });
            }
        }

        // ============================================================
        // UPDATE TASK - API
        // ============================================================
        [HttpPut]
        public IActionResult Update([FromForm] UserTask task, IFormFile? attachmentFile)
        {
            try
            {
                if (task.Id <= 0)
                {
                    return Json(new { success = false, message = "Invalid task ID." });
                }

                if (string.IsNullOrEmpty(task.Summary))
                {
                    return Json(new { success = false, message = "Summary is required." });
                }

                using (SqlConnection conn = new SqlConnection(GetConnectionString()))
                {
                    conn.Open();
                    using (var assignmentCheck = new SqlCommand("SELECT AssignedTo FROM Tasks WHERE Id=@Id AND IsDeleted=0", conn))
                    {
                        assignmentCheck.Parameters.AddWithValue("@Id", task.Id);
                        var currentValue = assignmentCheck.ExecuteScalar();
                        var currentAssignee = currentValue == null || currentValue == DBNull.Value ? (int?)null : Convert.ToInt32(currentValue);
                        if (currentAssignee != task.AssignedTo)
                            return Json(new { success = false, message = "Confirm the assignment correction before updating this task." });
                    }

                    string query = @"
                        UPDATE Tasks SET
                            AssignedTo = @AssignedTo,
                            TaskDate = @TaskDate,
                            Summary = @Summary,
                            Status = @Status,
                            Priority = @Priority,
                            AttachmentPath = @AttachmentPath,
                            ModifiedBy = @ModifiedBy,
                            ModifiedDate = @ModifiedDate
                        WHERE Id = @Id AND IsDeleted = 0 AND " + RecordScope.CanAccess("fn_UserCanAccessTask", "Id");

                    using (SqlCommand cmd = new SqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@Id", task.Id);
                        cmd.Parameters.AddWithValue("@AssignedTo", task.AssignedTo ?? (object)DBNull.Value);
                        cmd.Parameters.AddWithValue("@TaskDate", task.TaskDate);
                        cmd.Parameters.AddWithValue("@Summary", task.Summary);
                        cmd.Parameters.AddWithValue("@Status", task.Status ?? "Pending");
                        cmd.Parameters.AddWithValue("@Priority", task.Priority ?? "Medium");
                        task.AttachmentPath = SaveTaskAttachment(attachmentFile) ?? task.AttachmentPath;
                        cmd.Parameters.AddWithValue("@AttachmentPath", task.AttachmentPath ?? (object)DBNull.Value);
                        cmd.Parameters.AddWithValue("@ModifiedBy", GetCurrentUser());
                        cmd.Parameters.AddWithValue("@ModifiedDate", DateTime.Now);
                        RecordScope.From(HttpContext).AddParameters(cmd);

                        var rowsAffected = cmd.ExecuteNonQuery();

                        if (rowsAffected > 0)
                        {
                            return Json(new { success = true, message = "Task updated successfully!" });
                        }
                        else
                        {
                            return Json(new { success = false, message = "Task not found or no changes made." });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error updating task ID: {task.Id}");
                return Json(new { success = false, message = "Error updating task: " + ex.Message });
            }
        }

        private string? SaveTaskAttachment(IFormFile? file)
        {
            if (file == null || file.Length == 0) return null;
            if (file.Length > 5 * 1024 * 1024) throw new InvalidOperationException("Attachment cannot exceed 5 MB.");
            var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (!new[] { ".pdf", ".doc", ".docx", ".jpg", ".jpeg", ".png" }.Contains(extension))
                throw new InvalidOperationException("Unsupported attachment type.");
            var folder = Path.Combine(_webHostEnvironment.WebRootPath, "uploads", "tasks");
            Directory.CreateDirectory(folder);
            var fileName = $"{Guid.NewGuid():N}{extension}";
            using var stream = System.IO.File.Create(Path.Combine(folder, fileName));
            file.CopyTo(stream);
            return "/uploads/tasks/" + fileName;
        }

        // ============================================================
        // DELETE TASK - API
        // ============================================================
        [HttpDelete]
        public IActionResult Delete(int id)
        {
            try
            {
                using (SqlConnection conn = new SqlConnection(GetConnectionString()))
                {
                    string query = @"
                        UPDATE Tasks SET 
                            IsDeleted = 1,
                            ModifiedBy = @ModifiedBy,
                            ModifiedDate = @ModifiedDate
                        WHERE Id = @Id AND " + RecordScope.CanAccess("fn_UserCanAccessTask", "Id");

                    using (SqlCommand cmd = new SqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@Id", id);
                        cmd.Parameters.AddWithValue("@ModifiedBy", GetCurrentUser());
                        cmd.Parameters.AddWithValue("@ModifiedDate", DateTime.Now);
                        RecordScope.From(HttpContext).AddParameters(cmd);

                        var rowsAffected = cmd.ExecuteNonQuery();

                        if (rowsAffected > 0)
                        {
                            return Json(new { success = true, message = "Task deleted successfully!" });
                        }
                        else
                        {
                            return Json(new { success = false, message = "Task not found." });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error deleting task ID: {id}");
                return Json(new { success = false, message = "Error deleting task: " + ex.Message });
            }
        }

        // ============================================================
        // UPDATE TASK STATUS - API
        // ============================================================
        [HttpPost]
        public IActionResult UpdateStatus(int id, string status)
        {
            try
            {
                using (SqlConnection conn = new SqlConnection(GetConnectionString()))
                {
                    string query = @"
                        UPDATE Tasks SET 
                            Status = @Status,
                            ModifiedBy = @ModifiedBy,
                            ModifiedDate = @ModifiedDate
                        WHERE Id = @Id AND IsDeleted = 0 AND " + RecordScope.CanAccess("fn_UserCanAccessTask", "Id");

                    using (SqlCommand cmd = new SqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@Id", id);
                        cmd.Parameters.AddWithValue("@Status", status);
                        cmd.Parameters.AddWithValue("@ModifiedBy", GetCurrentUser());
                        cmd.Parameters.AddWithValue("@ModifiedDate", DateTime.Now);
                        RecordScope.From(HttpContext).AddParameters(cmd);

                        conn.Open();
                        var rowsAffected = cmd.ExecuteNonQuery();

                        if (rowsAffected > 0)
                        {
                            return Json(new { success = true, message = "Status updated successfully!" });
                        }
                        else
                        {
                            return Json(new { success = false, message = "Task not found." });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error updating task status for ID: {id}");
                return Json(new { success = false, message = "Error updating status: " + ex.Message });
            }
        }

        // ============================================================
        // GET USERS - Helper
        // ============================================================
        private List<User> GetUsers()
        {
            var users = new List<User>();

            using (SqlConnection conn = new SqlConnection(GetConnectionString()))
            {
                string query = "SELECT Id, Name, Email FROM Users WHERE IsActive = 1 AND IsDeleted = 0 ORDER BY Name";
                using (SqlCommand cmd = new SqlCommand(query, conn))
                {
                    conn.Open();
                    using (SqlDataReader reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            users.Add(new User
                            {
                                Id = Convert.ToInt32(reader["Id"]),
                                Name = reader["Name"]?.ToString() ?? string.Empty,
                                Email = reader["Email"]?.ToString() ?? string.Empty
                            });
                        }
                    }
                }
            }

            return users;
        }

        // ============================================================
        // GET TASK BY ID - Helper
        // ============================================================
        private UserTask? GetTaskById(int id)
        {
            using (SqlConnection conn = new SqlConnection(GetConnectionString()))
            {
                conn.Open();
                TaskDelegationSchema.Ensure(conn);
                var currentUserId = int.TryParse(HttpContext.Session.GetString("UserId"), out var parsedUserId) ? parsedUserId : -1;
                var isAdmin = (HttpContext.Session.GetString("LoginType") ?? "") == "Company" ||
                              (HttpContext.Session.GetString("UserRole") ?? "") == "Admin";
                string query = @"SELECT * FROM Tasks t WHERE t.Id=@Id AND t.IsDeleted=0
                    AND (@IsAdmin=1 OR t.AssignedTo=@CurrentUserId OR EXISTS (
                        SELECT 1 FROM TaskDelegations d WHERE d.TaskId=t.Id
                        AND (d.FromUserId=@CurrentUserId OR d.ToUserId=@CurrentUserId)))";
                using (SqlCommand cmd = new SqlCommand(query, conn))
                {
                    cmd.Parameters.AddWithValue("@Id", id);
                    cmd.Parameters.AddWithValue("@IsAdmin", isAdmin);
                    cmd.Parameters.AddWithValue("@CurrentUserId", currentUserId);

                    using (SqlDataReader reader = cmd.ExecuteReader())
                    {
                        if (reader.Read())
                        {
                            return new UserTask
                            {
                                Id = Convert.ToInt32(reader["Id"]),
                                LeadId = reader["LeadId"] != DBNull.Value ? Convert.ToInt32(reader["LeadId"]) : (int?)null,
                                OpportunityId = reader["OpportunityId"] != DBNull.Value ? Convert.ToInt32(reader["OpportunityId"]) : (int?)null,
                                AssignedTo = reader["AssignedTo"] != DBNull.Value ? Convert.ToInt32(reader["AssignedTo"]) : (int?)null,
                                TaskDate = Convert.ToDateTime(reader["TaskDate"]),
                                Summary = reader["Summary"]?.ToString() ?? string.Empty,
                                Status = reader["Status"]?.ToString() ?? "Pending",
                                Priority = reader["Priority"]?.ToString(),
                                AttachmentPath = reader["AttachmentPath"]?.ToString(),
                                CreatedDate = Convert.ToDateTime(reader["CreatedDate"]),
                                CreatedBy = reader["CreatedBy"]?.ToString(),
                                ModifiedDate = reader["ModifiedDate"] != DBNull.Value ? Convert.ToDateTime(reader["ModifiedDate"]) : null,
                                ModifiedBy = reader["ModifiedBy"]?.ToString(),
                                IsDeleted = Convert.ToBoolean(reader["IsDeleted"])
                            };
                        }
                    }
                }
            }
            return null;
        }

        // ============================================================
        // GET OPPORTUNITIES WITH TASK COUNT - Helper
        // ============================================================
        private List<dynamic> GetOpportunitiesWithTaskCount()
        {
            var opportunities = new List<dynamic>();

            using (SqlConnection conn = new SqlConnection(GetConnectionString()))
            {
                conn.Open();
                TaskDelegationSchema.Ensure(conn);
                var currentUserId = int.TryParse(HttpContext.Session.GetString("UserId"), out var parsedUserId) ? parsedUserId : -1;
                var isAdmin = (HttpContext.Session.GetString("LoginType") ?? "") == "Company" ||
                              (HttpContext.Session.GetString("UserRole") ?? "") == "Admin";
                string query = @"
                    SELECT 
                        o.Id, 
                        o.Company,
                        o.OpportunityFrom,
                        o.SalesStage AS Stage,
                        (SELECT COUNT(*) FROM Tasks t WHERE t.OpportunityId = o.Id AND t.IsDeleted = 0
                          AND (@IsAdmin=1 OR t.AssignedTo=@CurrentUserId OR EXISTS (
                              SELECT 1 FROM TaskDelegations d WHERE d.TaskId=t.Id
                              AND (d.FromUserId=@CurrentUserId OR d.ToUserId=@CurrentUserId)
                          ))) AS TaskCount
                    FROM Opportunities o
                    WHERE o.IsDeleted = 0 AND (@IsAdmin=1 OR EXISTS (
                        SELECT 1 FROM Tasks visibleTask WHERE visibleTask.OpportunityId=o.Id AND visibleTask.IsDeleted=0
                        AND (visibleTask.AssignedTo=@CurrentUserId OR EXISTS (
                            SELECT 1 FROM TaskDelegations visibleMember WHERE visibleMember.TaskId=visibleTask.Id
                            AND (visibleMember.FromUserId=@CurrentUserId OR visibleMember.ToUserId=@CurrentUserId)))))
                    ORDER BY o.Id DESC";

                using (SqlCommand cmd = new SqlCommand(query, conn))
                {
                    cmd.Parameters.AddWithValue("@IsAdmin", isAdmin);
                    cmd.Parameters.AddWithValue("@CurrentUserId", currentUserId);
                    using (SqlDataReader reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            opportunities.Add(new
                            {
                                Value = reader["Id"].ToString(),
                                Text = reader["Company"]?.ToString() ?? "Opportunity",
                                OpportunityFrom = reader["OpportunityFrom"]?.ToString() ?? "",
                                Stage = reader["Stage"]?.ToString() ?? "",
                                TaskCount = Convert.ToInt32(reader["TaskCount"])
                            });
                        }
                    }
                }
            }

            return opportunities;
        }
    }
}
