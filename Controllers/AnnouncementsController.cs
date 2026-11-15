using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using campusfix.Data;
using campusfix.Models;

namespace campusfix.Controllers;

public class AnnouncementsController : Controller
{
    private readonly HostelFixContext _context;

    public AnnouncementsController(HostelFixContext context)
    {
        _context = context;
    }

    [AllowAnonymous]
    [HttpGet]
    public async Task<IActionResult> Index(bool compose = false, int? editId = null, string? view = null)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var user = string.IsNullOrWhiteSpace(userId)
            ? null
            : await _context.Users.FindAsync(userId);
        var hostelId = user?.HostelId ?? "pentagon";
        var isAdministrator = User.Identity?.IsAuthenticated == true && User.IsInRole("HostelAdministrator");
        var viewMode = string.Equals(view, "sent", StringComparison.OrdinalIgnoreCase) && isAdministrator
            ? "sent"
            : "all";

        var model = new AnnouncementPageViewModel
        {
            IsAdministrator = isAdministrator,
            ShowForm = isAdministrator && (compose || editId.HasValue),
            ShowPublicList = viewMode == "all",
            ViewMode = viewMode,
            PublishedAnnouncements = await _context.Announcements.AsNoTracking()
                .Where(item => item.HostelId == hostelId && item.Status == "Published")
                .OrderByDescending(item => item.PublishedAt)
                .ThenByDescending(item => item.CreatedAt)
                .ToListAsync()
        };

        if (isAdministrator && user is not null)
        {
            model.MyAnnouncements = await _context.Announcements.AsNoTracking()
                .Where(item => item.HostelId == hostelId && item.CreatedByUserId == user.Id)
                .OrderByDescending(item => item.UpdatedAt)
                .ToListAsync();

            if (editId.HasValue)
            {
                var announcement = await _context.Announcements.AsNoTracking()
                    .FirstOrDefaultAsync(item => item.Id == editId.Value &&
                        item.HostelId == hostelId && item.CreatedByUserId == user.Id);
                if (announcement is null) return NotFound();
                model.Form = new AnnouncementFormViewModel
                {
                    Id = announcement.Id,
                    Title = announcement.Title,
                    Content = announcement.Content
                };
            }
        }

        return View(model);
    }

    [Authorize(Roles = "HostelAdministrator")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save([Bind(Prefix = "Form")] AnnouncementFormViewModel model, string submitAction)
    {
        var publish = string.Equals(submitAction, "publish", StringComparison.OrdinalIgnoreCase);
        if (!publish && !string.Equals(submitAction, "draft", StringComparison.OrdinalIgnoreCase))
            return BadRequest();

        if (publish)
        {
            if (string.IsNullOrWhiteSpace(model.Title))
                ModelState.AddModelError("Form.Title", "Enter a title before publishing.");
            if (string.IsNullOrWhiteSpace(model.Content))
                ModelState.AddModelError("Form.Content", "Enter a message before publishing.");
        }

        if (!ModelState.IsValid)
        {
            var formUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(formUserId)) return Challenge();
            var formUser = await _context.Users.FindAsync(formUserId);
            if (formUser is null || !formUser.IsActive) return Forbid();

            var page = new AnnouncementPageViewModel
            {
                IsAdministrator = true,
                ShowForm = true,
                ShowPublicList = false,
                ViewMode = "sent",
                Form = model,
                MyAnnouncements = await _context.Announcements.AsNoTracking()
                    .Where(item => item.HostelId == formUser.HostelId && item.CreatedByUserId == formUser.Id)
                    .OrderByDescending(item => item.UpdatedAt)
                    .ToListAsync()
            };
            return View("Index", page);
        }

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId)) return Challenge();
        var user = await _context.Users.FindAsync(userId);
        if (user is null || !user.IsActive) return Forbid();

        HostelAnnouncement announcement;
        if (model.Id > 0)
        {
            var existing = await _context.Announcements.FirstOrDefaultAsync(item =>
                item.Id == model.Id && item.HostelId == user.HostelId && item.CreatedByUserId == user.Id);
            if (existing is null) return NotFound();
            announcement = existing;
        }
        else
        {
            announcement = new HostelAnnouncement
            {
                CreatedByUserId = user.Id,
                HostelId = user.HostelId,
                CreatedAt = DateTime.UtcNow
            };
            _context.Announcements.Add(announcement);
        }

        var now = DateTime.UtcNow;
        announcement.Title = model.Title?.Trim() ?? "";
        announcement.Content = model.Content?.Trim() ?? "";
        announcement.Status = publish ? "Published" : "Draft";
        announcement.UpdatedAt = now;
        announcement.PublishedAt = publish ? announcement.PublishedAt ?? now : null;
        await _context.SaveChangesAsync();

        TempData["AnnouncementMessage"] = publish ? "Announcement published." : "Draft saved.";
        return RedirectToAction(nameof(Index), new { view = "sent" });
    }

    [Authorize(Roles = "HostelAdministrator")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId)) return Challenge();
        var user = await _context.Users.FindAsync(userId);
        if (user is null || !user.IsActive) return Forbid();

        var announcement = await _context.Announcements.FirstOrDefaultAsync(item =>
            item.Id == id && item.HostelId == user.HostelId && item.CreatedByUserId == user.Id);
        if (announcement is null) return NotFound();

        _context.Announcements.Remove(announcement);
        await _context.SaveChangesAsync();
        TempData["AnnouncementMessage"] = "Announcement deleted.";
        return RedirectToAction(nameof(Index), new { view = "sent" });
    }
}
