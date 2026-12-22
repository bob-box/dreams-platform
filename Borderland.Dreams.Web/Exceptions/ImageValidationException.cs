namespace Borderland.Dreams.Exceptions;

public sealed class ImageValidationException(string message, Exception? innerException = null)
    : Exception(message, innerException);
