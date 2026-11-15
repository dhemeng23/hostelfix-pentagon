namespace campusfix.Models;

public class Issue
{
    public int Id { get; set; }

    public string Reference { get; set; } = "";

    public string HostelId { get; set; } = "pentagon";

    public string Title { get; set; } = "";

    public string Location { get; set; } = "";

    public string LocationType { get; set; } = "Other";

    public string? Block { get; set; }

    public string? RoomNumber { get; set; }

    public string Description { get; set; } = "";

    public string Category { get; set; } = "Other";

    public string? ImagePath { get; set; }

    public string? SubmittedByUserId { get; set; }

    public string? AssignedToUserId { get; set; }

    public string? AssignedByUserId { get; set; }

    public DateTime? CreatedAt { get; set; }

    public DateTime? UpdatedAt { get; set; }

    public DateTime? AssignedAt { get; set; }

    public DateTime? CompletedAt { get; set; }

    public DateTime? VerifiedAt { get; set; }

    public string Status { get; set; } = "Submitted";

    public string? CompletionNotes { get; set; }

    public string? CompletionImagePath { get; set; }

    public string? VerifiedByUserId { get; set; }
}
