using Borderland.Dreams.Data;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Borderland.Dreams.Services;

public class UserDataDeletionService(
    ApplicationDbContext context,
    UserManager<User> userManager) : IUserDataDeletionService
{
    public async Task<IdentityResult> DeleteAsync(User user)
    {
        await using var transaction = await context.Database.BeginTransactionAsync();

        var ownedDreams = await context.Dream
            .IgnoreQueryFilters()
            .Where(dream => dream.Dreamers.Any(dreamer =>
                dreamer.UserID == user.Id && dreamer.IsMainDreamer))
            .ToListAsync();

        foreach (var dream in ownedDreams)
            dream.IsDeleted = true;

        var dreamerRows = await context.Dreamer
            .Where(dreamer => dreamer.UserID == user.Id)
            .ToListAsync();

        if (dreamerRows.Count > 0)
            context.Dreamer.RemoveRange(dreamerRows);

        if (ownedDreams.Count > 0 || dreamerRows.Count > 0)
            await context.SaveChangesAsync();

        var result = await userManager.DeleteAsync(user);
        if (result.Succeeded)
            await transaction.CommitAsync();

        return result;
    }
}
