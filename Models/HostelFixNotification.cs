namespace campusfix.Models;

public class HostelFixNotification
{
    public int Id { get; set; }

    public string UserId { get; set; } = string.Empty;

    public int? IssueId { get; set; }

    public string Title { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public bool IsRead { get; set; } = false;
}
