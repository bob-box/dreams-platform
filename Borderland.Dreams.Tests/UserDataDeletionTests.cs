using Borderland.Dreams.Data;
using Borderland.Dreams.Enums;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Borderland.Dreams.Tests;

public class UserDataDeletionTests
{
    [Fact]
    public async Task DeletingMainDreamerSoftDeletesOnlyDreamsTheyOwn()
    {
        await using var database = new FundingTestDatabase();
        await Seed(database);
        await using var scope = database.CreateScope();
        var services = scope.ServiceProvider;
        var context = services.GetRequiredService<ApplicationDbContext>();
        var userManager = services.GetRequiredService<UserManager<User>>();
        var user = await userManager.FindByIdAsync("main");

        var result = await services.GetRequiredService<IUserDataDeletionService>().DeleteAsync(user!);

        Assert.True(result.Succeeded);
        Assert.True(await context.Dream.IgnoreQueryFilters()
            .Where(dream => dream.ID == 1)
            .Select(dream => dream.IsDeleted)
            .SingleAsync());
        Assert.False(await context.Dream.IgnoreQueryFilters()
            .Where(dream => dream.ID == 2)
            .Select(dream => dream.IsDeleted)
            .SingleAsync());
    }

    [Fact]
    public async Task DeletingMainDreamerRetainsTheirFundingAndRemovesTheirWallet()
    {
        await using var database = new FundingTestDatabase();
        await Seed(database);
        await using var scope = database.CreateScope();
        var services = scope.ServiceProvider;
        var context = services.GetRequiredService<ApplicationDbContext>();
        var userManager = services.GetRequiredService<UserManager<User>>();
        var user = await userManager.FindByIdAsync("main");

        var result = await services.GetRequiredService<IUserDataDeletionService>().DeleteAsync(user!);

        Assert.True(result.Succeeded);
        Assert.Null(await userManager.FindByIdAsync("main"));
        Assert.Empty(await context.Wallet.Where(wallet => wallet.UserID == "main").ToListAsync());
        var retainedFunds = await context.Fund.OrderBy(fund => fund.DreamID).ToListAsync();
        Assert.Equal([1, 2], retainedFunds.Select(fund => fund.DreamID));
        Assert.All(retainedFunds, fund => Assert.Null(fund.UserID));
        Assert.Equal([25m, 10m], retainedFunds.Select(fund => fund.Amount));
    }

    [Fact]
    public async Task DeletingCoDreamerOnlyDeletesTheirOwnedDreams()
    {
        await using var database = new FundingTestDatabase();
        await Seed(database);
        await using var scope = database.CreateScope();
        var services = scope.ServiceProvider;
        var context = services.GetRequiredService<ApplicationDbContext>();
        var userManager = services.GetRequiredService<UserManager<User>>();
        var user = await userManager.FindByIdAsync("co");

        var result = await services.GetRequiredService<IUserDataDeletionService>().DeleteAsync(user!);

        Assert.True(result.Succeeded);
        Assert.False(await context.Dream.IgnoreQueryFilters()
            .Where(dream => dream.ID == 1)
            .Select(dream => dream.IsDeleted)
            .SingleAsync());
        Assert.True(await context.Dream.IgnoreQueryFilters()
            .Where(dream => dream.ID == 2)
            .Select(dream => dream.IsDeleted)
            .SingleAsync());
        Assert.False(await context.Dreamer.AnyAsync(dreamer =>
            dreamer.DreamID == 1 && dreamer.UserID == "co"));
    }

    private static async Task Seed(FundingTestDatabase database)
    {
        await using var scope = database.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await context.Database.EnsureCreatedAsync();
        context.Cloud.Add(new Cloud { ID = 1, Name = "First", Slug = "first" });
        context.Users.AddRange(
            new User { Id = "main", UserName = "main" },
            new User { Id = "co", UserName = "co" });
        context.Wallet.AddRange(
            new Wallet { UserID = "main", CloudID = 1 },
            new Wallet { UserID = "co", CloudID = 1 });
        context.Dream.AddRange(
            new Dream
            {
                ID = 1, Name = "Funded dream", CloudID = 1, Status = DreamStatus.ReadyForFunding,
                Dreamers =
                [
                    new Dreamer { UserID = "main", IsMainDreamer = true },
                    new Dreamer { UserID = "co" }
                ],
                Funds = [new Fund { UserID = "main", Amount = 25m }]
            },
            new Dream
            {
                ID = 2, Name = "Co-dreamer's dream", CloudID = 1, Status = DreamStatus.ReadyForFunding,
                Dreamers = [new Dreamer { UserID = "co", IsMainDreamer = true }],
                Funds = [new Fund { UserID = "main", Amount = 10m }]
            });

        await context.SaveChangesAsync();
    }
}
