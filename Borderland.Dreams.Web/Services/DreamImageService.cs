using System.Security.Claims;
using Borderland.Dreams.Authorization;
using Borderland.Dreams.Data;
using Borderland.Dreams.Exceptions;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Middleware;
using Borderland.Dreams.Models;
using Borderland.Dreams.Storage.Bunny;
using Borderland.Dreams.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Borderland.Dreams.Services;

public sealed class DreamImageService(
    ApplicationDbContext context,
    ICloudNameResolver cloudNameResolver,
    ICloudService cloudService,
    IAuthorizationService authorizationService,
    IMapperFacade mapper,
    IHttpContextAccessor httpContextAccessor,
    IAppTime appTime,
    IImageStorageClient storageClient,
    ImageSanitizer imageSanitizer,
    ILogger<DreamImageService> logger
) : IDreamImageService
{
    private const int MaxImagesPerDream = 10;

    private ClaimsPrincipal CurrentUser => httpContextAccessor.HttpContext?.User
        ?? throw new InvalidOperationException("No active HTTP context.");

    /// <summary>
    /// Brings a dream's images in line with what the user submitted: new uploads are added,
    /// omitted images are removed and the remaining ones are put in the chosen order.
    /// Everything that can fail without side effects runs before the first upload,
    /// so invalid input never leaves files behind in storage.
    /// </summary>
    /// <param name="dreamId">The dream whose images are edited.</param>
    /// <param name="imageOrder">The submitted order as "existing:&lt;id&gt;" and "new:&lt;uploadIndex&gt;" items.</param>
    /// <param name="uploads">The newly uploaded files, referenced by index from <paramref name="imageOrder"/>.</param>
    /// <returns>
    /// A status for missing or forbidden access, otherwise success with an optional warning
    /// if some removed images could not be deleted from storage yet.
    /// </returns>
    /// <exception cref="ImageValidationException">The order, limits or an uploaded file is invalid.</exception>
    public async Task<ImageSyncResult> SynchronizeAsync(
        int dreamId,
        IReadOnlyList<string> imageOrder,
        IReadOnlyList<IFormFile> uploads,
        CancellationToken cancellationToken = default)
    {
        var access = await LoadEditableDreamAsync(dreamId, cancellationToken);
        if (access.Dream is null || access.Cloud is null)
            return new ImageSyncResult(access.Status);

        var dream = access.Dream;
        var currentImages = dream.Images
            .Where(image => !image.IsPendingDeletion)
            .OrderBy(image => image.DisplayOrder)
            .ThenBy(image => image.ID)
            .ToList();

        var selections = DreamImageOrderParser.Parse(imageOrder, uploads.Count, currentImages);
        ValidateLimits(selections, uploads);

        // Everything that can fail without side effects runs before the first upload,
        // so a bad file never leaves anything behind in storage.
        var newImages = await SanitizeUploadsAsync(uploads, access.Cloud.Slug, cancellationToken);
        await UploadAndSaveAsync(dream, currentImages, selections, newImages, cancellationToken);

        // The database change is committed at this point, so cleanup must not be cancelled
        // by the request token. Failed deletes are retried on the next edit.
        var cleanupWarning = await CleanPendingImagesAsync(dream.Images, CancellationToken.None);
        return new ImageSyncResult(DreamServiceStatus.Success, cleanupWarning);
    }

    /// <summary>
    /// Loads the dream with its images and checks that the current user may edit it right now.
    /// Kept separate so the access rules (existence, authorization, edit deadline) live in one place
    /// and the caller only deals with a single result.
    /// </summary>
    /// <returns>The dream and its cloud on success, otherwise only a status explaining why not.</returns>
    private async Task<EditableDream> LoadEditableDreamAsync(int dreamId, CancellationToken cancellationToken)
    {
        var cloudId = cloudNameResolver.CloudID;
        var dream = await context.Dream
            .Include(item => item.Dreamers).ThenInclude(dreamer => dreamer.User)
            .Include(item => item.Images)
            .SingleOrDefaultAsync(item => item.ID == dreamId && item.CloudID == cloudId, cancellationToken);
        if (dream == null)
            return new EditableDream(DreamServiceStatus.NotFound);

        var authorization = await authorizationService.AuthorizeAsync(
            CurrentUser, mapper.ToViewModel(dream), Operations.Update);
        if (!authorization.Succeeded)
            return new EditableDream(DreamServiceStatus.NotAllowed);

        var cloud = await cloudService.GetById(cloudId);
        if (cloud == null)
            return new EditableDream(DreamServiceStatus.NotFound);

        // Admins may edit after the deadline, everyone else may not.
        if (!CurrentUser.IsInRole(Constants.AdminRole) && !cloud.IsBeforeEditDeadline(appTime))
            return new EditableDream(DreamServiceStatus.NotAllowed);

        return new EditableDream(DreamServiceStatus.Success, dream, cloud);
    }

    /// <summary>
    /// Deletes the stored files of images marked for deletion and then removes their database rows.
    /// A row is only removed once its file is gone, so images whose delete failed stay marked
    /// and are retried the next time the dream is edited.
    /// </summary>
    /// <returns>A warning for the user if any file could not be deleted, otherwise null.</returns>
    private async Task<string?> CleanPendingImagesAsync(IEnumerable<DreamImage> images, CancellationToken cancellationToken)
    {
        var cleaned = new List<DreamImage>();
        var cleanupFailures = 0;
        foreach (var image in images.Where(image => image.IsPendingDeletion).ToList())
        {
            try
            {
                await storageClient.DeleteAsync(image.StoragePath, cancellationToken);
                cleaned.Add(image);
            }
            catch (BunnyStorageException ex)
            {
                cleanupFailures++;
                logger.LogError(ex, "Failed to clean up image {DreamImageId}.", image.ID);
            }
        }

        if (cleaned.Count > 0)
        {
            context.DreamImage.RemoveRange(cleaned);
            await context.SaveChangesAsync(cancellationToken);
        }

        return cleanupFailures == 0
            ? null
            : "Some removed images could not be deleted from storage yet. Their cleanup will be retried the next time this Dream is edited.";
    }

    /// <summary>
    /// Removes files that were uploaded but never linked to a dream, after a failed edit.
    /// Best effort: a failure is only logged, so one stuck file doesn't hide the original error.
    /// </summary>
    private async Task DeleteUploadedImagesAsync(IEnumerable<string> storagePaths)
    {
        foreach (var storagePath in storagePaths)
        {
            try
            {
                await storageClient.DeleteAsync(storagePath, CancellationToken.None);
            }
            catch (BunnyStorageException ex)
            {
                logger.LogError(ex, "Failed to clean up an unlinked image at {StoragePath}.", storagePath);
            }
        }
    }

    /// <summary>
    /// Checks the image count, and that every upload is non-empty and within the size limit.
    /// These checks only look at metadata, so they run first and reject bad requests
    /// before any image is decoded.
    /// </summary>
    /// <exception cref="ImageValidationException">A limit is exceeded or a file is empty.</exception>
    private static void ValidateLimits(IReadOnlyCollection<ImageSelection> selections, IReadOnlyList<IFormFile> uploads)
    {
        if (selections.Count > MaxImagesPerDream)
            throw new ImageValidationException($"A Dream can have at most {MaxImagesPerDream} images.");

        foreach (var upload in uploads)
        {
            if (upload.Length == 0)
                throw new ImageValidationException("An uploaded image is empty.");

            if (upload.Length > ImageSanitizer.MaxInputBytes)
                throw new ImageValidationException($"Each image must be smaller than {ImageSanitizer.MaxInputInMB} MB.");
        }
    }

    /// <summary>
    /// Validates and sanitizes every upload (including metadata removal) and gives each one
    /// a unique storage path. Nothing is stored yet, so a failure here has no side effects.
    /// </summary>
    /// <param name="cloudSlug">Used as the storage folder, which keeps each cloud's images separate.</param>
    private async Task<List<PreparedImage>> SanitizeUploadsAsync(IReadOnlyList<IFormFile> uploads, string cloudSlug, CancellationToken cancellationToken)
    {
        var prepared = new List<PreparedImage>(uploads.Count);
        foreach (var upload in uploads)
        {
            await using var stream = upload.OpenReadStream();
            var processed = await imageSanitizer.SanitizeAsync(stream, cancellationToken);
            prepared.Add(new PreparedImage(processed, $"{cloudSlug}/{Guid.NewGuid():N}{processed.Extension}"));
        }

        return prepared;
    }

    /// <summary>
    /// Applies the user's choices to the tracked entities: images left out are marked for deletion
    /// (the file is removed after the commit), kept images get their new position
    /// and new uploads are added as new rows. Does not save.
    /// </summary>
    private void ApplySelections(
        Dream dream,
        IReadOnlyList<DreamImage> currentImages,
        IReadOnlyList<ImageSelection> selections,
        IReadOnlyList<PreparedImage> newImages)
    {
        var retained = selections.OfType<ExistingImageSelection>().Select(selection => selection.Image).ToHashSet();
        foreach (var image in currentImages.Where(image => !retained.Contains(image)))
            image.IsPendingDeletion = true;

        for (var order = 0; order < selections.Count; order++)
        {
            switch (selections[order])
            {
                case ExistingImageSelection existing:
                    existing.Image.DisplayOrder = order;
                    break;
                case NewImageSelection added:
                    context.DreamImage.Add(new DreamImage
                    {
                        DreamID = dream.ID,
                        StoragePath = newImages[added.UploadIndex].StoragePath,
                        DisplayOrder = order
                    });
                    break;
            }
        }
    }

    /// <summary>
    /// Uploads the new files and saves the database change as one unit.
    /// If anything fails before the commit, the files uploaded so far are deleted again,
    /// otherwise they would stay in storage with no row pointing to them.
    /// </summary>
    private async Task UploadAndSaveAsync(
        Dream dream,
        IReadOnlyList<DreamImage> currentImages,
        IReadOnlyList<ImageSelection> selections,
        IReadOnlyList<PreparedImage> newImages,
        CancellationToken cancellationToken)
    {
        var uploadedPaths = new List<string>();
        try
        {
            foreach (var image in newImages)
            {
                // Tracked before uploading, because a timed out request may still have stored the file.
                uploadedPaths.Add(image.StoragePath);
                await storageClient.UploadAsync(
                    image.StoragePath, image.Sanitized.Content, image.Sanitized.ContentType, cancellationToken);
            }

            ApplySelections(dream, currentImages, selections, newImages);
            await context.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            // Any failure before the commit would otherwise leave files in storage that no row points to.
            await DeleteUploadedImagesAsync(uploadedPaths);
            throw;
        }
    }

    /// <summary>
    /// The outcome of the access check: a dream and cloud when editing is allowed,
    /// otherwise only the status explaining why not.
    /// </summary>
    private sealed record EditableDream(DreamServiceStatus Status, Dream? Dream = null, CloudViewModel? Cloud = null);

    /// <summary>
    /// An upload that has been sanitized and is waiting to be stored at its planned path.
    /// </summary>
    private sealed record PreparedImage(SanitizedImage Sanitized, string StoragePath);
}