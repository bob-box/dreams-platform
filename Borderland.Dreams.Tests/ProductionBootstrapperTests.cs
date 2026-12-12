using Borderland.Dreams.Authorization;
using Borderland.Dreams.Data;
using Borderland.Dreams.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Borderland.Dreams.Tests;

public class ProductionBootstrapperTests
{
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

        var created = await ProductionBootstrapper.CreateInitialAdminAsync(
            context, userManager, roleManager, "admin@example.com", "first-password");

        Assert.True(created);
        var admin = await userManager.FindByEmailAsync("admin@example.com")
            ?? throw new InvalidOperationException("Expected the bootstrap admin to exist.");
        Assert.True(admin.EmailConfirmed);
        Assert.True(await userManager.IsInRoleAsync(admin, Constants.AdminRole));
        Assert.True(await userManager.CheckPasswordAsync(admin, "first-password"));

        var createdAgain = await ProductionBootstrapper.CreateInitialAdminAsync(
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
            ProductionBootstrapper.CreateInitialAdminAsync(
                context, userManager, roleManager, "existing@example.com", "bootstrap-password"));

        Assert.False(await userManager.IsInRoleAsync(existingUser, Constants.AdminRole));
        Assert.False(await roleManager.RoleExistsAsync(Constants.AdminRole));
    }

    [Fact]
    public async Task RequiresPasswordBeforeCreatingAnyProductionRecords()
    {
        await using var database = new FundingTestDatabase();
        await using var scope = database.CreateScope();
        var services = scope.ServiceProvider;
        var context = services.GetRequiredService<ApplicationDbContext>();
        var userManager = services.GetRequiredService<UserManager<User>>();
        var roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();
        await context.Database.EnsureCreatedAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ProductionBootstrapper.CreateInitialAdminAsync(
                context, userManager, roleManager, "admin@example.com", null));

        Assert.Null(await userManager.FindByEmailAsync("admin@example.com"));
        Assert.False(await roleManager.RoleExistsAsync(Constants.AdminRole));
    }
}
