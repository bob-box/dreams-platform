using Borderland.Dreams.Authorization;
using Borderland.Dreams.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Borderland.Dreams.Data;

/// <summary>
/// Runs the production or staging initial-admin bootstrap without adding development users or demo data.
/// </summary>
/// <remarks>
/// <para>
/// <c>--bootstrap-production</c> is allowed only when <c>ASPNETCORE_ENVIRONMENT</c> is
/// <c>Production</c>. It reads <c>ProductionBootstrap__AdminEmail</c> and
/// <c>ProductionBootstrap__AdminPassword</c>.
/// </para>
/// <para>
/// <c>--bootstrap-staging</c> is allowed only when <c>ASPNETCORE_ENVIRONMENT</c> is
/// <c>Staging</c>. It reads <c>StagingBootstrap__AdminEmail</c> and
/// <c>StagingBootstrap__AdminPassword</c>.
/// </para>
/// <para>
/// Both bootstrap modes apply pending database migrations before creating the administrator.
/// Use <c>--migrate-only</c> separately to apply migrations without creating an account.
/// </para>
/// </remarks>
public static class InitialAdminBootstrapper
{
    /// <summary>
    /// Contains the command-line options consumed by the application startup.
    /// </summary>
    /// <param name="ApplicationArguments">Arguments forwarded to the web application builder.</param>
    /// <param name="MigrateOnly">Whether startup should apply migrations and then exit.</param>
    /// <param name="BootstrapProduction">Whether to bootstrap the initial Production administrator.</param>
    /// <param name="BootstrapStaging">Whether to bootstrap the initial Staging administrator.</param>
    public sealed record StartupOptions(
        string[] ApplicationArguments,
        bool MigrateOnly,
        bool BootstrapProduction,
        bool BootstrapStaging);

    /// <summary>
    /// Parses startup flags and removes those flags before forwarding the remaining arguments to ASP.NET Core.
    /// </summary>
    /// <returns>The recognized startup options and arguments for the web application builder.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when <c>--migrate-only</c> is combined with either admin bootstrap flag.
    /// </exception>
    public static StartupOptions ParseArguments(string[] args)
    {
        var migrateOnly = args.Contains("--migrate-only", StringComparer.Ordinal);
        var bootstrapProduction = args.Contains("--bootstrap-production", StringComparer.Ordinal);
        var bootstrapStaging = args.Contains("--bootstrap-staging", StringComparer.Ordinal);

        if (migrateOnly && (bootstrapProduction || bootstrapStaging))
        {
            throw new InvalidOperationException("Run --migrate-only and an admin bootstrap separately.");
        }

        var applicationArguments = args.Where(argument =>
            argument != "--migrate-only" &&
            argument != "--bootstrap-production" &&
            argument != "--bootstrap-staging").ToArray();

        return new StartupOptions(
            applicationArguments,
            migrateOnly,
            bootstrapProduction,
            bootstrapStaging);
    }

    /// <summary>
    /// Applies migrations and runs the requested Production or Staging initial-admin bootstrap.
    /// </summary>
    /// <returns><see langword="true"/> if an admin bootstrap ran; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the requested bootstrap modes conflict or the selected mode does not match the application environment.
    /// </exception>
    public static async Task<bool> TryRunAsync(WebApplication app, StartupOptions options)
    {
        if (!options.BootstrapProduction && !options.BootstrapStaging)
            return false;

        var configurationSection = GetConfigurationSection(
            app.Environment.EnvironmentName,
            options.BootstrapProduction,
            options.BootstrapStaging);
        var bootstrapEnvironmentName = options.BootstrapProduction ? "Production" : "Staging";

        await using var scope = app.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await dbContext.Database.MigrateAsync();

        var created = await CreateInitialAdminAsync(
            dbContext,
            scope.ServiceProvider.GetRequiredService<UserManager<User>>(),
            scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>(),
            app.Configuration[$"{configurationSection}:AdminEmail"],
            app.Configuration[$"{configurationSection}:AdminPassword"]);

        Console.WriteLine(created
            ? $"{bootstrapEnvironmentName} bootstrap created the initial admin account."
            : $"{bootstrapEnvironmentName} bootstrap found the initial admin account already configured.");
        return true;
    }

    /// <summary>
    /// Selects the configuration section for the requested initial-admin bootstrap.
    /// </summary>
    /// <returns><c>ProductionBootstrap</c> or <c>StagingBootstrap</c>, matching the requested environment.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown unless exactly one bootstrap mode is requested and its environment matches.
    /// </exception>
    public static string GetConfigurationSection(
        string currentEnvironmentName,
        bool bootstrapProduction,
        bool bootstrapStaging)
    {
        if (bootstrapProduction == bootstrapStaging)
        {
            throw new InvalidOperationException("Specify exactly one admin bootstrap environment.");
        }

        if (bootstrapProduction && !string.Equals(currentEnvironmentName, "Production", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("--bootstrap-production can only run in the Production environment.");
        }

        if (bootstrapStaging && !string.Equals(currentEnvironmentName, "Staging", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("--bootstrap-staging can only run in the Staging environment.");
        }

        return bootstrapProduction ? "ProductionBootstrap" : "StagingBootstrap";
    }

    /// <summary>
    /// Creates an admin account and assigns it the Admin role, or leaves an existing admin unchanged.
    /// </summary>
    /// <param name="email">
    /// The initial admin email from <c>ProductionBootstrap:AdminEmail</c> or
    /// <c>StagingBootstrap:AdminEmail</c>.
    /// </param>
    /// <param name="password">
    /// The initial admin password from <c>ProductionBootstrap:AdminPassword</c> or
    /// <c>StagingBootstrap:AdminPassword</c>.
    /// </param>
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

    private static void EnsureSucceeded(IdentityResult result, string action)
    {
        if (!result.Succeeded)
        {
            var errors = string.Join("; ", result.Errors.Select(error => error.Description));
            throw new InvalidOperationException($"Failed to {action}: {errors}");
        }
    }
}
