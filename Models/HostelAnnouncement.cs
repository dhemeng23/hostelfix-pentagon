using System.ComponentModel.DataAnnotations;

namespace campusfix.Models;

public class HostelAnnouncement
{
    public int Id { get; set; }

    [StringLength(120)]
    public string Title { get; set; } = "";

    [StringLength(5000)]
    public string Content { get; set; } = "";

    [StringLength(20)]
    public string Status { get; set; } = "Draft";

    [StringLength(450)]
    public string CreatedByUserId { get; set; } = "";

    public string HostelId { get; set; } = "pentagon";

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public DateTime? PublishedAt { get; set; }
}
