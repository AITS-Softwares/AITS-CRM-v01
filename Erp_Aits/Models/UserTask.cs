using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Http;

namespace Erp_Aits.Models
{
    public class UserTask
    {
        public int Id { get; set; }

        [Display(Name = "Lead")]
        public int? LeadId { get; set; }

        [Display(Name = "Opportunity")]
        public int? OpportunityId { get; set; }

        [Required(ErrorMessage = "Assigned To is required")]
        [Display(Name = "Assigned To")]
        public int? AssignedTo { get; set; }

        [Required(ErrorMessage = "Task Date is required")]
        [DataType(DataType.DateTime)]
        [Display(Name = "Task Date")]
        public DateTime TaskDate { get; set; } = DateTime.Now;

        [Required(ErrorMessage = "Summary is required")]
        [StringLength(500, ErrorMessage = "Summary cannot exceed 500 characters")]
        [Display(Name = "Summary")]
        public string Summary { get; set; } = string.Empty;

        [Display(Name = "Attachment")]
        public string? AttachmentPath { get; set; }

        [Display(Name = "Status")]
        public string Status { get; set; } = "Pending";

        [Display(Name = "Priority")]
        public string? Priority { get; set; }

        public DateTime CreatedDate { get; set; } = DateTime.Now;
        public string? CreatedBy { get; set; }
        public DateTime? ModifiedDate { get; set; }
        public string? ModifiedBy { get; set; }
        public bool IsDeleted { get; set; } = false;

        // Navigation properties
        public string? AssignedToName { get; set; }
        public string? LeadName { get; set; }
        public string? OpportunityName { get; set; }
    }

    public class UserTaskViewModel
    {
        public UserTask UserTask { get; set; } = new UserTask();
        public List<User> UserList { get; set; } = new List<User>();
        public List<string> StatusList { get; set; } = new List<string>();
        public List<string> PriorityList { get; set; } = new List<string>();
        public IFormFile? AttachmentFile { get; set; }  // Add this for file upload
    }

    public class TaskDetailsViewModel
    {
        public UserTask Task { get; set; } = new UserTask();
        public List<TaskDelegationStep> DelegationChain { get; set; } = new();
        public List<User> UserList { get; set; } = new();
        public bool CanDelegate { get; set; }
        public bool CanCorrectAssignment { get; set; }
    }

    public class TaskDelegationStep
    {
        public int Id { get; set; }
        public int TaskId { get; set; }
        public int? FromUserId { get; set; }
        public string FromName { get; set; } = "System";
        public int ToUserId { get; set; }
        public string ToName { get; set; } = "Unassigned";
        public string? Remark { get; set; }
        public int SequenceNumber { get; set; }
        public DateTime DelegatedDate { get; set; }
        public string ActionType { get; set; } = "Assigned";
    }

    public class DelegateTaskRequest
    {
        public int TaskId { get; set; }
        public int AssignedTo { get; set; }
        public string Remark { get; set; } = string.Empty;
    }

    public class CorrectTaskAssignmentRequest
    {
        public int TaskId { get; set; }
        public int AssignedTo { get; set; }
        public string Reason { get; set; } = "Mistaken assignment correction";
    }
}
