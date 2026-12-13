using System.Security.Claims;
using Borderland.Dreams.Authorization;
using Borderland.Dreams.Data;
using Borderland.Dreams.Enums;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Models;
using Borderland.Dreams.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Borderland.Dreams.Services;

/// <summary>
/// Service for managing private per-user favorite dreams with authorization and concurrency safety.
/// </summary>
public class FavoriteDreamService(
    ApplicationDbContext context,
    IAuthorizationService authorizationService,
    IAppTime appTime) : IFavoriteDreamService
{
    public async Task<bool> IsFavoritedAsync(int dreamId, string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
            return false;

        return await context.FavoriteDream
            .AsNoTracking()
            .AnyAsync(favorite => favorite.DreamID == dreamId && favorite.UserID == userId);
    }

    public async Task<FavoriteDreamServiceResult> SetFavoriteAsync(
        int cloudId,
        int dreamId,
        string userId,
        ClaimsPrincipal user,
        bool isFavorite)
    {
        if (string.IsNullOrWhiteSpace(userId))
            return new FavoriteDreamServiceResult(FavoriteDreamServiceStatus.NotAllowed);

        var dreamData = await context.Dream
            .AsNoTracking()
            .Where(d => d.ID == dreamId && d.CloudID == cloudId && !d.Cloud.IsDeleted)
            .Select(d => new
            {
                d.ID,
                d.CloudID,
                d.Status,
                Dreamers = d.Dreamers.Select(dreamer => new DreamerViewModel
                {
                    ID = dreamer.ID,
                    DreamID = dreamer.DreamID,
                    UserID = dreamer.UserID,
                    IsMainDreamer = dreamer.IsMainDreamer,
                    Name = string.Empty
                }).ToList()
            })
            .SingleOrDefaultAsync();

        if (dreamData == null)
            return new FavoriteDreamServiceResult(FavoriteDreamServiceStatus.NotFound);

        var dreamViewModel = new DreamViewModel
        {
            ID = dreamData.ID,
            CloudID = dreamData.CloudID,
            Status = dreamData.Status,
            Dreamers = dreamData.Dreamers
        };

        var authResult = await authorizationService.AuthorizeAsync(user, dreamViewModel, Operations.Read);
        if (!authResult.Succeeded)
            return new FavoriteDreamServiceResult(FavoriteDreamServiceStatus.NotAllowed);

        if (isFavorite)
        {
            var alreadyExists = await context.FavoriteDream
                .AsNoTracking()
                .AnyAsync(favorite => favorite.UserID == userId && favorite.DreamID == dreamId);
            if (alreadyExists)
                return new FavoriteDreamServiceResult(FavoriteDreamServiceStatus.Success);

            var favorite = new FavoriteDream
            {
                DreamID = dreamId,
                UserID = userId
            };
            context.FavoriteDream.Add(favorite);

            try
            {
                await context.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                // Detach the failed entity so the context stays clean, then treat unique-constraint races as idempotent.
                context.Entry(favorite).State = EntityState.Detached;
                var existsAfterRace = await context.FavoriteDream
                    .AsNoTracking()
                    .AnyAsync(f => f.UserID == userId && f.DreamID == dreamId);
                if (!existsAfterRace)
                    throw;
            }

            return new FavoriteDreamServiceResult(FavoriteDreamServiceStatus.Success);
        }

        await DeleteFavoriteRowAsync(dreamId, userId, ignoreQueryFilters: false);
        return new FavoriteDreamServiceResult(FavoriteDreamServiceStatus.Success);
    }

    public async Task<bool> RemoveFavoriteAsync(int dreamId, string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
            return false;

        return await DeleteFavoriteRowAsync(dreamId, userId, ignoreQueryFilters: true);
    }

    public async Task<IReadOnlyList<FavoriteDreamViewModel>> GetFavoritesForUserAsync(string userId, bool isAdmin)
    {
        if (string.IsNullOrWhiteSpace(userId))
            return [];

        var query = context.FavoriteDream
            .AsNoTracking()
            .Where(favorite => favorite.UserID == userId);

        if (!isAdmin)
        {
            query = query.Where(favorite =>
                (favorite.Dream.Status != DreamStatus.Draft && favorite.Dream.Status != DreamStatus.Hidden)
                || favorite.Dream.Dreamers.Any(dreamer => dreamer.UserID == userId));
        }

        var favorites = await query
            .OrderByDescending(favorite => favorite.CreatedAtUtc)
            .ThenByDescending(favorite => favorite.ID)
            .Select(favorite => new
            {
                favorite.DreamID,
                DreamName = favorite.Dream.Name,
                favorite.Dream.Status,
                CloudName = favorite.Dream.Cloud.Name,
                CloudSlug = favorite.Dream.Cloud.Slug,
                favorite.CreatedAtUtc
            })
            .ToListAsync();

        return favorites.Select(favorite => new FavoriteDreamViewModel
        {
            DreamID = favorite.DreamID,
            DreamName = favorite.DreamName,
            Status = favorite.Status,
            CloudName = favorite.CloudName,
            CloudSlug = favorite.CloudSlug,
            FavoritedAt = appTime.ToLocal(favorite.CreatedAtUtc)
        }).ToList();
    }

    private async Task<bool> DeleteFavoriteRowAsync(int dreamId, string userId, bool ignoreQueryFilters)
    {
        IQueryable<FavoriteDream> query = context.FavoriteDream;
        if (ignoreQueryFilters)
            query = query.IgnoreQueryFilters();

        var existing = await query
            .SingleOrDefaultAsync(favorite => favorite.UserID == userId && favorite.DreamID == dreamId);
        if (existing == null)
            return false;

        context.FavoriteDream.Remove(existing);
        try
        {
            await context.SaveChangesAsync();
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            context.Entry(existing).State = EntityState.Detached;
            return false;
        }
    }
}
