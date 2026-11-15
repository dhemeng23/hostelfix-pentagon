using Microsoft.AspNetCore.Identity;

namespace campusfix.Models;

public class HostelFixUser : IdentityUser
{
    public string FullName { get; set; } = "";

    public string? Block { get; set; }

    public string? RoomNumber { get; set; }

    public string? JobType { get; set; }
    public string HostelId { get; set; } = "pentagon";

    public bool IsActive { get; set; } = true;
}
