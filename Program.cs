using System.Threading.RateLimiting;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using campusfix.Data;
using campusfix.Models;

var builder = WebApplication.CreateBuilder(args);

// SQLite remains the default for local development. Production can opt into
// PostgreSQL without changing or migrating either existing local SQLite database.
var databaseProvider = builder.Configuration["HOSTELFIX_DATABASE_PROVIDER"];
var usePostgreSql =
    string.Equals(databaseProvider, "PostgreSQL", StringComparison.OrdinalIgnoreCase) ||
    !string.IsNullOrWhiteSpace(builder.Configuration["HOSTELFIX_POSTGRES_CONNECTION_STRING"]) ||
    !string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("HostelFixPostgres")) ||
    !string.IsNullOrWhiteSpace(builder.Configuration["DATABASE_URL"]);

if (usePostgreSql)
{
    var postgresConnectionString = PostgresConnectionString.Resolve(builder.Configuration);

    builder.Services.AddDbContext<PostgresHostelFixContext>(options =>
        options.UseNpgsql(postgresConnectionString));

    // Existing controllers continue to depend on HostelFixContext. The actual
    // runtime context remains PostgresHostelFixContext so EF selects its own migrations.
    builder.Services.AddScoped<HostelFixContext>(services =>
        services.GetRequiredService<PostgresHostelFixContext>());

    builder.Services.AddIdentity<HostelFixUser, IdentityRole>()
        .AddEntityFrameworkStores<PostgresHostelFixContext>()
        .AddDefaultTokenProviders();
}
else
{
    var sqliteConnectionString =
        builder.Configuration["HOSTELFIX_CONNECTION_STRING"]
        ?? builder.Configuration.GetConnectionString("HostelFix")
        ?? "Data Source=hostelfix-pentagon.db";

    builder.Services.AddDbContext<HostelFixContext>(options =>
        options.UseSqlite(sqliteConnectionString));

    builder.Services.AddIdentity<HostelFixUser, IdentityRole>()
        .AddEntityFrameworkStores<HostelFixContext>()
        .AddDefaultTokenProviders();
}

builder.Services.AddControllersWithViews();
builder.Services.AddHttpClient();

builder.Services.AddSession(options =>
{
    options.IdleTimeout = TimeSpan.FromMinutes(20);
    options.Cookie.Name = "CampusFix.Session";
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    options.OnRejected = async (context, cancellationToken) =>
    {
        var response = context.HttpContext.Response;
        response.StatusCode = StatusCodes.Status429TooManyRequests;
        response.ContentType = "text/html; charset=utf-8";

        bool isReportSubmission =
            context.HttpContext.GetEndpoint()?.Metadata
                .GetMetadata<EnableRateLimitingAttribute>()?.PolicyName
            == "report-submit";

        string heading = isReportSubmission
            ? "Too many report submissions"
            : "Too many login attempts";

        string message = isReportSubmission
            ? "HostelFix has temporarily limited report submissions from this connection."
            : "For your security, HostelFix has temporarily limited login requests from this connection.";

        string waitMessage = isReportSubmission
            ? "The limit is five reports per hour. Please wait up to 60 minutes before submitting another report."
            : "Please wait up to 5 minutes before trying again.";

        string link = isReportSubmission
            ? "<a href=\"/Home/Report\">Return to report form</a>"
            : "<a href=\"/Account/Login\">Return to sign in</a>";

        string html = """
            <!doctype html>
            <html lang="en">
            <head>
                <meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <title>__HEADING__ | HostelFix</title>
                <style>
                    body {
                        font-family: system-ui, sans-serif;
                        max-width: 560px;
                        margin: 12vh auto;
                        padding: 24px;
                        line-height: 1.6;
                        color: #202938;
                    }
                    a { color: #2457d6; }
                </style>
            </head>
            <body>
                <h1>__HEADING__</h1>
                <p>__MESSAGE__</p>
                <p>__WAIT__</p>
                <p>__LINK__</p>
            </body>
            </html>
            """;

        html = html.Replace("__HEADING__", heading)
                   .Replace("__MESSAGE__", message)
                   .Replace("__WAIT__", waitMessage)
                   .Replace("__LINK__", link);

        await response.WriteAsync(html, cancellationToken);
    };

    options.AddPolicy("admin-login", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString()
                ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20,
                Window = TimeSpan.FromMinutes(5),
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    options.AddPolicy("report-submit", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                ?? httpContext.Connection.RemoteIpAddress?.ToString()
                ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromHours(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});

var uploadDirectory =
    builder.Configuration["HOSTELFIX_UPLOAD_DIRECTORY"]
    ?? builder.Configuration["CampusFix:UploadDirectory"]
    ?? Path.Combine(
        builder.Environment.WebRootPath
            ?? Path.Combine(builder.Environment.ContentRootPath, "wwwroot"),
        "uploads",
        "issues");

Directory.CreateDirectory(uploadDirectory);

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.UseRouting();
app.UseSession();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();

app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(uploadDirectory),
    RequestPath = "/uploads/issues"
});

app.MapStaticAssets();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();

using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;
    var db = services.GetRequiredService<HostelFixContext>();
    db.Database.Migrate();

    var roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();
    string[] roles = { "Student", "Staff", "Porter", "ChiefPorter", "Worker", "HostelAdministrator" };

    foreach (var role in roles)
    {
        if (!await roleManager.RoleExistsAsync(role))
        {
            var result = await roleManager.CreateAsync(new IdentityRole(role));
            if (!result.Succeeded)
            {
                throw new InvalidOperationException(
                    $"Could not create role '{role}': " +
                    string.Join("; ", result.Errors.Select(error => error.Description)));
            }
        }
    }

    var configuration = services.GetRequiredService<IConfiguration>();
    var userManager = services.GetRequiredService<UserManager<HostelFixUser>>();

    var existingUsers = await userManager.Users.ToListAsync();
    foreach (var existingUser in existingUsers)
    {
        var existingRoles = await userManager.GetRolesAsync(existingUser);

        if (existingRoles.Contains("PlatformAdmin", StringComparer.OrdinalIgnoreCase))
        {
            if (!existingRoles.Contains("HostelAdministrator", StringComparer.OrdinalIgnoreCase))
            {
                var addAdministrator = await userManager.AddToRoleAsync(existingUser, "HostelAdministrator");
                if (!addAdministrator.Succeeded)
                    throw new InvalidOperationException("Could not migrate a PlatformAdmin account: " +
                        string.Join("; ", addAdministrator.Errors.Select(error => error.Description)));
            }

            var removePlatformRole = await userManager.RemoveFromRoleAsync(existingUser, "PlatformAdmin");
            if (!removePlatformRole.Succeeded)
                throw new InvalidOperationException("Could not remove the legacy PlatformAdmin role: " +
                    string.Join("; ", removePlatformRole.Errors.Select(error => error.Description)));
        }

        if (existingRoles.Contains("Security", StringComparer.OrdinalIgnoreCase))
        {
            var refreshedRoles = await userManager.GetRolesAsync(existingUser);
            if (!refreshedRoles.Contains("Worker", StringComparer.OrdinalIgnoreCase))
            {
                var addWorker = await userManager.AddToRoleAsync(existingUser, "Worker");
                if (!addWorker.Succeeded)
                    throw new InvalidOperationException("Could not migrate a Security account to Worker: " +
                        string.Join("; ", addWorker.Errors.Select(error => error.Description)));
            }

            existingUser.JobType = "Security";
            var updateSecurityUser = await userManager.UpdateAsync(existingUser);
            if (!updateSecurityUser.Succeeded)
                throw new InvalidOperationException("Could not set the Security worker job type: " +
                    string.Join("; ", updateSecurityUser.Errors.Select(error => error.Description)));

            var removeSecurityRole = await userManager.RemoveFromRoleAsync(existingUser, "Security");
            if (!removeSecurityRole.Succeeded)
                throw new InvalidOperationException("Could not remove the legacy Security role: " +
                    string.Join("; ", removeSecurityRole.Errors.Select(error => error.Description)));
        }
    }

    foreach (var legacyRoleName in new[] { "PlatformAdmin", "Security" })
    {
        var legacyRole = await roleManager.FindByNameAsync(legacyRoleName);
        if (legacyRole is not null)
        {
            var deleteLegacyRole = await roleManager.DeleteAsync(legacyRole);
            if (!deleteLegacyRole.Succeeded)
                throw new InvalidOperationException($"Could not remove legacy role '{legacyRoleName}': " +
                    string.Join("; ", deleteLegacyRole.Errors.Select(error => error.Description)));
        }
    }
    var adminUsername = configuration["InitialAdmin:Username"];
    var adminPassword = configuration["InitialAdmin:Password"];

    if (!string.IsNullOrWhiteSpace(adminUsername) &&
        !string.IsNullOrWhiteSpace(adminPassword) &&
        await userManager.FindByNameAsync(adminUsername) is null)
    {
        var admin = new HostelFixUser
        {
            UserName = adminUsername.Trim(),
            FullName = "HostelFix Hostel Administrator",
            HostelId = "pentagon",
            IsActive = true
        };

        var createResult = await userManager.CreateAsync(admin, adminPassword);

        if (!createResult.Succeeded)
        {
            throw new InvalidOperationException(
                "Initial administrator creation failed: " +
                string.Join("; ", createResult.Errors.Select(error => error.Description)));
        }

        var roleResult = await userManager.AddToRoleAsync(admin, "HostelAdministrator");

        if (!roleResult.Succeeded)
        {
            await userManager.DeleteAsync(admin);
            throw new InvalidOperationException(
                "Could not assign HostelAdministrator role: " +
                string.Join("; ", roleResult.Errors.Select(error => error.Description)));
        }
    }
}

app.Run();
