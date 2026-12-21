using System.Security.Claims;
using Borderland.Dreams.Areas.Identity.Pages.Account.Manage;
using Borderland.Dreams.Data;
using Borderland.Dreams.Enums;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Middleware;
using Borderland.Dreams.Models;
using Borderland.Dreams.Services;
using Borderland.Dreams.ViewModels;
using Hangfire;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Borderland.Dreams.Tests;

public class ReadOnlyQueryNoTrackingTests
{
    [Fact]
    public async Task CloudServiceGetAllDoesNotTrackEntities()
    {
        await using var database = new FundingTestDatabase();
        await Seed(database);

        await using var scope = database.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var service = scope.ServiceProvider.GetRequiredService<ICloudService>();

        var clouds = await service.GetAll();

        Assert.Single(clouds);
        Assert.Equal("First", clouds[0].Name);
        Assert.Empty(context.ChangeTracker.Entries());
    }

    [Fact]
    public async Task TagServiceGetAllDoesNotTrackEntities()
    {
        await using var database = new FundingTestDatabase();
        await Seed(database);

        await using var scope = database.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var service = scope.ServiceProvider.GetRequiredService<ITagService>();

        var tags = await service.GetAll();

        Assert.Single(tags);
        Assert.Equal("Art", tags[0].Title);
        Assert.Empty(context.ChangeTracker.Entries());
    }

    [Fact]
    public async Task TagServiceGetByIdDoesNotTrackEntities()
    {
        await using var database = new FundingTestDatabase();
        await Seed(database);

        await using var scope = database.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var service = scope.ServiceProvider.GetRequiredService<ITagService>();

        var tag = await service.GetById(1);

        Assert.NotNull(tag);
        Assert.Equal("Art", tag.Title);
        Assert.Empty(context.ChangeTracker.Entries());
    }

    [Fact]
    public async Task TagServiceUpdateAndDeleteStillPersistChanges()
    {
        await using var database = new FundingTestDatabase();
        await Seed(database);

        await using (var updateScope = database.CreateScope())
        {
            var service = updateScope.ServiceProvider.GetRequiredService<ITagService>();
            var updated = await service.Update(new TagViewModel { ID = 1, Title = "Music" });
            Assert.True(updated);
        }

        await using (var verifyUpdateScope = database.CreateScope())
        {
            var service = verifyUpdateScope.ServiceProvider.GetRequiredService<ITagService>();
            var tag = await service.GetById(1);
            Assert.NotNull(tag);
            Assert.Equal("Music", tag.Title);
        }

        await using (var deleteScope = database.CreateScope())
        {
            var service = deleteScope.ServiceProvider.GetRequiredService<ITagService>();
            var deleted = await service.Delete(1);
            Assert.True(deleted);
        }

        await using (var verifyDeleteScope = database.CreateScope())
        {
            var service = verifyDeleteScope.ServiceProvider.GetRequiredService<ITagService>();
            Assert.Null(await service.GetById(1));
        }
    }

    [Fact]
    public async Task FundingRoundServiceGetAllDoesNotTrackEntities()
    {
        await using var database = new FundingTestDatabase();
        await Seed(database);

        await using var scope = database.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var service = scope.ServiceProvider.GetRequiredService<IFundingRoundService>();

        var rounds = await service.GetAll();

        Assert.Single(rounds);
        Assert.Equal(100m, rounds[0].AllocationPerUser);
        Assert.Empty(context.ChangeTracker.Entries());
    }

    [Fact]
    public async Task EmailManagementServiceGetEmailsAsyncDoesNotTrackEntities()
    {
        await using var database = new FundingTestDatabase();
        await Seed(database);

        await using var scope = database.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var service = CreateEmailManagementService(scope.ServiceProvider);

        var emails = await service.GetEmailsAsync();

        Assert.Single(emails);
        Assert.Equal("Hello", emails[0].Subject);
        Assert.Empty(context.ChangeTracker.Entries());
    }

    [Fact]
    public async Task EmailManagementServiceGetSettingsAsyncDoesNotTrackEntities()
    {
        await using var database = new FundingTestDatabase();
        await Seed(database);

        await using var scope = database.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var service = CreateEmailManagementService(scope.ServiceProvider);

        var settings = await service.GetSettingsAsync();

        Assert.Equal("dreams@example.com", settings.FromAddress);
        Assert.Equal("Borderland Dreams", settings.FromName);
        Assert.Empty(context.ChangeTracker.Entries());
    }

    [Fact]
    public async Task FundedDreamsModelOnGetAsyncReturnsGroupedFundsWithoutTrackingFundsOrDreams()
    {
        await using var database = new FundingTestDatabase();
        await Seed(database);

        await using var scope = database.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var pageModel = new FundedDreamsModel(context, userManager)
        {
            PageContext = new PageContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, "user-1")], "Test"))
                }
            }
        };

        var result = await pageModel.OnGetAsync();

        Assert.IsType<PageResult>(result);
        var group = Assert.Single(pageModel.Clouds);
        Assert.Equal(1, group.CloudId);
        Assert.Equal("First", group.CloudName);
        Assert.Equal(25m, group.TotalAmountFunded);
        var dream = Assert.Single(group.Dreams);
        Assert.Equal("Dream One", dream.Name);
        Assert.Equal(25m, dream.AmountFundedByMe);
        Assert.Empty(context.ChangeTracker.Entries<Fund>());
        Assert.Empty(context.ChangeTracker.Entries<Dream>());
        Assert.Empty(context.ChangeTracker.Entries<Cloud>());
    }

    [Fact]
    public async Task WalletsModelOnGetAsyncReturnsWalletsWithoutTrackingClouds()
    {
        await using var database = new FundingTestDatabase();
        await Seed(database);

        await using var scope = database.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var pageModel = new WalletsModel(context, userManager)
        {
            PageContext = new PageContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, "user-1")], "Test"))
                }
            }
        };

        var result = await pageModel.OnGetAsync();

        Assert.IsType<PageResult>(result);
        var wallet = Assert.Single(pageModel.Wallets);
        Assert.Equal(1, wallet.CloudId);
        Assert.Equal("First", wallet.CloudName);
        Assert.Equal(75m, wallet.Balance);
        Assert.Empty(context.ChangeTracker.Entries<Cloud>());
    }

    private static EmailManagementService CreateEmailManagementService(IServiceProvider services) =>
        new(
            services.GetRequiredService<ApplicationDbContext>(),
            new ConfigurationBuilder().Build(),
            services.GetRequiredService<IMapperFacade>(),
            services.GetRequiredService<IAppTime>(),
            services.GetRequiredService<ICloudNameResolver>(),
            services.GetRequiredService<IBackgroundJobClient>(),
            NullLogger<EmailManagementService>.Instance);

    private static async Task Seed(FundingTestDatabase database)
    {
        await using var scope = database.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await context.Database.EnsureCreatedAsync();

        context.Cloud.Add(new Cloud { ID = 1, Name = "First", Slug = "first" });
        context.Users.Add(new User { Id = "user-1", UserName = "user-1" });
        context.Tag.Add(new Tag { ID = 1, CloudID = 1, Title = "Art" });
        context.Wallet.Add(new Wallet { UserID = "user-1", CloudID = 1, Balance = 75m });
        context.Dream.Add(new Dream
        {
            ID = 1,
            CloudID = 1,
            Name = "Dream One",
            Status = DreamStatus.ReadyForFunding,
            Dreamers = [new Dreamer { UserID = "user-1", IsMainDreamer = true }],
            Funds = [new Fund { UserID = "user-1", Amount = 25m }]
        });
        context.FundingRound.Add(new FundingRound
        {
            ID = 1,
            CloudID = 1,
            StartDateUtc = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
            EndDateUtc = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc),
            AllocationPerUser = 100m
        });
        context.EmailSettings.Add(new EmailSettings
        {
            ID = 1,
            FromAddress = "dreams@example.com",
            FromName = "Borderland Dreams"
        });
        context.Email.Add(new Email
        {
            ID = 1,
            CloudID = 1,
            Subject = "Hello",
            Body = "World",
            Audience = EmailAudience.AllDreams,
            Status = EmailStatus.Sent
        });

        await context.SaveChangesAsync();
    }
}
