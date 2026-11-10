using System.ComponentModel.DataAnnotations;

namespace campusfix.Models;

public class RegistrationStartViewModel
{
    [Required]
    [Display(Name = "Email address")]
    public string Contact { get; set; } = "";

    [Required]
    [StringLength(100, MinimumLength = 2)]
    [Display(Name = "Full name")]
    public string? FullName { get; set; }
}

public class RegistrationVerifyViewModel
{
    [Required]
    [StringLength(6, MinimumLength = 6)]
    [RegularExpression(@"^\d{6}$", ErrorMessage = "Enter the six-digit code.")]
    [Display(Name = "Verification code")]
    public string Code { get; set; } = "";
}

public class RegistrationCompleteViewModel
{
    [Required]
    [StringLength(100, MinimumLength = 8)]
    [DataType(DataType.Password)]
    [Display(Name = "Create password")]
    public string Password { get; set; } = "";

    [Required]
    [DataType(DataType.Password)]
    [Compare(nameof(Password), ErrorMessage = "The passwords do not match.")]
    [Display(Name = "Confirm password")]
    public string ConfirmPassword { get; set; } = "";
}

public class DevelopmentRegistrationRecord
{
    public string Contact { get; set; } = "";
    public string FullName { get; set; } = "";
    public string? Block { get; set; }
    public string Role { get; set; } = "Student";
    public string HostelId { get; set; } = "pentagon";
}
