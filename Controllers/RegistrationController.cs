using System.Security.Cryptography;
using System.Text;
using System.Net;
using System.Net.Mail;
using System.Net.Http.Headers;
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
    private readonly IHttpClientFactory _httpClientFactory;

    public RegistrationController(
        UserManager<HostelFixUser> userManager,
        SignInManager<HostelFixUser> signInManager,
        IConfiguration configuration,
        IWebHostEnvironment environment,
        ILogger<RegistrationController> logger,
        IHttpClientFactory httpClientFactory)
    {
        _userManager = userManager;
        _signInManager = signInManager;
        _configuration = configuration;
        _environment = environment;
        _logger = logger;
        _httpClientFactory = httpClientFactory;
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
        bool isEmail = IsValidEmail(contact);

        if (!IsValidEmail(contact) && !IsValidPhone(contact))
        {
            ModelState.AddModelError(nameof(model.Contact),
                "Enter a valid email address or mobile number.");
            return View("Register", model);
        }

        var registeredUser = await FindRegistrationUserAsync(contact);
        var records = _configuration.GetSection("DevelopmentRegistration:Records")
            .Get<List<DevelopmentRegistrationRecord>>() ?? new();
        var demoRecord = isDevelopment && registeredUser is null
            ? records.FirstOrDefault(r => ContactsMatch(r.Contact, contact))
            : null;

        if ((registeredUser is null && demoRecord is null) ||
            (demoRecord is not null && !IsAllowedDemoRole(demoRecord.Role)))
        {
            ModelState.AddModelError("", "We couldn’t find an eligible Student record for those details. Use the email or mobile number on your Pentagon Hostel record, or contact the hostel administrator.");
            return View("Register", model);
        }

        IList<string> registeredRoles = registeredUser is null
            ? new List<string>()
            : await _userManager.GetRolesAsync(registeredUser);
        if (registeredUser is not null &&
            (!registeredUser.IsActive || !IsEligibleRegistrationRole(registeredRoles)))
        {
            ModelState.AddModelError("", "We couldn’t find an eligible Student record for those details. Use the email or mobile number on your Pentagon Hostel record, or contact the hostel administrator.");
            return View("Register", model);
        }

        var role = registeredUser is null
            ? demoRecord!.Role
            : "Student";
        var block = registeredUser?.Block ?? demoRecord?.Block ?? "";
        var roomNumber = registeredUser?.RoomNumber ?? demoRecord?.RoomNumber ?? "";
        if (string.Equals(role, "Student", StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrWhiteSpace(block) || string.IsNullOrWhiteSpace(roomNumber)))
        {
            ModelState.AddModelError("", "Your Pentagon Hostel block and room assignment is missing. Contact the hostel administrator before signing up.");
            return View("Register", model);
        }

        if (registeredUser is not null &&
            ((isEmail && registeredUser.EmailConfirmed) ||
             (!isEmail && registeredUser.PhoneNumberConfirmed)))
        {
            var contactType = isEmail ? "email address" : "mobile number";
            ModelState.AddModelError(nameof(model.Contact),
                $"An account already exists with this {contactType}. Please sign in.");
            return View("Register", model);
        }

        if (!isEmail && !isDevelopment && !IsSmsConfigured())
        {
            ModelState.AddModelError("", "Phone verification is not set up yet. Use the email address on your Pentagon Hostel record.");
            return View("Register", model);
        }

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var canonicalContact = registeredUser is null
            ? demoRecord!.Contact.Trim()
            : isEmail
                ? registeredUser.Email ?? registeredUser.UserName ?? contact
                : registeredUser.PhoneNumber ?? registeredUser.UserName ?? contact;
        var fullName = registeredUser?.FullName ?? demoRecord!.FullName;
        var hostelId = registeredUser?.HostelId ?? demoRecord?.HostelId ?? "pentagon";

        if (!isDevelopment)
        {
            try
            {
                if (isEmail)
                {
                    if (!IsValidEmail(canonicalContact))
                        throw new InvalidOperationException("The account does not have a valid registered email address.");
                    await SendVerificationEmailAsync(canonicalContact, fullName, code);
                }
                else
                {
                    if (!IsValidPhone(canonicalContact))
                        throw new InvalidOperationException("The account does not have a valid registered mobile number.");
                    await SendVerificationSmsAsync(canonicalContact, code);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Registration verification code could not be sent.");
                ModelState.AddModelError("", "We could not send a verification code right now. Please try again later.");
                return View("Register", model);
            }
        }

        HttpContext.Session.SetString(Prefix + "Contact", canonicalContact);
        HttpContext.Session.SetString(Prefix + "FullName", fullName);
        HttpContext.Session.SetString(Prefix + "Block", block);
        HttpContext.Session.SetString(Prefix + "RoomNumber", roomNumber);
        HttpContext.Session.SetString(Prefix + "Role", role);
        HttpContext.Session.SetString(Prefix + "HostelId", hostelId);
        HttpContext.Session.SetString(Prefix + "UserId", registeredUser?.Id ?? "");
        HttpContext.Session.SetString(Prefix + "Channel", isEmail ? "email" : "sms");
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
                MaskContact(canonicalContact));
        }

        return RedirectToAction(nameof(Verify));
    }

    [HttpGet]
    public IActionResult Verify()
    {
        if (string.IsNullOrEmpty(HttpContext.Session.GetString(Prefix + "OtpHash")))
            return RedirectToAction(nameof(Register));

        ViewBag.VerificationChannel = HttpContext.Session.GetString(Prefix + "Channel");
        ViewBag.VerificationDestination = MaskContact(HttpContext.Session.GetString(Prefix + "Contact") ?? "");
        ViewBag.DevelopmentOtp = TempData["DevelopmentOtp"];
        ViewBag.DevelopmentOtpNotice = TempData["DevelopmentOtpNotice"];
        return View(new RegistrationVerifyViewModel());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("admin-login")]
    public async Task<IActionResult> Verify(RegistrationVerifyViewModel model)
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

        var registeredUserId = HttpContext.Session.GetString(Prefix + "UserId");
        if (!string.IsNullOrWhiteSpace(registeredUserId))
        {
            var registeredUser = await _userManager.FindByIdAsync(registeredUserId);
            if (registeredUser is null || !registeredUser.IsActive)
            {
                ClearRegistrationSession();
                ModelState.AddModelError(string.Empty, "That Pentagon Hostel account is no longer available. Please contact the hostel administrator.");
                return View(model);
            }

            var registeredRoles = await _userManager.GetRolesAsync(registeredUser);
            if (!IsEligibleRegistrationRole(registeredRoles))
            {
                ClearRegistrationSession();
                ModelState.AddModelError(string.Empty, "That Pentagon Hostel account is no longer eligible for signup. Please contact the hostel administrator.");
                return View(model);
            }

            // Refresh the read-only identity details from the source record after OTP verification.
            HttpContext.Session.SetString(Prefix + "FullName", registeredUser.FullName ?? "");
            HttpContext.Session.SetString(Prefix + "Block", registeredUser.Block ?? "");
            HttpContext.Session.SetString(Prefix + "RoomNumber", registeredUser.RoomNumber ?? "");
            HttpContext.Session.SetString(Prefix + "Role",
                "Student");
            HttpContext.Session.SetString(Prefix + "HostelId", registeredUser.HostelId ?? "pentagon");

            if (registeredRoles.Contains("Student", StringComparer.OrdinalIgnoreCase) &&
                (string.IsNullOrWhiteSpace(registeredUser.Block) || string.IsNullOrWhiteSpace(registeredUser.RoomNumber)))
            {
                ClearRegistrationSession();
                ModelState.AddModelError(string.Empty, "Your Pentagon Hostel block and room assignment is missing. Contact the hostel administrator before signing up.");
                return View(model);
            }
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
        ViewBag.RoomNumber = HttpContext.Session.GetString(Prefix + "RoomNumber");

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
            ViewBag.RoomNumber = HttpContext.Session.GetString(Prefix + "RoomNumber");
            return View(model);
        }

        var contact = HttpContext.Session.GetString(Prefix + "Contact");
        var fullName = HttpContext.Session.GetString(Prefix + "FullName");
        var role = HttpContext.Session.GetString(Prefix + "Role");
        var block = HttpContext.Session.GetString(Prefix + "Block");
        var roomNumber = HttpContext.Session.GetString(Prefix + "RoomNumber");
        var hostelId = HttpContext.Session.GetString(Prefix + "HostelId");
        var registeredUserId = HttpContext.Session.GetString(Prefix + "UserId");
        var channel = HttpContext.Session.GetString(Prefix + "Channel");

        if (!string.IsNullOrWhiteSpace(registeredUserId))
        {
            var registeredUser = await _userManager.FindByIdAsync(registeredUserId);
            if (registeredUser is null || !registeredUser.IsActive)
            {
                ClearRegistrationSession();
                ModelState.AddModelError(string.Empty, "That Pentagon Hostel account is no longer available. Please contact the hostel administrator.");
                return View(model);
            }

            var registeredRoles = await _userManager.GetRolesAsync(registeredUser);
            if (!IsEligibleRegistrationRole(registeredRoles))
            {
                ClearRegistrationSession();
                return RedirectToAction(nameof(Register));
            }

            if (string.Equals(channel, "email", StringComparison.OrdinalIgnoreCase))
            {
                registeredUser.Email ??= contact;
                registeredUser.EmailConfirmed = true;
            }
            else
            {
                registeredUser.PhoneNumber ??= contact;
                registeredUser.PhoneNumberConfirmed = true;
            }

            var updateResult = await _userManager.UpdateAsync(registeredUser);
            if (!updateResult.Succeeded)
            {
                foreach (var error in updateResult.Errors)
                    ModelState.AddModelError(string.Empty, error.Description);
                ViewBag.FullName = fullName;
                ViewBag.Contact = contact;
                ViewBag.Block = block;
                ViewBag.RoomNumber = roomNumber;
                return View(model);
            }

            var passwordToken = await _userManager.GeneratePasswordResetTokenAsync(registeredUser);
            var passwordResult = await _userManager.ResetPasswordAsync(registeredUser, passwordToken, model.Password);
            if (!passwordResult.Succeeded)
            {
                foreach (var error in passwordResult.Errors)
                    ModelState.AddModelError(string.Empty, error.Description);
                ViewBag.FullName = fullName;
                ViewBag.Contact = contact;
                ViewBag.Block = block;
                ViewBag.RoomNumber = roomNumber;
                return View(model);
            }

            await _signInManager.SignInAsync(registeredUser, isPersistent: false);
            ClearRegistrationSession();
            return registeredRoles.Contains("Student", StringComparer.OrdinalIgnoreCase)
                ? RedirectToAction("Index", "Home")
                : RedirectToAction("Admin", "Home");
        }

        if (string.IsNullOrWhiteSpace(contact) ||
            string.IsNullOrWhiteSpace(fullName) ||
            string.IsNullOrWhiteSpace(role) ||
            !IsAllowedDemoRole(role))
        {
            ClearRegistrationSession();
            return RedirectToAction(nameof(Register));
        }

        if (await FindRegistrationUserAsync(contact) is not null)
        {
            ClearRegistrationSession();
            var contactType = contact.Contains('@') ? "email address" : "phone number";
            TempData["LoginMessage"] =
                $"An account already exists with this {contactType}. Please sign in.";
            return RedirectToAction("Login", "Account");
        }

        var isEmail = string.Equals(channel, "email", StringComparison.OrdinalIgnoreCase);

        var user = new HostelFixUser
        {
            UserName = contact,
            Email = isEmail ? contact : null,
            PhoneNumber = isEmail ? null : contact,
            EmailConfirmed = isEmail,
            PhoneNumberConfirmed = !isEmail,
            FullName = fullName,
            Block = string.IsNullOrWhiteSpace(block) ? null : block,
            RoomNumber = string.IsNullOrWhiteSpace(roomNumber) ? null : roomNumber,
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
            ViewBag.RoomNumber = roomNumber;
            return View(model);
        }

        var roleResult = await _userManager.AddToRoleAsync(user, role);

        if (!roleResult.Succeeded)
        {
            await _userManager.DeleteAsync(user);

            foreach (var error in roleResult.Errors)
                ModelState.AddModelError("", error.Description);

            ViewBag.FullName = fullName;
            ViewBag.Contact = contact;
            ViewBag.Block = block;
            ViewBag.RoomNumber = roomNumber;
            return View(model);
        }

        await _signInManager.SignInAsync(user, isPersistent: false);
        ClearRegistrationSession();

        return string.Equals(role, "Student", StringComparison.OrdinalIgnoreCase)
            ? RedirectToAction("Index", "Home")
            : RedirectToAction("Admin", "Home");
    }

    private async Task<HostelFixUser?> FindRegistrationUserAsync(string contact)
    {
        if (IsValidEmail(contact))
        {
            return await _userManager.FindByEmailAsync(contact)
                ?? await _userManager.FindByNameAsync(contact);
        }

        var normalizedPhone = NormalizePhone(contact);

        var phoneUsers = await _userManager.Users
            .Where(user => user.PhoneNumber != null || user.UserName != null)
            .ToListAsync();

        return phoneUsers.FirstOrDefault(user =>
            (!string.IsNullOrWhiteSpace(user.PhoneNumber) && NormalizePhone(user.PhoneNumber) == normalizedPhone) ||
            (!string.IsNullOrWhiteSpace(user.UserName) && NormalizePhone(user.UserName) == normalizedPhone))
            ?? await _userManager.FindByNameAsync(contact);
    }

    private static bool IsEligibleRegistrationRole(IList<string> roles)
    {
        return roles.Contains("Student", StringComparer.OrdinalIgnoreCase) &&
            !roles.Any(role => new[] { "Staff", "Porter", "Worker", "ChiefPorter", "HostelAdministrator" }
                .Contains(role, StringComparer.OrdinalIgnoreCase));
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
            Subject = "Your PentFix verification code",
            Body = $"Hello {fullName},\n\nYour PentFix verification code is {code}. It expires in 10 minutes.\n\nIf you did not request this code, you can ignore this message.",
            IsBodyHtml = false
        };
        using var client = new SmtpClient(host, port) { EnableSsl = enableSsl };
        string? username = _configuration["Email:Username"];
        string? password = _configuration["Email:Password"];
        if (!string.IsNullOrWhiteSpace(username))
            client.Credentials = new NetworkCredential(username, password);
        await client.SendMailAsync(message);
    }

    private async Task SendVerificationSmsAsync(string to, string code)
    {
        string accountSid = _configuration["Sms:TwilioAccountSid"] ?? "";
        string authToken = _configuration["Sms:TwilioAuthToken"] ?? "";
        string messagingServiceSid = _configuration["Sms:TwilioMessagingServiceSid"] ?? "";
        string from = _configuration["Sms:TwilioFrom"] ?? "";

        if (string.IsNullOrWhiteSpace(accountSid) || string.IsNullOrWhiteSpace(authToken) ||
            (string.IsNullOrWhiteSpace(messagingServiceSid) && string.IsNullOrWhiteSpace(from)))
            throw new InvalidOperationException("SMS verification settings are not configured.");

        var webOtpDomain = _configuration["Sms:WebOtpDomain"]
            ?? _configuration["RENDER_EXTERNAL_HOSTNAME"];
        bool hasTrustedWebOtpDomain = !string.IsNullOrWhiteSpace(webOtpDomain) &&
            Uri.CheckHostName(webOtpDomain) == UriHostNameType.Dns;
        string smsBody = $"Your PentFix verification code is {code}. It expires in 10 minutes.";
        if (hasTrustedWebOtpDomain)
            smsBody += $"\n@{webOtpDomain} #{code}";

        var form = new Dictionary<string, string>
        {
            ["To"] = "+" + NormalizePhone(to),
            ["Body"] = smsBody
        };
        form[string.IsNullOrWhiteSpace(messagingServiceSid) ? "From" : "MessagingServiceSid"] =
            string.IsNullOrWhiteSpace(messagingServiceSid) ? from : messagingServiceSid;

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"https://api.twilio.com/2010-04-01/Accounts/{Uri.EscapeDataString(accountSid)}/Messages.json")
        {
            Content = new FormUrlEncodedContent(form)
        };
        var credentials = Convert.ToBase64String(Encoding.ASCII.GetBytes($"{accountSid}:{authToken}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);

        using var response = await _httpClientFactory.CreateClient().SendAsync(request);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException("The SMS provider rejected the verification message.");
    }

    private bool IsSmsConfigured()
    {
        string accountSid = _configuration["Sms:TwilioAccountSid"] ?? "";
        string authToken = _configuration["Sms:TwilioAuthToken"] ?? "";
        string messagingServiceSid = _configuration["Sms:TwilioMessagingServiceSid"] ?? "";
        string from = _configuration["Sms:TwilioFrom"] ?? "";
        return !string.IsNullOrWhiteSpace(accountSid) &&
            !string.IsNullOrWhiteSpace(authToken) &&
            (!string.IsNullOrWhiteSpace(messagingServiceSid) || !string.IsNullOrWhiteSpace(from));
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
            "Contact", "FullName", "Block", "RoomNumber", "Role", "HostelId", "UserId", "Channel",
            "OtpHash", "OtpExpiry", "Attempts", "Verified"
        })
        {
            HttpContext.Session.Remove(Prefix + key);
        }
    }

    private static bool IsAllowedDemoRole(string role) =>
        string.Equals(role, "Student", StringComparison.OrdinalIgnoreCase);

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
