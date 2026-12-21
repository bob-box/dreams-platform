using System.Security.Claims;
using Borderland.Dreams.Areas.Identity.Pages.Account.Manage;
using Borderland.Dreams.Data;
using Borderland.Dreams.Enums;
using Borderland.Dreams.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.DependencyInjection;

namespace Borderland.Dreams.Tests;

public class FundedDreamsTests
{
    [Fact]
    public async Task OnGetAsyncSumsMultiRoundContributionsPerDreamAndExcludesSoftDeletedDreamsAndClouds()
    {
        await using var database = new FundingTestDatabase();
        const string userId = "funder-1";

        await using (var seedScope = database.CreateScope())
        {
            var context = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await context.Database.EnsureCreatedAsync();

            context.Users.Add(new User { Id = userId, UserName = "funder1", Name = "Funder One" });
            context.Cloud.AddRange(
                new Cloud { ID = 1, Name = "Active Cloud", Slug = "active-cloud", IsDeleted = false },
                new Cloud { ID = 2, Name = "Deleted Cloud", Slug = "deleted-cloud", IsDeleted = true });

            var round1 = new FundingRound
            {
                ID = 1,
                CloudID = 1,
                StartDateUtc = database.Clock.UtcNow.AddDays(-10),
                EndDateUtc = database.Clock.UtcNow.AddDays(-5)
            };
            var round2 = new FundingRound
            {
                ID = 2,
                CloudID = 1,
                StartDateUtc = database.Clock.UtcNow.AddDays(-4),
                EndDateUtc = database.Clock.UtcNow.AddDays(-1)
            };
            context.FundingRound.AddRange(round1, round2);

            context.Dream.AddRange(
                new Dream
                {
                    ID = 1,
                    Name = "Dream A",
                    CloudID = 1,
                    Status = DreamStatus.PartiallyFunded,
                    IsDeleted = false,
                    Funds =
                    [
                        new Fund { UserID = userId, Amount = 25m, FundingRoundID = 1 },
                        new Fund { UserID = userId, Amount = 40m, FundingRoundID = 2 }
                    ]
                },
                new Dream
                {
                    ID = 2,
                    Name = "Dream B",
                    CloudID = 1,
                    Status = DreamStatus.PartiallyFunded,
                    IsDeleted = false,
                    Funds =
                    [
                        new Fund { UserID = userId, Amount = 15m, FundingRoundID = 1 }
                    ]
                },
                new Dream
                {
                    ID = 3,
                    Name = "Deleted Dream",
                    CloudID = 1,
                    Status = DreamStatus.PartiallyFunded,
                    IsDeleted = true,
                    Funds =
                    [
                        new Fund { UserID = userId, Amount = 10m, FundingRoundID = 1 }
                    ]
                },
                new Dream
                {
                    ID = 4,
                    Name = "Dream In Deleted Cloud",
                    CloudID = 2,
                    Status = DreamStatus.PartiallyFunded,
                    IsDeleted = false,
                    Funds =
                    [
                        new Fund { UserID = userId, Amount = 20m }
                    ]
                });

            await context.SaveChangesAsync();
        }

        await using var pageScope = database.CreateScope();
        var dbContext = pageScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var userManager = pageScope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var model = new FundedDreamsModel(dbContext, userManager)
        {
            PageContext = new PageContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, userId)],
                        "TestAuth"))
                }
            }
        };

        var result = await model.OnGetAsync();

        Assert.IsType<PageResult>(result);
        var cloudGroup = Assert.Single(model.Clouds);
        Assert.Equal(1, cloudGroup.CloudId);
        Assert.Equal("Active Cloud", cloudGroup.CloudName);
        Assert.Equal("active-cloud", cloudGroup.CloudSlug);
        Assert.Equal(80m, cloudGroup.TotalAmountFunded);
        Assert.Equal(2, cloudGroup.Dreams.Count);

        var dreamA = Assert.Single(cloudGroup.Dreams, d => d.ID == 1);
        Assert.Equal("Dream A", dreamA.Name);
        Assert.Equal(65m, dreamA.AmountFundedByMe);

        var dreamB = Assert.Single(cloudGroup.Dreams, d => d.ID == 2);
        Assert.Equal("Dream B", dreamB.Name);
        Assert.Equal(15m, dreamB.AmountFundedByMe);
    }
}
