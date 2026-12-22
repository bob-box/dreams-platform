namespace Borderland.Dreams.Storage.Bunny;

public sealed class BunnyStorageException(string message, Exception? innerException = null)
    : Exception(message, innerException);
