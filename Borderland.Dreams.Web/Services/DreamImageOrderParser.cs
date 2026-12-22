using Borderland.Dreams.Exceptions;
using Borderland.Dreams.Models;

namespace Borderland.Dreams.Services;

// A selection is either an image that already exists or a newly uploaded one, never both.
internal abstract record ImageSelection;
internal sealed record ExistingImageSelection(DreamImage Image) : ImageSelection;
internal sealed record NewImageSelection(int UploadIndex) : ImageSelection;

internal static class DreamImageOrderParser
{
    /// <summary>
    /// Turns the submitted image order into typed selections and checks every item
    /// against the dream's current images and the uploaded files, because form data can't be trusted.
    /// Each item is either "existing:&lt;imageId&gt;" for an image the dream already has,
    /// or "new:&lt;uploadIndex&gt;" for a file in the current upload list (zero-based).
    /// Images left out of the order are not in the result, and the caller marks them for deletion.
    /// </summary>
    /// <param name="imageOrder">The submitted items, in the order the user wants them shown.</param>
    /// <param name="uploadCount">The number of uploaded files. Every index from 0 to this value minus 1 must appear exactly once.</param>
    /// <param name="currentImages">The dream's images that are not pending deletion.</param>
    /// <returns>One selection per input item, in the same order.</returns>
    /// <exception cref="ImageValidationException">
    /// An item is malformed, refers to an unknown image or upload, appears twice,
    /// or an uploaded file is missing from the order.
    /// </exception>
    public static List<ImageSelection> Parse(
        IReadOnlyList<string> imageOrder,
        int uploadCount,
        IReadOnlyCollection<DreamImage> currentImages)
    {
        // Example, with current images 12 and 15 and two uploads:
        //
        //   imageOrder    = ["new:1", "existing:15", "new:0", "existing:12"]
        //   uploadCount   = 2
        //   currentImages = [DreamImage(ID: 12), DreamImage(ID: 15)]
        //
        // Result, where the list position is the final display order:
        //
        //   [
        //     NewImageSelection(UploadIndex: 1),
        //     ExistingImageSelection(Image: DreamImage(ID: 15)),
        //     NewImageSelection(UploadIndex: 0),
        //     ExistingImageSelection(Image: DreamImage(ID: 12))
        //   ]
        //
        // Invalid input throws DreamImageValidationException, for example:
        //   "existing:99" (not this dream's image), "new:2" with only two uploads,
        //   "existing:12" listed twice, or "photo:1" (wrong key).

        var currentById = currentImages.ToDictionary(image => image.ID);
        var seenExistingIds = new HashSet<int>();
        var seenNewIndexes = new HashSet<int>();
        var selections = new List<ImageSelection>(imageOrder.Count);

        foreach (var item in imageOrder)
        {
            var separator = item.IndexOf(':');
            if (separator <= 0 || !int.TryParse(item.AsSpan(separator + 1), out var value))
                throw Invalid();

            var kind = item[..separator];
            if (kind == "existing" && currentById.TryGetValue(value, out var image) && seenExistingIds.Add(value))
                selections.Add(new ExistingImageSelection(image));
            else if (kind == "new" && value >= 0 && value < uploadCount && seenNewIndexes.Add(value))
                selections.Add(new NewImageSelection(value));
            else
                throw Invalid();
        }

        // Every upload must be placed somewhere, otherwise it would be silently dropped.
        if (seenNewIndexes.Count != uploadCount)
            throw Invalid();

        return selections;
    }

    private static ImageValidationException Invalid() => new("The image order was invalid. Review the selected images and try again.");
}