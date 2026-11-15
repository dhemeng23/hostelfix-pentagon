using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using campusfix.Data;
using campusfix.Models;

namespace campusfix.Controllers;

[Authorize(Roles = "HostelAdministrator,ChiefPorter")]
public class AccountManagementController : Controller
{
    private static readonly string[] AllowedStudentBlocks =
        { "A", "B", "C", "Kampala", "Dar Es Salaam", "Nairobi", "Addis Ababa" };

    private readonly UserManager<HostelFixUser> _userManager;
    private readonly RoleManager<IdentityRole> _roleManager;
    private readonly HostelFixContext _context;

    public AccountManagementController(
        UserManager<HostelFixUser> userManager,
        RoleManager<IdentityRole> roleManager,
        HostelFixContext context)
    {
        _userManager = userManager;
        _roleManager = roleManager;
        _context = context;
    }

    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var currentUser = await _userManager.GetUserAsync(User);
        if (currentUser is null) return Challenge();

        var usersQuery = _context.Users.AsNoTracking()
            .Where(u => u.HostelId == currentUser.HostelId);

        // This count is taken from the same HostelFixContext used by Identity.
        // It helps distinguish an empty account store from a display/filtering issue.
        ViewBag.AccountStoreConnected = await _context.Database.CanConnectAsync();
        if (ViewBag.AccountStoreConnected != true)
        {
            ViewBag.AccountStoreCount = 0;
            return View(new ManageAccountsViewModel
            {
                Students = new List<ManagedAccountViewModel>(),
                Staff = new List<ManagedAccountViewModel>()
            });
        }

        ViewBag.AccountStoreCount = await usersQuery.CountAsync();
        var users = await usersQuery.OrderBy(u => u.FullName).ToListAsync();
        var studentAccounts = new List<ManagedAccountViewModel>();
        var staffAccounts = new List<ManagedAccountViewModel>();

        foreach (var user in users)
        {
            var roles = (await _userManager.GetRolesAsync(user)).ToArray();
            var item = new ManagedAccountViewModel
            {
                Id = user.Id,
                FullName = user.FullName,
                Email = user.Email ?? user.UserName ?? "",
                PhoneNumber = user.PhoneNumber,
                Block = user.Block,
                RoomNumber = user.RoomNumber,
                HostelId = user.HostelId,
                IsActive = user.IsActive,
                Roles = roles
            };

            if (roles.Contains("Student", StringComparer.OrdinalIgnoreCase))
                studentAccounts.Add(item);
            if (roles.Any(role => new[] { "Porter", "Staff", "Worker", "HostelAdministrator", "ChiefPorter" }
                    .Contains(role, StringComparer.OrdinalIgnoreCase)))
                staffAccounts.Add(item);
        }

        return View(new ManageAccountsViewModel
        {
            Students = studentAccounts,
            Staff = staffAccounts
        });
    }

    [HttpGet]
    public IActionResult Create()
    {
        ViewBag.Roles = User.IsInRole("HostelAdministrator")
            ? new[] { "Student", "Porter", "Staff", "Worker", "ChiefPorter", "HostelAdministrator" }
            : new[] { "Student", "Porter", "Staff", "Worker" };
        return View(new CreateAccountViewModel());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(CreateAccountViewModel model)
    {
        var allowedRoles = User.IsInRole("HostelAdministrator")
            ? new[] { "Student", "Porter", "Staff", "Worker", "ChiefPorter", "HostelAdministrator" }
            : new[] { "Student", "Porter", "Staff", "Worker" };

        var canonicalRole = allowedRoles.FirstOrDefault(role =>
            string.Equals(role, model.Role?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (canonicalRole is null)
            ModelState.AddModelError(nameof(model.Role), "Select a valid account role.");
        else
            model.Role = canonicalRole;

        var workerJobTypes = new[] { "Security", "Cleaner", "Plumber", "Carpenter", "Electrician", "General Attendant" };

        var email = model.Email?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(email) &&
            (await _userManager.FindByEmailAsync(email) is not null ||
             await _userManager.FindByNameAsync(email) is not null))
            ModelState.AddModelError(nameof(model.Email), "An account already uses this email address.");

        var phoneNumber = string.IsNullOrWhiteSpace(model.PhoneNumber) ? null : model.PhoneNumber.Trim();
        if (phoneNumber is not null && !IsValidPhone(phoneNumber))
            ModelState.AddModelError(nameof(model.PhoneNumber), "Enter a valid mobile number.");
        else if (phoneNumber is not null)
        {
            var existingPhoneUsers = await _userManager.Users
                .Where(user => user.PhoneNumber != null)
                .ToListAsync();
            if (existingPhoneUsers.Any(user => NormalizePhone(user.PhoneNumber!) == NormalizePhone(phoneNumber)))
                ModelState.AddModelError(nameof(model.PhoneNumber), "An account already uses this phone number.");
        }

        if ((model.Role == "Student" || model.Role == "Porter") && string.IsNullOrWhiteSpace(model.Block))
            ModelState.AddModelError(nameof(model.Block), "Assign a block or area to this account.");

        if (model.Role == "Student")
        {
            if (!string.IsNullOrWhiteSpace(model.Block) &&
                !AllowedStudentBlocks.Contains(model.Block.Trim(), StringComparer.OrdinalIgnoreCase))
                ModelState.AddModelError(nameof(model.Block), "Select a valid student residential block or area.");

            if (string.IsNullOrWhiteSpace(model.RoomNumber))
                ModelState.AddModelError(nameof(model.RoomNumber), "Assign this student a room number.");
        }

        if (model.Role == "Worker")
        {
            var selectedJobType = workerJobTypes.FirstOrDefault(
                type => string.Equals(type, model.JobType?.Trim(), StringComparison.OrdinalIgnoreCase));

            if (selectedJobType is null)
                ModelState.AddModelError(nameof(model.JobType), "Select a valid worker job type.");
            else
                model.JobType = selectedJobType;
        }
        else
        {
            model.JobType = null;
        }

        if (model.Role != "Student" && model.Role != "Staff" && model.Role != "Porter" && model.Role != "Worker")
            model.Block = null;

        if (model.Role != "Student")
            model.RoomNumber = null;

        if (!ModelState.IsValid)
        {
            ViewBag.Roles = allowedRoles;
            return View(model);
        }

        if (!await _roleManager.RoleExistsAsync(model.Role))
        {
            ModelState.AddModelError(nameof(model.Role), $"The role '{model.Role}' is not initialized yet. Restart HostelFix and try again.");
            ViewBag.Roles = allowedRoles;
            return View(model);
        }

        var creator = await _userManager.GetUserAsync(User);
        if (creator is null) return Challenge();

        var user = new HostelFixUser
        {
            UserName = email,
            Email = email,
            PhoneNumber = phoneNumber,
            EmailConfirmed = false,
            PhoneNumberConfirmed = false,
            FullName = model.FullName.Trim(),
            Block = string.IsNullOrWhiteSpace(model.Block) ? null : model.Block.Trim(),
            RoomNumber = string.IsNullOrWhiteSpace(model.RoomNumber) ? null : model.RoomNumber.Trim(),
            JobType = model.JobType,
            HostelId = creator.HostelId,
            IsActive = true
        };

        var createResult = await _userManager.CreateAsync(user, model.Password);
        if (!createResult.Succeeded)
        {
            foreach (var error in createResult.Errors)
                ModelState.AddModelError("", error.Description);
            ViewBag.Roles = allowedRoles;
            return View(model);
        }

        var roleResult = await _userManager.AddToRoleAsync(user, model.Role);
        if (!roleResult.Succeeded)
        {
            await _userManager.DeleteAsync(user);
            foreach (var error in roleResult.Errors)
                ModelState.AddModelError("", error.Description);
            ViewBag.Roles = allowedRoles;
            return View(model);
        }

        TempData["AccountMessage"] = $"Account created for {user.FullName} ({model.Role}).";
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> EditRoom(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return BadRequest();

        var currentUser = await _userManager.GetUserAsync(User);
        var target = await _userManager.FindByIdAsync(id);
        if (currentUser is null || target is null) return NotFound();
        if (target.HostelId != currentUser.HostelId) return Forbid();

        var roles = await _userManager.GetRolesAsync(target);
        if (!roles.Contains("Student", StringComparer.OrdinalIgnoreCase)) return Forbid();

        ViewBag.StudentName = target.FullName;
        return View(new UpdateStudentRoomViewModel
        {
            Id = target.Id,
            Block = target.Block ?? "",
            RoomNumber = target.RoomNumber ?? ""
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EditRoom(UpdateStudentRoomViewModel model)
    {
        if (string.IsNullOrWhiteSpace(model.Id)) return BadRequest();

        var currentUser = await _userManager.GetUserAsync(User);
        var target = await _userManager.FindByIdAsync(model.Id);
        if (currentUser is null || target is null) return NotFound();
        if (target.HostelId != currentUser.HostelId) return Forbid();

        var roles = await _userManager.GetRolesAsync(target);
        if (!roles.Contains("Student", StringComparer.OrdinalIgnoreCase)) return Forbid();

        var block = model.Block?.Trim() ?? "";
        var roomNumber = model.RoomNumber?.Trim() ?? "";
        var canonicalBlock = AllowedStudentBlocks.FirstOrDefault(value =>
            string.Equals(value, block, StringComparison.OrdinalIgnoreCase));
        if (canonicalBlock is null)
            ModelState.AddModelError(nameof(model.Block), "Select a valid student residential block or area.");
        if (string.IsNullOrWhiteSpace(roomNumber))
            ModelState.AddModelError(nameof(model.RoomNumber), "Enter the student's room number.");

        if (!ModelState.IsValid)
        {
            ViewBag.StudentName = target.FullName;
            return View(model);
        }

        target.Block = canonicalBlock;
        target.RoomNumber = roomNumber;
        var updateResult = await _userManager.UpdateAsync(target);
        if (!updateResult.Succeeded)
        {
            foreach (var error in updateResult.Errors)
                ModelState.AddModelError(string.Empty, error.Description);
            ViewBag.StudentName = target.FullName;
            return View(model);
        }

        TempData["AccountMessage"] = $"Room assignment updated for {target.FullName}.";
        return RedirectToAction(nameof(Index));
    }

    private static bool IsValidPhone(string value)
    {
        var digits = new string(value.Where(char.IsDigit).ToArray());
        return digits.Length >= 7 && digits.Length <= 15;
    }

    private static string NormalizePhone(string value)
    {
        var digits = new string(value.Where(char.IsDigit).ToArray());
        if (digits.StartsWith("00")) digits = digits[2..];
        if (digits.Length == 10 && digits.StartsWith("0")) digits = "233" + digits[1..];
        return digits;
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return BadRequest();

        var currentUser = await _userManager.GetUserAsync(User);
        var target = await _userManager.FindByIdAsync(id);
        if (currentUser is null || target is null) return NotFound();

        if (currentUser.Id == target.Id)
        {
            TempData["AccountError"] = "You cannot delete the account you are currently using.";
            return RedirectToAction(nameof(Index));
        }

        if (target.HostelId != currentUser.HostelId)
            return Forbid();

        var targetRoles = await _userManager.GetRolesAsync(target);
        if (targetRoles.Contains("HostelAdministrator"))
        {
            if (!User.IsInRole("HostelAdministrator"))
                return Forbid();

            var hostelAccounts = await _context.Users
                .Where(account => account.HostelId == target.HostelId)
                .ToListAsync();
            var administratorCount = 0;
            foreach (var account in hostelAccounts)
            {
                if ((await _userManager.GetRolesAsync(account)).Contains("HostelAdministrator"))
                    administratorCount++;
            }

            if (administratorCount <= 1)
            {
                TempData["AccountError"] = "The last Hostel Administrator account cannot be deleted.";
                return RedirectToAction(nameof(Index));
            }
        }

        var notifications = await _context.Notifications.Where(n => n.UserId == target.Id).ToListAsync();
        _context.Notifications.RemoveRange(notifications);

        var affectedIssues = await _context.Issues
            .Where(i => i.SubmittedByUserId == target.Id || i.AssignedToUserId == target.Id ||
                        i.AssignedByUserId == target.Id || i.VerifiedByUserId == target.Id)
            .ToListAsync();
        foreach (var issue in affectedIssues)
        {
            if (issue.SubmittedByUserId == target.Id) issue.SubmittedByUserId = null;
            if (issue.AssignedByUserId == target.Id) issue.AssignedByUserId = null;
            if (issue.VerifiedByUserId == target.Id) issue.VerifiedByUserId = null;
            if (issue.AssignedToUserId == target.Id)
            {
                var previousStatus = issue.Status;
                issue.AssignedToUserId = null;
                issue.AssignedAt = null;
                if (issue.Status is "Assigned" or "In Progress" or "Awaiting Verification")
                {
                    issue.Status = "Pending";
                    _context.IssueStatusHistories.Add(new IssueStatusHistory
                    {
                        IssueId = issue.Id,
                        PreviousStatus = previousStatus,
                        NewStatus = "Pending",
                        ChangedByUserId = currentUser.Id,
                        ChangedAt = DateTime.UtcNow,
                        Notes = "The assigned account was deleted; this report was returned to the unassigned queue."
                    });
                }
            }
            issue.UpdatedAt = DateTime.UtcNow;
        }

        var histories = await _context.IssueStatusHistories
            .Where(h => h.ChangedByUserId == target.Id).ToListAsync();
        foreach (var history in histories) history.ChangedByUserId = null;

        await _context.SaveChangesAsync();
        var deleteResult = await _userManager.DeleteAsync(target);
        if (!deleteResult.Succeeded)
        {
            TempData["AccountError"] = "The account could not be deleted: " +
                string.Join("; ", deleteResult.Errors.Select(e => e.Description));
            return RedirectToAction(nameof(Index));
        }

        TempData["AccountMessage"] = $"Deleted account for {target.FullName}. Existing reports were preserved.";
        return RedirectToAction(nameof(Index));
    }
}
