using System.ComponentModel.DataAnnotations;

namespace campusfix.Models;

public class AnnouncementPageViewModel
{
    public List<HostelAnnouncement> PublishedAnnouncements { get; set; } = new();
    public List<HostelAnnouncement> MyAnnouncements { get; set; } = new();
    public AnnouncementFormViewModel Form { get; set; } = new();
    public bool IsAdministrator { get; set; }
    public bool ShowForm { get; set; }
    public bool ShowPublicList { get; set; } = true;
    public string ViewMode { get; set; } = "all";
}

public class AnnouncementFormViewModel
{
    public int Id { get; set; }

    [StringLength(120, ErrorMessage = "The title must be 120 characters or fewer.")]
    [Display(Name = "Announcement title")]
    public string? Title { get; set; }

    [StringLength(5000, ErrorMessage = "The announcement must be 5,000 characters or fewer.")]
    [Display(Name = "Message")]
    public string? Content { get; set; }
}
