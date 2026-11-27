namespace Erp_Aits.Models
{
    // All of these are read LIVE from the Calling Agent's own PostgreSQL
    // database — nothing here is ever written back, nothing is synced or
    // copied into SQL Server.

    public class CallCampaign
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? Description { get; set; }
        public string? AudioUrl { get; set; }
        public string? Status { get; set; }
        public int MaxRetries { get; set; }
        public int RetryIntervalMinutes { get; set; }
        public DateTimeOffset? ScheduledAt { get; set; }
        public DateTimeOffset? CreatedAt { get; set; }
        public DateTimeOffset? StartedAt { get; set; }
        public DateTimeOffset? CompletedAt { get; set; }

        public int TotalContacts { get; set; }
        public int InterestedCount { get; set; }
        public int NotInterestedCount { get; set; }
        public int PendingCount { get; set; }
        public int FailedCount { get; set; }
    }

    public class CampaignContact
    {
        public Guid Id { get; set; }
        public Guid CampaignId { get; set; }
        public string ContactPhone { get; set; } = string.Empty;
        public string? ContactName { get; set; }
        public string? ContactEmail { get; set; }
        public string Status { get; set; } = "Pending";
        public int RetryCount { get; set; }
        public string? Notes { get; set; }
        public DateTimeOffset? LastCalledAt { get; set; }
        public DateTimeOffset CreatedDate { get; set; }
    }

    public class CallLog
    {
        public Guid Id { get; set; }
        public Guid CampaignId { get; set; }
        public Guid ContactId { get; set; }
        public string PhoneNumber { get; set; } = string.Empty;
        public string Direction { get; set; } = "Outbound";
        public string Status { get; set; } = string.Empty;
        public int DurationSeconds { get; set; }
        public int AttemptNumber { get; set; } = 1;
        public DateTimeOffset CalledAt { get; set; }
        public DateTimeOffset? EndedAt { get; set; }
        public string? Mood { get; set; }
        public string? Notes { get; set; }
        public string? Summary { get; set; }
    }

    public class Callback
    {
        public Guid Id { get; set; }
        public Guid CampaignId { get; set; }
        public Guid ContactId { get; set; }
        public string PhoneNumber { get; set; } = string.Empty;
        public string? ContactName { get; set; }
        public string Status { get; set; } = "Pending";
        public DateTimeOffset RequestedAt { get; set; }
        public DateTimeOffset? CompletedAt { get; set; }
        public DateTimeOffset? PreferredCallbackAt { get; set; }
        public string? Notes { get; set; }
    }

    public class CallLead
    {
        public Guid Id { get; set; }
        public string FirstName { get; set; } = string.Empty;
        public string? LastName { get; set; }
        public string FullName => string.IsNullOrWhiteSpace(LastName) ? FirstName : $"{FirstName} {LastName}";
        public string PhoneNumber { get; set; } = string.Empty;
        public string? Email { get; set; }
        public string? OrganizationName { get; set; }
        public string? JobTitle { get; set; }
        public string Status { get; set; } = "New";
        public string Source { get; set; } = "Manual";
        public string? Notes { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset? ContactedAt { get; set; }
        public DateTimeOffset? QualifiedAt { get; set; }
        public DateTimeOffset? ConvertedAt { get; set; }
    }
}