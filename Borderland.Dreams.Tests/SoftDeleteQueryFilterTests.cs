using Borderland.Dreams.Data;
using Borderland.Dreams.Enums;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Borderland.Dreams.Tests;

public class SoftDeleteQueryFilterTests
{
    [Fact]
    public async Task GetDreamsByUserIdExcludesDreamsInSoftDeletedClouds()
    {
        await using var database = new FundingTestDatabase();
        const string userId = "dreamer-1";

        await using (var seedScope = database.CreateScope())
        {
            var context = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await context.Database.EnsureCreatedAsync();

            context.Users.Add(new User { Id = userId, UserName = "dreamer1", Name = "Dreamer One" });
            context.Cloud.AddRange(
                new Cloud { ID = 1, Name = "Active Cloud", Slug = "active-cloud", IsDeleted = false },
                new Cloud { ID = 2, Name = "Deleted Cloud", Slug = "deleted-cloud", IsDeleted = true });
            context.Dream.AddRange(
                new Dream
                {
                    ID = 1,
                    Name = "Active Cloud Dream",
                    CloudID = 1,
                    Status = DreamStatus.ReadyForFunding,
                    IsDeleted = false,
                    Dreamers = [new Dreamer { UserID = userId, IsMainDreamer = true }]
                },
                new Dream
                {
                    ID = 2,
                    Name = "Deleted Cloud Dream",
                    CloudID = 2,
                    Status = DreamStatus.ReadyForFunding,
                    IsDeleted = false,
                    Dreamers = [new Dreamer { UserID = userId, IsMainDreamer = true }]
                });

            await context.SaveChangesAsync();
        }

        await using var queryScope = database.CreateScope();
        var dreamService = queryScope.ServiceProvider.GetRequiredService<IDreamService>();

        var dreams = await dreamService.GetDreamsByUserId(userId);

        var dream = Assert.Single(dreams);
        Assert.Equal(1, dream.ID);
        Assert.Equal("Active Cloud Dream", dream.Name);
        Assert.Equal("Active Cloud", dream.CloudName);
    }

    [Fact]
    public async Task DreamAndCommentQueryFiltersExcludeSoftDeletedDreamsAndClouds()
    {
        await using var database = new FundingTestDatabase();
        const string userId = "member-1";

        await using (var seedScope = database.CreateScope())
        {
            var context = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await context.Database.EnsureCreatedAsync();

            context.Users.Add(new User { Id = userId, UserName = "member1", Name = "Member One" });
            context.Cloud.AddRange(
                new Cloud { ID = 1, Name = "Active Cloud", Slug = "active-cloud", IsDeleted = false },
                new Cloud { ID = 2, Name = "Deleted Cloud", Slug = "deleted-cloud", IsDeleted = true });
            context.Dream.AddRange(
                new Dream { ID = 1, Name = "Active Dream", CloudID = 1, IsDeleted = false },
                new Dream { ID = 2, Name = "Deleted Dream", CloudID = 1, IsDeleted = true },
                new Dream { ID = 3, Name = "Dream In Deleted Cloud", CloudID = 2, IsDeleted = false });
            context.Comment.AddRange(
                new Comment { ID = 1, DreamID = 1, AuthorID = userId, Body = "Active comment" },
                new Comment { ID = 2, DreamID = 2, AuthorID = userId, Body = "Comment on deleted dream" },
                new Comment { ID = 3, DreamID = 3, AuthorID = userId, Body = "Comment in deleted cloud" });

            await context.SaveChangesAsync();
        }

        await using var queryScope = database.CreateScope();
        var dbContext = queryScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var commentService = queryScope.ServiceProvider.GetRequiredService<ICommentService>();

        var visibleDreams = await dbContext.Dream.AsNoTracking().ToListAsync();
        Assert.Equal([1], visibleDreams.Select(d => d.ID));

        var visibleComments = await dbContext.Comment.AsNoTracking().ToListAsync();
        Assert.Equal([1], visibleComments.Select(c => c.ID));

        Assert.Single(await commentService.GetForDream(1));
        Assert.Empty(await commentService.GetForDream(2));
        Assert.Empty(await commentService.GetForDream(3));
    }
}
