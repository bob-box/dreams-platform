using Borderland.Dreams.Authorization;
using Borderland.Dreams.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Borderland.Dreams.Data;

/// <summary>
/// Creates the first administrator of a deployed environment, so someone can sign in without seeding demo data.
/// </summary>
/// <remarks>
/// Run with <c>--bootstrap-admin</c>. The account is read from <c>AdminBootstrap__AdminEmail</c> and
/// <c>AdminBootstrap__AdminPassword</c>. Pending migrations are applied first.
/// </remarks>
public static class InitialAdminBootstrapper
{
    private const string MigrateOnlyFlag = "--migrate-only";
    private const string BootstrapAdminFlag = "--bootstrap-admin";

    public sealed record StartupOptions(
        string[] ApplicationArguments,
        bool MigrateOnly,
        bool BootstrapAdmin);

    /// <summary>
    /// Reads the startup flags and removes them, so only regular arguments reach ASP.NET Core.
    /// </summary>
    public static StartupOptions ParseArguments(string[] args)
    {
        var migrateOnly = args.Contains(MigrateOnlyFlag, StringComparer.Ordinal);
        var bootstrapAdmin = args.Contains(BootstrapAdminFlag, StringComparer.Ordinal);

        if (migrateOnly && bootstrapAdmin)
        {
            throw new InvalidOperationException($"Run {MigrateOnlyFlag} and {BootstrapAdminFlag} separately.");
        }

        var applicationArguments = args
            .Where(argument => argument != MigrateOnlyFlag && argument != BootstrapAdminFlag)
            .ToArray();

        return new StartupOptions(applicationArguments, migrateOnly, bootstrapAdmin);
    }

    /// <summary>
    /// Runs the bootstrap if requested. Returns true so that startup can exit without starting the web server.
    /// </summary>
    public static async Task<bool> TryRunAsync(WebApplication app, StartupOptions options)
    {
        if (!options.BootstrapAdmin)
            return false;

        await using var scope = app.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await dbContext.Database.MigrateAsync();

        var created = await CreateInitialAdminAsync(
            dbContext,
            scope.ServiceProvider.GetRequiredService<UserManager<User>>(),
            scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>(),
            app.Configuration["AdminBootstrap:AdminEmail"],
            app.Configuration["AdminBootstrap:AdminPassword"]);

        Console.WriteLine(created
            ? "Bootstrap created the initial admin account."
            : "Bootstrap found the initial admin account already configured.");
        return true;
    }

    /// <summary>
    /// Creates an admin account in one transaction, so a failure leaves nothing half-done.
    /// Existing accounts are never promoted or given a new password, to prevent accidental takeover.
    /// </summary>
    /// <returns>True if the account was created, false if it was already an admin.</returns>
    public static async Task<bool> CreateInitialAdminAsync(
        ApplicationDbContext context,
        UserManager<User> userManager,
        RoleManager<IdentityRole> roleManager,
        string? email,
        string? password)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            throw new InvalidOperationException("Set the initial admin email before bootstrapping.");
        }

        var adminEmail = email.Trim();
        var existingUser = await userManager.FindByEmailAsync(adminEmail);
        if (existingUser is not null)
        {
            if (await userManager.IsInRoleAsync(existingUser, Constants.AdminRole))
            {
                return false;
            }

            throw new InvalidOperationException(
                $"A user with email '{adminEmail}' already exists but is not an admin. No changes were made.");
        }

        if (string.IsNullOrEmpty(password))
        {
            throw new InvalidOperationException("Set the initial admin password before bootstrapping.");
        }

        await using var transaction = await context.Database.BeginTransactionAsync();

        if (!await roleManager.RoleExistsAsync(Constants.AdminRole))
        {
            var roleResult = await roleManager.CreateAsync(new IdentityRole(Constants.AdminRole));
            EnsureSucceeded(roleResult, "create the Admin role");
        }

        var admin = new User
        {
            UserName = adminEmail,
            Email = adminEmail,
            Name = "Administrator",
            EmailConfirmed = true
        };
        var userResult = await userManager.CreateAsync(admin, password);
        EnsureSucceeded(userResult, "create the initial admin user");

        var assignmentResult = await userManager.AddToRoleAsync(admin, Constants.AdminRole);
        EnsureSucceeded(assignmentResult, "assign the Admin role");

        await transaction.CommitAsync();
        return true;
    }

    /// <summary>
    /// Throws on a failed Identity result, because Identity reports errors without throwing.
    /// </summary>
    private static void EnsureSucceeded(IdentityResult result, string action)
    {
        if (!result.Succeeded)
        {
            var errors = string.Join("; ", result.Errors.Select(error => error.Description));
            throw new InvalidOperationException($"Failed to {action}: {errors}");
        }
    }
}