using Borderland.Dreams.Exceptions;
using Borderland.Dreams.Models;
using Borderland.Dreams.Services;

namespace Borderland.Dreams.Tests;

public class DreamImageOrderParserTests
{
    [Fact]
    public void ParseReturnsSelectionsInTheSubmittedOrder()
    {
        var current = CreateImages(12, 15);

        var result = DreamImageOrderParser.Parse(
            ["new:1", "existing:15", "new:0", "existing:12"],
            2,
            current);

        Assert.Equal(4, result.Count);
        Assert.Equal(1, Assert.IsType<NewImageSelection>(result[0]).UploadIndex);
        Assert.Equal(15, Assert.IsType<ExistingImageSelection>(result[1]).Image.ID);
        Assert.Equal(0, Assert.IsType<NewImageSelection>(result[2]).UploadIndex);
        Assert.Equal(12, Assert.IsType<ExistingImageSelection>(result[3]).Image.ID);
    }

    [Fact]
    public void ParseReturnsTheSameImageInstancesAsTheCurrentImages()
    {
        // The service marks images as deleted by reference, so the parser must not copy them.
        var current = CreateImages(12);

        var result = DreamImageOrderParser.Parse(["existing:12"], 0, current);

        Assert.Same(current[0], Assert.IsType<ExistingImageSelection>(result[0]).Image);
    }

    [Fact]
    public void ParseReturnsEmptyListWhenNothingIsSubmitted()
    {
        var result = DreamImageOrderParser.Parse([], 0, CreateImages(12));

        Assert.Empty(result);
    }

    [Fact]
    public void ParseOmitsCurrentImagesThatAreLeftOut()
    {
        var current = CreateImages(12, 15);

        var result = DreamImageOrderParser.Parse(["existing:15"], 0, current);

        var selection = Assert.IsType<ExistingImageSelection>(Assert.Single(result));
        Assert.Equal(15, selection.Image.ID);
    }

    [Theory]
    [InlineData("existing:99")]   // Not one of this dream's images.
    [InlineData("existing:0")]
    [InlineData("existing:-1")]
    [InlineData("new:2")]         // Only two uploads, so the valid indexes are 0 and 1.
    [InlineData("new:-1")]
    [InlineData("photo:1")]       // Unknown kind.
    [InlineData("existing")]      // No separator.
    [InlineData(":1")]            // Empty kind.
    [InlineData("existing:")]     // Empty value.
    [InlineData("existing:abc")]
    [InlineData("")]
    public void ParseRejectsInvalidItems(string item)
    {
        var current = CreateImages(12);

        Assert.Throws<ImageValidationException>(() =>
            DreamImageOrderParser.Parse([item, "new:0", "new:1"], 2, current));
    }

    [Fact]
    public void ParseRejectsAnExistingImageListedTwice()
    {
        var current = CreateImages(12);

        Assert.Throws<ImageValidationException>(() =>
            DreamImageOrderParser.Parse(["existing:12", "existing:12"], 0, current));
    }

    [Fact]
    public void ParseRejectsAnUploadListedTwice()
    {
        Assert.Throws<ImageValidationException>(() =>
            DreamImageOrderParser.Parse(["new:0", "new:0"], 1, []));
    }

    [Fact]
    public void ParseRejectsAnUploadThatIsMissingFromTheOrder()
    {
        // Two files were uploaded but only one is placed, so the other would be silently dropped.
        Assert.Throws<ImageValidationException>(() =>
            DreamImageOrderParser.Parse(["new:0"], 2, []));
    }

    [Fact]
    public void ParseRejectsAnOrderThatReferencesUploadsWhenThereAreNone()
    {
        Assert.Throws<ImageValidationException>(() =>
            DreamImageOrderParser.Parse(["new:0"], 0, []));
    }

    [Fact]
    public void ParseRejectsAnImageThatIsNotInTheCurrentImages()
    {
        // The service leaves images pending deletion out of the current images,
        // so a posted id for one of them must be treated as unknown.
        var current = CreateImages(12);

        var exception = Assert.Throws<ImageValidationException>(() =>
            DreamImageOrderParser.Parse(["existing:12", "existing:13"], 0, current));

        Assert.Contains("order was invalid", exception.Message);
    }

    // Creates images with the given ids. StoragePath is required by the model but irrelevant to the parser.
    private static DreamImage[] CreateImages(params int[] ids) =>
        ids.Select(id => new DreamImage { ID = id, StoragePath = $"test/{id}.jpg" }).ToArray();
}