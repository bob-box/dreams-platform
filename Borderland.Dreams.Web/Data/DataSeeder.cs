using Borderland.Dreams.Authorization;
using Borderland.Dreams.Models;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Borderland.Dreams.Utils;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Scheduling;

namespace Borderland.Dreams.Data;

public static class DataSeeder
{
    private static AppTime _appTime = null!; // Will be set in SeedAsync method

    public static void Seed(ApplicationDbContext context)
    {
        SeedAsync(context.ApplicationServiceProvider).GetAwaiter().GetResult();
    }

    public static async Task SeedAsync(IServiceProvider serviceProvider)
    {
        _appTime = serviceProvider.GetRequiredService<IAppTime>() as AppTime ?? throw new Exception("Failed to resolve AppTime from service provider.");
        await AddRolesAsync(serviceProvider);
        string adminId = await AddAdminUserAsync(serviceProvider);
        string userId = await AddUserAsync(serviceProvider);
        int cloudId = await AddTestCloudAsync(serviceProvider);
        await AddUsersToCloudAsync(serviceProvider, cloudId, adminId, userId);
        var testTags = await AddTestTagsAsync(serviceProvider, cloudId);
        var firstTag = testTags.First();
        var dreamId = await AddTestDreamAsync(serviceProvider, userId, cloudId, firstTag);
        var fundingRoundId = await AddTestFundingRoundAsync(serviceProvider, cloudId);
        await AddFundsToTestDreamAsync(serviceProvider, cloudId, userId, dreamId, fundingRoundId);
    }

    private static async Task AddRolesAsync(IServiceProvider serviceProvider)
    {
        var roleManager = serviceProvider.GetRequiredService<RoleManager<IdentityRole>>();

        var roles = new[] { Constants.AdminRole, Constants.MemberRole };
        foreach (var role in roles)
        {
            if (!await roleManager.RoleExistsAsync(role))
            {
                await roleManager.CreateAsync(new IdentityRole(role));
            }
        }
    }

    private static async Task<string> AddAdminUserAsync(IServiceProvider serviceProvider)
    {
        var userManager = serviceProvider.GetRequiredService<UserManager<User>>();

        var adminEmail = "admin@dreams.com";
        var adminPassword = "password1";

        var userExist = await userManager.FindByEmailAsync(adminEmail);
        if (userExist == null)
        {
            var adminUser = new User
            {
                UserName = adminEmail,
                Name = "Admin User",
                Email = adminEmail,
                EmailConfirmed = true
            };

            var result = await userManager.CreateAsync(adminUser, adminPassword);
            if (result.Succeeded)
            {
                await userManager.AddToRoleAsync(adminUser, Constants.AdminRole);
                return adminUser.Id;
            }
            else
            {
                throw new Exception("Failed to create the admin user: " + string.Join(", ", result.Errors));
            }
        }

        return userExist.Id;
    }

    private static async Task<string> AddUserAsync(IServiceProvider serviceProvider)
    {
        var userManager = serviceProvider.GetRequiredService<UserManager<User>>();
        var userEmail = "user@dreams.com";
        var userPassword = "password1";
        var userExist = await userManager.FindByEmailAsync(userEmail);

        if (userExist == null)
        {
            var user = new User
            {
                UserName = userEmail,
                Name = "Test User",
                Email = userEmail,
                EmailConfirmed = true
            };

            var result = await userManager.CreateAsync(user, userPassword);
            if (result.Succeeded)
            {
                await userManager.AddToRoleAsync(user, Constants.MemberRole);
            }
            else
            {
                throw new Exception("Failed to create the user: " + string.Join(", ", result.Errors));
            }
            return user.Id;
        }
        return userExist.Id;
    }

    public static async Task<int> AddTestCloudAsync(IServiceProvider serviceProvider)
    {
        var context = serviceProvider.GetRequiredService<ApplicationDbContext>();
        var cloudExists = await context.Cloud.SingleOrDefaultAsync(x => x.Name == "test");
        if (cloudExists == null)
        {
            var cloud = new Cloud
            {
                Name = "test",
                Slug = CloudSlugGenerator.Generate("test"),
                TotalFundsAvailable = 1000m,
                TotalFundsSpent = 0m,
                DreamCreatePeriodStartUtc = _appTime.UtcNow,
                DreamCreatePeriodEndUtc = _appTime.UtcNow.AddDays(7),
                DreamEditDeadlineUtc = _appTime.UtcNow.AddDays(10),
                DreamApplicationFields =
                [
                    new DreamApplicationField
                    {
                        Title = "Description",
                        MaxCharacters = 10000,
                        DisplayOrder = 0
                    }
                ]
            };
            context.Cloud.Add(cloud);
            await context.SaveChangesAsync();
            return cloud.ID;
        }

        return cloudExists.ID;
    }

    private static async Task AddUsersToCloudAsync(IServiceProvider serviceProvider, int cloudId, params string[] userIds)
    {
        var userManager = serviceProvider.GetRequiredService<UserManager<User>>();
        var context = serviceProvider.GetRequiredService<ApplicationDbContext>();
        var joinedCloudClaim = new Claim(Constants.JOINED_CLOUD_CLAIM, cloudId.ToString());

        foreach (var userId in userIds.Distinct())
        {
            var user = await userManager.FindByIdAsync(userId) ?? throw new Exception($"Failed to find user with id '{userId}'.");
            var claims = await userManager.GetClaimsAsync(user);
            var alreadyJoined = claims.Any(claim =>
                claim.Type == joinedCloudClaim.Type &&
                claim.Value == joinedCloudClaim.Value);

            if (!alreadyJoined)
            {
                var result = await userManager.AddClaimAsync(user, joinedCloudClaim);
                user.Wallets.Add(new Wallet() { CloudID = cloudId });
                await context.SaveChangesAsync();
                if (!result.Succeeded)
                {
                    throw new Exception("Failed to add joined cloud claim: " + string.Join(", ", result.Errors.Select(error => error.Description)));
                }
            }
        }
    }

    private static async Task<List<Tag>> AddTestTagsAsync(IServiceProvider serviceProvider, int cloudId)
    {
        var context = serviceProvider.GetRequiredService<ApplicationDbContext>();
        var testTagTitles = new[] { "test tag 1", "test tag 2" };

        var existingTags = await context.Tag
            .Where(tag => tag.CloudID == cloudId && testTagTitles.Contains(tag.Title))
            .ToListAsync();

        var existingTitles = existingTags
            .Select(tag => tag.Title)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var newTags = testTagTitles
            .Where(title => !existingTitles.Contains(title))
            .Select(title => new Tag { CloudID = cloudId, Title = title })
            .ToList();

        if (newTags.Count > 0)
        {
            await context.Tag.AddRangeAsync(newTags);
            await context.SaveChangesAsync();
        }

        return existingTags
            .Concat(newTags)        // combine existing + newly inserted in memory
            .OrderBy(tag => tag.Title)
            .ToList();
    }

    private static async Task<int> AddTestDreamAsync(IServiceProvider serviceProvider, string userId, int cloudId, Tag tag)
    {
        var dreamName = "Test Dream";
        var context = serviceProvider.GetRequiredService<ApplicationDbContext>();

        var dream = await context.Dream
            .Include(x => x.Tags)
            .FirstOrDefaultAsync(x => x.Name == dreamName && x.CloudID == cloudId);

        if (dream == null)
        {
            var descriptionField = await context.DreamApplicationField
                .SingleAsync(field => field.CloudID == cloudId && field.DisplayOrder == 0);
            dream = new Dream
            {
                CloudID = cloudId,
                Name = dreamName,
                ApplicationAnswers =
                [
                    new DreamApplicationAnswer
                    {
                        FieldID = descriptionField.ID,
                        Value = "This is a test dream used for development and testing purposes."
                    }
                ],
                Tags = [tag],
                Status = Enums.DreamStatus.Active,
                Dreamers =
                [
                    new Dreamer { UserID = userId, IsMainDreamer = true }
                ]
            };
            context.Dream.Add(dream);
            await context.SaveChangesAsync();
        }

        if (!dream.Tags.Any(x => x.ID == tag.ID))
        {
            dream.Tags.Add(tag);
            await context.SaveChangesAsync();
        }
        return dream.ID;
    }

    public static async Task<int> AddTestFundingRoundAsync(IServiceProvider serviceProvider, int cloudId)
    {
        var context = serviceProvider.GetRequiredService<ApplicationDbContext>();
        var existingFundingRound = await context.FundingRound
            .Where(round => round.CloudID == cloudId)
            .SingleOrDefaultAsync();
        if (existingFundingRound != null)
            return existingFundingRound.ID;

        var fundingRound = new FundingRound
        {
            CloudID = cloudId,
            StartDateUtc = _appTime.UtcNow.AddDays(-1),
            EndDateUtc = _appTime.UtcNow.AddDays(30),
            MaxPercentagePerDream = 10m, // 10% of per-user allocation
            AllocationPerUser = 100m // each user receives 100 units
        };
        // await using var transaction = await context.Database.BeginTransactionAsync();
        context.FundingRound.Add(fundingRound);
        await context.SaveChangesAsync();

        var schedulerService = serviceProvider.GetRequiredService<FundingRoundSchedulerService>();
        schedulerService.ScheduleFundingRoundJobs(fundingRound);
        await context.SaveChangesAsync();
        // await transaction.CommitAsync();

        return fundingRound.ID;
    }

    private static async Task AddFundsToTestDreamAsync(IServiceProvider serviceProvider, int cloudId, string userId, int dreamId, int fundingRoundId)
    {
        var context = serviceProvider.GetRequiredService<ApplicationDbContext>();

        var existingFund = await context.Fund
            .FirstOrDefaultAsync(f => f.DreamID == dreamId && f.UserID == userId && f.FundingRoundID == fundingRoundId);

        if (existingFund == null)
        {
            var fund = new Fund
            {
                DreamID = dreamId,
                UserID = userId,
                FundingRoundID = fundingRoundId,
                Amount = 10m,
            };
            context.Fund.Add(fund);
            await context.SaveChangesAsync();
        }
    }
}