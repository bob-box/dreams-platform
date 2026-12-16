using System.Security.Claims;
using Borderland.Dreams.Authorization;
using Borderland.Dreams.Data;
using Borderland.Dreams.Enums;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Models;
using Borderland.Dreams.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Borderland.Dreams.Tests;

public class DreamUpdateTests
{
    [Fact]
    public async Task CoDreamerCannotModifyDreamersOrEscalatePrivileges()
    {
        await using var database = new FundingTestDatabase();
        var (cloudId, dreamId, mainUser, coUser, outsiderUser) = await SeedDreamWithUsersAsync(database);

        database.Clock.UtcNow = database.Clock.UtcNow.AddHours(1);

        await using (var updateScope = database.CreateScope(cloudId))
        {
            SetCurrentUser(updateScope, coUser.Id, cloudId);
            var dreamService = updateScope.ServiceProvider.GetRequiredService<IDreamService>();
            var existing = (await dreamService.GetFull(dreamId)).Dream!;

            var result = await dreamService.Update(new DreamViewModel
            {
                ID = existing.ID,
                Name = "Updated by co-dreamer",
                Dreamers =
                [
                    // Attempt to remove mainUser, promote coUser, and add outsiderUser
                    new DreamerViewModel
                    {
                        ID = 0,
                        DreamID = existing.ID,
                        UserID = coUser.Id,
                        IsMainDreamer = true
                    },
                    new DreamerViewModel
                    {
                        ID = 0,
                        DreamID = existing.ID,
                        UserID = outsiderUser.Id,
                        IsMainDreamer = false
                    }
                ],
                BudgetItems = existing.BudgetItems,
                SelectedTagIds = [],
                ApplicationAnswers = []
            });

            Assert.Equal(DreamServiceStatus.Success, result.Status);
        }

        await using var verifyScope = database.CreateScope(cloudId);
        var context = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var dream = await context.Dream
            .AsNoTracking()
            .Include(d => d.Dreamers)
            .SingleAsync(d => d.ID == dreamId);

        Assert.Equal("Updated by co-dreamer", dream.Name);
        Assert.Equal(2, dream.Dreamers.Count);
        Assert.Contains(dream.Dreamers, d => d.UserID == mainUser.Id && d.IsMainDreamer);
        Assert.Contains(dream.Dreamers, d => d.UserID == coUser.Id && !d.IsMainDreamer);
        Assert.DoesNotContain(dream.Dreamers, d => d.UserID == outsiderUser.Id);
    }

    [Fact]
    public async Task UpdateWithExistingBudgetItemsAndDreamersSucceedsAndPreservesIdentityAndTimestamps()
    {
        await using var database = new FundingTestDatabase();
        var (cloudId, dreamId, mainUser, coUser, _) = await SeedDreamWithUsersAsync(database, withBudgetItems: true);

        int keptBudgetItemId;
        DateTime keptCreatedAtUtc;
        int removedBudgetItemId;

        await using (var inspectScope = database.CreateScope(cloudId))
        {
            var context = inspectScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var items = await context.BudgetItem
                .AsNoTracking()
                .Where(b => b.DreamID == dreamId)
                .OrderBy(b => b.ID)
                .ToListAsync();
            Assert.Equal(2, items.Count);
            keptBudgetItemId = items[0].ID;
            keptCreatedAtUtc = items[0].CreatedAtUtc;
            removedBudgetItemId = items[1].ID;
        }

        database.Clock.UtcNow = database.Clock.UtcNow.AddHours(1);

        await using (var updateScope = database.CreateScope(cloudId))
        {
            SetCurrentUser(updateScope, mainUser.Id, cloudId);
            var dreamService = updateScope.ServiceProvider.GetRequiredService<IDreamService>();
            var existing = (await dreamService.GetFull(dreamId)).Dream!;

            var keptVm = existing.BudgetItems.Single(b => b.ID == keptBudgetItemId);
            keptVm.Name = "Edited existing item";
            keptVm.MinAmount = 250m;
            keptVm.MaxAmount = 400m;

            var result = await dreamService.Update(new DreamViewModel
            {
                ID = existing.ID,
                Name = "Updated dream",
                Dreamers = existing.Dreamers,
                BudgetItems =
                [
                    keptVm,
                    new BudgetItemViewModel
                    {
                        ID = 0,
                        DreamID = existing.ID,
                        Name = "Newly added item",
                        Type = BudgetItemType.Requesting,
                        MinAmount = 100m
                    }
                ],
                SelectedTagIds = [],
                ApplicationAnswers = []
            });

            Assert.Equal(DreamServiceStatus.Success, result.Status);
        }

        await using var verifyScope = database.CreateScope(cloudId);
        var verifyContext = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var dream = await verifyContext.Dream
            .AsNoTracking()
            .Include(d => d.Dreamers)
            .Include(d => d.BudgetItems)
            .SingleAsync(d => d.ID == dreamId);

        Assert.Equal("Updated dream", dream.Name);
        Assert.Equal(2, dream.Dreamers.Count);
        Assert.Contains(dream.Dreamers, d => d.UserID == mainUser.Id && d.IsMainDreamer);
        Assert.Contains(dream.Dreamers, d => d.UserID == coUser.Id && !d.IsMainDreamer);

        Assert.Equal(2, dream.BudgetItems.Count);
        Assert.DoesNotContain(dream.BudgetItems, b => b.ID == removedBudgetItemId);

        var keptItem = Assert.Single(dream.BudgetItems, b => b.ID == keptBudgetItemId);
        Assert.Equal("Edited existing item", keptItem.Name);
        Assert.Equal(250m, keptItem.MinAmount);
        Assert.Equal(400m, keptItem.MaxAmount);
        Assert.Equal(keptCreatedAtUtc, keptItem.CreatedAtUtc);

        var addedItem = Assert.Single(dream.BudgetItems, b => b.ID != keptBudgetItemId);
        Assert.True(addedItem.ID > 0);
        Assert.Equal(dreamId, addedItem.DreamID);
        Assert.Equal("Newly added item", addedItem.Name);
        Assert.Equal(100m, addedItem.MinAmount);
    }

    [Fact]
    public async Task MainDreamerAndAdminCanAddAndRemoveValidCloudMemberDreamers()
    {
        await using var database = new FundingTestDatabase();
        var (cloudId, dreamId, mainUser, coUser, outsiderUser) = await SeedDreamWithUsersAsync(database);

        // Main dreamer swaps coUser for outsiderUser (both are members of cloudId)
        await using (var mainScope = database.CreateScope(cloudId))
        {
            SetCurrentUser(mainScope, mainUser.Id, cloudId);
            var dreamService = mainScope.ServiceProvider.GetRequiredService<IDreamService>();
            var existing = (await dreamService.GetFull(dreamId)).Dream!;

            var result = await dreamService.Update(new DreamViewModel
            {
                ID = existing.ID,
                Name = existing.Name,
                Dreamers =
                [
                    existing.Dreamers.Single(d => d.UserID == mainUser.Id),
                    new DreamerViewModel
                    {
                        ID = 0,
                        DreamID = existing.ID,
                        UserID = outsiderUser.Id,
                        IsMainDreamer = false
                    }
                ],
                BudgetItems = [],
                SelectedTagIds = [],
                ApplicationAnswers = []
            });

            Assert.Equal(DreamServiceStatus.Success, result.Status);
        }

        // Admin (not a dreamer) restores coUser
        await using (var adminScope = database.CreateScope(cloudId))
        {
            SetCurrentUser(adminScope, "admin-user-id", cloudId, isAdmin: true);
            var dreamService = adminScope.ServiceProvider.GetRequiredService<IDreamService>();
            var existing = (await dreamService.GetFull(dreamId)).Dream!;

            var result = await dreamService.Update(new DreamViewModel
            {
                ID = existing.ID,
                Name = existing.Name,
                Dreamers =
                [
                    existing.Dreamers.Single(d => d.UserID == mainUser.Id),
                    new DreamerViewModel
                    {
                        ID = 0,
                        DreamID = existing.ID,
                        UserID = coUser.Id,
                        IsMainDreamer = false
                    }
                ],
                BudgetItems = [],
                SelectedTagIds = [],
                ApplicationAnswers = []
            });

            Assert.Equal(DreamServiceStatus.Success, result.Status);
        }

        await using var verifyScope = database.CreateScope(cloudId);
        var context = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var dreamers = await context.Dreamer
            .AsNoTracking()
            .Where(d => d.DreamID == dreamId)
            .ToListAsync();

        Assert.Equal(2, dreamers.Count);
        Assert.Contains(dreamers, d => d.UserID == mainUser.Id && d.IsMainDreamer);
        Assert.Contains(dreamers, d => d.UserID == coUser.Id && !d.IsMainDreamer);
    }

    [Fact]
    public async Task AddingNonExistentOrNonCloudMemberUserIsRejected()
    {
        await using var database = new FundingTestDatabase();
        var (cloudId, dreamId, mainUser, coUser, _) = await SeedDreamWithUsersAsync(database);

        User nonMemberUser;
        await using (var userScope = database.CreateScope(cloudId))
        {
            var userManager = userScope.ServiceProvider.GetRequiredService<UserManager<User>>();
            nonMemberUser = new User
            {
                Id = "non-member",
                UserName = "non-member@example.com",
                Email = "non-member@example.com",
                Name = "Non Member",
                EmailConfirmed = true
            };
            Assert.True((await userManager.CreateAsync(nonMemberUser)).Succeeded);
        }

        foreach (var invalidUserId in new[] { "does-not-exist", nonMemberUser.Id })
        {
            await using var updateScope = database.CreateScope(cloudId);
            SetCurrentUser(updateScope, mainUser.Id, cloudId);
            var dreamService = updateScope.ServiceProvider.GetRequiredService<IDreamService>();
            var existing = (await dreamService.GetFull(dreamId)).Dream!;

            await Assert.ThrowsAsync<InvalidOperationException>(() => dreamService.Update(new DreamViewModel
            {
                ID = existing.ID,
                Name = existing.Name,
                Dreamers =
                [
                    existing.Dreamers.Single(d => d.UserID == mainUser.Id),
                    new DreamerViewModel
                    {
                        ID = 0,
                        DreamID = existing.ID,
                        UserID = invalidUserId,
                        IsMainDreamer = false
                    }
                ],
                BudgetItems = [],
                SelectedTagIds = [],
                ApplicationAnswers = []
            }));
        }

        await using var verifyScope = database.CreateScope(cloudId);
        var context = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var dreamers = await context.Dreamer.AsNoTracking().Where(d => d.DreamID == dreamId).ToListAsync();
        Assert.Equal(2, dreamers.Count);
        Assert.Contains(dreamers, d => d.UserID == mainUser.Id && d.IsMainDreamer);
        Assert.Contains(dreamers, d => d.UserID == coUser.Id && !d.IsMainDreamer);
    }

    [Fact]
    public async Task MainDreamerCannotSubmitZeroOrMultipleMainDreamersOrDuplicateUserIds()
    {
        await using var database = new FundingTestDatabase();
        var (cloudId, dreamId, mainUser, coUser, _) = await SeedDreamWithUsersAsync(database);

        var invalidDreamerSets = new List<List<DreamerViewModel>>
        {
            // Zero main dreamers
            new()
            {
                new DreamerViewModel { DreamID = dreamId, UserID = mainUser.Id, IsMainDreamer = false },
                new DreamerViewModel { DreamID = dreamId, UserID = coUser.Id, IsMainDreamer = false }
            },
            // Multiple main dreamers
            new()
            {
                new DreamerViewModel { DreamID = dreamId, UserID = mainUser.Id, IsMainDreamer = true },
                new DreamerViewModel { DreamID = dreamId, UserID = coUser.Id, IsMainDreamer = true }
            },
            // Duplicate UserIDs
            new()
            {
                new DreamerViewModel { DreamID = dreamId, UserID = mainUser.Id, IsMainDreamer = true },
                new DreamerViewModel { DreamID = dreamId, UserID = mainUser.Id, IsMainDreamer = false }
            }
        };

        foreach (var dreamerSet in invalidDreamerSets)
        {
            await using var updateScope = database.CreateScope(cloudId);
            SetCurrentUser(updateScope, mainUser.Id, cloudId);
            var dreamService = updateScope.ServiceProvider.GetRequiredService<IDreamService>();

            await Assert.ThrowsAsync<InvalidOperationException>(() => dreamService.Update(new DreamViewModel
            {
                ID = dreamId,
                Name = "Invalid dreamers",
                Dreamers = dreamerSet,
                BudgetItems = [],
                SelectedTagIds = [],
                ApplicationAnswers = []
            }));
        }
    }

    [Fact]
    public async Task OverpostingBudgetItemIdFromAnotherDreamIsRejected()
    {
        await using var database = new FundingTestDatabase();
        var (cloudId, dreamId, mainUser, _, _) = await SeedDreamWithUsersAsync(database);

        int otherDreamBudgetItemId;
        await using (var seedScope = database.CreateScope(cloudId))
        {
            var context = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var otherDream = new Dream
            {
                CloudID = cloudId,
                Name = "Other Dream",
                Status = DreamStatus.Draft,
                Dreamers = [new Dreamer { UserID = mainUser.Id, IsMainDreamer = true }],
                BudgetItems = [new BudgetItem { Name = "Other Item", Type = BudgetItemType.Requesting, MinAmount = 50m }]
            };
            context.Dream.Add(otherDream);
            await context.SaveChangesAsync();
            otherDreamBudgetItemId = otherDream.BudgetItems.Single().ID;
        }

        database.Clock.UtcNow = database.Clock.UtcNow.AddHours(1);

        await using (var updateScope = database.CreateScope(cloudId))
        {
            SetCurrentUser(updateScope, mainUser.Id, cloudId);
            var dreamService = updateScope.ServiceProvider.GetRequiredService<IDreamService>();
            var existing = (await dreamService.GetFull(dreamId)).Dream!;

            await Assert.ThrowsAsync<InvalidOperationException>(() => dreamService.Update(new DreamViewModel
            {
                ID = existing.ID,
                Name = existing.Name,
                Dreamers = existing.Dreamers,
                BudgetItems =
                [
                    new BudgetItemViewModel
                    {
                        ID = otherDreamBudgetItemId,
                        DreamID = existing.ID,
                        Name = "Hijacked Item",
                        Type = BudgetItemType.Requesting,
                        MinAmount = 999m
                    }
                ],
                SelectedTagIds = [],
                ApplicationAnswers = []
            }));
        }

        await using var verifyScope = database.CreateScope(cloudId);
        var verifyContext = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var untouched = await verifyContext.BudgetItem.AsNoTracking().SingleAsync(b => b.ID == otherDreamBudgetItemId);
        Assert.Equal("Other Item", untouched.Name);
        Assert.Equal(50m, untouched.MinAmount);
    }

    private static async Task<(int CloudId, int DreamId, User MainUser, User CoUser, User OutsiderUser)> SeedDreamWithUsersAsync(
        FundingTestDatabase database,
        bool withBudgetItems = false)
    {
        await using var scope = database.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await context.Database.EnsureCreatedAsync();

        var cloud = new Cloud { Name = "Test Cloud", Slug = "test-cloud" };
        context.Cloud.Add(cloud);
        await context.SaveChangesAsync();

        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var mainUser = await CreateMemberAsync(userManager, "main-user", "main@example.com", cloud.ID);
        var coUser = await CreateMemberAsync(userManager, "co-user", "co@example.com", cloud.ID);
        var outsiderUser = await CreateMemberAsync(userManager, "outsider-user", "outsider@example.com", cloud.ID);

        var dream = new Dream
        {
            CloudID = cloud.ID,
            Name = "Original Dream",
            Status = DreamStatus.Draft,
            Dreamers =
            [
                new Dreamer { UserID = mainUser.Id, IsMainDreamer = true },
                new Dreamer { UserID = coUser.Id, IsMainDreamer = false }
            ],
            BudgetItems = withBudgetItems
                ?
                [
                    new BudgetItem { Name = "Item 1", Type = BudgetItemType.Requesting, MinAmount = 100m },
                    new BudgetItem { Name = "Item 2", Type = BudgetItemType.Existing, MinAmount = 50m }
                ]
                : []
        };

        context.Dream.Add(dream);
        await context.SaveChangesAsync();

        return (cloud.ID, dream.ID, mainUser, coUser, outsiderUser);
    }

    private static async Task<User> CreateMemberAsync(UserManager<User> userManager, string id, string email, int cloudId)
    {
        var user = new User
        {
            Id = id,
            UserName = email,
            Email = email,
            Name = id,
            EmailConfirmed = true
        };
        Assert.True((await userManager.CreateAsync(user)).Succeeded);
        Assert.True((await userManager.AddClaimAsync(user, new Claim(Constants.JOINED_CLOUD_CLAIM, cloudId.ToString()))).Succeeded);
        return user;
    }

    private static void SetCurrentUser(AsyncServiceScope scope, string userId, int cloudId, bool isAdmin = false)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId),
            new(Constants.JOINED_CLOUD_CLAIM, cloudId.ToString())
        };
        if (isAdmin)
        {
            claims.Add(new Claim(ClaimTypes.Role, Constants.AdminRole));
        }

        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        accessor.HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"))
        };
    }
}
