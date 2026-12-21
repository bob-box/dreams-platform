using Borderland.Dreams.Data;
using Borderland.Dreams.Middleware;
using Borderland.Dreams.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Borderland.Dreams.Tests;

public class CloudNameResolverMiddlewareTests
{
    [Fact]
    public async Task InvokeAsync_UnknownCloudSlug_RedirectsToRootWithoutCallingNext()
    {
        await using var database = new FundingTestDatabase();
        await using var scope = database.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await context.Database.EnsureCreatedAsync();

        var cloudCache = scope.ServiceProvider.GetRequiredService<ICloudCache>();
        var resolver = new CloudNameResolver();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.RouteValues["cloudSlug"] = "nonexistent-cloud";

        var nextCalled = false;
        var middleware = new CloudNameResolverMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(httpContext, resolver, context, cloudCache);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status302Found, httpContext.Response.StatusCode);
        Assert.Equal("/", httpContext.Response.Headers.Location.ToString());
        Assert.Equal(-1, resolver.CloudID);
        Assert.Equal("", resolver.CloudName);
    }

    [Fact]
    public async Task InvokeAsync_KnownCloudSlug_SetsResolverCachesCloudAndCallsNext()
    {
        await using var database = new FundingTestDatabase();
        int cloudId;
        await using (var seedScope = database.CreateScope())
        {
            var seedContext = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await seedContext.Database.EnsureCreatedAsync();
            var cloud = new Cloud { Name = "Borderland 2026", Slug = "bl2026" };
            seedContext.Cloud.Add(cloud);
            await seedContext.SaveChangesAsync();
            cloudId = cloud.ID;
        }

        await using var scope = database.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var cloudCache = scope.ServiceProvider.GetRequiredService<ICloudCache>();
        var resolver = new CloudNameResolver();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.RouteValues["cloudSlug"] = "bl2026";

        var nextCalled = false;
        var middleware = new CloudNameResolverMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(httpContext, resolver, context, cloudCache);

        Assert.True(nextCalled);
        Assert.Equal(cloudId, resolver.CloudID);
        Assert.Equal("Borderland 2026", resolver.CloudName);
        Assert.True(cloudCache.TryGet("bl2026", out var cachedId, out var cachedName));
        Assert.Equal(cloudId, cachedId);
        Assert.Equal("Borderland 2026", cachedName);
    }
}
