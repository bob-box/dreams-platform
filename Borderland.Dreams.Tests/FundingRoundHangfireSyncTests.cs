using Borderland.Dreams.Data;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Models;
using Borderland.Dreams.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Borderland.Dreams.Tests;

public class FundingRoundHangfireSyncTests
{
    [Fact]
    public async Task Update_WhenSaveChangesFails_DoesNotCancelOrScheduleHangfireJobs()
    {
        var jobs = new RecordingBackgroundJobClient();
        var interceptor = new FaultInjectingSaveChangesInterceptor(jobs.Events);
        await using var database = new FundingTestDatabase(jobs, interceptor);

        var (cloudId, roundId) = await SeedFutureFundingRoundAsync(database, "old-start", "old-end");

        interceptor.Enabled = true;
        interceptor.FailOnSaveCall = call => call == 1 ? new DbUpdateException("Simulated DB failure") : null;

        await using var scope = database.CreateScope(cloudId);
        var service = scope.ServiceProvider.GetRequiredService<IFundingRoundService>();

        await Assert.ThrowsAsync<DbUpdateException>(() => service.Update(new FundingRoundViewModel
        {
            ID = roundId,
            CloudID = cloudId,
            StartDate = database.Clock.UtcNow.AddDays(3),
            EndDate = database.Clock.UtcNow.AddDays(5),
            AllocationPerUser = 250m,
            MaxPercentagePerDream = 50m
        }));

        Assert.Empty(jobs.DeletedJobIds);
        Assert.Empty(jobs.CreatedJobIds);
    }

    [Fact]
    public async Task Update_WhenJobIdSaveFails_CancelsNewJobsAndPreservesPreviousJobs()
    {
        var jobs = new RecordingBackgroundJobClient();
        var interceptor = new FaultInjectingSaveChangesInterceptor(jobs.Events);
        await using var database = new FundingTestDatabase(jobs, interceptor);

        var originalStart = database.Clock.UtcNow.AddDays(1);
        var originalEnd = database.Clock.UtcNow.AddDays(2);
        var (cloudId, roundId) = await SeedFutureFundingRoundAsync(database, "old-start", "old-end");

        interceptor.Enabled = true;
        interceptor.FailOnSaveCall = call => call == 2 ? new DbUpdateException("Simulated job ID save failure") : null;

        await using (var scope = database.CreateScope(cloudId))
        {
            var service = scope.ServiceProvider.GetRequiredService<IFundingRoundService>();

            await Assert.ThrowsAsync<DbUpdateException>(() => service.Update(new FundingRoundViewModel
            {
                ID = roundId,
                CloudID = cloudId,
                StartDate = database.Clock.UtcNow.AddDays(3),
                EndDate = database.Clock.UtcNow.AddDays(5),
                AllocationPerUser = 250m,
                MaxPercentagePerDream = 50m
            }));
        }

        Assert.DoesNotContain("old-start", jobs.DeletedJobIds);
        Assert.DoesNotContain("old-end", jobs.DeletedJobIds);
        Assert.Contains("job-1", jobs.DeletedJobIds);
        Assert.Contains("job-2", jobs.DeletedJobIds);

        await using var verifyScope = database.CreateScope(cloudId);
        var verifyContext = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var persisted = await verifyContext.FundingRound.AsNoTracking().SingleAsync(r => r.ID == roundId);

        Assert.Equal(originalStart, persisted.StartDateUtc);
        Assert.Equal(originalEnd, persisted.EndDateUtc);
        Assert.Equal(100m, persisted.AllocationPerUser);
        Assert.Equal(100m, persisted.MaxPercentagePerDream);
        Assert.Equal("old-start", persisted.StartJobId);
        Assert.Equal("old-end", persisted.EndJobId);
    }

    [Fact]
    public async Task Update_WhenScheduleFails_RollsBackRoundAndPreservesPreviousJobs()
    {
        var jobs = new RecordingBackgroundJobClient
        {
            CreateExceptionFactory = call => call == 2 ? new InvalidOperationException("Simulated Hangfire failure") : null
        };
        await using var database = new FundingTestDatabase(jobs);

        var originalStart = database.Clock.UtcNow.AddDays(1);
        var originalEnd = database.Clock.UtcNow.AddDays(2);
        var (cloudId, roundId) = await SeedFutureFundingRoundAsync(database, "old-start", "old-end");

        await using (var scope = database.CreateScope(cloudId))
        {
            var service = scope.ServiceProvider.GetRequiredService<IFundingRoundService>();

            await Assert.ThrowsAsync<InvalidOperationException>(() => service.Update(new FundingRoundViewModel
            {
                ID = roundId,
                CloudID = cloudId,
                StartDate = database.Clock.UtcNow.AddDays(3),
                EndDate = database.Clock.UtcNow.AddDays(5),
                AllocationPerUser = 250m,
                MaxPercentagePerDream = 50m
            }));
        }

        Assert.DoesNotContain("old-start", jobs.DeletedJobIds);
        Assert.DoesNotContain("old-end", jobs.DeletedJobIds);
        Assert.Contains("job-1", jobs.DeletedJobIds);

        await using var verifyScope = database.CreateScope(cloudId);
        var verifyContext = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var persisted = await verifyContext.FundingRound.AsNoTracking().SingleAsync(r => r.ID == roundId);

        Assert.Equal(originalStart, persisted.StartDateUtc);
        Assert.Equal(originalEnd, persisted.EndDateUtc);
        Assert.Equal(100m, persisted.AllocationPerUser);
        Assert.Equal(100m, persisted.MaxPercentagePerDream);
        Assert.Equal("old-start", persisted.StartJobId);
        Assert.Equal("old-end", persisted.EndJobId);
    }

    [Fact]
    public async Task Update_Succeeds_CommitsBeforeCancellingPreviousJobsAndPersistsNewJobIds()
    {
        var jobs = new RecordingBackgroundJobClient();
        var interceptor = new FaultInjectingSaveChangesInterceptor(jobs.Events);
        await using var database = new FundingTestDatabase(jobs, interceptor);

        var (cloudId, roundId) = await SeedFutureFundingRoundAsync(database, "old-start", "old-end");
        var newStart = database.Clock.UtcNow.AddDays(3);
        var newEnd = database.Clock.UtcNow.AddDays(5);

        interceptor.Enabled = true;

        await using (var scope = database.CreateScope(cloudId))
        {
            var service = scope.ServiceProvider.GetRequiredService<IFundingRoundService>();
            var result = await service.Update(new FundingRoundViewModel
            {
                ID = roundId,
                CloudID = cloudId,
                StartDate = newStart,
                EndDate = newEnd,
                AllocationPerUser = 250m,
                MaxPercentagePerDream = 50m
            });

            Assert.Equal(FundingRoundServiceStatus.Success, result.Status);
        }

        var lastSaveIndex = jobs.Events.FindLastIndex(e => e.StartsWith("save:", StringComparison.Ordinal));
        var deleteOldStartIndex = jobs.Events.IndexOf("delete:old-start");
        var deleteOldEndIndex = jobs.Events.IndexOf("delete:old-end");

        Assert.True(lastSaveIndex >= 0, "Expected SaveChangesAsync to be recorded.");
        Assert.True(deleteOldStartIndex > lastSaveIndex, $"Expected old start job deletion after final save, got: {string.Join(", ", jobs.Events)}");
        Assert.True(deleteOldEndIndex > lastSaveIndex, $"Expected old end job deletion after final save, got: {string.Join(", ", jobs.Events)}");

        await using var verifyScope = database.CreateScope(cloudId);
        var verifyContext = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var persisted = await verifyContext.FundingRound.AsNoTracking().SingleAsync(r => r.ID == roundId);

        Assert.Equal(newStart, persisted.StartDateUtc);
        Assert.Equal(newEnd, persisted.EndDateUtc);
        Assert.Equal(250m, persisted.AllocationPerUser);
        Assert.Equal(50m, persisted.MaxPercentagePerDream);
        Assert.Equal("job-1", persisted.StartJobId);
        Assert.Equal("job-2", persisted.EndJobId);
    }

    [Fact]
    public async Task Delete_WhenSaveChangesFails_DoesNotCancelHangfireJobs()
    {
        var jobs = new RecordingBackgroundJobClient();
        var interceptor = new FaultInjectingSaveChangesInterceptor(jobs.Events);
        await using var database = new FundingTestDatabase(jobs, interceptor);

        var (cloudId, roundId) = await SeedFutureFundingRoundAsync(database, "old-start", "old-end");

        interceptor.Enabled = true;
        interceptor.FailOnSaveCall = call => call == 1 ? new DbUpdateException("Simulated DB delete failure") : null;

        await using var scope = database.CreateScope(cloudId);
        var service = scope.ServiceProvider.GetRequiredService<IFundingRoundService>();

        await Assert.ThrowsAsync<DbUpdateException>(() => service.Delete(roundId));

        Assert.Empty(jobs.DeletedJobIds);
    }

    [Fact]
    public async Task Delete_Succeeds_RemovesRoundAndCancelsHangfireJobs()
    {
        var jobs = new RecordingBackgroundJobClient();
        var interceptor = new FaultInjectingSaveChangesInterceptor(jobs.Events);
        await using var database = new FundingTestDatabase(jobs, interceptor);

        var (cloudId, roundId) = await SeedFutureFundingRoundAsync(database, "old-start", "old-end");

        interceptor.Enabled = true;

        await using (var scope = database.CreateScope(cloudId))
        {
            var service = scope.ServiceProvider.GetRequiredService<IFundingRoundService>();
            var result = await service.Delete(roundId);
            Assert.Equal(FundingRoundServiceStatus.Success, result.Status);
        }

        var saveIndex = jobs.Events.IndexOf("save:1");
        var deleteStartIndex = jobs.Events.IndexOf("delete:old-start");
        var deleteEndIndex = jobs.Events.IndexOf("delete:old-end");

        Assert.True(saveIndex >= 0, "Expected SaveChangesAsync to be recorded.");
        Assert.True(deleteStartIndex > saveIndex, $"Expected start job deletion after save, got: {string.Join(", ", jobs.Events)}");
        Assert.True(deleteEndIndex > saveIndex, $"Expected end job deletion after save, got: {string.Join(", ", jobs.Events)}");

        await using var verifyScope = database.CreateScope(cloudId);
        var verifyContext = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(await verifyContext.FundingRound.AnyAsync(r => r.ID == roundId));
    }

    private static async Task<(int CloudId, int RoundId)> SeedFutureFundingRoundAsync(
        FundingTestDatabase database,
        string startJobId,
        string endJobId)
    {
        await using var scope = database.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await context.Database.EnsureCreatedAsync();

        var cloud = new Cloud { Name = "Test Cloud", Slug = "test-cloud", TotalFundsAvailable = 10000m };
        context.Cloud.Add(cloud);
        await context.SaveChangesAsync();

        var round = new FundingRound
        {
            CloudID = cloud.ID,
            StartDateUtc = database.Clock.UtcNow.AddDays(1),
            EndDateUtc = database.Clock.UtcNow.AddDays(2),
            AllocationPerUser = 100m,
            MaxPercentagePerDream = 100m,
            StartJobId = startJobId,
            EndJobId = endJobId
        };
        context.FundingRound.Add(round);
        await context.SaveChangesAsync();

        return (cloud.ID, round.ID);
    }
}
