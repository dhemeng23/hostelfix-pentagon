using System.ComponentModel.DataAnnotations;

namespace campusfix.Models;

public class CreateAccountViewModel
{
    [Required]
    [StringLength(100)]
    [Display(Name = "Full name")]
    public string FullName { get; set; } = "";

    [Required]
    [EmailAddress]
    [StringLength(256)]
    [Display(Name = "Email address")]
    public string Email { get; set; } = "";

    [StringLength(32)]
    [Display(Name = "Phone number (optional)")]
    public string? PhoneNumber { get; set; }

    [Required]
    [StringLength(100, MinimumLength = 8)]
    [DataType(DataType.Password)]
    public string Password { get; set; } = "";

    [Required]
    [Display(Name = "Account role")]
    public string Role { get; set; } = "Student";

    [StringLength(40)]
    [Display(Name = "Assigned block / area")]
    public string? Block { get; set; }

    [StringLength(20)]
    [Display(Name = "Student room number")]
    public string? RoomNumber { get; set; }

    [StringLength(40)]
    [Display(Name = "Worker job type")]
    public string? JobType { get; set; }
}
