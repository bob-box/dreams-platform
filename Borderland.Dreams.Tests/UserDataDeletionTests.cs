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

    [Fact]
    public async Task DirectUserDeletionWithDreamerRowsIsBlocked()
    {
        await using var database = new FundingTestDatabase();
        await Seed(database);

        await using (var scope = database.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var user = await userManager.FindByIdAsync("main");

            await Assert.ThrowsAsync<DbUpdateException>(() => userManager.DeleteAsync(user!));
        }

        await using (var verifyScope = database.CreateScope())
        {
            var context = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.NotNull(await context.Users.FindAsync("main"));
            Assert.True(await context.Dreamer.AnyAsync(dreamer =>
                dreamer.DreamID == 1 && dreamer.UserID == "main" && dreamer.IsMainDreamer));
        }
    }

    [Fact]
    public async Task DirectUserDeletionWithoutDreamerRowsRetainsFundsWithNullUserId()
    {
        await using var database = new FundingTestDatabase();
        await Seed(database);

        await using (var seedScope = database.CreateScope())
        {
            var context = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            context.Users.Add(new User { Id = "funder-only", UserName = "funder-only" });
            context.Fund.Add(new Fund { DreamID = 1, UserID = "funder-only", Amount = 40m });
            await context.SaveChangesAsync();
        }

        await using (var deleteScope = database.CreateScope())
        {
            var userManager = deleteScope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var funder = await userManager.FindByIdAsync("funder-only");

            var result = await userManager.DeleteAsync(funder!);
            Assert.True(result.Succeeded);
        }

        await using (var verifyScope = database.CreateScope())
        {
            var context = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Null(await context.Users.FindAsync("funder-only"));
            var fundsForDream1 = await context.Fund
                .Where(fund => fund.DreamID == 1)
                .OrderBy(fund => fund.Amount)
                .ToListAsync();
            Assert.Equal([25m, 40m], fundsForDream1.Select(fund => fund.Amount));
            Assert.Null(fundsForDream1.Single(fund => fund.Amount == 40m).UserID);
        }
    }

    [Fact]
    public async Task ModelConfiguresSafeUserDeleteBehaviors()
    {
        await using var database = new FundingTestDatabase();
        await using var scope = database.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var dreamerUserFk = context.Model.FindEntityType(typeof(Dreamer))!
            .GetForeignKeys()
            .Single(fk => fk.PrincipalEntityType.ClrType == typeof(User));
        var fundUserFk = context.Model.FindEntityType(typeof(Fund))!
            .GetForeignKeys()
            .Single(fk => fk.PrincipalEntityType.ClrType == typeof(User));

        Assert.Equal(DeleteBehavior.Restrict, dreamerUserFk.DeleteBehavior);
        Assert.Equal(DeleteBehavior.SetNull, fundUserFk.DeleteBehavior);
    }

    [Fact]
    public void PostgreSqlModelSnapshotMatchesForeignKeyDeleteBehaviors()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=localhost;Database=dreams_test;Username=postgres;Password=postgres")
            .Options;

        using var context = new ApplicationDbContext(
            options,
            new FundingTestDatabase.TestClock(),
            new Microsoft.AspNetCore.Http.HttpContextAccessor());

        var migrationsAssembly = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions
            .GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrationsAssembly>(context);
        var modelDiffer = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions
            .GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrationsModelDiffer>(context);
        var designTimeModel = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions
            .GetService<Microsoft.EntityFrameworkCore.Metadata.IDesignTimeModel>(context).Model;
        var modelInitializer = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions
            .GetService<Microsoft.EntityFrameworkCore.Infrastructure.IModelRuntimeInitializer>(context);
        var snapshotModel = migrationsAssembly.ModelSnapshot?.Model;
        if (snapshotModel is Microsoft.EntityFrameworkCore.Metadata.IMutableModel mutableModel)
            snapshotModel = mutableModel.FinalizeModel();
        if (snapshotModel != null)
            snapshotModel = modelInitializer.Initialize(snapshotModel);

        var diffs = modelDiffer.GetDifferences(
            snapshotModel?.GetRelationalModel(),
            designTimeModel.GetRelationalModel());

        Assert.DoesNotContain(diffs, op =>
            op is Microsoft.EntityFrameworkCore.Migrations.Operations.DropForeignKeyOperation
                or Microsoft.EntityFrameworkCore.Migrations.Operations.AddForeignKeyOperation);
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
