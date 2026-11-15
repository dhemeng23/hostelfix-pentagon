using System.Security.Claims;
using System.Diagnostics;
using System.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Authorization;
using campusfix.Models;
using campusfix.Data;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace campusfix.Controllers;

public class HomeController : Controller
{
    private readonly HostelFixContext _context;
    private readonly string _uploadDirectory;

    private static readonly string[] AllowedCategories =
    {
        "Electrical",
        "Plumbing",
        "Furniture",
        "Internet",
        "Cleaning",
        "Infrastructure",
        "Other"
    };

    private const long MaxImageSize = 5 * 1024 * 1024;

    private static readonly string[] AllowedStatuses =
    {
        "Pending",
        "Submitted",
        "Assigned",
        "In Progress",
        "Awaiting Verification",
        "Returned for Rework",
        "Resolved",
        "Done"
    };

    public HomeController(
        HostelFixContext context,
        IWebHostEnvironment environment,
        IConfiguration configuration)
    {
        _context = context;
        _uploadDirectory =
            configuration["HOSTELFIX_UPLOAD_DIRECTORY"]
            ?? configuration["CampusFix:UploadDirectory"]
            ?? Path.Combine(
                environment.WebRootPath
                    ?? Path.Combine(environment.ContentRootPath, "wwwroot"),
                "uploads",
                "issues");
    }

    // PUBLIC HOME
    public IActionResult Index()
    {
        return View();
    }

    [HttpGet]
    public IActionResult About() => View();

    [HttpGet]
    public IActionResult Contact() => View();

    // Students can submit reports only for their assigned room.
    [Authorize(Roles = "Student")]
    [HttpGet]
    public async Task<IActionResult> Report()
    {
        if (!IsStudentReporter()) return Forbid();

        var reportingUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var reportingUser = await _context.Users.FindAsync(reportingUserId);
        if (reportingUser is null || !reportingUser.IsActive)
            return Forbid();

        var reportsThisWeek = await CountStudentReportsThisWeekAsync(reportingUser.Id, DateTime.UtcNow);
        SetStudentReportViewState(reportingUser, reportsThisWeek, DateTime.UtcNow);
        ViewBag.RoomAssignmentMissing = !HasStudentRoomAssignment(reportingUser);
        return View();
    }

    [Authorize(Roles = "Student")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("report-submit")]
    [RequestSizeLimit(6 * 1024 * 1024)]
    public async Task<IActionResult> Report(
        string Title,
        string Description,
        string Category,
        IFormFile? image)
    {
        if (!IsStudentReporter()) return Forbid();

        var reportingUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var reportingUser = await _context.Users.FindAsync(reportingUserId);
        if (reportingUser is null || !reportingUser.IsActive)
            return Forbid();

        await using var reportTransaction = await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var now = DateTime.UtcNow;
        var reportsThisWeek = await CountStudentReportsThisWeekAsync(reportingUser.Id, now);
        SetStudentReportViewState(reportingUser, reportsThisWeek, now);
        if (!HasStudentRoomAssignment(reportingUser))
        {
            ViewBag.RoomAssignmentMissing = true;
            ModelState.AddModelError(string.Empty, "Your room assignment is missing. Contact the hostel administrator to set your block and room before reporting an issue.");
            return View();
        }

        if (reportsThisWeek >= 3)
        {
            ViewBag.ReportLimitReached = true;
            ModelState.AddModelError(string.Empty, "You have reached the limit of three reports this week. The limit resets on Monday.");
        }

        if (string.IsNullOrWhiteSpace(Title))
            ModelState.AddModelError(nameof(Title), "Enter an issue title.");
        else if (Title.Trim().Length > 120)
            ModelState.AddModelError(nameof(Title), "The title cannot exceed 120 characters.");

        if (string.IsNullOrWhiteSpace(Description))
            ModelState.AddModelError(nameof(Description), "Describe the issue.");
        else if (Description.Trim().Length > 3000)
            ModelState.AddModelError(nameof(Description), "The description cannot exceed 3,000 characters.");

        if (!AllowedCategories.Contains(Category))
            ModelState.AddModelError(nameof(Category), "Select a valid category.");

        string? imageExtension = null;
        if (image is { Length: > 0 })
        {
            if (image.Length > MaxImageSize)
                ModelState.AddModelError("image", "The image must be 5 MB or smaller.");
            else
            {
                imageExtension = await GetImageExtensionAsync(image);
                if (imageExtension is null)
                    ModelState.AddModelError("image", "Upload a valid JPEG, PNG, or WebP image.");
            }
        }

        if (!ModelState.IsValid)
        {
            ViewBag.SelectedCategory = Category;
            return View();
        }

        string location = $"{FormatBlockLabel(reportingUser.Block!)} · Room {reportingUser.RoomNumber!.Trim()}";
        string routingBlock = NormalizeRoutingBlock(reportingUser.Block!);

        string? savedImagePath = null;
        try
        {
            if (image is { Length: > 0 } && imageExtension is not null)
            {
                Directory.CreateDirectory(_uploadDirectory);
                string fileName = $"{Guid.NewGuid():N}{imageExtension}";
                string fullPath = Path.Combine(_uploadDirectory, fileName);
                await using (var fileStream = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await image.CopyToAsync(fileStream);
                savedImagePath = $"/uploads/issues/{fileName}";
            }

            var issue = new Issue
            {
                Title = Title.Trim(),
                Location = location,
                LocationType = "Room",
                Description = Description.Trim(),
                Category = Category,
                ImagePath = savedImagePath,
                HostelId = reportingUser.HostelId,
                Block = routingBlock,
                RoomNumber = reportingUser.RoomNumber.Trim(),
                SubmittedByUserId = reportingUser.Id,
                CreatedAt = now,
                UpdatedAt = now,
                Status = "Pending"
            };

            _context.Issues.Add(issue);
            await _context.SaveChangesAsync();

            issue.Reference = $"PF {now:yyMMdd} {issue.Id:D5}";
            _context.IssueStatusHistories.Add(new IssueStatusHistory
            {
                IssueId = issue.Id,
                PreviousStatus = null,
                NewStatus = "Pending",
                ChangedByUserId = reportingUser.Id,
                ChangedAt = now,
                Notes = "Report submitted."
            });

            // Auto-assign block/area reports only when an active Porter is configured for that area.
            // Administration Block stays unassigned for a hostel administrator to route manually.
            if (!string.Equals(routingBlock, "Administration Block", StringComparison.OrdinalIgnoreCase))
            {
                var porter = await (
                    from candidate in _context.Users
                    join userRole in _context.UserRoles on candidate.Id equals userRole.UserId
                    join role in _context.Roles on userRole.RoleId equals role.Id
                    where candidate.HostelId == issue.HostelId
                        && candidate.IsActive
                        && role.Name == "Porter"
                        && candidate.Block != null
                        && candidate.Block.ToLower() == routingBlock.ToLower()
                    orderby candidate.FullName
                    select candidate).FirstOrDefaultAsync();

                if (porter is not null)
                {
                    issue.AssignedToUserId = porter.Id;
                    issue.AssignedByUserId = null;
                    issue.AssignedAt = now;
                    issue.Status = "Assigned";
                    _context.IssueStatusHistories.Add(new IssueStatusHistory
                    {
                        IssueId = issue.Id,
                        PreviousStatus = "Pending",
                        NewStatus = "Assigned",
                        ChangedByUserId = null,
                        ChangedAt = now,
                        Notes = $"Automatically assigned to the Porter responsible for {routingBlock}."
                    });
                    _context.Notifications.Add(new HostelFixNotification
                    {
                        UserId = porter.Id,
                        IssueId = issue.Id,
                        Title = "New task assigned",
                        Message = $"Report {issue.Reference}: {issue.Title} was automatically assigned to your area.",
                        CreatedAt = now
                    });
                    _context.Notifications.Add(new HostelFixNotification
                    {
                        UserId = reportingUser.Id,
                        IssueId = issue.Id,
                        Title = "Report assigned",
                        Message = $"Report {issue.Reference}: {issue.Title} was routed to the responsible Porter.",
                        CreatedAt = now
                    });
                }
                else
                {
                    var chiefIds = await (
                        from candidate in _context.Users
                        join userRole in _context.UserRoles on candidate.Id equals userRole.UserId
                        join role in _context.Roles on userRole.RoleId equals role.Id
                        where candidate.HostelId == issue.HostelId && candidate.IsActive && role.Name == "ChiefPorter"
                        select candidate.Id).Distinct().ToListAsync();
                    foreach (var chiefId in chiefIds)
                    {
                        _context.Notifications.Add(new HostelFixNotification
                        {
                            UserId = chiefId,
                            IssueId = issue.Id,
                            Title = "Report needs assignment",
                            Message = $"Report {issue.Reference}: {issue.Title} has no active Porter configured for {routingBlock}. Please review and assign it.",
                            CreatedAt = now
                        });
                    }
                }
            }
            else
            {
                var chiefIds = await (
                    from candidate in _context.Users
                    join userRole in _context.UserRoles on candidate.Id equals userRole.UserId
                    join role in _context.Roles on userRole.RoleId equals role.Id
                    where candidate.HostelId == issue.HostelId && candidate.IsActive && role.Name == "ChiefPorter"
                    select candidate.Id).Distinct().ToListAsync();
                foreach (var chiefId in chiefIds)
                {
                    _context.Notifications.Add(new HostelFixNotification
                    {
                        UserId = chiefId,
                        IssueId = issue.Id,
                        Title = "Report needs assignment",
                        Message = $"Report {issue.Reference}: {issue.Title} is in the Administration Block and needs manual assignment.",
                        CreatedAt = now
                    });
                }
            }

            await _context.SaveChangesAsync();
            await reportTransaction.CommitAsync();
            return RedirectToAction(nameof(ReportSuccess), new { id = issue.Id });
        }
        catch
        {
            if (savedImagePath is not null)
            {
                try
                {
                    string filePath = Path.Combine(_uploadDirectory, Path.GetFileName(savedImagePath));
                    if (System.IO.File.Exists(filePath)) System.IO.File.Delete(filePath);
                }
                catch (Exception cleanupException)
                {
                    Console.Error.WriteLine($"Could not clean up uploaded image after report submission failed: {cleanupException.Message}");
                }
            }
            throw;
        }
    }

    private async Task<int> CountStudentReportsThisWeekAsync(string studentId, DateTime nowUtc)
    {
        var weekStartUtc = GetCurrentWeekStartUtc(nowUtc);
        var nextWeekStartUtc = weekStartUtc.AddDays(7);
        return await _context.Issues.CountAsync(issue =>
            issue.SubmittedByUserId == studentId &&
            issue.CreatedAt >= weekStartUtc &&
            issue.CreatedAt < nextWeekStartUtc);
    }

    private bool IsStudentReporter() =>
        User.IsInRole("Student") &&
        !new[] { "Staff", "Worker", "Porter", "ChiefPorter", "HostelAdministrator" }
            .Any(User.IsInRole);

    private static DateTime GetCurrentWeekStartUtc(DateTime nowUtc)
    {
        var utcDate = DateTime.SpecifyKind(nowUtc.Date, DateTimeKind.Utc);
        var daysSinceMonday = ((int)utcDate.DayOfWeek + 6) % 7;
        return utcDate.AddDays(-daysSinceMonday);
    }

    private static bool HasStudentRoomAssignment(HostelFixUser user) =>
        !string.IsNullOrWhiteSpace(user.Block) &&
        !string.IsNullOrWhiteSpace(user.RoomNumber) &&
        user.RoomNumber.Trim().Length <= 20;

    private void SetStudentReportViewState(HostelFixUser user, int reportsThisWeek, DateTime nowUtc)
    {
        var nextWeekStart = GetCurrentWeekStartUtc(nowUtc).AddDays(7);
        ViewBag.StudentBlock = string.IsNullOrWhiteSpace(user.Block) ? "" : FormatBlockLabel(user.Block);
        ViewBag.StudentRoomNumber = user.RoomNumber ?? "";
        ViewBag.ReportLimit = 3;
        ViewBag.ReportsUsedThisWeek = reportsThisWeek;
        ViewBag.ReportsRemainingThisWeek = Math.Max(0, 3 - reportsThisWeek);
        ViewBag.ReportLimitReached = reportsThisWeek >= 3;
        ViewBag.WeekResetDate = nextWeekStart.ToString("dddd, dd MMM");
    }

    private static string FormatBlockLabel(string block)
    {
        var value = block.Trim();
        return value.ToUpperInvariant() switch
        {
            "A" or "BLOCK A" => "Block A",
            "B" or "BLOCK B" => "Block B",
            "C" or "BLOCK C" => "Block C",
            _ => value
        };
    }

    private static string NormalizeRoutingBlock(string block)
    {
        var value = block.Trim();
        return value.ToUpperInvariant() switch
        {
            "A" or "BLOCK A" => "A",
            "B" or "BLOCK B" => "B",
            "C" or "BLOCK C" => "C",
            _ => value
        };
    }

    private static async Task<string?> GetImageExtensionAsync(IFormFile image)
    {
        byte[] header = new byte[12];

        await using var stream = image.OpenReadStream();

        int bytesRead = await stream.ReadAsync(header.AsMemory(0, header.Length));

        // JPEG
        if (bytesRead >= 3 &&
            header[0] == 0xFF &&
            header[1] == 0xD8 &&
            header[2] == 0xFF)
        {
            return ".jpg";
        }

        // PNG
        if (bytesRead >= 8 &&
            header[0] == 0x89 &&
            header[1] == 0x50 &&
            header[2] == 0x4E &&
            header[3] == 0x47 &&
            header[4] == 0x0D &&
            header[5] == 0x0A &&
            header[6] == 0x1A &&
            header[7] == 0x0A)
        {
            return ".png";
        }

        // WebP
        if (bytesRead >= 12 &&
            header[0] == (byte)'R' &&
            header[1] == (byte)'I' &&
            header[2] == (byte)'F' &&
            header[3] == (byte)'F' &&
            header[8] == (byte)'W' &&
            header[9] == (byte)'E' &&
            header[10] == (byte)'B' &&
            header[11] == (byte)'P')
        {
            return ".webp";
        }

        return null;
    }

    // REPORT CONFIRMATION
    [Authorize(Roles = "Student")]
    [HttpGet]
    public async Task<IActionResult> ReportSuccess(int id)
    {
        if (!IsStudentReporter()) return Forbid();

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (id <= 0 || string.IsNullOrWhiteSpace(userId))
            return NotFound();

        var issue = await _context.Issues.AsNoTracking()
            .Where(report => report.Id == id && report.SubmittedByUserId == userId)
            .Select(report => new { report.Id, report.Reference })
            .FirstOrDefaultAsync();
        if (issue is null) return NotFound();

        ViewBag.ReportId = issue.Id;
        ViewBag.ReportReference = issue.Reference;
        return View();
    }

    // HOSTEL REPORTS
    [Authorize(Roles = "Student,Porter,ChiefPorter,Staff,Worker,HostelAdministrator")]
    [HttpGet]
    public IActionResult Reports(string? search, string? status, int page = 1)
    {
        const int pageSize = 10;
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var user = _context.Users.Find(userId);

        if (user is null)
            return Forbid();

        var query = _context.Issues.AsNoTracking();

        query = query.Where(issue => issue.HostelId == user.HostelId);

        if (User.IsInRole("Student"))
        {
            query = query.Where(issue => issue.SubmittedByUserId == user.Id);
            ViewBag.ReportHeading = "My Reports";
            ViewBag.ReportDescription = "Track the maintenance issues you have submitted.";
            ViewBag.EmptyHeading = "You haven't submitted any reports yet";
            ViewBag.EmptyDescription = "When you report an issue, its status and progress will appear here.";
            ViewBag.ReportCountLabel = "Your reports";
        }
        else if (User.IsInRole("Porter") && !User.IsInRole("ChiefPorter") && !User.IsInRole("HostelAdministrator"))
        {
            query = query.Where(issue => issue.Block == user.Block);
            ViewBag.ReportHeading = "Block Reports";
            ViewBag.ReportDescription = "Review maintenance reports for your assigned block.";
            ViewBag.EmptyHeading = "No reports for your block";
            ViewBag.EmptyDescription = "Reports for your assigned block will appear here.";
            ViewBag.ReportCountLabel = "Block reports";
        }
        else if ((User.IsInRole("Staff") || User.IsInRole("Worker")) &&
                 !User.IsInRole("ChiefPorter") && !User.IsInRole("HostelAdministrator"))
        {
            query = query.Where(issue => issue.AssignedToUserId == user.Id);
            ViewBag.ReportHeading = "Assigned Reports";
            ViewBag.ReportDescription = "Review and track maintenance reports assigned to you.";
            ViewBag.EmptyHeading = "No reports assigned to you";
            ViewBag.EmptyDescription = "Newly assigned maintenance reports will appear here.";
            ViewBag.ReportCountLabel = "Assigned reports";
        }
        else if (User.IsInRole("ChiefPorter") || User.IsInRole("HostelAdministrator"))
        {
            ViewBag.ReportHeading = "Hostel Reports";
            ViewBag.ReportDescription = "Oversee maintenance reports submitted across your hostel.";
            ViewBag.EmptyHeading = "No reports have been submitted";
            ViewBag.EmptyDescription = "Reports submitted within your hostel will appear here.";
            ViewBag.ReportCountLabel = "Hostel reports";
        }
        else
        {
            ViewBag.ReportHeading = "Hostel Reports";
            ViewBag.ReportDescription = "Oversee maintenance reports submitted across your hostel.";
            ViewBag.EmptyHeading = "No reports have been submitted";
            ViewBag.EmptyDescription = "Reports submitted within your hostel will appear here.";
            ViewBag.ReportCountLabel = "Hostel reports";
        }

        // Summary figures mirror the operational dashboard.
        ViewBag.TotalReports = query.Count();
        ViewBag.PendingCount = query.Count(issue => issue.Status == "Pending" || issue.Status == "Submitted");
        ViewBag.AssignedCount = query.Count(issue => issue.Status == "Assigned");
        ViewBag.ProgressCount = query.Count(issue => issue.Status == "In Progress");
        ViewBag.AwaitingCount = query.Count(issue => issue.Status == "Awaiting Verification");
        ViewBag.DoneCount = query.Count(issue => issue.Status == "Done" || issue.Status == "Resolved");
        ViewBag.ReturnedCount = query.Count(issue => issue.Status == "Returned for Rework");

        if (!string.IsNullOrWhiteSpace(search))
        {
            string term = search.Trim();
            query = query.Where(issue =>
                issue.Title.Contains(term) ||
                issue.Location.Contains(term) ||
                issue.Description.Contains(term) ||
                issue.Category.Contains(term));
        }

        string[] allowedFilters =
        {
            "Pending", "Assigned", "In Progress", "Awaiting Verification",
            "Done", "Returned for Rework"
        };

        if (!string.IsNullOrWhiteSpace(status) &&
            allowedFilters.Contains(status, StringComparer.Ordinal))
        {
            query = status switch
            {
                "Pending" => query.Where(issue => issue.Status == "Pending" || issue.Status == "Submitted"),
                "Done" => query.Where(issue => issue.Status == "Done" || issue.Status == "Resolved"),
                _ => query.Where(issue => issue.Status == status)
            };
        }
        else
        {
            status = "";
        }

        int filteredCount = query.Count();
        int totalPages = Math.Max(1, (int)Math.Ceiling(filteredCount / (double)pageSize));
        page = Math.Clamp(page, 1, totalPages);
        var issues = query.OrderByDescending(issue => issue.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToList();

        ViewBag.Search = search?.Trim() ?? "";
        ViewBag.Status = status;
        ViewBag.FilteredCount = filteredCount;
        ViewBag.Page = page;
        ViewBag.TotalPages = totalPages;
        return View(issues);
    }

    // STUDENT REPORTS
    [Authorize(Roles = "Student")]
    [HttpGet]
    public async Task<IActionResult> MyReports()
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var user = await _context.Users.FindAsync(userId);

        if (user is null)
            return Forbid();

        var issues = await _context.Issues
            .AsNoTracking()
            .Where(issue => issue.HostelId == user.HostelId &&
                            issue.SubmittedByUserId == user.Id)
            .OrderByDescending(issue => issue.Id)
            .ToListAsync();

        return View(issues);
    }

    // HOSTELFIX STAFF DASHBOARD
    [Authorize(Roles = "HostelAdministrator,ChiefPorter,Porter,Staff,Worker")]
    public async Task<IActionResult> Admin()
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var user = await _context.Users.FindAsync(userId);

        if (user is null)
            return Forbid();

        var query = _context.Issues.AsQueryable();

        query = query.Where(issue => issue.HostelId == user.HostelId);

        if (User.IsInRole("Porter") &&
            !User.IsInRole("ChiefPorter") &&
            !User.IsInRole("HostelAdministrator"))
            query = query.Where(issue => issue.Block == user.Block);

        if ((User.IsInRole("Staff") || User.IsInRole("Worker")) &&
            !User.IsInRole("ChiefPorter") &&
            !User.IsInRole("HostelAdministrator"))
            query = query.Where(issue => issue.AssignedToUserId == user.Id);

        var issues = await query
            .AsNoTracking()
            .OrderByDescending(issue => issue.Id)
            .ToListAsync();

        if (User.IsInRole("HostelAdministrator"))
        {
            ViewBag.DashboardHeading = "Hostel Operations Dashboard";
            ViewBag.DashboardDescription = "Oversee maintenance activity and coordinate work across your hostel.";
            ViewBag.DashboardScope = "HOSTEL OVERVIEW";
        }
        else if (User.IsInRole("ChiefPorter"))
        {
            ViewBag.DashboardHeading = "Hostel Operations Dashboard";
            ViewBag.DashboardDescription = "Oversee maintenance activity and coordinate work across your hostel.";
            ViewBag.DashboardScope = "HOSTEL OVERVIEW";
        }
        else if (User.IsInRole("Porter"))
        {
            ViewBag.DashboardHeading = "Block Operations Dashboard";
            ViewBag.DashboardDescription = "Track reports and maintenance work within your assigned block.";
            ViewBag.DashboardScope = "ASSIGNED BLOCK";
        }
        else if (User.IsInRole("Worker"))
        {
            ViewBag.DashboardHeading = "Worker Dashboard";
            ViewBag.DashboardDescription = "Review maintenance reports assigned to your worker account.";
            ViewBag.DashboardScope = "YOUR ASSIGNED WORK";
        }
        else
        {
            ViewBag.DashboardHeading = "Staff Dashboard";
            ViewBag.DashboardDescription = "Track maintenance reports assigned to your account.";
            ViewBag.DashboardScope = "YOUR ASSIGNED WORK";
        }

        return View(issues);
    }

    // REVIEW AN INDIVIDUAL REPORT
    [Authorize(Roles = "HostelAdministrator,ChiefPorter,Porter,Staff,Worker")]
    public async Task<IActionResult> Manage(int id)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var user = await _context.Users.FindAsync(userId);
        var issue = await _context.Issues.FindAsync(id);

        if (user is null || issue is null)
            return NotFound();

        if (issue.HostelId != user.HostelId)
            return Forbid();

        if (User.IsInRole("Porter") &&
            !User.IsInRole("ChiefPorter") &&
            !User.IsInRole("HostelAdministrator") &&
            issue.Block != user.Block)
            return Forbid();

        if ((User.IsInRole("Staff") || User.IsInRole("Worker")) &&
            !User.IsInRole("ChiefPorter") &&
            !User.IsInRole("HostelAdministrator") &&
            issue.AssignedToUserId != user.Id)
            return Forbid();

        bool isScopedPorter = User.IsInRole("Porter") && !User.IsInRole("ChiefPorter") && !User.IsInRole("HostelAdministrator");

        var assignees = await (
            from candidate in _context.Users
            join userRole in _context.UserRoles
                on candidate.Id equals userRole.UserId
            join role in _context.Roles
                on userRole.RoleId equals role.Id
            where candidate.HostelId == issue.HostelId
                && candidate.IsActive
                && (role.Name == "Porter" || role.Name == "Staff" || role.Name == "Worker")
                && ((role.Name == "Staff" && !isScopedPorter) || (role.Name == "Worker" && candidate.Block == issue.Block) || (role.Name == "Porter" && !isScopedPorter && candidate.Block == issue.Block))
            select new
            {
                candidate.Id,
                candidate.FullName,
                candidate.Block,
                role.Name
            }).ToListAsync();

        ViewBag.Assignees = assignees
            .GroupBy(candidate => candidate.Id)
            .Select(group => new SelectListItem
            {
                Value = group.Key,
                Text = group.First().FullName + " (" + string.Join(", ", group.Select(x => x.Name).Distinct()) + ")" +
                    (string.IsNullOrWhiteSpace(group.First().Block)
                        ? ""
                        : " · " + (new[] { "A", "B", "C" }.Contains(group.First().Block) ? "Block " : "") + group.First().Block)
            })
            .OrderBy(item => item.Text)
            .ToList();

        var history = await _context.IssueStatusHistories
            .Where(entry => entry.IssueId == issue.Id)
            .OrderByDescending(entry => entry.ChangedAt)
            .ToListAsync();

        var changerIds = history
            .Where(entry => !string.IsNullOrWhiteSpace(entry.ChangedByUserId))
            .Select(entry => entry.ChangedByUserId!)
            .Distinct()
            .ToList();

        var changerNames = await _context.Users
            .Where(account => changerIds.Contains(account.Id))
            .Select(account => new { account.Id, account.FullName, account.UserName })
            .ToDictionaryAsync(
                account => account.Id,
                account => !string.IsNullOrWhiteSpace(account.FullName)
                    ? account.FullName
                    : account.UserName ?? "Unknown user");

        ViewBag.StatusHistory = history.Select(entry => new
        {
            entry.PreviousStatus,
            entry.NewStatus,
            entry.ChangedAt,
            entry.Notes,
            entry.EvidenceImagePath,
            ChangedBy = entry.ChangedByUserId != null &&
                        changerNames.TryGetValue(entry.ChangedByUserId, out var name)
                            ? name
                            : "System / unknown user"
        }).ToList();

        return View(issue);
    }

    // ASSIGN A REPORT TO A PORTER OR STAFF MEMBER
    [Authorize(Roles = "HostelAdministrator,ChiefPorter,Porter")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AssignIssue(
        int id,
        string assignedToUserId,
        string? notes)
    {
        if (string.IsNullOrWhiteSpace(assignedToUserId))
            return BadRequest("Select a staff member to assign this report to.");

        var currentUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var currentUser = await _context.Users.FindAsync(currentUserId);
        var issue = await _context.Issues.FindAsync(id);

        if (currentUser is null || issue is null)
            return NotFound();

        if (issue.HostelId != currentUser.HostelId)
            return Forbid();

        if (User.IsInRole("Porter") &&
            !User.IsInRole("ChiefPorter") &&
            !User.IsInRole("HostelAdministrator") &&
            issue.Block != currentUser.Block)
            return Forbid();

        if (issue.Status == "Done")
            return BadRequest("A completed report cannot be reassigned.");

        var candidate = await _context.Users.FirstOrDefaultAsync(
            u => u.Id == assignedToUserId
                && u.HostelId == issue.HostelId
                && u.IsActive);

        if (candidate is null)
            return BadRequest("The selected account is inactive or belongs to another hostel.");

        var candidateRoles = await (
            from userRole in _context.UserRoles
            join role in _context.Roles on userRole.RoleId equals role.Id
            where userRole.UserId == candidate.Id
            select role.Name).ToListAsync();

        bool isScopedPorter = User.IsInRole("Porter") &&
            !User.IsInRole("ChiefPorter") &&
            !User.IsInRole("HostelAdministrator");

        if (isScopedPorter && !candidateRoles.Contains("Worker"))
            return BadRequest("Porters can assign reports only to Workers in their own block.");

        if (!candidateRoles.Contains("Staff") &&
            !candidateRoles.Contains("Worker") &&
            !candidateRoles.Contains("Porter"))
            return BadRequest("Reports can only be assigned to a Porter, staff member, or Worker account.");

        if ((candidateRoles.Contains("Porter") || candidateRoles.Contains("Worker")) &&
            candidate.Block != issue.Block)
            return BadRequest("The selected Porter or Worker is not assigned to this report's block.");

        var previousStatus = issue.Status;
        var previousAssigneeId = issue.AssignedToUserId;
        var now = DateTime.UtcNow;

        issue.AssignedToUserId = candidate.Id;
        issue.AssignedByUserId = currentUser.Id;
        issue.AssignedAt = now;
        issue.Status = "Assigned";
        issue.UpdatedAt = now;

        _context.IssueStatusHistories.Add(new IssueStatusHistory
        {
            IssueId = issue.Id,
            PreviousStatus = previousStatus,
            NewStatus = "Assigned",
            ChangedByUserId = currentUser.Id,
            ChangedAt = now,
            Notes = string.IsNullOrWhiteSpace(notes)
                ? "Assigned to " + candidate.FullName
                : "Assigned to " + candidate.FullName + ": " + notes.Trim()
        });

        if (!string.IsNullOrWhiteSpace(previousAssigneeId) &&
            previousAssigneeId != candidate.Id)
        {
            _context.Notifications.Add(new HostelFixNotification
            {
                UserId = previousAssigneeId,
                IssueId = issue.Id,
                Title = "Task reassigned",
                Message = $"Report {issue.Reference}: {issue.Title} has been reassigned to another team member.",
                CreatedAt = now
            });
        }

        _context.Notifications.Add(new HostelFixNotification
        {
            UserId = candidate.Id,
            IssueId = issue.Id,
            Title = "New task assigned",
            Message = $"You have been assigned report {issue.Reference}: {issue.Title}",
            CreatedAt = now
        });

        if (!string.IsNullOrWhiteSpace(issue.SubmittedByUserId) &&
            issue.SubmittedByUserId != candidate.Id)
        {
            _context.Notifications.Add(new HostelFixNotification
            {
                UserId = issue.SubmittedByUserId,
                IssueId = issue.Id,
                Title = "Report assigned",
                Message = $"Your report {issue.Reference}: {issue.Title} has been assigned.",
                CreatedAt = now
            });
        }

        await _context.SaveChangesAsync();

        TempData["AssignmentMessage"] = "Report assigned to " + candidate.FullName + ".";
        return RedirectToAction(nameof(Manage), new { id });
    }

    // READ-ONLY DETAILS FOR THE REPORTING USER
    [Authorize]
    public async Task<IActionResult> ReportDetails(int id)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
            return Challenge();

        var issue = await _context.Issues
            .FirstOrDefaultAsync(item =>
                item.Id == id && item.SubmittedByUserId == userId);

        if (issue is null)
            return NotFound();

        var history = await _context.IssueStatusHistories
            .Where(entry => entry.IssueId == issue.Id)
            .OrderByDescending(entry => entry.ChangedAt)
            .ToListAsync();

        var changerIds = history
            .Where(entry => !string.IsNullOrWhiteSpace(entry.ChangedByUserId))
            .Select(entry => entry.ChangedByUserId!)
            .Distinct()
            .ToList();

        var changerNames = await _context.Users
            .Where(account => changerIds.Contains(account.Id))
            .Select(account => new { account.Id, account.FullName, account.UserName })
            .ToDictionaryAsync(
                account => account.Id,
                account => !string.IsNullOrWhiteSpace(account.FullName)
                    ? account.FullName
                    : account.UserName ?? "Unknown user");

        ViewBag.StatusHistory = history.Select(entry => new
        {
            entry.PreviousStatus,
            entry.NewStatus,
            entry.ChangedAt,
            entry.Notes,
            entry.EvidenceImagePath,
            ChangedBy = entry.ChangedByUserId != null &&
                        changerNames.TryGetValue(entry.ChangedByUserId, out var name)
                            ? name
                            : "System / unknown user"
        }).ToList();

        return View(issue);
    }

// UPDATE REPORT STATUS, COMPLETION EVIDENCE, AND AUDIT HISTORY
    [Authorize(Roles = "HostelAdministrator,ChiefPorter,Porter,Staff,Worker")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(6 * 1024 * 1024)]
    public async Task<IActionResult> UpdateStatus(
        int id,
        string status,
        string? notes,
        IFormFile? completionImage)
    {
        if (string.IsNullOrWhiteSpace(status) ||
            !AllowedStatuses.Contains(status))
            return BadRequest("Invalid report status.");

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var user = await _context.Users.FindAsync(userId);
        var issue = await _context.Issues.FindAsync(id);

        if (user is null || issue is null)
            return NotFound();

        bool isHostelAdministrator = User.IsInRole("HostelAdministrator");
        bool isChief = User.IsInRole("ChiefPorter");
        bool isPorter = User.IsInRole("Porter");
        bool isStaff = User.IsInRole("Staff");
        bool isWorkerRole = User.IsInRole("Worker");
        bool canVerify = isHostelAdministrator || isChief;
        bool isWorker = !canVerify && (isPorter || isStaff || isWorkerRole);

        if (issue.HostelId != user.HostelId)
            return Forbid();

        if (isPorter && !isChief && !isHostelAdministrator &&
            issue.Block != user.Block)
            return Forbid();

        if (isWorker && issue.AssignedToUserId != user.Id)
            return Forbid();

        if (canVerify)
        {
            if (status == "Done" &&
                issue.Status != "Awaiting Verification" &&
                !string.IsNullOrWhiteSpace(issue.AssignedToUserId))
                return BadRequest("Assigned work must be submitted for verification before it can be marked Done.");

            if (status == "Returned for Rework" &&
                issue.Status != "Awaiting Verification")
                return BadRequest("Only work awaiting verification can be returned.");

            if (!new[] { "Assigned", "In Progress", "Awaiting Verification",
                         "Done", "Returned for Rework", "Pending", "Submitted",
                         "Resolved" }.Contains(status))
                return Forbid();
        }
        else
        {
            if (status != "In Progress" &&
                status != "Awaiting Verification")
                return Forbid();

            if (status == "In Progress" &&
                issue.Status != "Assigned" &&
                issue.Status != "Returned for Rework" &&
                issue.Status != "In Progress")
                return BadRequest("This task cannot be started from its current status.");

            if (status == "Awaiting Verification" &&
                issue.Status != "In Progress")
                return BadRequest("Start the task before submitting it for verification.");

            if (status == "Awaiting Verification" &&
                string.IsNullOrWhiteSpace(notes))
                return BadRequest("Add completion notes before requesting verification.");
        }

        if (notes?.Trim().Length > 500)
            return BadRequest("Notes cannot exceed 500 characters.");

        string? extension = null;

        if (completionImage is { Length: > 0 })
        {
            if (completionImage.Length > MaxImageSize)
                return BadRequest("The completion photo must be 5 MB or smaller.");

            extension = await GetImageExtensionAsync(completionImage);

            if (extension is null)
                return BadRequest("Upload a valid JPEG, PNG, or WebP completion photo.");
        }

        string? newImagePath = null;

        try
        {
            if (completionImage is { Length: > 0 } && extension is not null)
            {
                Directory.CreateDirectory(_uploadDirectory);
                string fileName = $"{Guid.NewGuid():N}{extension}";
                string fullPath = Path.Combine(_uploadDirectory, fileName);

                await using (var stream = new FileStream(
                    fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    await completionImage.CopyToAsync(stream);
                }

                newImagePath = $"/uploads/issues/{fileName}";
            }

            var previousStatus = issue.Status;

            if (previousStatus == status && newImagePath is null &&
                string.IsNullOrWhiteSpace(notes))
                return RedirectToAction(nameof(Manage), new { id });

            var now = DateTime.UtcNow;
            issue.Status = status;
            issue.UpdatedAt = now;

            if (!string.IsNullOrWhiteSpace(notes))
                issue.CompletionNotes = notes.Trim();

            if (newImagePath is not null)
                issue.CompletionImagePath = newImagePath;

            if (status == "Assigned")
                issue.AssignedAt = now;

            if (status == "Awaiting Verification")
                issue.CompletedAt = now;

            if (status == "Done")
            {
                issue.VerifiedAt = now;
                issue.VerifiedByUserId = user.Id;
                issue.CompletedAt ??= now;
            }

            if (status == "Returned for Rework")
            {
                issue.VerifiedAt = null;
                issue.VerifiedByUserId = null;
            }

            _context.IssueStatusHistories.Add(new IssueStatusHistory
            {
                IssueId = issue.Id,
                PreviousStatus = previousStatus,
                NewStatus = status,
                ChangedByUserId = user.Id,
                ChangedAt = now,
                Notes = string.IsNullOrWhiteSpace(notes)
                    ? null
                    : notes.Trim(),
                EvidenceImagePath = newImagePath
            });

            var notificationRecipients = new HashSet<string>();

            if (!string.IsNullOrWhiteSpace(issue.SubmittedByUserId))
                notificationRecipients.Add(issue.SubmittedByUserId);

            if (status == "Returned for Rework" &&
                !string.IsNullOrWhiteSpace(issue.AssignedToUserId))
                notificationRecipients.Add(issue.AssignedToUserId);

            foreach (var recipientId in notificationRecipients)
            {
                bool isWorkerReceivingRework =
                    status == "Returned for Rework" &&
                    recipientId == issue.AssignedToUserId;

                string title = status == "Done"
                    ? "Report completed"
                    : isWorkerReceivingRework
                        ? "Task returned for rework"
                        : status == "Returned for Rework"
                            ? "Report needs more work"
                            : "Report status updated";

                string message = isWorkerReceivingRework
                    ? $"Report {issue.Reference}: {issue.Title} was returned for rework. Check the review notes."
                    : $"Report {issue.Reference}: {issue.Title} is now marked '{status}'.";

                _context.Notifications.Add(new HostelFixNotification
                {
                    UserId = recipientId,
                    IssueId = issue.Id,
                    Title = title,
                    Message = message,
                    CreatedAt = now
                });
            }

            await _context.SaveChangesAsync();

            TempData["StatusMessage"] = status == "Done"
                ? "Work approved and marked Done."
                : status == "Returned for Rework"
                    ? "Work returned to the assigned worker for further action."
                    : "Report updated successfully.";

            return RedirectToAction(nameof(Manage), new { id });
        }
        catch
        {
            if (newImagePath is not null)
            {
                try
                {
                    var fullPath = Path.Combine(
                        _uploadDirectory,
                        Path.GetFileName(newImagePath));
                    if (System.IO.File.Exists(fullPath))
                        System.IO.File.Delete(fullPath);
                }
                catch
                {
                    // Preserve the original save error.
                }
            }

            throw;
        }
    }

    // REPORT DELETION RESTRICTED TO HOSTEL ADMINISTRATORS
    [Authorize(Roles = "HostelAdministrator,ChiefPorter")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult DeleteReport(int id)
    {
        var issue = _context.Issues.Find(id);

        if (issue is null)
            return NotFound();

        var currentUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var currentUser = _context.Users.Find(currentUserId);
        if (currentUser is null || issue.HostelId != currentUser.HostelId)
            return Forbid();

        string? imageToDelete = null;

        if (!string.IsNullOrWhiteSpace(issue.ImagePath))
        {
            const string imagePrefix = "/uploads/issues/";

            if (issue.ImagePath.StartsWith(imagePrefix, StringComparison.Ordinal))
            {
                string fileName = issue.ImagePath[imagePrefix.Length..];

                bool safeFileName =
                    !string.IsNullOrWhiteSpace(fileName) &&
                    fileName == Path.GetFileName(fileName) &&
                    !fileName.Contains((char)92) &&
                    !fileName.Contains('/') &&
                    new[] { ".jpg", ".png", ".webp" }
                        .Contains(Path.GetExtension(fileName), StringComparer.OrdinalIgnoreCase);

                if (safeFileName)
                {
                    string uploadDirectory = Path.GetFullPath(_uploadDirectory);
                    string fullPath = Path.GetFullPath(Path.Combine(uploadDirectory, fileName));
                    string expectedPrefix = uploadDirectory + Path.DirectorySeparatorChar;

                    if (fullPath.StartsWith(
                        expectedPrefix,
                        OperatingSystem.IsWindows()
                            ? StringComparison.OrdinalIgnoreCase
                            : StringComparison.Ordinal))
                    {
                        imageToDelete = fullPath;
                    }
                }
            }
        }

        _context.Issues.Remove(issue);
        _context.SaveChanges();

        if (imageToDelete is not null)
        {
            try
            {
                if (System.IO.File.Exists(imageToDelete))
                    System.IO.File.Delete(imageToDelete);
            }
            catch (IOException ex)
            {
                Console.Error.WriteLine($"Could not remove image for deleted report {id}: {ex.Message}");
            }
            catch (UnauthorizedAccessException ex)
            {
                Console.Error.WriteLine($"Permission denied removing image for deleted report {id}: {ex.Message}");
            }
        }

        return RedirectToAction(nameof(Admin));
    }

    // PRIVACY
    public IActionResult Privacy()
    {
        return View();
    }

    // ERROR
    [ResponseCache(
        Duration = 0,
        Location = ResponseCacheLocation.None,
        NoStore = true)]
    public IActionResult Error()
    {
        return View(new ErrorViewModel
        {
            RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier
        });
    }

    // Show only notifications belonging to the signed-in user.
    [Authorize]
    public async Task<IActionResult> Notifications()
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
            return Challenge();

        var notifications = await _context.Notifications
            .Where(n => n.UserId == userId)
            .OrderByDescending(n => n.CreatedAt)
            .ToListAsync();

        return View(notifications);
    }

    // Users can mark only their own notifications as read.
    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkNotificationRead(int id)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
            return Challenge();

        var notification = await _context.Notifications
            .FirstOrDefaultAsync(n => n.Id == id && n.UserId == userId);

        if (notification is null)
            return NotFound();

        notification.IsRead = true;
        await _context.SaveChangesAsync();

        return RedirectToAction(nameof(Notifications));
    }

}
