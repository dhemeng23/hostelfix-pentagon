using System.ComponentModel.DataAnnotations;

namespace campusfix.Models;

public class ManagedAccountViewModel
{
    public string Id { get; set; } = "";
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public string? PhoneNumber { get; set; }
    public string? Block { get; set; }
    public string? RoomNumber { get; set; }
    public string HostelId { get; set; } = "";
    public bool IsActive { get; set; }
    public string[] Roles { get; set; } = Array.Empty<string>();
}

public class UpdateStudentRoomViewModel
{
    [Required]
    public string Id { get; set; } = "";

    [Required]
    [StringLength(40)]
    [Display(Name = "Assigned block")]
    public string Block { get; set; } = "";

    [Required]
    [StringLength(20)]
    [Display(Name = "Room number")]
    public string RoomNumber { get; set; } = "";
}
