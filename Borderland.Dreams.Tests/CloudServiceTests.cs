using Borderland.Dreams.Data;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Models;
using Borderland.Dreams.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Borderland.Dreams.Tests;

public class CloudServiceTests
{
    [Fact]
    public async Task UpdateNeverChangesTheInitialCloudSlug()
    {
        await using var database = new FundingTestDatabase();
        await using var scope = database.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await context.Database.EnsureCreatedAsync();

        var cloud = new Cloud
        {
            Name = "Initial cloud name",
            Slug = "initial-cloud-slug"
        };
        context.Cloud.Add(cloud);
        await context.SaveChangesAsync();

        var service = scope.ServiceProvider.GetRequiredService<ICloudService>();
        var result = await service.Update(new CloudViewModel
        {
            ID = cloud.ID,
            Name = "Renamed cloud",
            Slug = "replacement-slug"
        });

        Assert.Equal(CloudServiceStatus.Success, result);
        var persisted = await context.Cloud.SingleAsync(item => item.ID == cloud.ID);
        Assert.Equal("initial-cloud-slug", persisted.Slug);

        var viewModel = await service.GetById(cloud.ID);
        Assert.Equal("initial-cloud-slug", viewModel.Slug);
    }
}
