using Borderland.Dreams.Authorization;
using Borderland.Dreams.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Borderland.Dreams.Data;

/// <summary>
/// Creates the initial production administrator without adding development users or demo data.
/// </summary>
public static class ProductionBootstrapper
{
    /// <summary>
    /// Creates an admin account and assigns it the Admin role, or leaves an existing admin unchanged.
    /// </summary>
    /// <param name="context">The database context shared with the Identity managers.</param>
    /// <param name="userManager">Manages the admin account.</param>
    /// <param name="roleManager">Manages the Admin role.</param>
    /// <param name="email">The configured value of <c>ProductionBootstrap:AdminEmail</c>.</param>
    /// <param name="password">The configured value of <c>ProductionBootstrap:AdminPassword</c>.</param>
    /// <returns><see langword="true"/> if the account was created; otherwise, <see langword="false"/> if it was already an admin.</returns>
    /// <remarks>
    /// Role, account, and role assignment changes share a transaction. An existing non-admin account is never promoted,
    /// and an existing admin's password is never changed.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The email or password is missing, the email belongs to a non-admin account, or an Identity operation fails.
    /// </exception>
    public static async Task<bool> CreateInitialAdminAsync(
        ApplicationDbContext context,
        UserManager<User> userManager,
        RoleManager<IdentityRole> roleManager,
        string? email,
        string? password)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            throw new InvalidOperationException("Set ProductionBootstrap:AdminEmail before bootstrapping.");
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
            throw new InvalidOperationException("Set ProductionBootstrap:AdminPassword before bootstrapping.");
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

    private static void EnsureSucceeded(IdentityResult result, string action)
    {
        if (!result.Succeeded)
        {
            var errors = string.Join("; ", result.Errors.Select(error => error.Description));
            throw new InvalidOperationException($"Failed to {action}: {errors}");
        }
    }
}
