using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using System.Data;
using Erp_Aits.Models;
using Erp_Aits.Services;

namespace Erp_Aits.Controllers
{
    public class TasksController : Controller
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<TasksController> _logger;
        private readonly IWebHostEnvironment _webHostEnvironment;

        public TasksController(IConfiguration configuration, ILogger<TasksController> logger, IWebHostEnvironment webHostEnvironment)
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

        private int? GetCurrentUserId() => int.TryParse(HttpContext.Session.GetString("UserId"), out var id) ? id : null;

        // GET: Tasks/CreateTaskModal
        public IActionResult CreateTaskModal(int leadId = 0, int opportunityId = 0)
        {
            var users = GetUsers();

            var viewModel = new UserTaskViewModel
            {
                UserTask = new UserTask
                {
                    LeadId = leadId > 0 ? leadId : (int?)null,
                    OpportunityId = opportunityId > 0 ? opportunityId : (int?)null,
                    TaskDate = DateTime.Now,
                    Status = "Pending",
                    Priority = "Medium"
                },
                UserList = users,
                StatusList = new List<string> { "Pending", "In Progress", "Completed", "Cancelled" },
                PriorityList = new List<string> { "Low", "Medium", "High", "Urgent" }
            };

            return PartialView("_CreateTaskModal", viewModel);
        }

        // POST: Tasks/Create - FIXED with file upload
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Create(UserTaskViewModel viewModel)
        {
            try
            {
                if (ModelState.IsValid)
                {
                    string attachmentPath = null;

                    // Handle file upload
                    if (viewModel.AttachmentFile != null && viewModel.AttachmentFile.Length > 0)
                    {
                        // Create uploads folder if it doesn't exist
                        string uploadsFolder = Path.Combine(_webHostEnvironment.WebRootPath, "uploads", "tasks");
                        if (!Directory.Exists(uploadsFolder))
                        {
                            Directory.CreateDirectory(uploadsFolder);
                        }

                        // Generate unique filename
                        string uniqueFileName = Guid.NewGuid().ToString() + "_" + viewModel.AttachmentFile.FileName;
                        string filePath = Path.Combine(uploadsFolder, uniqueFileName);

                        // Save file
                        using (var fileStream = new FileStream(filePath, FileMode.Create))
                        {
                            viewModel.AttachmentFile.CopyTo(fileStream);
                        }

                        // Save relative path to database
                        attachmentPath = "/uploads/tasks/" + uniqueFileName;
                    }

                    using (SqlConnection conn = new SqlConnection(GetConnectionString()))
                    {
                        conn.Open();
                        var scope = RecordScope.From(HttpContext);
                        if (viewModel.UserTask.LeadId.HasValue && !scope.CanAccessRecord(conn, "fn_UserCanAccessLead", viewModel.UserTask.LeadId.Value))
                            return StatusCode(StatusCodes.Status403Forbidden, new { success = false, message = "You cannot create a task for this lead." });
                        if (viewModel.UserTask.OpportunityId.HasValue && !scope.CanAccessRecord(conn, "fn_UserCanAccessOpportunity", viewModel.UserTask.OpportunityId.Value))
                            return StatusCode(StatusCodes.Status403Forbidden, new { success = false, message = "You cannot create a task for this opportunity." });
                        string query = @"INSERT INTO Tasks (
                            LeadId, OpportunityId, AssignedTo, TaskDate, Summary, 
                            AttachmentPath, Status, Priority, CreatedBy, CompanyId
                        ) VALUES (
                            @LeadId, @OpportunityId, @AssignedTo, @TaskDate, @Summary,
                            @AttachmentPath, @Status, @Priority, @CreatedBy, @CompanyId
                        );
                        SELECT SCOPE_IDENTITY();";

                        using (SqlCommand cmd = new SqlCommand(query, conn))
                        {
                            var task = viewModel.UserTask;

                            cmd.Parameters.AddWithValue("@LeadId", (object?)task.LeadId ?? DBNull.Value);
                            cmd.Parameters.AddWithValue("@OpportunityId", (object?)task.OpportunityId ?? DBNull.Value);
                            cmd.Parameters.AddWithValue("@AssignedTo", (object?)task.AssignedTo ?? DBNull.Value);
                            cmd.Parameters.AddWithValue("@TaskDate", task.TaskDate);
                            cmd.Parameters.AddWithValue("@Summary", task.Summary);
                            cmd.Parameters.AddWithValue("@AttachmentPath", (object?)attachmentPath ?? DBNull.Value);
                            cmd.Parameters.AddWithValue("@Status", task.Status);
                            cmd.Parameters.AddWithValue("@Priority", (object?)task.Priority ?? DBNull.Value);
                            cmd.Parameters.AddWithValue("@CreatedBy", GetCurrentUser());
                            cmd.Parameters.AddWithValue("@CompanyId", (object?)scope.CompanyId ?? DBNull.Value);

                            int newId = Convert.ToInt32(cmd.ExecuteScalar());

                            if (newId > 0)
                            {
                                if (task.AssignedTo.HasValue)
                                    TaskDelegationSchema.AddInitial(conn, newId, GetCurrentUserId(), GetCurrentUser(), task.AssignedTo.Value);
                                return Json(new { success = true, message = "Task created successfully!" });
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error creating task");
                return Json(new { success = false, message = "Error creating task: " + ex.Message });
            }

            return Json(new { success = false, message = "Failed to create task." });
        }

        // GET: Tasks/GetTasks
        [HttpGet]
        public IActionResult Details(int id)
        {
            using var conn = new SqlConnection(GetConnectionString());
            conn.Open();
            TaskDelegationSchema.Ensure(conn);
            string query = @"
                SELECT t.*, u.Name AS AssignedToName,
                       LTRIM(RTRIM(CONCAT(l.FirstName, ' ', l.LastName))) AS LeadName,
                       o.Company AS OpportunityName
                FROM Tasks t
                LEFT JOIN Users u ON t.AssignedTo = u.Id
                LEFT JOIN Leads l ON t.LeadId = l.Id
                LEFT JOIN Opportunities o ON t.OpportunityId = o.Id
                WHERE t.Id = @Id AND t.IsDeleted = 0 AND " + RecordScope.CanAccess("fn_UserCanAccessTask", "t.Id");
            using var cmd = new SqlCommand(query, conn);
            cmd.Parameters.AddWithValue("@Id", id);
            RecordScope.From(HttpContext).AddParameters(cmd);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return NotFound();

            var task = new UserTask
            {
                Id = Convert.ToInt32(reader["Id"]),
                LeadId = reader["LeadId"] == DBNull.Value ? null : Convert.ToInt32(reader["LeadId"]),
                OpportunityId = reader["OpportunityId"] == DBNull.Value ? null : Convert.ToInt32(reader["OpportunityId"]),
                AssignedTo = reader["AssignedTo"] == DBNull.Value ? null : Convert.ToInt32(reader["AssignedTo"]),
                AssignedToName = reader["AssignedToName"]?.ToString() ?? "Unassigned",
                LeadName = reader["LeadName"]?.ToString(),
                OpportunityName = reader["OpportunityName"]?.ToString(),
                TaskDate = Convert.ToDateTime(reader["TaskDate"]),
                Summary = reader["Summary"]?.ToString() ?? string.Empty,
                Status = reader["Status"]?.ToString() ?? "Pending",
                Priority = reader["Priority"]?.ToString(),
                AttachmentPath = reader["AttachmentPath"]?.ToString(),
                CreatedDate = reader["CreatedDate"] == DBNull.Value ? DateTime.MinValue : Convert.ToDateTime(reader["CreatedDate"]),
                CreatedBy = reader["CreatedBy"]?.ToString(),
                ModifiedDate = reader["ModifiedDate"] == DBNull.Value ? null : Convert.ToDateTime(reader["ModifiedDate"]),
                ModifiedBy = reader["ModifiedBy"]?.ToString()
            };

            reader.Close();
            var chain = TaskDelegationSchema.GetChain(conn, task.Id, task.CreatedBy, task.AssignedToName);
            var currentUserId = GetCurrentUserId();
            var isAdmin = (HttpContext.Session.GetString("LoginType") ?? "") == "Company" ||
                          (HttpContext.Session.GetString("UserRole") ?? "") == "Admin";
            var isChainMember = currentUserId.HasValue &&
                (task.AssignedTo == currentUserId || chain.Any(step => step.FromUserId == currentUserId || step.ToUserId == currentUserId));
            if (!isAdmin && !isChainMember)
                return RedirectToAction("AccessDenied", "Account");
            var latestAssignedByUserId = chain.LastOrDefault()?.FromUserId;
            return View(new TaskDetailsViewModel {
                Task = task, DelegationChain = chain, UserList = GetUsers(),
                CanDelegate = task.Status != "Completed" && task.Status != "Cancelled" &&
                    (isAdmin || (currentUserId.HasValue && task.AssignedTo == currentUserId)),
                CanCorrectAssignment = string.Equals(task.Status, "Pending", StringComparison.OrdinalIgnoreCase) &&
                    (isAdmin || (currentUserId.HasValue && latestAssignedByUserId == currentUserId))
            });
        }

        [HttpGet]
        public IActionResult GetDelegationChain(int id)
        {
            using var conn = new SqlConnection(GetConnectionString()); conn.Open();
            TaskDelegationSchema.Ensure(conn);
            string? creator = null, assignee = null; int? assignedTo = null;
            var chainQuery = "SELECT t.CreatedBy,t.AssignedTo,COALESCE(u.Name,'Unassigned') Assignee FROM Tasks t LEFT JOIN Users u ON t.AssignedTo=u.Id WHERE t.Id=@Id AND t.IsDeleted=0 AND " + RecordScope.CanAccess("fn_UserCanAccessTask", "t.Id");
            using (var cmd = new SqlCommand(chainQuery, conn))
            { cmd.Parameters.AddWithValue("@Id", id); RecordScope.From(HttpContext).AddParameters(cmd); using var reader = cmd.ExecuteReader(); if (!reader.Read()) return NotFound(); creator=reader["CreatedBy"]?.ToString(); assignee=reader["Assignee"]?.ToString(); assignedTo=reader["AssignedTo"]==DBNull.Value?null:Convert.ToInt32(reader["AssignedTo"]); }
            var chain = TaskDelegationSchema.GetChain(conn, id, creator, assignee);
            var currentUserId = GetCurrentUserId();
            var isAdmin = (HttpContext.Session.GetString("LoginType") ?? "") == "Company" || (HttpContext.Session.GetString("UserRole") ?? "") == "Admin";
            var isChainMember = currentUserId.HasValue && (assignedTo == currentUserId || chain.Any(step => step.FromUserId == currentUserId || step.ToUserId == currentUserId));
            if (!isAdmin && !isChainMember)
                return StatusCode(StatusCodes.Status403Forbidden, new { success=false, message="You do not have permission to view this task because you are not in its delegation chain." });
            return Json(new { success=true, names=BuildChainNames(chain), steps=chain });
        }

        [HttpPost]
        public IActionResult Delegate([FromBody] DelegateTaskRequest request)
        {
            if (request.TaskId <= 0 || request.AssignedTo <= 0 || string.IsNullOrWhiteSpace(request.Remark))
                return Json(new { success=false, message="Assignee and delegation remark are required." });
            var currentUserId = GetCurrentUserId();
            var isAdmin = (HttpContext.Session.GetString("LoginType") ?? "") == "Company" || (HttpContext.Session.GetString("UserRole") ?? "") == "Admin";
            using var conn = new SqlConnection(GetConnectionString()); conn.Open(); TaskDelegationSchema.Ensure(conn);
            int? currentAssignee; string createdBy; string currentAssigneeName;
            using (var cmd = new SqlCommand("SELECT t.AssignedTo,t.CreatedBy,COALESCE(u.Name,'Unassigned') AssigneeName FROM Tasks t LEFT JOIN Users u ON t.AssignedTo=u.Id WHERE t.Id=@Id AND t.IsDeleted=0 AND t.Status NOT IN ('Completed','Cancelled')", conn))
            { cmd.Parameters.AddWithValue("@Id", request.TaskId); using var reader=cmd.ExecuteReader(); if(!reader.Read()) return Json(new {success=false,message="Active task not found."}); currentAssignee=reader["AssignedTo"]==DBNull.Value?null:Convert.ToInt32(reader["AssignedTo"]); createdBy=reader["CreatedBy"]?.ToString()??"System"; currentAssigneeName=reader["AssigneeName"]?.ToString()??"Unassigned"; }
            if (!isAdmin && (!currentUserId.HasValue || currentAssignee != currentUserId)) return Json(new {success=false,message="Only the current assignee can delegate this task."});
            if (currentAssignee == request.AssignedTo) return Json(new {success=false,message="Select a different user."});
            using (var cmd = new SqlCommand("SELECT COUNT(*) FROM Users WHERE Id=@Id AND IsActive=1 AND IsDeleted=0",conn)) { cmd.Parameters.AddWithValue("@Id",request.AssignedTo); if(Convert.ToInt32(cmd.ExecuteScalar())==0)return Json(new{success=false,message="Selected user is unavailable."}); }
            TaskDelegationSchema.AddInitial(conn, request.TaskId, currentUserId, createdBy, currentAssignee ?? request.AssignedTo);
            using (var cmd = new SqlCommand("SELECT COUNT(*) FROM TaskDelegations WHERE TaskId=@TaskId AND ToUserId=@UserId",conn)) { cmd.Parameters.AddWithValue("@TaskId",request.TaskId);cmd.Parameters.AddWithValue("@UserId",request.AssignedTo);if(Convert.ToInt32(cmd.ExecuteScalar())>0)return Json(new{success=false,message="This user is already in the delegation chain."}); }
            using var transaction=conn.BeginTransaction();
            try {
                using(var update=new SqlCommand("UPDATE Tasks SET AssignedTo=@To,Status='Pending',ModifiedBy=@By,ModifiedDate=GETDATE() WHERE Id=@Id",conn,transaction)){update.Parameters.AddWithValue("@To",request.AssignedTo);update.Parameters.AddWithValue("@By",GetCurrentUser());update.Parameters.AddWithValue("@Id",request.TaskId);update.ExecuteNonQuery();}
                using(var insert=new SqlCommand(@"INSERT INTO TaskDelegations(TaskId,FromUserId,FromName,ToUserId,Remark,SequenceNumber,ActionType)
                    VALUES(@TaskId,@FromUserId,@FromName,@ToUserId,@Remark,(SELECT ISNULL(MAX(SequenceNumber),0)+1 FROM TaskDelegations WHERE TaskId=@TaskId),'Delegated')",conn,transaction)){
                    insert.Parameters.AddWithValue("@TaskId",request.TaskId);insert.Parameters.AddWithValue("@FromUserId",currentUserId??currentAssignee??(object)DBNull.Value);insert.Parameters.AddWithValue("@FromName",GetCurrentUser()=="System"?currentAssigneeName:GetCurrentUser());insert.Parameters.AddWithValue("@ToUserId",request.AssignedTo);insert.Parameters.AddWithValue("@Remark",request.Remark.Trim());insert.ExecuteNonQuery();}
                transaction.Commit(); return Json(new{success=true,message="Task delegated successfully."});
            } catch(Exception ex) { transaction.Rollback(); _logger.LogError(ex,"Task delegation failed"); return Json(new{success=false,message="Unable to delegate task."}); }
        }

        [HttpPost]
        public IActionResult CorrectAssignment([FromBody] CorrectTaskAssignmentRequest request)
        {
            if (request.TaskId <= 0 || request.AssignedTo <= 0)
                return Json(new { success = false, message = "Select a valid replacement assignee." });

            var currentUserId = GetCurrentUserId();
            var currentUserName = GetCurrentUser();
            var isAdmin = (HttpContext.Session.GetString("LoginType") ?? "") == "Company" ||
                          (HttpContext.Session.GetString("UserRole") ?? "") == "Admin";

            using var conn = new SqlConnection(GetConnectionString());
            conn.Open();
            TaskDelegationSchema.Ensure(conn);

            int currentAssignee;
            string currentAssigneeName;
            string status;
            string createdBy;
            using (var command = new SqlCommand(@"SELECT t.AssignedTo, t.Status, t.CreatedBy,
                    COALESCE(u.Name, 'Unassigned') AS AssigneeName
                FROM Tasks t LEFT JOIN Users u ON t.AssignedTo = u.Id
                WHERE t.Id=@Id AND t.IsDeleted=0", conn))
            {
                command.Parameters.AddWithValue("@Id", request.TaskId);
                using var reader = command.ExecuteReader();
                if (!reader.Read() || reader["AssignedTo"] == DBNull.Value)
                    return Json(new { success = false, message = "Active assigned task not found." });
                currentAssignee = Convert.ToInt32(reader["AssignedTo"]);
                currentAssigneeName = reader["AssigneeName"]?.ToString() ?? "Unassigned";
                status = reader["Status"]?.ToString() ?? "Pending";
                createdBy = reader["CreatedBy"]?.ToString() ?? "System";
            }

            if (currentAssignee == request.AssignedTo)
                return Json(new { success = true, message = "The assignee is already correct." });
            if (!string.Equals(status, "Pending", StringComparison.OrdinalIgnoreCase))
                return Json(new { success = false, message = "Assignment can only be corrected while the task is Pending." });

            using (var userCommand = new SqlCommand("SELECT COUNT(*) FROM Users WHERE Id=@Id AND IsActive=1 AND IsDeleted=0", conn))
            {
                userCommand.Parameters.AddWithValue("@Id", request.AssignedTo);
                if (Convert.ToInt32(userCommand.ExecuteScalar()) == 0)
                    return Json(new { success = false, message = "Selected user is unavailable." });
            }

            int? creatorUserId = null;
            using (var creatorCommand = new SqlCommand("SELECT TOP 1 Id FROM Users WHERE Name=@Name AND IsActive=1 AND IsDeleted=0", conn))
            {
                creatorCommand.Parameters.AddWithValue("@Name", createdBy);
                var value = creatorCommand.ExecuteScalar();
                if (value != null && value != DBNull.Value) creatorUserId = Convert.ToInt32(value);
            }
            TaskDelegationSchema.AddInitial(conn, request.TaskId, creatorUserId, createdBy, currentAssignee);

            int latestStepId;
            int? assignedByUserId;
            using (var latestCommand = new SqlCommand(@"SELECT TOP 1 Id, FromUserId, ToUserId
                FROM TaskDelegations WHERE TaskId=@TaskId ORDER BY SequenceNumber DESC, Id DESC", conn))
            {
                latestCommand.Parameters.AddWithValue("@TaskId", request.TaskId);
                using var reader = latestCommand.ExecuteReader();
                if (!reader.Read() || Convert.ToInt32(reader["ToUserId"]) != currentAssignee)
                    return Json(new { success = false, message = "The delegation chain is not in a correctable state." });
                latestStepId = Convert.ToInt32(reader["Id"]);
                assignedByUserId = reader["FromUserId"] == DBNull.Value ? null : Convert.ToInt32(reader["FromUserId"]);
            }

            if (!isAdmin && (!currentUserId.HasValue || assignedByUserId != currentUserId))
                return Json(new { success = false, message = "Only the person who made the latest assignment or an Admin can correct it." });

            using (var chainCommand = new SqlCommand(@"SELECT COUNT(*) FROM TaskDelegations
                WHERE TaskId=@TaskId AND Id<>@LatestStepId
                  AND (ToUserId=@UserId OR (SequenceNumber=1 AND FromUserId=@UserId))", conn))
            {
                chainCommand.Parameters.AddWithValue("@TaskId", request.TaskId);
                chainCommand.Parameters.AddWithValue("@LatestStepId", latestStepId);
                chainCommand.Parameters.AddWithValue("@UserId", request.AssignedTo);
                if (Convert.ToInt32(chainCommand.ExecuteScalar()) > 0)
                    return Json(new { success = false, message = "This user is already present in the delegation chain." });
            }

            string newAssigneeName;
            using (var nameCommand = new SqlCommand("SELECT Name FROM Users WHERE Id=@Id", conn))
            {
                nameCommand.Parameters.AddWithValue("@Id", request.AssignedTo);
                newAssigneeName = nameCommand.ExecuteScalar()?.ToString() ?? "Selected user";
            }

            using var transaction = conn.BeginTransaction();
            try
            {
                var auditText = $"Assignment corrected from {currentAssigneeName} to {newAssigneeName} by {currentUserName}.";
                using (var taskCommand = new SqlCommand(@"UPDATE Tasks SET AssignedTo=@AssignedTo,
                    ModifiedBy=@ModifiedBy, ModifiedDate=GETDATE() WHERE Id=@TaskId", conn, transaction))
                {
                    taskCommand.Parameters.AddWithValue("@AssignedTo", request.AssignedTo);
                    taskCommand.Parameters.AddWithValue("@ModifiedBy", currentUserName);
                    taskCommand.Parameters.AddWithValue("@TaskId", request.TaskId);
                    taskCommand.ExecuteNonQuery();
                }
                using (var chainUpdate = new SqlCommand(@"UPDATE TaskDelegations SET ToUserId=@AssignedTo,
                    ActionType='Corrected', Remark=CONCAT(CASE WHEN NULLIF(Remark,'') IS NULL THEN '' ELSE Remark + CHAR(13) + CHAR(10) END,@Audit)
                    WHERE Id=@Id", conn, transaction))
                {
                    chainUpdate.Parameters.AddWithValue("@AssignedTo", request.AssignedTo);
                    chainUpdate.Parameters.AddWithValue("@Audit", auditText);
                    chainUpdate.Parameters.AddWithValue("@Id", latestStepId);
                    chainUpdate.ExecuteNonQuery();
                }
                using (var auditCommand = new SqlCommand(@"INSERT INTO TaskAssignmentCorrections
                    (TaskId,OldAssigneeId,NewAssigneeId,CorrectedByUserId,CorrectedByName,Reason)
                    VALUES(@TaskId,@OldAssigneeId,@NewAssigneeId,@CorrectedByUserId,@CorrectedByName,@Reason)", conn, transaction))
                {
                    auditCommand.Parameters.AddWithValue("@TaskId", request.TaskId);
                    auditCommand.Parameters.AddWithValue("@OldAssigneeId", currentAssignee);
                    auditCommand.Parameters.AddWithValue("@NewAssigneeId", request.AssignedTo);
                    auditCommand.Parameters.AddWithValue("@CorrectedByUserId", currentUserId ?? (object)DBNull.Value);
                    auditCommand.Parameters.AddWithValue("@CorrectedByName", currentUserName);
                    auditCommand.Parameters.AddWithValue("@Reason", string.IsNullOrWhiteSpace(request.Reason) ? "Mistaken assignment correction" : request.Reason.Trim());
                    auditCommand.ExecuteNonQuery();
                }
                transaction.Commit();
                return Json(new { success = true, message = $"Assignment corrected to {newAssigneeName}." });
            }
            catch (Exception ex)
            {
                transaction.Rollback();
                _logger.LogError(ex, "Task assignment correction failed for task {TaskId}", request.TaskId);
                return Json(new { success = false, message = "Unable to correct the assignment." });
            }
        }

        private static List<string> BuildChainNames(List<TaskDelegationStep> chain)
        {
            var names = new List<string>();
            foreach (var step in chain) { if (names.Count==0 && !string.IsNullOrWhiteSpace(step.FromName)) names.Add(step.FromName); if (!string.IsNullOrWhiteSpace(step.ToName) && (names.Count==0 || names[^1]!=step.ToName)) names.Add(step.ToName); }
            return names;
        }

        // GET: Tasks/GetTasks
        public IActionResult GetTasks(int leadId = 0, int opportunityId = 0)
        {
            try
            {
                var tasks = new List<object>();

                using (SqlConnection conn = new SqlConnection(GetConnectionString()))
                {
                    string query = @"
                        SELECT t.*, u.Name as AssignedToName 
                        FROM Tasks t
                        LEFT JOIN Users u ON t.AssignedTo = u.Id
                        WHERE t.IsDeleted = 0 AND " + RecordScope.CanAccess("fn_UserCanAccessTask", "t.Id");

                    if (leadId > 0)
                    {
                        query += " AND t.LeadId = @LeadId";
                    }
                    else if (opportunityId > 0)
                    {
                        query += " AND t.OpportunityId = @OpportunityId";
                    }

                    query += " ORDER BY t.TaskDate DESC";

                    using (SqlCommand cmd = new SqlCommand(query, conn))
                    {
                        if (leadId > 0)
                        {
                            cmd.Parameters.AddWithValue("@LeadId", leadId);
                        }
                        else if (opportunityId > 0)
                        {
                            cmd.Parameters.AddWithValue("@OpportunityId", opportunityId);
                        }

                        RecordScope.From(HttpContext).AddParameters(cmd);

                        conn.Open();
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
                                    AttachmentPath = reader["AttachmentPath"]?.ToString()
                                });
                            }
                        }
                    }
                }

                return Json(tasks);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting tasks");
                return Json(new List<object>());
            }
        }

        private List<User> GetUsers()
        {
            var users = new List<User>();

            using (SqlConnection conn = new SqlConnection(GetConnectionString()))
            {
                string query = "SELECT Id, Name FROM Users WHERE IsActive = 1 AND IsDeleted = 0 ORDER BY Name";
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
                                Name = reader["Name"]?.ToString() ?? string.Empty
                            });
                        }
                    }
                }
            }

            return users;
        }
    }
}
