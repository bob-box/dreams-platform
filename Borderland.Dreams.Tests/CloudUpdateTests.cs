using Borderland.Dreams.Areas.Admin.Controllers;
using Borderland.Dreams.Data;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Models;
using Borderland.Dreams.ViewModels;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Borderland.Dreams.Tests;

public class CloudUpdateTests
{
    [Fact]
    public async Task UpdatePreservesTotalFundsSpentAndNonEditableFields()
    {
        await using var database = new FundingTestDatabase();
        int cloudId;
        DateTime createdAtUtc;

        await using (var seedScope = database.CreateScope())
        {
            var context = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await context.Database.EnsureCreatedAsync();

            var cloud = new Cloud
            {
                Name = "Borderland 2026",
                Slug = "borderland-2026",
                TotalFundsAvailable = 10000m,
                TotalFundsSpent = 2500m,
                DreamCreatePeriodStartUtc = new DateTime(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc),
                DreamCreatePeriodEndUtc = new DateTime(2026, 4, 1, 10, 0, 0, DateTimeKind.Utc),
                DreamEditDeadlineUtc = new DateTime(2026, 5, 1, 10, 0, 0, DateTimeKind.Utc),
                SendDreamWelcomeEmail = true,
                DreamWelcomeEmailSubject = "Welcome!",
                DreamWelcomeEmailBody = "<p>Hello dreamer</p>"
            };

            context.Cloud.Add(cloud);
            await context.SaveChangesAsync();
            cloudId = cloud.ID;
            createdAtUtc = cloud.CreatedAtUtc;
        }

        var newStart = new DateTime(2026, 3, 15, 12, 0, 0, DateTimeKind.Utc);
        var newEnd = new DateTime(2026, 4, 15, 12, 0, 0, DateTimeKind.Utc);
        var newDeadline = new DateTime(2026, 5, 15, 12, 0, 0, DateTimeKind.Utc);

        await using (var updateScope = database.CreateScope(cloudId))
        {
            var cloudService = updateScope.ServiceProvider.GetRequiredService<ICloudService>();
            var status = await cloudService.Update(new CloudViewModel
            {
                ID = cloudId,
                Name = "Borderland 2026 Updated",
                Slug = "attempted-slug-change",
                TotalFundsAvailable = 15000m,
                TotalFundsSpent = 0m,
                DreamCreatePeriodStart = newStart,
                DreamCreatePeriodEnd = newEnd,
                DreamEditDeadline = newDeadline,
                SendDreamWelcomeEmail = false,
                DreamWelcomeEmailSubject = null,
                DreamWelcomeEmailBody = null
            });

            Assert.Equal(CloudServiceStatus.Success, status);
        }

        await using var verifyScope = database.CreateScope(cloudId);
        var verifyContext = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var updatedCloud = await verifyContext.Cloud.AsNoTracking().SingleAsync(c => c.ID == cloudId);

        Assert.Equal("Borderland 2026 Updated", updatedCloud.Name);
        Assert.Equal(15000m, updatedCloud.TotalFundsAvailable);
        Assert.Equal(newStart, updatedCloud.DreamCreatePeriodStartUtc);
        Assert.Equal(newEnd, updatedCloud.DreamCreatePeriodEndUtc);
        Assert.Equal(newDeadline, updatedCloud.DreamEditDeadlineUtc);

        // Non-editable fields must be preserved
        Assert.Equal(2500m, updatedCloud.TotalFundsSpent);
        Assert.Equal("borderland-2026", updatedCloud.Slug);
        Assert.Equal(createdAtUtc, updatedCloud.CreatedAtUtc);
        Assert.False(updatedCloud.IsDeleted);
        Assert.True(updatedCloud.SendDreamWelcomeEmail);
        Assert.Equal("Welcome!", updatedCloud.DreamWelcomeEmailSubject);
        Assert.Equal("<p>Hello dreamer</p>", updatedCloud.DreamWelcomeEmailBody);
    }

    [Fact]
    public async Task UpdateReturnsNameAlreadyInUseWhenAnotherCloudHasSameName()
    {
        await using var database = new FundingTestDatabase();
        int cloudId;

        await using (var seedScope = database.CreateScope())
        {
            var context = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await context.Database.EnsureCreatedAsync();

            var cloud1 = new Cloud { Name = "Cloud Alpha", Slug = "cloud-alpha", TotalFundsAvailable = 1000m, TotalFundsSpent = 100m };
            var cloud2 = new Cloud { Name = "Cloud Beta", Slug = "cloud-beta", TotalFundsAvailable = 2000m, TotalFundsSpent = 200m };
            context.Cloud.AddRange(cloud1, cloud2);
            await context.SaveChangesAsync();
            cloudId = cloud1.ID;
        }

        await using (var updateScope = database.CreateScope(cloudId))
        {
            var cloudService = updateScope.ServiceProvider.GetRequiredService<ICloudService>();
            var status = await cloudService.Update(new CloudViewModel
            {
                ID = cloudId,
                Name = "Cloud Beta",
                TotalFundsAvailable = 1500m
            });

            Assert.Equal(CloudServiceStatus.NameAlreadyInUse, status);
        }

        await using var verifyScope = database.CreateScope(cloudId);
        var verifyContext = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var cloud = await verifyContext.Cloud.AsNoTracking().SingleAsync(c => c.ID == cloudId);
        Assert.Equal("Cloud Alpha", cloud.Name);
        Assert.Equal(1000m, cloud.TotalFundsAvailable);
        Assert.Equal(100m, cloud.TotalFundsSpent);
    }

    [Fact]
    public async Task UpdateReturnsNameAlreadyInUseWhenSoftDeletedCloudHasSameName()
    {
        await using var database = new FundingTestDatabase();
        int cloudId;

        await using (var seedScope = database.CreateScope())
        {
            var context = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await context.Database.EnsureCreatedAsync();

            var activeCloud = new Cloud { Name = "Active Cloud", Slug = "active-cloud", TotalFundsAvailable = 1000m, TotalFundsSpent = 100m };
            var deletedCloud = new Cloud { Name = "Archived Cloud", Slug = "archived-cloud", IsDeleted = true };
            context.Cloud.AddRange(activeCloud, deletedCloud);
            await context.SaveChangesAsync();
            cloudId = activeCloud.ID;
        }

        await using (var updateScope = database.CreateScope(cloudId))
        {
            var cloudService = updateScope.ServiceProvider.GetRequiredService<ICloudService>();
            var status = await cloudService.Update(new CloudViewModel
            {
                ID = cloudId,
                Name = "Archived Cloud",
                TotalFundsAvailable = 1500m
            });

            Assert.Equal(CloudServiceStatus.NameAlreadyInUse, status);
        }

        await using var verifyScope = database.CreateScope(cloudId);
        var verifyContext = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var cloud = await verifyContext.Cloud.AsNoTracking().SingleAsync(c => c.ID == cloudId);
        Assert.Equal("Active Cloud", cloud.Name);
        Assert.Equal(1000m, cloud.TotalFundsAvailable);
        Assert.Equal(100m, cloud.TotalFundsSpent);
    }

    [Fact]
    public async Task UpdateSucceedsWhenKeepingSameName()
    {
        await using var database = new FundingTestDatabase();
        int cloudId;

        await using (var seedScope = database.CreateScope())
        {
            var context = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await context.Database.EnsureCreatedAsync();

            var cloud = new Cloud
            {
                Name = "Steady Cloud",
                Slug = "steady-cloud",
                TotalFundsAvailable = 5000m,
                TotalFundsSpent = 1200m
            };
            context.Cloud.Add(cloud);
            await context.SaveChangesAsync();
            cloudId = cloud.ID;
        }

        await using (var updateScope = database.CreateScope(cloudId))
        {
            var cloudService = updateScope.ServiceProvider.GetRequiredService<ICloudService>();
            var status = await cloudService.Update(new CloudViewModel
            {
                ID = cloudId,
                Name = "Steady Cloud",
                TotalFundsAvailable = 7500m,
                TotalFundsSpent = 0m
            });

            Assert.Equal(CloudServiceStatus.Success, status);
        }

        await using var verifyScope = database.CreateScope(cloudId);
        var verifyContext = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var updatedCloud = await verifyContext.Cloud.AsNoTracking().SingleAsync(c => c.ID == cloudId);
        Assert.Equal("Steady Cloud", updatedCloud.Name);
        Assert.Equal(7500m, updatedCloud.TotalFundsAvailable);
        Assert.Equal(1200m, updatedCloud.TotalFundsSpent);
    }

    [Fact]
    public async Task EditPostReturnsValidationErrorAndPreservesTotalFundsSpentOnDuplicateName()
    {
        await using var database = new FundingTestDatabase();
        int cloudId;

        await using (var seedScope = database.CreateScope())
        {
            var context = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await context.Database.EnsureCreatedAsync();

            var cloud1 = new Cloud { Name = "Cloud One", Slug = "cloud-one", TotalFundsAvailable = 5000m, TotalFundsSpent = 1750m };
            var cloud2 = new Cloud { Name = "Cloud Two", Slug = "cloud-two", TotalFundsAvailable = 3000m, TotalFundsSpent = 500m };
            context.Cloud.AddRange(cloud1, cloud2);
            await context.SaveChangesAsync();
            cloudId = cloud1.ID;
        }

        await using var actionScope = database.CreateScope(cloudId);
        var cloudService = actionScope.ServiceProvider.GetRequiredService<ICloudService>();
        var controller = new CloudController(cloudService);

        var submitted = new CloudViewModel
        {
            ID = cloudId,
            Name = "Cloud Two",
            TotalFundsAvailable = 6000m,
            TotalFundsSpent = 0m
        };

        var result = await controller.Edit(cloudId, submitted);

        var viewResult = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<CloudViewModel>(viewResult.Model);
        Assert.False(controller.ModelState.IsValid);
        var nameErrors = Assert.Contains(nameof(CloudViewModel.Name), controller.ModelState);
        Assert.NotEmpty(nameErrors!.Errors);
        Assert.Equal(1750m, model.TotalFundsSpent);
        Assert.Equal(4250m, model.TotalFundsRemaining);
    }

    [Fact]
    public async Task EditPostPreservesTotalFundsSpentWhenModelStateIsInvalid()
    {
        await using var database = new FundingTestDatabase();
        int cloudId;

        await using (var seedScope = database.CreateScope())
        {
            var context = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await context.Database.EnsureCreatedAsync();

            var cloud = new Cloud { Name = "Cloud One", Slug = "cloud-one", TotalFundsAvailable = 5000m, TotalFundsSpent = 1750m };
            context.Cloud.Add(cloud);
            await context.SaveChangesAsync();
            cloudId = cloud.ID;
        }

        await using var actionScope = database.CreateScope(cloudId);
        var cloudService = actionScope.ServiceProvider.GetRequiredService<ICloudService>();
        var controller = new CloudController(cloudService);
        controller.ModelState.AddModelError(nameof(CloudViewModel.TotalFundsAvailable), "Invalid amount");

        var submitted = new CloudViewModel
        {
            ID = cloudId,
            Name = "Cloud One",
            TotalFundsAvailable = -10m,
            TotalFundsSpent = 0m
        };

        var result = await controller.Edit(cloudId, submitted);

        var viewResult = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<CloudViewModel>(viewResult.Model);
        Assert.Equal(1750m, model.TotalFundsSpent);
    }
}
