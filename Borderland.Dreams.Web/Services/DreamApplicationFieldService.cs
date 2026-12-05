using Borderland.Dreams.Data;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Middleware;
using Borderland.Dreams.Models;
using Borderland.Dreams.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace Borderland.Dreams.Services;

public class DreamApplicationFieldService(
    ApplicationDbContext context,
    ICloudNameResolver cloudNameResolver,
    IMapperFacade mapper) : IDreamApplicationFieldService
{
    private int CurrentCloudId => cloudNameResolver.CloudID > 0
        ? cloudNameResolver.CloudID
        : throw new InvalidOperationException("Dream application fields require an active cloud.");

    /// <summary>
    /// Returns this Cloud's application fields in the order dreamers see them.
    /// </summary>
    public async Task<IReadOnlyList<DreamApplicationFieldViewModel>> GetAll()
    {
        var fields = await context.DreamApplicationField
            .AsNoTracking()
            .Where(field => field.CloudID == CurrentCloudId)
            .OrderBy(field => field.DisplayOrder)
            .ThenBy(field => field.ID)
            .ToListAsync();
        return mapper.ToViewModels(fields);
    }

    /// <summary>
    /// Finds a field only within the active Cloud so field IDs cannot cross Cloud boundaries.
    /// </summary>
    public async Task<DreamApplicationFieldViewModel?> GetById(int fieldId)
    {
        var field = await GetField(fieldId);
        return field == null ? null : mapper.ToViewModel(field);
    }

    /// <summary>
    /// Adds a new field at the end of the active Cloud's application form.
    /// </summary>
    public async Task Create(DreamApplicationFieldViewModel viewModel)
    {
        var lastOrder = await context.DreamApplicationField
            .Where(field => field.CloudID == CurrentCloudId)
            .Select(field => (int?)field.DisplayOrder)
            .MaxAsync() ?? -1;

        context.DreamApplicationField.Add(new DreamApplicationField
        {
            CloudID = CurrentCloudId,
            Title = viewModel.Title.Trim(),
            HelpText = (viewModel.HelpText ?? string.Empty).Trim(),
            MaxCharacters = viewModel.MaxCharacters,
            DisplayOrder = lastOrder + 1
        });

        await context.SaveChangesAsync();
    }

    /// <summary>
    /// Updates a field's editable settings without changing its position or saved answers.
    /// </summary>
    /// <returns><see langword="true"/> if the field belongs to this Cloud and was updated.</returns>
    public async Task<bool> Update(DreamApplicationFieldViewModel viewModel)
    {
        var field = await GetField(viewModel.ID);
        if (field == null)
            return false;

        field.Title = viewModel.Title.Trim();
        field.HelpText = (viewModel.HelpText ?? string.Empty).Trim();
        field.MaxCharacters = viewModel.MaxCharacters;
        await context.SaveChangesAsync();
        return true;
    }

    /// <summary>
    /// Permanently removes a field; its saved answers are removed through the configured cascade (see ApplicationDbContext).
    /// </summary>
    /// <returns><see langword="true"/> if the field belonged to this Cloud and was deleted.</returns>
    public async Task<bool> Delete(int fieldId)
    {
        var field = await GetField(fieldId);
        if (field == null)
            return false;

        context.DreamApplicationField.Remove(field);
        await context.SaveChangesAsync();
        return true;
    }

    /// <summary>
    /// Moves a field one position within this Cloud's ordered application form.
    /// </summary>
    /// <param name="direction">Use -1 to move earlier or 1 to move later.</param>
    /// <returns><see langword="true"/> if the field moved; otherwise it was missing or already at that boundary.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="direction"/> is not -1 or 1.</exception>
    public async Task<bool> Move(int fieldId, int direction)
    {
        // Restrict movement to one adjacent position so callers can't skip or arbitrarily reorder fields.
        if (direction is not (-1 or 1))
            throw new ArgumentOutOfRangeException(nameof(direction));

        // Apply the same deterministic order as the list view before finding the field's adjacent position.
        var fields = await context.DreamApplicationField
            .Where(field => field.CloudID == CurrentCloudId)
            .OrderBy(field => field.DisplayOrder)
            .ThenBy(field => field.ID)
            .ToListAsync();
        var currentIndex = fields.FindIndex(field => field.ID == fieldId);
        var targetIndex = currentIndex + direction;
        // Keep the operation Cloud-scoped and leave boundary moves unchanged.
        if (currentIndex < 0 || targetIndex < 0 || targetIndex >= fields.Count)
            return false;

        // Swap the neighbors, then normalize positions so the order remains contiguous.
        (fields[currentIndex], fields[targetIndex]) = (fields[targetIndex], fields[currentIndex]);
        for (var index = 0; index < fields.Count; index++)
            fields[index].DisplayOrder = index;

        await context.SaveChangesAsync();
        return true;
    }

    /// <summary>
    /// Loads a tracked field only when it belongs to the active Cloud.
    /// </summary>
    private Task<DreamApplicationField?> GetField(int fieldId)
    {
        return context.DreamApplicationField
            .SingleOrDefaultAsync(field => field.ID == fieldId && field.CloudID == CurrentCloudId);
    }

}
