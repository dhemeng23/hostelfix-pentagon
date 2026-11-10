using System.Security.Cryptography;
using System.Text;
using System.Net;
using System.Net.Mail;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using campusfix.Models;

namespace campusfix.Controllers;

public class RegistrationController : Controller
{
    private const string Prefix = "HostelFix.Registration.";
    private static readonly TimeSpan OtpLifetime = TimeSpan.FromMinutes(10);
    private const int MaximumAttempts = 5;

    private readonly UserManager<HostelFixUser> _userManager;
    private readonly SignInManager<HostelFixUser> _signInManager;
    private readonly IConfiguration _configuration;
    private readonly IWebHostEnvironment _environment;
    private readonly ILogger<RegistrationController> _logger;

    public RegistrationController(
        UserManager<HostelFixUser> userManager,
        SignInManager<HostelFixUser> signInManager,
        IConfiguration configuration,
        IWebHostEnvironment environment,
        ILogger<RegistrationController> logger)
    {
        _userManager = userManager;
        _signInManager = signInManager;
        _configuration = configuration;
        _environment = environment;
        _logger = logger;
    }

    [HttpGet]
    public IActionResult Register()
    {
        ClearRegistrationSession();
        return View(new RegistrationStartViewModel());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("admin-login")]
    public async Task<IActionResult> Start(RegistrationStartViewModel model)
    {
        if (!ModelState.IsValid)
            return View("Register", model);

        var contact = model.Contact.Trim();
        var isDevelopment = _environment.IsDevelopment();

        if (!IsValidEmail(contact) && !(isDevelopment && IsValidPhone(contact)))
        {
            ModelState.AddModelError(nameof(model.Contact),
                isDevelopment
                    ? "Enter a valid email address or phone number."
                    : "Enter a valid email address.");
            return View("Register", model);
        }

        if (!isDevelopment && string.IsNullOrWhiteSpace(model.FullName))
        {
            ModelState.AddModelError(nameof(model.FullName), "Enter your full name.");
            return View("Register", model);
        }

        var existingUser = await FindExistingAccountAsync(contact);
        if (existingUser is not null)
        {
            var contactType = contact.Contains('@') ? "email address" : "phone number";
            ModelState.AddModelError(nameof(model.Contact),
                $"An account already exists with this {contactType}. Please sign in instead.");
            return View("Register", model);
        }

        var records = _configuration.GetSection("DevelopmentRegistration:Records")
            .Get<List<DevelopmentRegistrationRecord>>() ?? new();
        var record = isDevelopment
            ? records.FirstOrDefault(r => ContactsMatch(r.Contact, contact))
            : null;

        if (isDevelopment && (record is null || !IsAllowedDemoRole(record.Role)))
        {
            ModelState.AddModelError("", "We could not verify those details. Check them and try again.");
            return View("Register", model);
        }

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var fullName = record?.FullName ?? model.FullName!.Trim();
        var role = record?.Role ?? "Student";
        var block = record?.Block ?? "";
        var hostelId = record?.HostelId ?? "pentagon";

        if (!isDevelopment)
        {
            try
            {
                await SendVerificationEmailAsync(contact, fullName, code);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Registration verification email could not be sent.");
                ModelState.AddModelError("", "We could not send a verification code right now. Please try again later.");
                return View("Register", model);
            }
        }

        HttpContext.Session.SetString(Prefix + "Contact", record?.Contact.Trim() ?? contact);
        HttpContext.Session.SetString(Prefix + "FullName", fullName);
        HttpContext.Session.SetString(Prefix + "Block", block);
        HttpContext.Session.SetString(Prefix + "Role", role);
        HttpContext.Session.SetString(Prefix + "HostelId", hostelId);
        HttpContext.Session.SetString(Prefix + "OtpHash", HashCode(code));
        HttpContext.Session.SetString(Prefix + "OtpExpiry",
            DateTimeOffset.UtcNow.Add(OtpLifetime).ToUnixTimeSeconds().ToString());
        HttpContext.Session.SetInt32(Prefix + "Attempts", 0);
        HttpContext.Session.SetInt32(Prefix + "Verified", 0);

        if (isDevelopment)
        {
            // Local demo only: show the simulated code without sending email or SMS.
            TempData["DevelopmentOtp"] = code;
            TempData["DevelopmentOtpNotice"] =
                "DEVELOPMENT DEMO ONLY: This simulated code was not sent by SMS or email.";
            _logger.LogInformation(
                "Development registration OTP generated for test contact {Contact}. No message was sent.",
                MaskContact(contact));
        }

        return RedirectToAction(nameof(Verify));
    }

    [HttpGet]
    public IActionResult Verify()
    {
        if (string.IsNullOrEmpty(HttpContext.Session.GetString(Prefix + "OtpHash")))
            return RedirectToAction(nameof(Register));

        ViewBag.DevelopmentOtp = TempData["DevelopmentOtp"];
        ViewBag.DevelopmentOtpNotice = TempData["DevelopmentOtpNotice"];
        return View(new RegistrationVerifyViewModel());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("admin-login")]
    public IActionResult Verify(RegistrationVerifyViewModel model)
    {
        var expectedHash = HttpContext.Session.GetString(Prefix + "OtpHash");
        var expiryText = HttpContext.Session.GetString(Prefix + "OtpExpiry");

        if (string.IsNullOrEmpty(expectedHash) ||
            !long.TryParse(expiryText, out var expiry) ||
            DateTimeOffset.UtcNow.ToUnixTimeSeconds() > expiry)
        {
            ClearRegistrationSession();
            ModelState.AddModelError("", "Your verification code has expired. Please start again.");
            return View(model);
        }

        var attempts = HttpContext.Session.GetInt32(Prefix + "Attempts") ?? 0;

        if (attempts >= MaximumAttempts)
        {
            ClearRegistrationSession();
            ModelState.AddModelError("", "Too many attempts. Please start registration again.");
            return View(model);
        }

        if (!ModelState.IsValid ||
            !CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(expectedHash),
                Encoding.UTF8.GetBytes(HashCode(model.Code))))
        {
            attempts++;
            HttpContext.Session.SetInt32(Prefix + "Attempts", attempts);

            ModelState.AddModelError("", "That code is incorrect. Please try again.");
            return View(model);
        }

        HttpContext.Session.SetInt32(Prefix + "Verified", 1);
        HttpContext.Session.Remove(Prefix + "OtpHash");
        return RedirectToAction(nameof(Complete));
    }

    [HttpGet]
    public IActionResult Complete()
    {
        if (HttpContext.Session.GetInt32(Prefix + "Verified") != 1)
            return RedirectToAction(nameof(Register));

        ViewBag.FullName = HttpContext.Session.GetString(Prefix + "FullName");
        ViewBag.Contact = HttpContext.Session.GetString(Prefix + "Contact");
        ViewBag.Block = HttpContext.Session.GetString(Prefix + "Block");

        return View(new RegistrationCompleteViewModel());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("admin-login")]
    public async Task<IActionResult> Complete(RegistrationCompleteViewModel model)
    {
        if (HttpContext.Session.GetInt32(Prefix + "Verified") != 1)
            return RedirectToAction(nameof(Register));

        if (!ModelState.IsValid)
        {
            ViewBag.FullName = HttpContext.Session.GetString(Prefix + "FullName");
            ViewBag.Contact = HttpContext.Session.GetString(Prefix + "Contact");
            ViewBag.Block = HttpContext.Session.GetString(Prefix + "Block");
            return View(model);
        }

        var contact = HttpContext.Session.GetString(Prefix + "Contact");
        var fullName = HttpContext.Session.GetString(Prefix + "FullName");
        var role = HttpContext.Session.GetString(Prefix + "Role");
        var block = HttpContext.Session.GetString(Prefix + "Block");
        var hostelId = HttpContext.Session.GetString(Prefix + "HostelId");

        if (string.Equals(role, "Security", StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrWhiteSpace(block))
        {
            ModelState.AddModelError(string.Empty, "The Security worker account needs an assigned block before it can be created.");
            ViewBag.FullName = fullName;
            ViewBag.Contact = contact;
            ViewBag.Block = block;
            return View(model);
        }

        if (string.IsNullOrWhiteSpace(contact) ||
            string.IsNullOrWhiteSpace(fullName) ||
            string.IsNullOrWhiteSpace(role) ||
            !IsAllowedDemoRole(role))
        {
            ClearRegistrationSession();
            return RedirectToAction(nameof(Register));
        }

        if (await FindExistingAccountAsync(contact) is not null)
        {
            ClearRegistrationSession();
            var contactType = contact.Contains('@') ? "email address" : "phone number";
            TempData["LoginMessage"] =
                $"An account already exists with this {contactType}. Please sign in.";
            return RedirectToAction("Login", "Account");
        }

        var isEmail = contact.Contains('@');

        var user = new HostelFixUser
        {
            UserName = contact,
            Email = isEmail ? contact : null,
            PhoneNumber = isEmail ? null : contact,
            EmailConfirmed = isEmail,
            PhoneNumberConfirmed = !isEmail,
            FullName = fullName,
            Block = string.IsNullOrWhiteSpace(block) ? null : block,
            JobType = string.Equals(role, "Security", StringComparison.OrdinalIgnoreCase) ? "Security" : null,
            HostelId = string.IsNullOrWhiteSpace(hostelId) ? "pentagon" : hostelId,
            IsActive = true
        };

        var createResult = await _userManager.CreateAsync(user, model.Password);

        if (!createResult.Succeeded)
        {
            foreach (var error in createResult.Errors)
                ModelState.AddModelError("", error.Description);

            ViewBag.FullName = fullName;
            ViewBag.Contact = contact;
            ViewBag.Block = block;
            return View(model);
        }

        var roleToAssign = string.Equals(role, "Security", StringComparison.OrdinalIgnoreCase) ? "Worker" : role;
        var roleResult = await _userManager.AddToRoleAsync(user, roleToAssign);

        if (!roleResult.Succeeded)
        {
            await _userManager.DeleteAsync(user);

            foreach (var error in roleResult.Errors)
                ModelState.AddModelError("", error.Description);

            ViewBag.FullName = fullName;
            ViewBag.Contact = contact;
            ViewBag.Block = block;
            return View(model);
        }

        await _signInManager.SignInAsync(user, isPersistent: false);
        ClearRegistrationSession();

        return role == "Student"
            ? RedirectToAction("Index", "Home")
            : RedirectToAction("Admin", "Home");
    }

    private async Task<HostelFixUser?> FindExistingAccountAsync(string contact)
    {
        if (contact.Contains('@'))
        {
            return await _userManager.FindByEmailAsync(contact)
                ?? await _userManager.FindByNameAsync(contact);
        }

        var normalizedPhone = NormalizePhone(contact);

        var phoneUsers = await _userManager.Users
            .Where(user => user.PhoneNumber != null)
            .ToListAsync();

        return phoneUsers.FirstOrDefault(user =>
            NormalizePhone(user.PhoneNumber!) == normalizedPhone)
            ?? await _userManager.FindByNameAsync(contact);
    }

    private static bool IsValidEmail(string contact)
    {
        try
        {
            var address = new MailAddress(contact);
            return address.Address.Equals(contact, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static bool IsValidPhone(string contact)
    {
        var digits = new string(contact.Where(char.IsDigit).ToArray());
        return digits.Length >= 7 && digits.Length <= 15;
    }

    private async Task SendVerificationEmailAsync(string to, string fullName, string code)
    {
        string host = _configuration["Email:SmtpHost"] ?? "";
        string from = _configuration["Email:From"] ?? "";
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(from))
            throw new InvalidOperationException("Registration email settings are not configured.");

        int port = int.TryParse(_configuration["Email:Port"], out var parsedPort) ? parsedPort : 587;
        bool enableSsl = !bool.TryParse(_configuration["Email:EnableSsl"], out var parsedSsl) || parsedSsl;
        using var message = new MailMessage(from, to)
        {
            Subject = "Your HostelFix verification code",
            Body = $"Hello {fullName},\n\nYour HostelFix verification code is {code}. It expires in 10 minutes.\n\nIf you did not request this code, you can ignore this message.",
            IsBodyHtml = false
        };
        using var client = new SmtpClient(host, port) { EnableSsl = enableSsl };
        string? username = _configuration["Email:Username"];
        string? password = _configuration["Email:Password"];
        if (!string.IsNullOrWhiteSpace(username))
            client.Credentials = new NetworkCredential(username, password);
        await client.SendMailAsync(message);
    }

    private static bool ContactsMatch(string registered, string supplied)
    {
        if (registered.Contains('@') || supplied.Contains('@'))
            return string.Equals(registered.Trim(), supplied.Trim(),
                StringComparison.OrdinalIgnoreCase);

        return NormalizePhone(registered) == NormalizePhone(supplied);
    }

    private static string NormalizePhone(string phone)
    {
        var digits = new string(phone.Where(char.IsDigit).ToArray());

        if (digits.StartsWith("00"))
            digits = digits[2..];

        // Treat Ghanaian local numbers and +233 numbers as equivalent.
        if (digits.Length == 10 && digits.StartsWith("0"))
            digits = "233" + digits[1..];

        return digits;
    }

    private void ClearRegistrationSession()
    {
        foreach (var key in new[]
        {
            "Contact", "FullName", "Block", "Role", "HostelId",
            "OtpHash", "OtpExpiry", "Attempts", "Verified"
        })
        {
            HttpContext.Session.Remove(Prefix + key);
        }
    }

    private static bool IsAllowedDemoRole(string role) =>
        new[] { "Student", "Staff", "Porter", "Security", "ChiefPorter" }
            .Contains(role, StringComparer.OrdinalIgnoreCase);

    private static string HashCode(string code) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code)));

    private static string MaskContact(string contact)
    {
        if (contact.Contains('@'))
        {
            var parts = contact.Split('@', 2);
            return parts[0].Length <= 2
                ? "***@" + parts[1]
                : parts[0][..2] + "***@" + parts[1];
        }

        return contact.Length <= 4 ? "****" : "****" + contact[^4..];
    }
}
