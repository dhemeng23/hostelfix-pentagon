namespace campusfix.Models;

public class IssueStatusHistory
{
    public int Id { get; set; }

    public int IssueId { get; set; }

    public string? PreviousStatus { get; set; }

    public string NewStatus { get; set; } = "Submitted";

    public string? ChangedByUserId { get; set; }

    public DateTime ChangedAt { get; set; } = DateTime.UtcNow;

    public string? Notes { get; set; }

    public string? EvidenceImagePath { get; set; }
}
