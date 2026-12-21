using Borderland.Dreams.Authorization;
using Borderland.Dreams.Data;
using Borderland.Dreams.Enums;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Borderland.Dreams.Tests;

public class UserServiceTests
{
    [Theory]
    [InlineData(WalletAction.Add, 50, 60, 70)]
    [InlineData(WalletAction.Set, 50, 50, 50)]
    public async Task UpdateWallet_SkipsUserWithoutWalletAndPersistsOtherUsers(
        WalletAction action, int amount, decimal expectedUser1Balance, decimal expectedUser3Balance)
    {
        await using var database = new FundingTestDatabase();
        await SeedUsers(database);

        await using (var scope = database.CreateScope(cloudId: 1))
        {
            var userService = scope.ServiceProvider.GetRequiredService<IUserService>();
            await userService.UpdateWallet("", action, amount);
        }

        await using var inspection = database.CreateScope(cloudId: 1);
        var context = inspection.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var wallets = await context.Wallet
            .AsNoTracking()
            .Where(w => w.CloudID == 1)
            .ToDictionaryAsync(w => w.UserID, w => w.Balance);

        Assert.Equal(expectedUser1Balance, wallets["user1"]);
        Assert.Equal(expectedUser3Balance, wallets["user3"]);
        Assert.False(wallets.ContainsKey("user2"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task UpdateWallet_ThrowsWhenCloudIdIsNotPositive(int invalidCloudId)
    {
        await using var database = new FundingTestDatabase();
        await SeedUsers(database);

        await using (var scope = database.CreateScope(cloudId: invalidCloudId))
        {
            var userService = scope.ServiceProvider.GetRequiredService<IUserService>();
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => userService.UpdateWallet("", WalletAction.Add, 10));
        }

        await using var inspection = database.CreateScope(cloudId: 1);
        var context = inspection.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var user1Balance = await context.Wallet
            .AsNoTracking()
            .Where(w => w.CloudID == 1 && w.UserID == "user1")
            .Select(w => w.Balance)
            .SingleAsync();

        Assert.Equal(10m, user1Balance);
    }

    private static async Task SeedUsers(FundingTestDatabase database)
    {
        await using var scope = database.CreateScope(cloudId: 1);
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await context.Database.EnsureCreatedAsync();

        context.Cloud.Add(new Cloud { ID = 1, Name = "First", Slug = "first", TotalFundsAvailable = 500m });
        context.Users.AddRange(
            new User { Id = "user1", UserName = "user1", Email = "user1@example.invalid" },
            new User { Id = "user2", UserName = "user2", Email = "user2@example.invalid" },
            new User { Id = "user3", UserName = "user3", Email = "user3@example.invalid" });
        context.UserClaims.AddRange(
            new IdentityUserClaim<string> { UserId = "user1", ClaimType = Constants.JOINED_CLOUD_CLAIM, ClaimValue = "1" },
            new IdentityUserClaim<string> { UserId = "user2", ClaimType = Constants.JOINED_CLOUD_CLAIM, ClaimValue = "1" },
            new IdentityUserClaim<string> { UserId = "user3", ClaimType = Constants.JOINED_CLOUD_CLAIM, ClaimValue = "1" });
        context.Wallet.AddRange(
            new Wallet { UserID = "user1", CloudID = 1, Balance = 10m },
            new Wallet { UserID = "user3", CloudID = 1, Balance = 20m });

        await context.SaveChangesAsync();
    }
}
