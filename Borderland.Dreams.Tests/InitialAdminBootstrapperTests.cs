using Borderland.Dreams.Authorization;
using Borderland.Dreams.Data;
using Borderland.Dreams.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Borderland.Dreams.Tests;

public class InitialAdminBootstrapperTests
{
    [Fact]
    public void ParseArgumentsRemovesBootstrapFlagAndPreservesApplicationArguments()
    {
        var options = InitialAdminBootstrapper.ParseArguments(
            ["--bootstrap-admin", "--urls", "http://localhost:5000"]);

        Assert.True(options.BootstrapAdmin);
        Assert.False(options.MigrateOnly);
        Assert.Equal(new[] { "--urls", "http://localhost:5000" }, options.ApplicationArguments);
    }

    [Fact]
    public void ParseArgumentsRemovesMigrateOnlyFlag()
    {
        var options = InitialAdminBootstrapper.ParseArguments(["--migrate-only"]);

        Assert.True(options.MigrateOnly);
        Assert.False(options.BootstrapAdmin);
        Assert.Empty(options.ApplicationArguments);
    }

    [Fact]
    public void ParseArgumentsRejectsCombiningMigrationAndBootstrap()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InitialAdminBootstrapper.ParseArguments(["--migrate-only", "--bootstrap-admin"]));
    }

    [Fact]
    public async Task CreatesAdminAndRepeatedRunDoesNotChangeItsPassword()
    {
        await using var database = new FundingTestDatabase();
        await using var scope = database.CreateScope();
        var services = scope.ServiceProvider;
        var context = services.GetRequiredService<ApplicationDbContext>();
        var userManager = services.GetRequiredService<UserManager<User>>();
        var roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();
        await context.Database.EnsureCreatedAsync();

        var created = await InitialAdminBootstrapper.CreateInitialAdminAsync(
            context, userManager, roleManager, "admin@example.com", "first-password");

        Assert.True(created);
        var admin = await userManager.FindByEmailAsync("admin@example.com")
            ?? throw new InvalidOperationException("Expected the bootstrap admin to exist.");
        Assert.True(admin.EmailConfirmed);
        Assert.True(await userManager.IsInRoleAsync(admin, Constants.AdminRole));
        Assert.True(await userManager.CheckPasswordAsync(admin, "first-password"));

        var createdAgain = await InitialAdminBootstrapper.CreateInitialAdminAsync(
            context, userManager, roleManager, "admin@example.com", "replacement-password");

        Assert.False(createdAgain);
        Assert.True(await userManager.CheckPasswordAsync(admin, "first-password"));
        Assert.False(await userManager.CheckPasswordAsync(admin, "replacement-password"));
    }

    [Fact]
    public async Task DoesNotPromoteAnExistingNonAdminUser()
    {
        await using var database = new FundingTestDatabase();
        await using var scope = database.CreateScope();
        var services = scope.ServiceProvider;
        var context = services.GetRequiredService<ApplicationDbContext>();
        var userManager = services.GetRequiredService<UserManager<User>>();
        var roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();
        await context.Database.EnsureCreatedAsync();

        var existingUser = new User
        {
            UserName = "existing@example.com",
            Email = "existing@example.com",
            Name = "Existing user"
        };
        Assert.True((await userManager.CreateAsync(existingUser, "existing-password")).Succeeded);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InitialAdminBootstrapper.CreateInitialAdminAsync(
                context, userManager, roleManager, "existing@example.com", "bootstrap-password"));

        Assert.False(await userManager.IsInRoleAsync(existingUser, Constants.AdminRole));
        Assert.False(await roleManager.RoleExistsAsync(Constants.AdminRole));
    }

    [Fact]
    public async Task RequiresPasswordBeforeCreatingAnyBootstrapRecords()
    {
        await using var database = new FundingTestDatabase();
        await using var scope = database.CreateScope();
        var services = scope.ServiceProvider;
        var context = services.GetRequiredService<ApplicationDbContext>();
        var userManager = services.GetRequiredService<UserManager<User>>();
        var roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();
        await context.Database.EnsureCreatedAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InitialAdminBootstrapper.CreateInitialAdminAsync(
                context, userManager, roleManager, "admin@example.com", null));

        Assert.Null(await userManager.FindByEmailAsync("admin@example.com"));
        Assert.False(await roleManager.RoleExistsAsync(Constants.AdminRole));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task RequiresEmailBeforeCreatingAnyBootstrapRecords(string? email)
    {
        await using var database = new FundingTestDatabase();
        await using var scope = database.CreateScope();
        var services = scope.ServiceProvider;
        var context = services.GetRequiredService<ApplicationDbContext>();
        var userManager = services.GetRequiredService<UserManager<User>>();
        var roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();
        await context.Database.EnsureCreatedAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InitialAdminBootstrapper.CreateInitialAdminAsync(
                context, userManager, roleManager, email, "bootstrap-password"));

        Assert.False(await roleManager.RoleExistsAsync(Constants.AdminRole));
    }
}