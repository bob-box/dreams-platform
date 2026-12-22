namespace Borderland.Dreams.Interfaces;

public interface IImageStorageClient
{
    Task UploadAsync(
        string storagePath,
        byte[] content,
        string contentType,
        CancellationToken cancellationToken = default);
    Task DeleteAsync(string storagePath, CancellationToken cancellationToken = default);
}
