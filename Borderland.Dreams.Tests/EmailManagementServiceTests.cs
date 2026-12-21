using Borderland.Dreams.Data;
using Borderland.Dreams.Enums;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Middleware;
using Borderland.Dreams.Models;
using Borderland.Dreams.Services;
using Borderland.Dreams.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Borderland.Dreams.Tests;

public class EmailManagementServiceTests
{
    [Fact]
    public async Task UpdateEmailAsync_WhenSaveChangesFails_PreservesOriginalContentAndDoesNotDeletePreviousJob()
    {
        var jobs = new RecordingBackgroundJobClient();
        var interceptor = new FaultInjectingSaveChangesInterceptor(jobs.Events);
        await using var database = new FundingTestDatabase(jobs, interceptor);

        var originalScheduledAt = database.Clock.UtcNow.AddHours(2);
        var (cloudId, emailId) = await SeedScheduledEmailAsync(database, originalScheduledAt, "prev-job-1");

        interceptor.Enabled = true;
        interceptor.FailOnSaveCall = call => call == 1 ? new DbUpdateException("Simulated DB failure") : null;

        await using (var scope = database.CreateScope(cloudId))
        {
            var service = CreateService(scope, jobs, database.Clock);
            var result = await service.UpdateEmailAsync(emailId, new EmailViewModel
            {
                Subject = "Edited Subject",
                Body = "Edited Body",
                Audience = EmailAudience.DreamStatus,
                DreamStatus = DreamStatus.Active,
                ScheduledAt = database.Clock.UtcNow.AddHours(4)
            });

            Assert.Equal(EmailManagementStatus.Error, result.Status);
            Assert.Equal("The update could not be updated. Its previous scheduled time has been restored.", result.Message);
        }

        Assert.DoesNotContain("prev-job-1", jobs.DeletedJobIds);
        Assert.Contains("job-1", jobs.DeletedJobIds);

        await using var verifyScope = database.CreateScope(cloudId);
        var verifyContext = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var persisted = await verifyContext.Email.AsNoTracking().SingleAsync(item => item.ID == emailId);

        Assert.Equal(EmailStatus.Scheduled, persisted.Status);
        Assert.Equal("Original Subject", persisted.Subject);
        Assert.Equal("Original Body", persisted.Body);
        Assert.Equal(EmailAudience.AllDreams, persisted.Audience);
        Assert.Null(persisted.DreamStatus);
        Assert.Equal("[]", persisted.SelectedDreamIds);
        Assert.Equal(originalScheduledAt, persisted.ScheduledAtUtc);
        Assert.Equal("prev-job-1", persisted.HangfireJobId);
    }

    [Fact]
    public async Task UpdateEmailAsync_WhenScheduleFails_PreservesOriginalContentAndPreviousJob()
    {
        var jobs = new RecordingBackgroundJobClient
        {
            CreateExceptionFactory = _ => new InvalidOperationException("Simulated Hangfire failure")
        };
        await using var database = new FundingTestDatabase(jobs);

        var originalScheduledAt = database.Clock.UtcNow.AddHours(2);
        var (cloudId, emailId) = await SeedScheduledEmailAsync(database, originalScheduledAt, "prev-job-1");

        await using (var scope = database.CreateScope(cloudId))
        {
            var service = CreateService(scope, jobs, database.Clock);
            var result = await service.UpdateEmailAsync(emailId, new EmailViewModel
            {
                Subject = "Edited Subject",
                Body = "Edited Body",
                Audience = EmailAudience.AllDreams,
                ScheduledAt = database.Clock.UtcNow.AddHours(4)
            });

            Assert.Equal(EmailManagementStatus.Error, result.Status);
            Assert.Equal("The update could not be updated. Its previous scheduled time has been restored.", result.Message);
        }

        Assert.Empty(jobs.DeletedJobIds);

        await using var verifyScope = database.CreateScope(cloudId);
        var verifyContext = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var persisted = await verifyContext.Email.AsNoTracking().SingleAsync(item => item.ID == emailId);

        Assert.Equal(EmailStatus.Scheduled, persisted.Status);
        Assert.Equal("Original Subject", persisted.Subject);
        Assert.Equal("Original Body", persisted.Body);
        Assert.Equal(originalScheduledAt, persisted.ScheduledAtUtc);
        Assert.Equal("prev-job-1", persisted.HangfireJobId);
    }

    [Fact]
    public async Task UpdateEmailAsync_Succeeds_CommitsUpdatedFieldsWithScheduledStatusAndDeletesPreviousJobAfterSave()
    {
        var jobs = new RecordingBackgroundJobClient();
        var interceptor = new FaultInjectingSaveChangesInterceptor(jobs.Events);
        await using var database = new FundingTestDatabase(jobs, interceptor);

        var originalScheduledAt = database.Clock.UtcNow.AddHours(2);
        var newScheduledAt = database.Clock.UtcNow.AddHours(5);
        var (cloudId, emailId) = await SeedScheduledEmailAsync(database, originalScheduledAt, "prev-job-1");

        interceptor.Enabled = true;

        await using (var scope = database.CreateScope(cloudId))
        {
            var service = CreateService(scope, jobs, database.Clock);
            var result = await service.UpdateEmailAsync(emailId, new EmailViewModel
            {
                Subject = "Updated Subject",
                Body = "Updated Body",
                Audience = EmailAudience.DreamStatus,
                DreamStatus = DreamStatus.Active,
                ScheduledAt = newScheduledAt
            });

            Assert.Equal(EmailManagementStatus.Success, result.Status);
        }

        var saveIndex = jobs.Events.IndexOf("save:1");
        var deletePrevIndex = jobs.Events.IndexOf("delete:prev-job-1");
        Assert.True(saveIndex >= 0, "Expected SaveChangesAsync to be recorded.");
        Assert.True(deletePrevIndex > saveIndex, $"Expected previous job deletion after SaveChangesAsync, got order: {string.Join(", ", jobs.Events)}");

        await using var verifyScope = database.CreateScope(cloudId);
        var verifyContext = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var persisted = await verifyContext.Email.AsNoTracking().SingleAsync(item => item.ID == emailId);

        Assert.Equal(EmailStatus.Scheduled, persisted.Status);
        Assert.Equal("Updated Subject", persisted.Subject);
        Assert.Equal("Updated Body", persisted.Body);
        Assert.Equal(EmailAudience.DreamStatus, persisted.Audience);
        Assert.Equal(DreamStatus.Active, persisted.DreamStatus);
        Assert.Equal(newScheduledAt, persisted.ScheduledAtUtc);
        Assert.Equal("job-1", persisted.HangfireJobId);
    }

    private static EmailManagementService CreateService(
        AsyncServiceScope scope,
        RecordingBackgroundJobClient jobs,
        IAppTime appTime)
    {
        var configuration = new ConfigurationBuilder().Build();
        return new EmailManagementService(
            scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(),
            configuration,
            scope.ServiceProvider.GetRequiredService<IMapperFacade>(),
            appTime,
            scope.ServiceProvider.GetRequiredService<ICloudNameResolver>(),
            jobs,
            NullLogger<EmailManagementService>.Instance);
    }

    private static async Task<(int CloudId, int EmailId)> SeedScheduledEmailAsync(
        FundingTestDatabase database,
        DateTime scheduledAtUtc,
        string hangfireJobId)
    {
        await using var scope = database.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await context.Database.EnsureCreatedAsync();

        var cloud = new Cloud { Name = "Test Cloud", Slug = "test-cloud" };
        context.Cloud.Add(cloud);
        await context.SaveChangesAsync();

        var email = new Email
        {
            CloudID = cloud.ID,
            Subject = "Original Subject",
            Body = "Original Body",
            Audience = EmailAudience.AllDreams,
            DreamStatus = null,
            SelectedDreamIds = "[]",
            ScheduledAtUtc = scheduledAtUtc,
            Status = EmailStatus.Scheduled,
            HangfireJobId = hangfireJobId
        };
        context.Email.Add(email);
        await context.SaveChangesAsync();

        return (cloud.ID, email.ID);
    }
}
