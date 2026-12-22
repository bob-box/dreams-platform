using Borderland.Dreams.Exceptions;
using Borderland.Dreams.Services;
using ImageMagick;

namespace Borderland.Dreams.Tests;

public class ImageSanitizerTests
{
    [Fact]
    public async Task ValidateAsyncRemovesExifAndPreservesFormatAndDimensions()
    {
        var source = new MagickImage(MagickColors.Red, 32, 32);
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.ImageDescription, "private metadata");
        source.SetProfile(exif);
        using var sourceBytes = new MemoryStream();
        source.Write(sourceBytes, MagickFormat.Jpeg);
        source.Dispose();

        var sanitizer = new ImageSanitizer();
        await using var input = new MemoryStream(sourceBytes.ToArray());
        var result = await sanitizer.SanitizeAsync(input);

        Assert.Equal(".jpg", result.Extension);
        Assert.Equal("image/jpeg", result.ContentType);

        using var sanitized = new MagickImage(result.Content);
        Assert.Equal(MagickFormat.Jpeg, sanitized.Format);
        Assert.Equal(32u, sanitized.Width);
        Assert.Equal(32u, sanitized.Height);
        Assert.Null(sanitized.GetExifProfile());
    }

    [Fact]
    public async Task ValidateAsyncRejectsAnimatedAndUnsupportedFiles()
    {
        using var frames = new MagickImageCollection();
        frames.Add(new MagickImage(MagickColors.Red, 32, 32));
        frames.Add(new MagickImage(MagickColors.Blue, 32, 32));
        using var animatedBytes = new MemoryStream();
        frames.Write(animatedBytes, MagickFormat.WebP);

        var sanitizer = new ImageSanitizer();
        await using var animatedInput = new MemoryStream(animatedBytes.ToArray());
        var exception = await Assert.ThrowsAsync<ImageValidationException>(() =>
            sanitizer.SanitizeAsync(animatedInput));
        Assert.Contains("Animated images are not supported", exception.Message);

        await using var unsupportedInput = new MemoryStream([1, 2, 3, 4]);
        var exception2 = await Assert.ThrowsAsync<ImageValidationException>(() =>
            sanitizer.SanitizeAsync(unsupportedInput));
        Assert.Contains("not a valid", exception2.Message);
    }

    [Fact]
    public async Task ValidateAsyncDetectsOtherSupportedFormatsAndRejectsOversizedInput()
    {
        var sanitizer = new ImageSanitizer();
        foreach (var (format, extension, contentType) in new[]
        {
            (MagickFormat.Png, ".png", "image/png"),
            (MagickFormat.WebP, ".webp", "image/webp")
        })
        {
            using var image = new MagickImage(MagickColors.Blue, 16, 16);
            using var bytes = new MemoryStream();
            image.Write(bytes, format);
            await using var input = new MemoryStream(bytes.ToArray());

            var result = await sanitizer.SanitizeAsync(input);

            Assert.Equal(extension, result.Extension);
            Assert.Equal(contentType, result.ContentType);
            using var sanitized = new MagickImage(result.Content);
            Assert.Equal(format, sanitized.Format);
            Assert.Equal(16u, sanitized.Width);
            Assert.Equal(16u, sanitized.Height);
        }

        await using var oversizedInput = new MemoryStream(new byte[ImageSanitizer.MaxInputBytes + 1]);
        var exception = await Assert.ThrowsAsync<ImageValidationException>(() =>
            sanitizer.SanitizeAsync(oversizedInput));
        Assert.Contains("smaller than", exception.Message);
    }

    [Fact]
    public async Task SanitizeAsyncAppliesExifRotationToThePixels()
    {
        // Orientation 6 (RightTop) means "rotate 90 degrees clockwise when displaying".
        // The sanitizer removes the tag, so the rotation must already be baked into the pixels.
        using var image = new MagickImage(MagickColors.Red, 32, 16);
        // An EXIF profile must exist for the orientation to be written at all,
        // and the image's own Orientation is what ends up in the tag.
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.Orientation, (ushort)6);
        image.SetProfile(exif);
        image.Orientation = Orientation.RightTop;
        using var bytes = new MemoryStream();
        image.Write(bytes, MagickFormat.Jpeg);
        var source = bytes.ToArray();

        // Precondition: the source file really is stored rotated, otherwise this test proves nothing.
        using (var check = new MagickImage(source))
        {
            Assert.Equal(Orientation.RightTop, check.Orientation);
            Assert.Equal(32u, check.Width);
        }

        var result = await new ImageSanitizer().SanitizeAsync(new MemoryStream(source));

        using var sanitized = new MagickImage(result.Content);
        Assert.Equal(16u, sanitized.Width);
        Assert.Equal(32u, sanitized.Height);
        Assert.Null(sanitized.GetExifProfile());
    }

    [Fact]
    public async Task SanitizeAsyncRemovesIptcMetadata()
    {
        using var image = new MagickImage(MagickColors.Red, 32, 32);
        var iptc = new IptcProfile();
        iptc.SetValue(IptcTag.Caption, "private caption");
        image.SetProfile(iptc);
        using var bytes = new MemoryStream();
        image.Write(bytes, MagickFormat.Jpeg);

        var result = await new ImageSanitizer().SanitizeAsync(new MemoryStream(bytes.ToArray()));

        using var sanitized = new MagickImage(result.Content);
        Assert.Null(sanitized.GetIptcProfile());
    }

    [Theory]
    [InlineData(MagickFormat.Gif)]
    [InlineData(MagickFormat.Bmp)]
    [InlineData(MagickFormat.Tiff)]
    public async Task SanitizeAsyncRejectsStillImagesInUnsupportedFormats(MagickFormat format)
    {
        // A valid image is not enough: only JPEG, PNG and WebP are allowed.
        var source = CreateImage(format, 16, 16);

        var exception = await Assert.ThrowsAsync<ImageValidationException>(() =>
            new ImageSanitizer().SanitizeAsync(new MemoryStream(source)));

        Assert.Contains("JPEG, PNG, or WebP", exception.Message);
    }

    [Fact]
    public async Task SanitizeAsyncRejectsAnimatedGifs()
    {
        using var frames = new MagickImageCollection();
        frames.Add(new MagickImage(MagickColors.Red, 16, 16));
        frames.Add(new MagickImage(MagickColors.Blue, 16, 16));
        using var bytes = new MemoryStream();
        frames.Write(bytes, MagickFormat.Gif);

        var exception = await Assert.ThrowsAsync<ImageValidationException>(() =>
            new ImageSanitizer().SanitizeAsync(new MemoryStream(bytes.ToArray())));

        Assert.Contains("Animated", exception.Message);
    }

    [Fact]
    public async Task SanitizeAsyncStillWorksAfterARejectedFile()
    {
        // Protects the finally block: if the semaphore were not released on failure,
        // every later upload would hang forever.
        var sanitizer = new ImageSanitizer();
        await Assert.ThrowsAsync<ImageValidationException>(() =>
            sanitizer.SanitizeAsync(new MemoryStream([1, 2, 3, 4])));

        var result = await sanitizer.SanitizeAsync(new MemoryStream(CreateImage(MagickFormat.Png, 16, 16)))
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(".png", result.Extension);
    }

    [Fact]
    public async Task SanitizeAsyncKeepsTransparencyInPng()
    {
        using var image = new MagickImage(MagickColors.Transparent, 16, 16);
        using var bytes = new MemoryStream();
        image.Write(bytes, MagickFormat.Png);

        var result = await new ImageSanitizer().SanitizeAsync(new MemoryStream(bytes.ToArray()));

        using var sanitized = new MagickImage(result.Content);
        Assert.True(sanitized.HasAlpha);
    }

    /// <summary>
    /// Creates an encoded image in the given format, optionally with an EXIF profile.
    /// </summary>
    private static byte[] CreateImage(MagickFormat format, uint width, uint height, ExifProfile? exif = null)
    {
        using var image = new MagickImage(MagickColors.Red, width, height);
        if (exif != null)
            image.SetProfile(exif);

        using var bytes = new MemoryStream();
        image.Write(bytes, format);
        return bytes.ToArray();
    }
}
