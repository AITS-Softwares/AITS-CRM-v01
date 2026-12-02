using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using System.Data;
using Erp_Aits.Models;
using Erp_Aits.Services;

namespace Erp_Aits.Controllers
{
    public class EventsController : Controller
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<EventsController> _logger;
        private readonly IWebHostEnvironment _webHostEnvironment;

        public EventsController(IConfiguration configuration, ILogger<EventsController> logger, IWebHostEnvironment webHostEnvironment)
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

        // GET: Events/CreateEventModal
        public IActionResult CreateEventModal(int leadId = 0, int opportunityId = 0)
        {
            var users = GetUsers();

            var viewModel = new EventViewModel
            {
                Event = new Event
                {
                    LeadId = leadId > 0 ? leadId : (int?)null,
                    OpportunityId = opportunityId > 0 ? opportunityId : (int?)null,
                    EventDate = DateTime.Now,
                    EventType = "Call",
                    Status = "Scheduled"
                },
                UserList = users,
                EventTypeList = new List<string> { "Call", "Email", "Meeting", "Demo", "Follow-up" },
                StatusList = new List<string> { "Scheduled", "Completed", "Cancelled", "Postponed" }
            };

            return PartialView("_CreateEventModal", viewModel);
        }

        // POST: Events/Create - FIXED with file upload
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Create(EventViewModel viewModel)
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
                        string uploadsFolder = Path.Combine(_webHostEnvironment.WebRootPath, "uploads", "events");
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
                        attachmentPath = "/uploads/events/" + uniqueFileName;
                    }

                    using (SqlConnection conn = new SqlConnection(GetConnectionString()))
                    {
                        conn.Open();
                        EventEnhancementSchema.Ensure(conn);
                        var scope = RecordScope.From(HttpContext);
                        if (viewModel.Event.LeadId.HasValue && !scope.CanAccessRecord(conn, "fn_UserCanAccessLead", viewModel.Event.LeadId.Value))
                            return StatusCode(StatusCodes.Status403Forbidden, new { success = false, message = "You cannot create an event for this lead." });
                        if (viewModel.Event.OpportunityId.HasValue && !scope.CanAccessRecord(conn, "fn_UserCanAccessOpportunity", viewModel.Event.OpportunityId.Value))
                            return StatusCode(StatusCodes.Status403Forbidden, new { success = false, message = "You cannot create an event for this opportunity." });

                        string query = @"INSERT INTO Events (
                            LeadId, OpportunityId, AssignedTo, EventType, EventDate, 
                            Summary, AttachmentPath, Status, CreatedBy, CompanyId,
                            CoPartner1, CoPartner2, CoPartner3, CoPartner4, CoPartner5,
                            CheckInTime, CheckOutTime, CheckInLatitude, CheckInLongitude
                        ) VALUES (
                            @LeadId, @OpportunityId, @AssignedTo, @EventType, @EventDate,
                            @Summary, @AttachmentPath, @Status, @CreatedBy, @CompanyId,
                            @CoPartner1, @CoPartner2, @CoPartner3, @CoPartner4, @CoPartner5,
                            @CheckInTime, @CheckOutTime, @CheckInLatitude, @CheckInLongitude
                        );
                        SELECT SCOPE_IDENTITY();";

                        using (SqlCommand cmd = new SqlCommand(query, conn))
                        {
                            var evt = viewModel.Event;

                            cmd.Parameters.AddWithValue("@LeadId", (object?)evt.LeadId ?? DBNull.Value);
                            cmd.Parameters.AddWithValue("@OpportunityId", (object?)evt.OpportunityId ?? DBNull.Value);
                            cmd.Parameters.AddWithValue("@AssignedTo", (object?)evt.AssignedTo ?? DBNull.Value);
                            cmd.Parameters.AddWithValue("@EventType", evt.EventType);
                            cmd.Parameters.AddWithValue("@EventDate", evt.EventDate);
                            cmd.Parameters.AddWithValue("@Summary", evt.Summary);
                            cmd.Parameters.AddWithValue("@AttachmentPath", (object?)attachmentPath ?? DBNull.Value);
                            cmd.Parameters.AddWithValue("@Status", evt.Status);
                            cmd.Parameters.AddWithValue("@CreatedBy", GetCurrentUser());
                            cmd.Parameters.AddWithValue("@CompanyId", (object?)scope.CompanyId ?? DBNull.Value);
                            EventEnhancementSchema.AddCoPartnerParameters(cmd, evt.CoPartners);
                            cmd.Parameters.AddWithValue("@CheckInTime", (object?)evt.CheckInTime ?? DBNull.Value);
                            cmd.Parameters.AddWithValue("@CheckOutTime", (object?)evt.CheckOutTime ?? DBNull.Value);
                            cmd.Parameters.AddWithValue("@CheckInLatitude", (object?)evt.CheckInLatitude ?? DBNull.Value);
                            cmd.Parameters.AddWithValue("@CheckInLongitude", (object?)evt.CheckInLongitude ?? DBNull.Value);

                            int newId = Convert.ToInt32(cmd.ExecuteScalar());

                            if (newId > 0)
                            {
                                return Json(new { success = true, message = "Event created successfully!" });
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error creating event");
                return Json(new { success = false, message = "Error creating event: " + ex.Message });
            }

            return Json(new { success = false, message = "Failed to create event." });
        }

        [HttpGet]
        public IActionResult Details(int id)
        {
            using var conn = new SqlConnection(GetConnectionString());
            conn.Open();
            EventEnhancementSchema.Ensure(conn);

            string query = @"
                SELECT e.*, u.Name AS AssignedToName,
                       LTRIM(RTRIM(CONCAT(l.FirstName, ' ', l.LastName))) AS LeadName,
                       o.Company AS OpportunityName
                FROM Events e
                LEFT JOIN Users u ON e.AssignedTo = u.Id
                LEFT JOIN Leads l ON e.LeadId = l.Id
                LEFT JOIN Opportunities o ON e.OpportunityId = o.Id
                WHERE e.Id = @Id AND e.IsDeleted = 0 AND " + RecordScope.CanAccess("fn_UserCanAccessEvent", "e.Id");

            using var cmd = new SqlCommand(query, conn);
            cmd.Parameters.AddWithValue("@Id", id);
            RecordScope.From(HttpContext).AddParameters(cmd);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
            {
                return NotFound();
            }

            var eventItem = new Event
            {
                Id = Convert.ToInt32(reader["Id"]),
                LeadId = reader["LeadId"] == DBNull.Value ? null : Convert.ToInt32(reader["LeadId"]),
                OpportunityId = reader["OpportunityId"] == DBNull.Value ? null : Convert.ToInt32(reader["OpportunityId"]),
                AssignedTo = reader["AssignedTo"] == DBNull.Value ? null : Convert.ToInt32(reader["AssignedTo"]),
                AssignedToName = reader["AssignedToName"]?.ToString() ?? "Unassigned",
                LeadName = reader["LeadName"]?.ToString(),
                OpportunityName = reader["OpportunityName"]?.ToString(),
                EventType = reader["EventType"]?.ToString() ?? "Event",
                EventDate = Convert.ToDateTime(reader["EventDate"]),
                Summary = reader["Summary"]?.ToString() ?? string.Empty,
                Status = reader["Status"]?.ToString() ?? "Scheduled",
                AttachmentPath = reader["AttachmentPath"]?.ToString(),
                CreatedDate = reader["CreatedDate"] == DBNull.Value ? DateTime.MinValue : Convert.ToDateTime(reader["CreatedDate"]),
                CreatedBy = reader["CreatedBy"]?.ToString(),
                ModifiedDate = reader["ModifiedDate"] == DBNull.Value ? null : Convert.ToDateTime(reader["ModifiedDate"]),
                ModifiedBy = reader["ModifiedBy"]?.ToString()
            };

            for (var index = 1; index <= EventEnhancementSchema.MaxCoPartners; index++)
            {
                var name = reader[$"CoPartner{index}"]?.ToString();
                if (!string.IsNullOrWhiteSpace(name)) eventItem.CoPartners.Add(name);
            }

            var model = new EventDetailsViewModel
            {
                Event = eventItem,
                CheckInTime = reader["CheckInTime"] == DBNull.Value ? null : Convert.ToDateTime(reader["CheckInTime"]),
                CheckOutTime = reader["CheckOutTime"] == DBNull.Value ? null : Convert.ToDateTime(reader["CheckOutTime"]),
                CheckInLatitude = reader["CheckInLatitude"] == DBNull.Value ? null : Convert.ToDecimal(reader["CheckInLatitude"]),
                CheckInLongitude = reader["CheckInLongitude"] == DBNull.Value ? null : Convert.ToDecimal(reader["CheckInLongitude"])
            };

            return View(model);
        }

        [HttpPost]
        public IActionResult CheckIn([FromBody] EventCheckInRequest request)
        {
            if (request.EventId <= 0 || request.Latitude < -90 || request.Latitude > 90 ||
                request.Longitude < -180 || request.Longitude > 180)
            {
                return Json(new { success = false, message = "Invalid event or location." });
            }

            using var conn = new SqlConnection(GetConnectionString());
            conn.Open();
            EventEnhancementSchema.Ensure(conn);
            string query = @"
                UPDATE Events SET CheckInTime = @Now, CheckInLatitude = @Latitude,
                    CheckInLongitude = @Longitude, CheckOutTime = NULL
                WHERE Id = @Id AND IsDeleted = 0 AND CheckInTime IS NULL AND " + RecordScope.CanAccess("fn_UserCanAccessEvent", "Id");
            using var cmd = new SqlCommand(query, conn);
            cmd.Parameters.AddWithValue("@Id", request.EventId);
            cmd.Parameters.AddWithValue("@Now", DateTime.Now);
            cmd.Parameters.AddWithValue("@Latitude", request.Latitude);
            cmd.Parameters.AddWithValue("@Longitude", request.Longitude);
            RecordScope.From(HttpContext).AddParameters(cmd);
            var updated = cmd.ExecuteNonQuery();
            return Json(new { success = updated > 0, message = updated > 0 ? "Checked in successfully." : "This event is already checked in." });
        }

        [HttpPost]
        public IActionResult CheckOut(int id)
        {
            using var conn = new SqlConnection(GetConnectionString());
            conn.Open();
            EventEnhancementSchema.Ensure(conn);
            string query = @"
                UPDATE Events SET CheckOutTime = @Now
                WHERE Id = @Id AND IsDeleted = 0 AND CheckInTime IS NOT NULL AND CheckOutTime IS NULL AND " + RecordScope.CanAccess("fn_UserCanAccessEvent", "Id");
            using var cmd = new SqlCommand(query, conn);
            cmd.Parameters.AddWithValue("@Id", id);
            cmd.Parameters.AddWithValue("@Now", DateTime.Now);
            RecordScope.From(HttpContext).AddParameters(cmd);
            var updated = cmd.ExecuteNonQuery();
            return Json(new { success = updated > 0, message = updated > 0 ? "Checked out successfully." : "Unable to check out this event." });
        }

        // GET: Events/GetEvents
        public IActionResult GetEvents(int leadId = 0, int opportunityId = 0)
        {
            try
            {
                var events = new List<object>();

                using (SqlConnection conn = new SqlConnection(GetConnectionString()))
                {
                    string query = @"
                        SELECT e.*, u.Name as AssignedToName 
                        FROM Events e
                        LEFT JOIN Users u ON e.AssignedTo = u.Id
                        WHERE e.IsDeleted = 0 AND " + RecordScope.CanAccess("fn_UserCanAccessEvent", "e.Id");

                    if (leadId > 0)
                    {
                        query += " AND e.LeadId = @LeadId";
                    }
                    else if (opportunityId > 0)
                    {
                        query += " AND e.OpportunityId = @OpportunityId";
                    }

                    query += " ORDER BY e.EventDate DESC";

                    using (SqlCommand cmd = new SqlCommand(query, conn))
                    {
                        RecordScope.From(HttpContext).AddParameters(cmd);
                        if (leadId > 0)
                        {
                            cmd.Parameters.AddWithValue("@LeadId", leadId);
                        }
                        else if (opportunityId > 0)
                        {
                            cmd.Parameters.AddWithValue("@OpportunityId", opportunityId);
                        }

                        conn.Open();
                        using (SqlDataReader reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                events.Add(new
                                {
                                    Id = Convert.ToInt32(reader["Id"]),
                                    EventType = reader["EventType"]?.ToString(),
                                    AssignedTo = reader["AssignedToName"]?.ToString() ?? "Unassigned",
                                    EventDate = Convert.ToDateTime(reader["EventDate"]).ToString("dd MMM yyyy HH:mm"),
                                    Summary = reader["Summary"]?.ToString(),
                                    Status = reader["Status"]?.ToString(),
                                    AttachmentPath = reader["AttachmentPath"]?.ToString()
                                });
                            }
                        }
                    }
                }

                return Json(events);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting events");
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
