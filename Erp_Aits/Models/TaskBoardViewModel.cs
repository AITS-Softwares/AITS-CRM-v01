namespace Erp_Aits.Models
{
    public class TaskBoardItem
    {
        public int Id { get; set; }
        public string Summary { get; set; } = string.Empty;
        public string AssignedTo { get; set; } = "Unassigned";
        public DateTime TaskDate { get; set; }
        public string Status { get; set; } = "Pending";
        public string Priority { get; set; } = "Medium";
        public string RelatedTo { get; set; } = string.Empty;
        public string CreatedBy { get; set; } = "System";
        public string DelegationChain { get; set; } = string.Empty;
    }

    public class TaskBoardViewModel
    {
        public List<TaskBoardItem> Todo { get; set; } = new();
        public List<TaskBoardItem> InProgress { get; set; } = new();
        public List<TaskBoardItem> Done { get; set; } = new();
        public bool IsPersonalView { get; set; }
    }
}
