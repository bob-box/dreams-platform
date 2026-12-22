using System.Security.Claims;
using Borderland.Dreams.Data;
using Borderland.Dreams.Exceptions;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Middleware;
using Borderland.Dreams.Models;
using Borderland.Dreams.Services;
using Borderland.Dreams.Storage.Bunny;
using ImageMagick;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Borderland.Dreams.Tests;

public class DreamImageServiceTests
{
    [Fact]
    public async Task SynchronizeAsyncPersistsReorderingAndRemovesDeletedImages()
    {
        await using var database = new FundingTestDatabase();
        await using var scope = database.CreateScope();
        var (context, service, storage, dream, accessor, userId) = await CreateServiceAsync(database, scope.ServiceProvider);
        SetCurrentUser(accessor, userId);
        IFormFile[] files =
        [
            CreateUpload("first.jpg", MagickColors.Red),
            CreateUpload("second.jpg", MagickColors.Blue)
        ];

        var created = await service.SynchronizeAsync(dream.ID, ["new:0", "new:1"], files);

        Assert.Equal(DreamServiceStatus.Success, created.Status);
        var images = await context.DreamImage
            .Where(image => image.DreamID == dream.ID)
            .OrderBy(image => image.DisplayOrder)
            .ToListAsync();
        Assert.Equal(2, images.Count);
        Assert.Equal(0, images[0].DisplayOrder);
        Assert.Equal(1, images[1].DisplayOrder);
        var cloud = await context.Cloud.SingleAsync(item => item.ID == dream.CloudID);
        Assert.All(images, image => Assert.StartsWith($"{cloud.Slug}/", image.StoragePath));
        Assert.All(images, image => Assert.EndsWith(".jpg", image.StoragePath));
        Assert.All(images, image => Assert.Equal("image/jpeg", storage.ContentTypes[image.StoragePath]));

        var firstId = images[0].ID;
        var secondId = images[1].ID;
        var reordered = await service.SynchronizeAsync(
            dream.ID,
            [$"existing:{secondId}", $"existing:{firstId}"],
            []);

        Assert.Equal(DreamServiceStatus.Success, reordered.Status);
        images = await context.DreamImage
            .Where(image => image.DreamID == dream.ID)
            .OrderBy(image => image.DisplayOrder)
            .ToListAsync();
        Assert.Equal([secondId, firstId], images.Select(image => image.ID));

        var removedPath = images[1].StoragePath;
        var removed = await service.SynchronizeAsync(dream.ID, [$"existing:{secondId}"], []);

        Assert.Equal(DreamServiceStatus.Success, removed.Status);
        Assert.Equal(secondId, (await context.DreamImage.SingleAsync()).ID);
        Assert.Contains(removedPath, storage.DeletedPaths);
    }

    [Fact]
    public async Task SynchronizeAsyncRejectsUnauthorizedAndCrossCloudChanges()
    {
        await using var database = new FundingTestDatabase();
        await using var firstScope = database.CreateScope();
        var (context, service, storage, dream, accessor, _) = await CreateServiceAsync(database, firstScope.ServiceProvider);

        var otherUser = new User
        {
            Id = "other-user",
            UserName = "other-user",
            Email = "other@example.invalid"
        };
        context.Users.Add(otherUser);
        await context.SaveChangesAsync();
        SetCurrentUser(accessor, otherUser.Id);

        var unauthorized = await service.SynchronizeAsync(dream.ID, ["new:0"], [CreateUpload("one.jpg", MagickColors.Red)]);
        Assert.Equal(DreamServiceStatus.NotAllowed, unauthorized.Status);
        Assert.Empty(storage.StoredImages);

        var otherCloud = new Cloud { Name = "Other cloud", Slug = "other-cloud" };
        context.Cloud.Add(otherCloud);
        await context.SaveChangesAsync();
        context.Dream.Add(new Dream { CloudID = otherCloud.ID, Name = "Other dream" });
        await context.SaveChangesAsync();

        var otherDreamId = await context.Dream
            .Where(item => item.CloudID == otherCloud.ID)
            .Select(item => item.ID)
            .SingleAsync();
        var crossCloud = await service.SynchronizeAsync(otherDreamId, [], []);
        Assert.Equal(DreamServiceStatus.NotFound, crossCloud.Status);
    }

    [Fact]
    public async Task SynchronizeAsyncCleansUploadedObjectsWhenALaterUploadFails()
    {
        await using var database = new FundingTestDatabase();
        await using var scope = database.CreateScope();
        var (context, service, storage, dream, accessor, userId) = await CreateServiceAsync(database, scope.ServiceProvider);
        SetCurrentUser(accessor, userId);
        storage.FailOnUploadNumber = 2;

        await Assert.ThrowsAsync<BunnyStorageException>(() => service.SynchronizeAsync(
            dream.ID,
            ["new:0", "new:1"],
            [CreateUpload("first.jpg", MagickColors.Red), CreateUpload("second.jpg", MagickColors.Blue)]));

        Assert.Empty(await context.DreamImage.ToListAsync());
        Assert.Empty(storage.StoredImages);
        // The failed upload's path is also cleaned up, since the file may have been stored before the error.
        Assert.Equal(2, storage.DeletedPaths.Count);
    }

    [Fact]
    public async Task SynchronizeAsyncReportsAndRetriesFailedImageCleanup()
    {
        await using var database = new FundingTestDatabase();
        await using var scope = database.CreateScope();
        var (context, service, storage, dream, accessor, userId) = await CreateServiceAsync(database, scope.ServiceProvider);
        SetCurrentUser(accessor, userId);
        await service.SynchronizeAsync(dream.ID, ["new:0"], [CreateUpload("one.jpg", MagickColors.Red)]);
        var imageId = await context.DreamImage.Select(image => image.ID).SingleAsync();
        storage.FailDelete = true;

        var failedCleanup = await service.SynchronizeAsync(dream.ID, [], []);

        Assert.Equal(DreamServiceStatus.Success, failedCleanup.Status);
        Assert.NotNull(failedCleanup.CleanupWarning);
        Assert.True((await context.DreamImage.SingleAsync(image => image.ID == imageId)).IsPendingDeletion);
        Assert.Single(storage.StoredImages);

        storage.FailDelete = false;
        var retriedCleanup = await service.SynchronizeAsync(dream.ID, [], []);

        Assert.Null(retriedCleanup.CleanupWarning);
        Assert.Empty(await context.DreamImage.ToListAsync());
        Assert.Empty(storage.StoredImages);
    }

    [Fact]
    public async Task SynchronizeAsyncRejectsChangesAfterTheCloudEditDeadline()
    {
        await using var database = new FundingTestDatabase();
        await using var scope = database.CreateScope();
        var (context, service, storage, dream, accessor, userId) = await CreateServiceAsync(database, scope.ServiceProvider);
        SetCurrentUser(accessor, userId);
        var cloud = await context.Cloud.SingleAsync(item => item.ID == dream.CloudID);
        cloud.DreamEditDeadlineUtc = database.Clock.Now.AddSeconds(-1);
        await context.SaveChangesAsync();

        var result = await service.SynchronizeAsync(dream.ID, [], []);

        Assert.Equal(DreamServiceStatus.NotAllowed, result.Status);
        Assert.Empty(storage.StoredImages);
    }

    [Fact]
    public async Task SynchronizeAsyncRejectsMoreThanTenImagesBeforeUploading()
    {
        await using var database = new FundingTestDatabase();
        await using var scope = database.CreateScope();
        var (_, service, storage, dream, accessor, userId) = await CreateServiceAsync(database, scope.ServiceProvider);
        SetCurrentUser(accessor, userId);
        var uploads = Enumerable.Range(0, 11)
            .Select(index => new FormFile(new MemoryStream(), 0, 0, "newImages", $"{index}.jpg"))
            .ToArray();
        var imageOrder = Enumerable.Range(0, uploads.Length)
            .Select(index => $"new:{index}")
            .ToArray();

        var exception = await Assert.ThrowsAsync<ImageValidationException>(() =>
            service.SynchronizeAsync(dream.ID, imageOrder, uploads));
        Assert.Contains("at most 10", exception.Message);
        Assert.Empty(storage.StoredImages);
    }

    [Fact]
    public async Task SynchronizeAsyncCleansUploadedObjectsWhenSavingFails()
    {
        await using var database = new FundingTestDatabase();
        await using var scope = database.CreateScope();
        var (context, service, storage, dream, accessor, userId) = await CreateServiceAsync(database, scope.ServiceProvider);
        SetCurrentUser(accessor, userId);
        using var cancellation = new CancellationTokenSource();
        // Cancels after the file is stored, so the failure happens at the database save.
        storage.OnUploaded = () => cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.SynchronizeAsync(
            dream.ID,
            ["new:0"],
            [CreateUpload("one.jpg", MagickColors.Red)],
            cancellation.Token));

        Assert.Empty(await context.DreamImage.ToListAsync());
        Assert.Empty(storage.StoredImages);
    }
    private static async Task<(ApplicationDbContext Context, DreamImageService Service, MemoryStorage Storage, Dream Dream, IHttpContextAccessor Accessor, string UserId)>
        CreateServiceAsync(FundingTestDatabase database, IServiceProvider services)
    {
        var context = services.GetRequiredService<ApplicationDbContext>();
        await context.Database.EnsureCreatedAsync();
        var user = new User
        {
            Id = "main-dreamer",
            UserName = "main-dreamer",
            Email = "main@example.invalid"
        };
        var cloud = new Cloud { Name = "Test cloud", Slug = $"test-{Guid.NewGuid():N}" };
        context.AddRange(user, cloud);
        await context.SaveChangesAsync();

        var dream = new Dream
        {
            CloudID = cloud.ID,
            Name = "Test dream",
            Dreamers =
            [
                new Dreamer
                {
                    UserID = user.Id,
                    IsMainDreamer = true
                }
            ]
        };
        context.Dream.Add(dream);
        await context.SaveChangesAsync();

        services.GetRequiredService<ICloudNameResolver>().CloudID = cloud.ID;
        var accessor = services.GetRequiredService<IHttpContextAccessor>();
        var storage = new MemoryStorage();
        var service = new DreamImageService(
            context,
            services.GetRequiredService<ICloudNameResolver>(),
            services.GetRequiredService<ICloudService>(),
            services.GetRequiredService<IAuthorizationService>(),
            services.GetRequiredService<IMapperFacade>(),
            services.GetRequiredService<IHttpContextAccessor>(),
            database.Clock,
            storage,
            new Services.ImageSanitizer(),
            services.GetRequiredService<ILogger<DreamImageService>>());

        return (context, service, storage, dream, accessor, user.Id);
    }

    private static void SetCurrentUser(IHttpContextAccessor accessor, string userId)
    {
        accessor.HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, userId)],
                "test"))
        };
    }

    private static IFormFile CreateUpload(string fileName, IMagickColor<byte> color)
    {
        var image = new MagickImage(color, 32, 32);
        using var content = new MemoryStream();
        image.Write(content, MagickFormat.Jpeg);
        image.Dispose();
        return new FormFile(new MemoryStream(content.ToArray()), 0, content.Length, "newImages", fileName);
    }

    private sealed class MemoryStorage : IImageStorageClient
    {
        private int uploadCount;

        public Dictionary<string, byte[]> StoredImages { get; } = [];
        public Dictionary<string, string> ContentTypes { get; } = [];
        public List<string> DeletedPaths { get; } = [];
        public int? FailOnUploadNumber { get; set; }
        public bool FailDelete { get; set; }
        public Action? OnUploaded { get; set; }

        public Task UploadAsync(
            string storagePath,
            byte[] content,
            string contentType,
            CancellationToken cancellationToken = default)
        {
            uploadCount++;
            if (uploadCount == FailOnUploadNumber)
                throw new BunnyStorageException("Upload failed.");
            StoredImages.Add(storagePath, content);
            ContentTypes.Add(storagePath, contentType);
            OnUploaded?.Invoke();
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string storagePath, CancellationToken cancellationToken = default)
        {
            if (FailDelete)
                throw new BunnyStorageException("Delete failed.");
            StoredImages.Remove(storagePath);
            ContentTypes.Remove(storagePath);
            DeletedPaths.Add(storagePath);
            return Task.CompletedTask;
        }
    }
}
