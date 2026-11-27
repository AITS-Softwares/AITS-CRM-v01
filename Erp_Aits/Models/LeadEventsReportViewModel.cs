namespace Erp_Aits.Models
{
    public class LeadEventsReportFilter
    {
        public string? SearchTerm { get; set; }
        public string? Source { get; set; }
        public string? EventType { get; set; }
        public int? AssignedTo { get; set; }
        public DateTime? FromDate { get; set; }
        public DateTime? ToDate { get; set; }
        public string SortBy { get; set; } = "eventDate";
        public string SortDirection { get; set; } = "desc";
        public int Page { get; set; } = 1;
        public int PageSize { get; set; } = 25;
    }

    public class LeadEventsReportRow
    {
        public int LeadId { get; set; }
        public int EventId { get; set; }
        public string LeadName { get; set; } = string.Empty;
        public string Organization { get; set; } = string.Empty;
        public string Source { get; set; } = string.Empty;
        public DateTime LeadCreatedDate { get; set; }
        public string EventSummary { get; set; } = string.Empty;
        public string EventType { get; set; } = string.Empty;
        public string AssignedToName { get; set; } = string.Empty;
        public DateTime EventDate { get; set; }
        public string EventStatus { get; set; } = string.Empty;
    }

    public class LeadEventsReportUserOption
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    public class LeadEventsReportViewModel
    {
        public LeadEventsReportFilter Filter { get; set; } = new();
        public List<LeadEventsReportRow> Rows { get; set; } = new();
        public List<string> Sources { get; set; } = new();
        public List<string> EventTypes { get; set; } = new();
        public List<LeadEventsReportUserOption> Users { get; set; } = new();
        public bool CanFilterByUser { get; set; }
        public string CurrentUserName { get; set; } = string.Empty;
        public int TotalRows { get; set; }
        public int UniqueLeads { get; set; }
        public int ScheduledEvents { get; set; }
        public int CompletedEvents { get; set; }
        public int TotalPages => Math.Max(1, (int)Math.Ceiling(TotalRows / (double)Math.Max(1, Filter.PageSize)));
        public int FirstRowNumber => TotalRows == 0 ? 0 : ((Filter.Page - 1) * Filter.PageSize) + 1;
        public int LastRowNumber => Math.Min(Filter.Page * Filter.PageSize, TotalRows);
    }
}
