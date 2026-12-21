using System.Data.Common;
using Borderland.Dreams.Data;
using Borderland.Dreams.Enums;
using Borderland.Dreams.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Borderland.Dreams.Tests;

public class AuditLoggingTests
{
    [Fact]
    public async Task SaveChangesAsyncBatchesUntrackedDreamLookupsWithoutSyncQueries()
    {
        var interceptor = new SyncGuardAndSelectCounterInterceptor();
        await using var database = new FundingTestDatabase(interceptor);

        await using (var seedScope = database.CreateScope())
        {
            var context = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await context.Database.EnsureCreatedAsync();

            context.Users.Add(new User { Id = "author-1", UserName = "author1", Name = "Author One" });
            context.Cloud.AddRange(
                new Cloud { ID = 10, Name = "Cloud Ten", Slug = "cloud-ten" },
                new Cloud { ID = 20, Name = "Cloud Twenty", Slug = "cloud-twenty" });
            context.Dream.AddRange(
                new Dream { ID = 100, Name = "Active Dream", CloudID = 10, IsDeleted = false },
                new Dream { ID = 200, Name = "Soft-Deleted Dream", CloudID = 20, IsDeleted = true });

            await context.SaveChangesAsync();
        }

        await using (var saveScope = database.CreateScope())
        {
            var context = saveScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            interceptor.Reset();

            context.Comment.Add(new Comment
            {
                DreamID = 100,
                AuthorID = "author-1",
                Body = "Comment on active dream"
            });
            context.BudgetItem.Add(new BudgetItem
            {
                DreamID = 100,
                Name = "Materials",
                MinAmount = 10,
                MaxAmount = 20
            });
            context.Fund.Add(new Fund
            {
                DreamID = 200,
                UserID = "author-1",
                Amount = 50m
            });

            await context.SaveChangesAsync();

            Assert.Equal(0, interceptor.SyncCommandCount);
            Assert.Equal(1, interceptor.AsyncDreamSelectCount);
        }

        await using var verifyScope = database.CreateScope();
        var verifyContext = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var auditRows = await verifyContext.AuditLog
            .Where(a => a.EntityType == "Comment" || a.EntityType == "Budget item" || a.EntityType == "Fund")
            .ToListAsync();

        Assert.Equal(3, auditRows.Count);
        Assert.Equal(10, Assert.Single(auditRows, a => a.EntityType == "Comment").CloudID);
        Assert.Equal(10, Assert.Single(auditRows, a => a.EntityType == "Budget item").CloudID);
        Assert.Equal(20, Assert.Single(auditRows, a => a.EntityType == "Fund").CloudID);
    }

    [Fact]
    public async Task SaveChangesAsyncResolvesPositiveDreamIdForDreamTagsOnNewlyAddedDream()
    {
        await using var database = new FundingTestDatabase();
        int cloudId;
        int tag1Id;
        int tag2Id;

        await using (var seedScope = database.CreateScope())
        {
            var context = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await context.Database.EnsureCreatedAsync();

            var cloud = new Cloud { Name = "Tag Cloud", Slug = "tag-cloud" };
            context.Cloud.Add(cloud);
            await context.SaveChangesAsync();
            cloudId = cloud.ID;

            var tag1 = new Tag { CloudID = cloudId, Title = "Art" };
            var tag2 = new Tag { CloudID = cloudId, Title = "Music" };
            context.Tag.AddRange(tag1, tag2);
            await context.SaveChangesAsync();
            tag1Id = tag1.ID;
            tag2Id = tag2.ID;
        }

        int newDreamId;
        await using (var createScope = database.CreateScope())
        {
            var context = createScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var tags = await context.Tag.Where(t => t.ID == tag1Id || t.ID == tag2Id).ToListAsync();

            var dream = new Dream
            {
                Name = "Tagged New Dream",
                CloudID = cloudId,
                Status = DreamStatus.Draft,
                Tags = tags
            };
            context.Dream.Add(dream);
            await context.SaveChangesAsync();
            newDreamId = dream.ID;
        }

        Assert.True(newDreamId > 0);

        await using var verifyScope = database.CreateScope();
        var verifyContext = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var dreamAudits = await verifyContext.AuditLog
            .Where(a => a.EntityType == "Dream")
            .ToListAsync();

        var createdAudit = Assert.Single(dreamAudits, a => a.Action == "Created");
        Assert.Equal(newDreamId, createdAudit.EntityID);
        Assert.Equal(cloudId, createdAudit.CloudID);

        var tagAudits = dreamAudits.Where(a => a.Action == "Updated").ToList();
        Assert.Equal(2, tagAudits.Count);
        Assert.All(tagAudits, audit =>
        {
            Assert.True(audit.EntityID > 0, $"Expected positive EntityID, got {audit.EntityID}");
            Assert.Equal(newDreamId, audit.EntityID);
            Assert.Equal(cloudId, audit.CloudID);
            Assert.Equal("Tagged New Dream", audit.EntityName);
        });
        Assert.Contains(tagAudits, a => a.Changes.Contains("Art"));
        Assert.Contains(tagAudits, a => a.Changes.Contains("Music"));
    }

    [Fact]
    public async Task SaveChangesAsyncAuditsTagAddAndRemoveOnExistingDream()
    {
        await using var database = new FundingTestDatabase();
        int cloudId;
        int dreamId;
        int tag1Id;
        int tag2Id;

        await using (var seedScope = database.CreateScope())
        {
            var context = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await context.Database.EnsureCreatedAsync();

            var cloud = new Cloud { Name = "Tag Cloud 2", Slug = "tag-cloud-2" };
            context.Cloud.Add(cloud);
            await context.SaveChangesAsync();
            cloudId = cloud.ID;

            var tag1 = new Tag { CloudID = cloudId, Title = "Light" };
            var tag2 = new Tag { CloudID = cloudId, Title = "Sound" };
            context.Tag.AddRange(tag1, tag2);
            await context.SaveChangesAsync();
            tag1Id = tag1.ID;
            tag2Id = tag2.ID;

            var dream = new Dream
            {
                Name = "Existing Dream",
                CloudID = cloudId,
                Status = DreamStatus.Draft,
                Tags = [tag1]
            };
            context.Dream.Add(dream);
            await context.SaveChangesAsync();
            dreamId = dream.ID;
        }

        await using (var updateScope = database.CreateScope())
        {
            var context = updateScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var dream = await context.Dream.Include(d => d.Tags).SingleAsync(d => d.ID == dreamId);
            var tag2 = await context.Tag.SingleAsync(t => t.ID == tag2Id);

            dream.Tags.Clear();
            dream.Tags.Add(tag2);
            await context.SaveChangesAsync();
        }

        await using var verifyScope = database.CreateScope();
        var verifyContext = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var tagAudits = await verifyContext.AuditLog
            .Where(a => a.EntityType == "Dream" && a.EntityID == dreamId && a.Action == "Updated")
            .ToListAsync();

        // 1 from initial seed (Light added), 2 from update (Light removed, Sound added)
        Assert.Equal(3, tagAudits.Count);
        Assert.All(tagAudits, audit =>
        {
            Assert.Equal(dreamId, audit.EntityID);
            Assert.Equal(cloudId, audit.CloudID);
            Assert.Equal("Existing Dream", audit.EntityName);
        });
        Assert.Contains(tagAudits, a => a.Changes.Contains("\"OldValue\":\"Light\",\"NewValue\":null"));
        Assert.Contains(tagAudits, a => a.Changes.Contains("\"OldValue\":null,\"NewValue\":\"Sound\""));
    }

    private sealed class SyncGuardAndSelectCounterInterceptor : DbCommandInterceptor
    {
        public int SyncCommandCount { get; private set; }
        public int AsyncDreamSelectCount { get; private set; }

        public void Reset()
        {
            SyncCommandCount = 0;
            AsyncDreamSelectCount = 0;
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            SyncCommandCount++;
            return result;
        }

        public override InterceptionResult<object> ScalarExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<object> result)
        {
            SyncCommandCount++;
            return result;
        }

        public override InterceptionResult<int> NonQueryExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result)
        {
            SyncCommandCount++;
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            var sql = command.CommandText.TrimStart();
            if (sql.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) &&
                sql.Contains("\"Dream\"", StringComparison.OrdinalIgnoreCase))
            {
                AsyncDreamSelectCount++;
            }

            return ValueTask.FromResult(result);
        }
    }
}
