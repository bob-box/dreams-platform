namespace Borderland.Dreams.Interfaces;

public record ImageSyncResult(DreamServiceStatus Status, string? CleanupWarning = null);

public interface IDreamImageService
{
    Task<ImageSyncResult> SynchronizeAsync(
        int dreamId,
        IReadOnlyList<string> imageOrder,
        IReadOnlyList<IFormFile> uploads,
        CancellationToken cancellationToken = default);
}
