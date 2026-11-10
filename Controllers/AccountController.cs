using System.Net;
using System.Net.Mail;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using campusfix.Models;

namespace campusfix.Controllers;

public class AccountController : Controller
{
    private readonly SignInManager<HostelFixUser> _signInManager;
    private readonly UserManager<HostelFixUser> _userManager;
    private readonly IConfiguration _configuration;
    private readonly ILogger<AccountController> _logger;

    public AccountController(
        SignInManager<HostelFixUser> signInManager,
        UserManager<HostelFixUser> userManager,
        IConfiguration configuration,
        ILogger<AccountController> logger)
    {
        _signInManager = signInManager;
        _userManager = userManager;
        _configuration = configuration;
        _logger = logger;
    }

    [HttpGet]
    public async Task<IActionResult> Login(string accountType = "Student", string? returnUrl = null)
    {
        if (User.Identity?.IsAuthenticated == true)
            return await RoleLandingAsync(returnUrl);

        ViewBag.ReturnUrl = returnUrl;
        ViewBag.AccountType = NormalizeAccountType(accountType);
        return View();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("admin-login")]
    public async Task<IActionResult> Login(
        string username, string password, string accountType = "Student", string? returnUrl = null)
    {
        ViewBag.ReturnUrl = returnUrl;
        ViewBag.AccountType = NormalizeAccountType(accountType);

        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
        {
            ModelState.AddModelError(string.Empty, "Enter your username and password.");
            return View();
        }

        var user = await FindUserForLoginAsync(username.Trim());
        if (user is null || !user.IsActive)
        {
            ModelState.AddModelError(string.Empty, "Those sign-in details could not be verified.");
            return View();
        }

        var roles = await _userManager.GetRolesAsync(user);
        bool isStudentChoice = NormalizeAccountType(accountType) == "Student";
        bool roleMatches = isStudentChoice
            ? roles.Contains("Student", StringComparer.OrdinalIgnoreCase)
            : roles.Any(role => new[] { "Staff", "Porter", "ChiefPorter", "Worker", "HostelAdministrator" }
                .Contains(role, StringComparer.OrdinalIgnoreCase));

        if (!roleMatches)
        {
            ModelState.AddModelError(string.Empty, "Those sign-in details could not be verified for the selected account type.");
            return View();
        }

        var result = await _signInManager.PasswordSignInAsync(
            user, password, isPersistent: false, lockoutOnFailure: true);

        if (result.Succeeded)
            return await RoleLandingAsync(returnUrl);

        ModelState.AddModelError(string.Empty, "Those sign-in details could not be verified.");
        return View();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await _signInManager.SignOutAsync();
        return RedirectToAction(nameof(Login));
    }

    [HttpGet]
    public IActionResult ForgotPassword() => View();

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("admin-login")]
    public async Task<IActionResult> ForgotPassword(string email)
    {
        // Always show the same result so this endpoint cannot be used to discover accounts.
        const string genericMessage = "If an active account has that email address, password-reset instructions will be sent.";
        if (!string.IsNullOrWhiteSpace(email))
        {
            var user = await _userManager.FindByEmailAsync(email.Trim());
            if (user is not null && user.IsActive && !string.IsNullOrWhiteSpace(user.Email))
            {
                var token = await _userManager.GeneratePasswordResetTokenAsync(user);
                var callbackUrl = Url.Action(
                    nameof(ResetPassword), "Account",
                    new { userId = user.Id, token }, Request.Scheme);

                if (!string.IsNullOrWhiteSpace(callbackUrl))
                {
                    try
                    {
                        await SendResetEmailAsync(user.Email, callbackUrl);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Password-reset email could not be sent. Configure Email:SmtpHost, Email:Port, Email:Username, Email:Password, Email:From and Email:EnableSsl.");
                    }
                }
            }
        }

        TempData["PasswordResetMessage"] = genericMessage;
        return RedirectToAction(nameof(ForgotPassword));
    }

    [HttpGet]
    public IActionResult ResetPassword(string? userId = null, string? token = null)
    {
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(token))
            return RedirectToAction(nameof(ForgotPassword));

        ViewBag.UserId = userId;
        ViewBag.Token = token;
        return View();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResetPassword(string userId, string token, string password, string confirmPassword)
    {
        ViewBag.UserId = userId;
        ViewBag.Token = token;
        if (string.IsNullOrWhiteSpace(password) || password.Length < 8)
            ModelState.AddModelError(nameof(password), "Use a password with at least eight characters.");
        if (!string.Equals(password, confirmPassword, StringComparison.Ordinal))
            ModelState.AddModelError(nameof(confirmPassword), "The passwords do not match.");

        if (!ModelState.IsValid)
            return View();

        var user = await _userManager.FindByIdAsync(userId);
        if (user is null || !user.IsActive)
            return RedirectToAction(nameof(ForgotPassword));

        var result = await _userManager.ResetPasswordAsync(user, token, password);
        if (!result.Succeeded)
        {
            foreach (var error in result.Errors)
                ModelState.AddModelError(string.Empty, error.Description);
            return View();
        }

        TempData["LoginMessage"] = "Your password has been reset. Sign in with your new password.";
        return RedirectToAction(nameof(Login));
    }

    private async Task SendResetEmailAsync(string to, string callbackUrl)
    {
        string host = _configuration["Email:SmtpHost"] ?? string.Empty;
        string from = _configuration["Email:From"] ?? string.Empty;
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(from))
            throw new InvalidOperationException("Email SMTP settings are not configured.");

        int port = int.TryParse(_configuration["Email:Port"], out var parsedPort) ? parsedPort : 587;
        bool enableSsl = !bool.TryParse(_configuration["Email:EnableSsl"], out var parsedSsl) || parsedSsl;
        using var message = new MailMessage(from, to)
        {
            Subject = "Reset your HostelFix password",
            Body = $"We received a request to reset your HostelFix password. Use this link to choose a new password:\n\n{callbackUrl}\n\nIf you did not request this, you can ignore this email.",
            IsBodyHtml = false
        };
        using var client = new SmtpClient(host, port) { EnableSsl = enableSsl };
        string? username = _configuration["Email:Username"];
        string? password = _configuration["Email:Password"];
        if (!string.IsNullOrWhiteSpace(username))
            client.Credentials = new NetworkCredential(username, password ?? string.Empty);
        await client.SendMailAsync(message);
    }

    private async Task<IActionResult> RoleLandingAsync(string? returnUrl)
    {
        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            return Redirect(returnUrl);
        var user = await _userManager.GetUserAsync(User);
        if (user is null) return RedirectToAction(nameof(Login));
        var roles = await _userManager.GetRolesAsync(user);
        return roles.Contains("Student")
            ? RedirectToAction("Index", "Home")
            : RedirectToAction("Admin", "Home");
    }

    private async Task<HostelFixUser?> FindUserForLoginAsync(string login)
    {
        var user = await _userManager.FindByNameAsync(login)
            ?? await _userManager.FindByEmailAsync(login);
        if (user is not null || !IsValidPhone(login))
            return user;

        var normalizedPhone = NormalizePhone(login);
        var candidates = await _userManager.Users
            .Where(account => account.PhoneNumber != null || account.UserName != null)
            .ToListAsync();
        return candidates.FirstOrDefault(account =>
            (!string.IsNullOrWhiteSpace(account.PhoneNumber) && NormalizePhone(account.PhoneNumber) == normalizedPhone) ||
            (!string.IsNullOrWhiteSpace(account.UserName) && NormalizePhone(account.UserName) == normalizedPhone));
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

    private static string NormalizeAccountType(string? value) =>
        string.Equals(value, "Staff", StringComparison.OrdinalIgnoreCase) ? "Staff" : "Student";

}
