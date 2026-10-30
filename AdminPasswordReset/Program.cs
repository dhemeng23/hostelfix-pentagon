using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using campusfix.Data;
using campusfix.Models;

var root = Directory.GetCurrentDirectory();
var config = new ConfigurationBuilder()
    .SetBasePath(root)
    .AddJsonFile("appsettings.json", optional: false)
    .AddUserSecrets<HostelFixUser>(optional: true)
    .AddEnvironmentVariables()
    .Build();

var connection = config.GetConnectionString("HostelFix")
    ?? "Data Source=hostelfix-pentagon.db";

var services = new ServiceCollection();
services.AddLogging();
services.AddDbContext<HostelFixContext>(options =>
    options.UseSqlite(connection));
services.AddIdentity<HostelFixUser, IdentityRole>()
    .AddEntityFrameworkStores<HostelFixContext>()
    .AddDefaultTokenProviders();

await using var provider = services.BuildServiceProvider();
using var scope = provider.CreateScope();

var db = scope.ServiceProvider.GetRequiredService<HostelFixContext>();
await db.Database.CanConnectAsync();

var users = scope.ServiceProvider.GetRequiredService<UserManager<HostelFixUser>>();
var username = config["InitialAdmin:Username"] ?? "hosteladmin";
var password = config["InitialAdmin:Password"];

if (string.IsNullOrWhiteSpace(password))
{
    Console.Error.WriteLine("No InitialAdmin:Password was found in User Secrets.");
    return;
}

var admin = await users.FindByNameAsync(username);
if (admin is null)
{
    Console.Error.WriteLine($"Account '{username}' was not found.");
    return;
}

var token = await users.GeneratePasswordResetTokenAsync(admin);
var result = await users.ResetPasswordAsync(admin, token, password);

if (!result.Succeeded)
{
    Console.Error.WriteLine(string.Join("; ", result.Errors.Select(e => e.Description)));
    return;
}

Console.WriteLine($"Password reset successfully for '{username}'.");
